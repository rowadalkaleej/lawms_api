using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Notifications;
using Application.DTOs.Admin;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;
using Microsoft.Extensions.Caching.Memory;

namespace Infrastructure.Tasks;

/// <summary>
/// Task visibility (A2, A3, 09 SC3): standalone or the item is visible (IN set), and scheduled tasks only for their
/// managers and the item's supervisors. The only place the rule lives (R1, R13).
/// </summary>
internal sealed class TaskAccess(ApplicationDbContext db, IWorkItemAccess items, PermissionHolders holders) : ITaskAccess
{
    public IQueryable<WorkTask> Visible(IQueryable<WorkTask> tasks, WorkItemViewer viewer)
    {
        // Tasks always reference an existing item (FK), so "not hidden" = "visible" (perf review 2026-12-15: IN (visible)
        // scanned every work item on each query; the hidden set comes from the small partial index).
        var hiddenItems = items.HiddenIds(viewer);
        var q = tasks.Where(t => t.WorkItemId == null || !hiddenItems.Contains(t.WorkItemId.Value));
        if (viewer.Has(Permissions.Tasks.Assign))
            return q;   // a task manager of every task they can see

        var me = viewer.UserId;
        var owned = db.WorkItemPeople.Where(p => p.UserId == me && p.Role == WorkItemRoles.Owner).Select(p => p.WorkItemId);
        if (viewer.Manages)
            return q.Where(t => t.Status != TaskStatuses.Scheduled || t.CreatedById == me || t.WorkItemId != null);
        if (viewer.Has(Permissions.Reviews.Perform))
        {
            var onItems = db.WorkItemPeople.Where(p => p.UserId == me).Select(p => p.WorkItemId);
            return q.Where(t => t.Status != TaskStatuses.Scheduled || t.CreatedById == me
                                || (t.WorkItemId != null && onItems.Contains(t.WorkItemId.Value)));
        }
        return q.Where(t => t.Status != TaskStatuses.Scheduled || t.CreatedById == me
                            || (t.WorkItemId != null && owned.Contains(t.WorkItemId.Value)));
    }

    public async Task<IReadOnlySet<Guid>> WhoCanSeeAsync(Guid taskId, IEnumerable<Guid> userIds, CancellationToken ct = default)
    {
        var task = await db.Tasks.AsNoTracking().Where(t => t.Id == taskId)
            .Select(t => new
            {
                t.WorkItemId, t.Status, t.CreatedById,
                Restricted = db.WorkItems.Any(w => w.Id == t.WorkItemId && w.Confidentiality != Confidentiality.Internal),
            }).FirstOrDefaultAsync(ct);
        if (task is null)
            return new HashSet<Guid>();
        var readers = await holders.AssignableAmongAsync(Permissions.Tasks.Read, task.Restricted, [.. userIds.Distinct()], ct);
        IReadOnlySet<Guid> seers = task.WorkItemId is { } itemId ? await items.WhoCanSeeAsync(itemId, readers, ct) : readers;
        if (task.Status != TaskStatuses.Scheduled || seers.Count == 0)
            return seers;

        // Scheduled: only task managers and supervisors on the item (09 SC3).
        var candidates = seers.ToList();
        var result = new HashSet<Guid>(candidates.Where(u => u == task.CreatedById));
        result.UnionWith(await holders.AmongAsync(Permissions.Tasks.Assign, candidates, ct));
        if (task.WorkItemId is { } id)
        {
            var people = await db.WorkItemPeople.AsNoTracking().Where(p => p.WorkItemId == id && candidates.Contains(p.UserId))
                .Select(p => new { p.UserId, p.Role }).ToListAsync(ct);
            result.UnionWith(people.Where(p => p.Role == WorkItemRoles.Owner).Select(p => p.UserId));
            result.UnionWith(await holders.AmongAsync(Permissions.WorkItems.Manage, candidates, ct));
            result.UnionWith(await holders.AmongAsync(Permissions.Reviews.Perform, [.. people.Select(p => p.UserId)], ct));
        }
        return result;
    }
}

/// <summary>Notification recipients of a task must still be able to see it at dispatch (C2, R1).</summary>
internal sealed class TaskNotificationSubjectAccess(ITaskAccess access) : INotificationSubjectAccess
{
    public string Kind => TaskTexts.SubjectKind;

    public async Task<IReadOnlySet<Guid>> WhoCanSeeAsync(string subjectId, IReadOnlyCollection<Guid> userIds, CancellationToken ct = default) =>
        Guid.TryParse(subjectId, out var id) ? await access.WhoCanSeeAsync(id, userIds, ct) : new HashSet<Guid>();
}

/// <summary>Per-year counter row (same pattern as work items). Runs inside the create transaction.</summary>
internal sealed class TaskReferenceGenerator(ApplicationDbContext db)
{
    public async Task<int> NextAsync(int year, CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""
            INSERT INTO lawms.task_counters (year, last_value) VALUES ({year}, 1)
            ON CONFLICT (year) DO UPDATE SET last_value = lawms.task_counters.last_value + 1
            RETURNING last_value AS "Value"
            """).ToListAsync(ct)).Single();
}

/// <summary>The single task settings row, cached 60 s and dropped on change.</summary>
internal sealed class TaskSettingsStore(ApplicationDbContext db, IMemoryCache cache)
{
    private const string Key = "tasks:settings";

    public async Task<TaskSettings> GetAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(Key, out TaskSettings? cached) && cached is not null)
            return cached;
        var row = await db.TaskSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == TaskSettings.SingletonId, ct) ?? TaskSettings.Default();
        cache.Set(Key, row, TimeSpan.FromSeconds(60));
        return row;
    }

    public void Invalidate() => cache.Remove(Key);
}

/// <summary>Working-time arithmetic for tasks (09 §1 release time, 03-design §8 due soon).</summary>
internal static class TaskClock
{
    /// <summary>Start of working time on the start date, or on the next working day (09 §1, my reading of Q40).</summary>
    public static DateTime ReleaseAt(WorkingTimeCalendar calendar, DateOnly startDate)
    {
        var midnight = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(startDate.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified), calendar.Zone);
        return calendar.NextOpen(midnight);
    }

    /// <summary>The date <paramref name="days"/> working days after <paramref name="from"/>.</summary>
    public static DateOnly AddWorkingDays(WorkingTimeCalendar calendar, DateOnly from, int days)
    {
        var date = from;
        for (var i = 0; days > 0 && i < 3700; i++)
        {
            date = date.AddDays(1);
            if (calendar.IsWorkingDate(date)) days--;
        }
        return date;
    }
}

/// <summary>Texts and payload helpers shared by the task services.</summary>
internal static class TaskTexts
{
    public const string SubjectKind = "task";
    public const string EntityName = "Task";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Link(string reference) => $"/tasks/{reference}";

    public static NotificationSubject Subject(WorkTask task) => new(SubjectKind, task.Id.ToString(), task.Reference, Link(task.Reference));

    /// <summary>Template values: the title only travels for tasks that are internal (standalone or internal item) (Q27).</summary>
    public static Dictionary<string, string> Params(WorkTask task, string confidentiality, params (string Key, string Value)[] extra)
    {
        var p = new Dictionary<string, string> { ["ref"] = task.Reference, ["conf"] = confidentiality };
        if (confidentiality == Confidentiality.Internal)
            p["title"] = task.Title;
        foreach (var (k, v) in extra)
            p[k] = v;
        return p;
    }

    /// <summary>Pending action titles appear in reminder emails: reference only for restricted tasks (C3).</summary>
    public static (string En, string Ar) PendingTitle(WorkTask task, string confidentiality) =>
        confidentiality == Confidentiality.Internal
            ? (task.Title, task.Title)
            : ($"Restricted task {task.Reference}", $"مهمة مقيدة {task.Reference}");

    public static string Data(object value) => JsonSerializer.Serialize(value, Json);
}

/// <summary>
/// T4 (Q4): on a restricted item every task person (assignee, reviewer, participants, invitees) must be on
/// the item. Missing people are added as members only when the caller confirms and may manage the item's people;
/// the item's history says why, they are notified, and it is audited (R2). The department manager who takes something on
/// joins without being asked.
/// </summary>
internal sealed class TaskItemMembership(
    ApplicationDbContext db, INotificationPublisher publisher, IAuditService audit, TimeProvider time)
{
    /// <summary>People not on the item, when the item needs them to be. Empty for internal items.</summary>
    public static IReadOnlyList<Guid> Missing(WorkItem item, IEnumerable<Guid> people) =>
        item.Confidentiality == Confidentiality.Internal ? [] : [.. people.Distinct().Where(u => !item.IsOnItem(u))];

    /// <summary>
    /// Checks T4 and adds the missing people when allowed. <paramref name="item"/> must be tracked with its people.
    /// Returns who was added, or the error to give back.
    /// </summary>
    public async Task<Result<IReadOnlyList<Guid>>> EnsureAsync(WorkItem? item, IEnumerable<Guid> people, bool confirm, WorkItemViewer viewer,
        string forReference, CancellationToken ct)
    {
        if (item is null)
            return Result.Success<IReadOnlyList<Guid>>([]);
        var missing = Missing(item, people);
        if (missing.Count == 0)
            return Result.Success<IReadOnlyList<Guid>>([]);
        var canAdd = !item.IsArchived && !WorkItemStatuses.IsFinished(item.Status) && (item.OwnerId == viewer.UserId || viewer.Manages);
        var onlyTheManager = viewer.FullAccess && missing.All(u => u == viewer.UserId);
        if (!canAdd || !(confirm || onlyTheManager))
            return TaskErrors.PersonNotOnItem(missing, canAdd);
        if (item.People.Count + missing.Count > WorkItemLimits.MaxPeople)
            return WorkItemErrors.TooManyPeople;

        var now = time.GetUtcNow().UtcDateTime;
        var added = item.AddMembers(missing, viewer.UserId, now);
        if (added.Count == 0)
            return Result.Success<IReadOnlyList<Guid>>([]);
        db.WorkItemActivities.Add(WorkItemActivity.Create(item.Id, WorkItemActivityKinds.AddedAsMemberForTask, viewer.UserId,
            TaskTexts.Data(new { people = added.Select(u => new { userId = u, role = WorkItemRoles.Member }), reference = forReference }), now));
        publisher.Publish(new NotificationRequest(NotificationTypes.WorkItemPeopleAdded, RecipientSpec.Users(added), viewer.UserId,
            WorkItemTexts.Subject(item), WorkItemTexts.Params(item, ("role", WorkItemRoles.Member))));
        await audit.LogAsync(AuditAction.WorkItemPeopleChanged, AuditOutcome.Success, WorkItemTexts.EntityName, item.Id.ToString(),
            $"Added people to work item {item.Reference} for {forReference}.",
            newValues: new { item.Reference, Added = added, For = forReference }, ct: ct);
        return Result.Success(added);
    }

    public static async Task<IReadOnlyList<UserReference>> RefsAsync(ApplicationDbContext db, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var refs = await People.RefsAsync(db, ids, ct);
        return [.. ids.Where(refs.ContainsKey).Select(i => refs[i])];
    }
}

/// <summary>Texts and payload helpers for calendar events.</summary>
internal static class CalendarTexts
{
    public const string SubjectKind = "calendar_event";
    public const string EntityName = "CalendarEvent";

    public static string Link(CalendarEvent e) => $"/calendar?date={e.EventDate:yyyy-MM-dd}&event={e.Id}";

    public static NotificationSubject Subject(CalendarEvent e) => new(SubjectKind, e.Id.ToString(), null, Link(e));
}
