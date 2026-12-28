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

    /// <summary>Live denials of a permission set by an administrator. A denial wins over being assigned (feature 11, 09 RR4).</summary>
    public IQueryable<UserPermissionOverride> Denials(string permission)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return db.UserPermissionOverrides.Where(o => o.Permission == permission && o.IsActive && !o.IsGranted && (o.ExpiresAtUtc == null || o.ExpiresAtUtc > now));
    }

    /// <summary>
    /// Active users among <paramref name="userIds"/> who can be assigned to a record for reading: on a restricted one being assigned is
    /// enough, unless the permission is denied (RR2, RR4, RR5); on an internal one they need the permission.
    /// </summary>
    public async Task<HashSet<Guid>> AssignableAmongAsync(string permission, bool restricted, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        if (!restricted) return await ActiveAmongAsync(permission, userIds, ct);
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var denied = Denials(permission);
        return await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.IsActive && !denied.Any(o => o.UserId == u.Id))
            .Select(u => u.Id).ToHashSetAsync(ct);
    }

    /// <summary>Who a restricted record can be open to: the people of its item and report, and the department managers.</summary>
    public async Task<IReadOnlyList<Guid>> RestrictedAudienceAsync(Guid? workItemId, Guid? reportId, CancellationToken ct) =>
        await db.WorkItemPeople.Where(p => p.WorkItemId == workItemId).Select(p => p.UserId)
            .Union(db.ReportPeople.Where(p => p.ReportId == reportId).Select(p => p.UserId))
            .Union(db.UserRoles.Where(ur => db.RoleClaims.Any(c => c.RoleId == ur.RoleId && c.ClaimType == Permissions.ClaimType
                && c.ClaimValue == Permissions.Records.FullAccess)).Select(ur => ur.UserId)).ToListAsync(ct);

    /// <summary>Active users who open every restricted record: the department manager (FA1).</summary>
    public Task<HashSet<Guid>> FullAccessAmongAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct) =>
        ActiveAmongAsync(Permissions.Records.FullAccess, userIds, ct);
}

/// <summary>The visibility rule (feature 11, 09 §2–§3): internal ∨ on the item (and not denied) ∨ the department manager.</summary>
internal sealed class WorkItemAccess(ApplicationDbContext db, ICurrentUser currentUser, PermissionHolders holders) : IWorkItemAccess
{
    public WorkItemViewer CurrentViewer => new(currentUser.UserId, currentUser.Permissions);

    public IQueryable<WorkItem> Visible(IQueryable<WorkItem> items, WorkItemViewer viewer)
    {
        if (viewer.FullAccess) return items;
        var mine = Mine(viewer);
        return items.Where(w => w.Confidentiality == Confidentiality.Internal || mine.Contains(w.Id));
    }

    /// <summary>IN (the viewer's items): built once per query from ix_work_item_people_user (P1), cheap to plan.</summary>
    private IQueryable<Guid> Mine(WorkItemViewer viewer)
    {
        var me = viewer.UserId;
        var mine = db.WorkItemPeople.Where(p => p.UserId == me);
        if (!viewer.Has(Permissions.WorkItems.Read))   // assigned without the permission: fine, unless it was denied
        {
            var denied = holders.Denials(Permissions.WorkItems.Read);
            mine = mine.Where(p => !denied.Any(o => o.UserId == p.UserId));
        }
        return mine.Select(p => p.WorkItemId);
    }

    public IQueryable<Guid> VisibleIds(WorkItemViewer viewer) => Visible(db.WorkItems, viewer).Select(w => w.Id);

    public IQueryable<Guid> HiddenIds(WorkItemViewer viewer)
    {
        if (viewer.FullAccess) return db.WorkItems.Where(_ => false).Select(w => w.Id);
        var mine = Mine(viewer);
        return db.WorkItems.Where(w => w.Confidentiality != Confidentiality.Internal && !mine.Contains(w.Id)).Select(w => w.Id);
    }

    public async Task<IReadOnlySet<Guid>> WhoCanSeeAsync(Guid workItemId, IEnumerable<Guid> userIds, CancellationToken ct = default)
    {
        var item = await db.WorkItems.AsNoTracking().Where(w => w.Id == workItemId).Select(w => new { w.Confidentiality }).FirstOrDefaultAsync(ct);
        if (item is null)
            return new HashSet<Guid>();
        var restricted = item.Confidentiality != Confidentiality.Internal;
        var asked = userIds.Distinct().ToList();
        var readers = await holders.AssignableAmongAsync(Permissions.WorkItems.Read, restricted, asked, ct);
        if (!restricted || asked.Count == 0)
            return readers;

        var candidates = readers.ToList();
        var seers = await db.WorkItemPeople.AsNoTracking()
            .Where(p => p.WorkItemId == workItemId && candidates.Contains(p.UserId)).Select(p => p.UserId).ToHashSetAsync(ct);
        seers.UnionWith(await holders.FullAccessAmongAsync(asked, ct));
        return seers;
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

    /// <summary>Pending action titles are shown in reminder emails: reference-only text for restricted items (C3).</summary>
    public static (string En, string Ar) PendingTitle(WorkItem item) =>
        item.Confidentiality == Confidentiality.Internal
            ? (item.Title, item.Title)
            : ($"Restricted work item {item.Reference}", $"موضوع عمل مقيد {item.Reference}");

    public static string Data(object value) => JsonSerializer.Serialize(value, Json);
}
