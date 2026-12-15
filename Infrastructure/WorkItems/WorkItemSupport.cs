using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Notifications;
using Application.Interfaces;
using Infrastructure.Persistence;
using Microsoft.Extensions.Caching.Memory;

namespace Infrastructure.WorkItems;

/// <summary>"Today" and the reference year in the app time zone (C17: Feature 04 working-time settings).</summary>
internal sealed class AppCalendar(ApplicationDbContext db, TimeProvider time)
{
    public async Task<DateOnly> TodayAsync(CancellationToken ct)
    {
        var zoneId = await db.WorkingTimeSettings.AsNoTracking().Where(w => w.Id == 1).Select(w => w.TimeZone).FirstOrDefaultAsync(ct)
                     ?? WorkingTime.DefaultTimeZone;
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId); }
        catch (TimeZoneNotFoundException) { zone = TimeZoneInfo.FindSystemTimeZoneById(WorkingTime.DefaultTimeZone); }
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).DateTime);
    }
}

/// <summary>The single settings row, cached 60 s (C8: IMemoryCache) and dropped on change.</summary>
internal sealed class WorkItemSettingsStore(ApplicationDbContext db, IMemoryCache cache)
{
    private const string Key = "work_items:settings";

    public async Task<WorkItemSettings> GetAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(Key, out WorkItemSettings? cached) && cached is not null)
            return cached;
        var row = await db.WorkItemSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == WorkItemSettings.SingletonId, ct)
                  ?? WorkItemSettings.Default();
        cache.Set(Key, row, TimeSpan.FromSeconds(60));
        return row;
    }

    public void Invalidate() => cache.Remove(Key);
}

/// <summary>Per-year counter row (A6). Must run inside the create transaction so a rollback gives the number back.</summary>
internal sealed class WorkItemReferenceGenerator(ApplicationDbContext db)
{
    public async Task<int> NextAsync(int year, CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""
            INSERT INTO lawms.work_item_counters (year, last_value) VALUES ({year}, 1)
            ON CONFLICT (year) DO UPDATE SET last_value = lawms.work_item_counters.last_value + 1
            RETURNING last_value AS "Value"
            """).ToListAsync(ct)).Single();
}

/// <summary>Who holds a permission among some users: active roles + live grants − live denials (same rule as Feature 01).</summary>
internal sealed class PermissionHolders(ApplicationDbContext db, TimeProvider time)
{
    public async Task<HashSet<Guid>> AmongAsync(string permission, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        if (userIds.Count == 0)
            return [];
        var ids = userIds.ToList();
        var now = time.GetUtcNow().UtcDateTime;
        var viaRoles = await (
            from ur in db.UserRoles
            join r in db.Roles on ur.RoleId equals r.Id
            where ids.Contains(ur.UserId) && r.IsActive
                  && db.RoleClaims.Any(rc => rc.RoleId == r.Id && rc.ClaimType == Permissions.ClaimType && rc.ClaimValue == permission)
            select ur.UserId).Distinct().ToListAsync(ct);
        var overrides = await db.UserPermissionOverrides.AsNoTracking()
            .Where(o => ids.Contains(o.UserId) && o.Permission == permission && o.IsActive && (o.ExpiresAtUtc == null || o.ExpiresAtUtc > now))
            .Select(o => new { o.UserId, o.IsGranted }).ToListAsync(ct);
        var holders = new HashSet<Guid>(viaRoles);
        holders.UnionWith(overrides.Where(o => o.IsGranted).Select(o => o.UserId));
        holders.ExceptWith(overrides.Where(o => !o.IsGranted).Select(o => o.UserId));
        return holders;
    }

    /// <summary>Active users among <paramref name="userIds"/> who hold the permission.</summary>
    public async Task<HashSet<Guid>> ActiveAmongAsync(string permission, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var ids = userIds.Distinct().ToList();
        var active = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.IsActive).Select(u => u.Id).ToListAsync(ct);
        return await AmongAsync(permission, active, ct);
    }
}

/// <summary>The visibility rule (A1, A2, W8): internal ∨ on the item ∨ (confidential ∧ records.view_confidential).</summary>
internal sealed class WorkItemAccess(ApplicationDbContext db, ICurrentUser currentUser, PermissionHolders holders) : IWorkItemAccess
{
    public WorkItemViewer CurrentViewer => new(currentUser.UserId, currentUser.Permissions);

    public IQueryable<WorkItem> Visible(IQueryable<WorkItem> items, WorkItemViewer viewer)
    {
        var me = viewer.UserId;
        // IN (the viewer's items): built once per query from ix_work_item_people_user (P1), cheap to plan.
        var mine = db.WorkItemPeople.Where(p => p.UserId == me).Select(p => p.WorkItemId);
        return viewer.CanViewConfidential
            ? items.Where(w => w.Confidentiality != Confidentiality.Restricted || mine.Contains(w.Id))
            : items.Where(w => w.Confidentiality == Confidentiality.Internal || mine.Contains(w.Id));
    }

    public IQueryable<Guid> VisibleIds(WorkItemViewer viewer) => Visible(db.WorkItems, viewer).Select(w => w.Id);

    public IQueryable<Guid> HiddenIds(WorkItemViewer viewer)
    {
        var me = viewer.UserId;
        var mine = db.WorkItemPeople.Where(p => p.UserId == me).Select(p => p.WorkItemId);
        return viewer.CanViewConfidential
            ? db.WorkItems.Where(w => w.Confidentiality == Confidentiality.Restricted && !mine.Contains(w.Id)).Select(w => w.Id)
            : db.WorkItems.Where(w => w.Confidentiality != Confidentiality.Internal && !mine.Contains(w.Id)).Select(w => w.Id);
    }

    public async Task<IReadOnlySet<Guid>> WhoCanSeeAsync(Guid workItemId, IEnumerable<Guid> userIds, CancellationToken ct = default)
    {
        var item = await db.WorkItems.AsNoTracking().Where(w => w.Id == workItemId).Select(w => new { w.Confidentiality }).FirstOrDefaultAsync(ct);
        if (item is null)
            return new HashSet<Guid>();
        var readers = await holders.ActiveAmongAsync(Permissions.WorkItems.Read, [.. userIds.Distinct()], ct);
        if (item.Confidentiality == Confidentiality.Internal || readers.Count == 0)
            return readers;

        var candidates = readers.ToList();
        var onItem = await db.WorkItemPeople.AsNoTracking()
            .Where(p => p.WorkItemId == workItemId && candidates.Contains(p.UserId)).Select(p => p.UserId).ToListAsync(ct);
        var result = new HashSet<Guid>(onItem);
        if (item.Confidentiality == Confidentiality.Confidential)
            result.UnionWith(await holders.AmongAsync(Permissions.Records.ViewConfidential, candidates, ct));
        return result;
    }
}

/// <summary>Notification recipients of a work item must still be able to see it at dispatch (C2).</summary>
internal sealed class WorkItemNotificationSubjectAccess(IWorkItemAccess access) : INotificationSubjectAccess
{
    public string Kind => WorkItemTexts.SubjectKind;

    public async Task<IReadOnlySet<Guid>> WhoCanSeeAsync(string subjectId, IReadOnlyCollection<Guid> userIds, CancellationToken ct = default)
    {
        if (!Guid.TryParse(subjectId, out var id))
            return new HashSet<Guid>();
        // A deleted item has no row: nobody gets the notice except the "deleted" type, which is sent before the delete commits.
        return await access.WhoCanSeeAsync(id, userIds, ct);
    }
}

/// <summary>Texts and payload helpers shared by the work item services.</summary>
internal static class WorkItemTexts
{
    public const string SubjectKind = "work_item";
    public const string EntityName = "WorkItem";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Link(string reference) => $"/work-items/{reference}";

    public static NotificationSubject Subject(WorkItem item) =>
        new(SubjectKind, item.Id.ToString(), item.Reference, Link(item.Reference));

    /// <summary>Template values: the title only travels for internal items (W14).</summary>
    public static Dictionary<string, string> Params(WorkItem item, params (string Key, string Value)[] extra)
    {
        var p = new Dictionary<string, string> { ["ref"] = item.Reference, ["conf"] = item.Confidentiality };
        if (item.Confidentiality == Confidentiality.Internal)
            p["title"] = item.Title;
        foreach (var (k, v) in extra)
            p[k] = v;
        return p;
    }

    /// <summary>Pending action titles are shown in reminder emails: reference-only text for confidential / restricted items (C3).</summary>
    public static (string En, string Ar) PendingTitle(WorkItem item) =>
        item.Confidentiality == Confidentiality.Internal
            ? (item.Title, item.Title)
            : ($"Confidential work item {item.Reference}", $"موضوع عمل سري {item.Reference}");

    public static string Data(object value) => JsonSerializer.Serialize(value, Json);
}
