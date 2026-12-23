using Microsoft.Extensions.Caching.Memory;
using Domain.Errors;
using Application.Abstractions.Authentication;
using Application.DTOs.Admin;
using Application.DTOs.Kpis;
using Application.Interfaces;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Kpis;

/// <summary>
/// What every KPI query needs (03-design §3–§5): the viewer, the listed people (<c>workPeople</c>), who may see whose
/// numbers, and rule V: one's own numbers count everything. Managers count internal and confidential work as totals and times, but
/// lists only name records they are assigned to (feature 10, 09 §4). Restricted work counts only for the person who did it.
/// </summary>
internal sealed class KpiScope(
    KpiCache cache,
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess items,
    ITaskAccess tasks,
    IReportAccess reports,
    ICorrespondenceAccess letters,
    PermissionHolders holders,
    IAvailabilityReader availability,
    AppCalendar calendar,
    WorkingTimeStore workingTime,
    TimeProvider time)
{
    private WorkItemViewer? _actAs;

    /// <summary>Jobs (digest X4, alerts X5) compute numbers as another viewer: rule V then uses that person's rights.</summary>
    public void ActAs(WorkItemViewer viewer) { _actAs = viewer; }

    public Guid Me => _actAs?.UserId ?? currentUser.UserId;
    public WorkItemViewer Viewer => _actAs ?? items.CurrentViewer;
    public DateTime Now => time.GetUtcNow().UtcDateTime;

    private KpiSettings? _settings;
    private WorkingTimeCalendar? _calendar;
    private DateOnly? _today;

    public async Task<KpiSettings> SettingsAsync(CancellationToken ct) =>
        _settings ??= await db.KpiSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? KpiSettings.Default();

    public async Task<WorkingTimeCalendar> CalendarAsync(CancellationToken ct) => _calendar ??= await workingTime.CalendarAsync(ct);

    public async Task<DateOnly> TodayAsync(CancellationToken ct) => _today ??= await calendar.TodayAsync(ct);

    public bool CanViewTeam => Viewer.Has(Permissions.Performance.ViewTeam);
    public bool CanViewWorkload => Viewer.Has(Permissions.Workload.View);
    public bool CanViewDashboard => Viewer.Has(Permissions.Dashboard.View);

    // ── cache (02-architecture A8) ──

    public KpiCache Cache => cache;

    /// <summary>A viewer's own copy for <paramref name="ttl"/>; failures are never kept.</summary>
    public async Task<Result<T>> CachedAsync<T>(string key, TimeSpan ttl, Func<Task<Result<T>>> make)
    {
        if (cache.TryGet<T>(Me, key, out var hit)) return hit!;
        var r = await make();
        if (r.IsSuccess) cache.Set(Me, key, ttl, r.Value);
        return r;
    }

    public async Task<T> CachedValueAsync<T>(string key, TimeSpan ttl, Func<Task<T>> make)
    {
        if (cache.TryGet<T>(Me, key, out var hit)) return hit!;
        var v = await make();
        cache.Set(Me, key, ttl, v);
        return v;
    }

    // ── rule V ──

    private bool CountsTeam => CanViewTeam || CanViewWorkload;

    private IQueryable<Guid> RestrictedItems => db.WorkItems.Where(w => w.Confidentiality == Confidentiality.Restricted).Select(w => w.Id);

    /// <summary>Tasks behind totals and times. For anything that names a task, use <see cref="VisibleTasks"/>.</summary>
    public IQueryable<WorkTask> CountableTasks(Guid? person)
    {
        if (person == Me || !CountsTeam) return VisibleTasks(person);
        var restricted = RestrictedItems;
        return db.Tasks.AsNoTracking().Where(t => t.WorkItemId == null || !restricted.Contains(t.WorkItemId.Value));
    }

    /// <summary>Work items behind totals. For anything that names an item, use <see cref="VisibleItems"/>.</summary>
    public IQueryable<WorkItem> CountableItems(Guid? person) =>
        person == Me || !CountsTeam ? VisibleItems(person) : db.WorkItems.AsNoTracking().Where(w => w.Confidentiality != Confidentiality.Restricted);

    /// <summary>Facts the viewer may count for <paramref name="person"/> (null = several people, never "own").</summary>
    public IQueryable<KpiFact> Countable(IQueryable<KpiFact> facts, Guid? person)
    {
        if (person == Me) return facts;
        if (CountsTeam)
        {
            var restrictedItems = RestrictedItems;
            var restrictedReports = db.Reports.Where(r => r.EffectiveLevel == Confidentiality.Restricted).Select(r => r.Id);
            return facts.Where(f => f.Level != Confidentiality.Restricted
                && (f.WorkItemId == null || !restrictedItems.Contains(f.WorkItemId.Value))
                && (f.SubjectKind != KpiSubjectKinds.Report || !restrictedReports.Contains(f.SubjectId)));
        }
        var hidden = items.HiddenIds(Viewer);
        // Feature 09 C3: a report can be stricter than its item, so report facts follow the report's own visibility; facts of a
        // deleted report follow their level snapshot (and their item, when it still exists).
        var hiddenReports = reports.HiddenIds(Viewer);
        var existingReports = db.Reports.Select(r => r.Id);
        return facts.Where(f =>
            (f.SubjectKind != KpiSubjectKinds.Report
             && ((f.WorkItemId != null && !hidden.Contains(f.WorkItemId.Value))
                 || (f.WorkItemId == null && f.Level == Confidentiality.Internal)))
            || (f.SubjectKind == KpiSubjectKinds.Report
                && (existingReports.Contains(f.SubjectId)
                    ? !hiddenReports.Contains(f.SubjectId)
                    : (f.WorkItemId == null || !hidden.Contains(f.WorkItemId.Value))
                      && f.Level == Confidentiality.Internal)));
    }

    /// <summary>Tasks the viewer may see (F06 rule); one's own tasks always.</summary>
    public IQueryable<WorkTask> VisibleTasks(Guid? person) =>
        person == Me ? db.Tasks.AsNoTracking() : tasks.Visible(db.Tasks.AsNoTracking(), Viewer);

    public IQueryable<Report> VisibleReports(Guid? person) =>
        person == Me ? db.Reports.AsNoTracking() : reports.Visible(db.Reports.AsNoTracking(), Viewer);

    public IQueryable<WorkItem> VisibleItems(Guid? person) =>
        person == Me ? db.WorkItems.AsNoTracking() : items.Visible(db.WorkItems.AsNoTracking(), Viewer);

    public IQueryable<Letter> VisibleLetters() => letters.Visible(db.Letters.AsNoTracking(), Viewer);

    /// <summary>Letters behind totals.</summary>
    public IQueryable<Letter> CountableLetters(Guid? person)
    {
        if (person == Me) return db.Letters.AsNoTracking();
        if (!CountsTeam) return VisibleLetters();
        var restricted = RestrictedItems;
        return db.Letters.AsNoTracking().Where(l => l.WorkItemId == null || !restricted.Contains(l.WorkItemId.Value));
    }

    /// <summary>Routings behind totals, by the level of their record.</summary>
    public IQueryable<Routing> CountableRoutings(Guid? person)
    {
        if (person == Me) return db.Routings.AsNoTracking();
        if (CountsTeam)
        {
            var restricted = RestrictedItems;
            return db.Routings.AsNoTracking().Where(r => r.WorkItemId == null || !restricted.Contains(r.WorkItemId.Value));
        }
        return VisibleRoutings();
    }

    /// <summary>Routings whose record the viewer can see. Letters have their own people, not only the item's.</summary>
    public IQueryable<Routing> VisibleRoutings()
    {
        var hidden = items.HiddenIds(Viewer);
        var mine = letters.Visible(db.Letters, Viewer).Select(l => l.Id);
        return db.Routings.AsNoTracking().Where(r => (r.WorkItemId == null || !hidden.Contains(r.WorkItemId.Value))
            && (r.SubjectKind != RoutingSubjectKinds.Correspondence || mine.Contains(r.SubjectId)));
    }

    // ── people (§3) ──

    /// <summary>Active users who can carry work, plus anyone holding open work now (Q21).</summary>
    public async Task<List<Guid>> WorkPeopleAsync(CancellationToken ct)
    {
        var active = await db.Users.AsNoTracking().Where(u => u.IsActive).Select(u => u.Id).ToListAsync(ct);
        var carry = await holders.AmongAsync(Permissions.Tasks.Create, active, ct);
        carry.UnionWith(await holders.AmongAsync(Permissions.WorkItems.Create, active, ct));
        var withTasks = await db.Tasks.AsNoTracking()
            .Where(t => t.AssigneeId != null && t.ArchivedAtUtc == null && TaskStatuses.Open.Contains(t.Status))
            .Select(t => t.AssigneeId!.Value).Distinct().ToListAsync(ct);
        var withItems = await db.WorkItems.AsNoTracking()
            .Where(w => w.ArchivedAtUtc == null && w.Status != WorkItemStatuses.Closed && w.Status != WorkItemStatuses.Cancelled)
            .Select(w => w.OwnerId).Distinct().ToListAsync(ct);
        var activeSet = active.ToHashSet();
        carry.UnionWith(withTasks.Concat(withItems).Where(activeSet.Contains));
        return [.. carry];
    }

    /// <summary>The person must be listed (or be me); 404 otherwise, 403 without the permission (§4).</summary>
    public async Task<Error?> CheckPersonAsync(Guid person, string permission, CancellationToken ct)
    {
        if (person == Me) return null;
        if (!Viewer.Has(permission)) return KpiErrors.Forbidden;
        var exists = await db.Users.AsNoTracking().AnyAsync(u => u.Id == person, ct);
        if (!exists) return KpiErrors.PersonNotFound;
        var listed = (await WorkPeopleAsync(ct)).Contains(person)
                     || await db.KpiFacts.AsNoTracking().AnyAsync(f => f.UserId == person, ct);   // inactive with history (K12)
        return listed ? null : KpiErrors.PersonNotFound;
    }

    public async Task<Dictionary<Guid, KpiPerson>> PeopleAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var list = ids.Distinct().ToList();
        var refs = await People.RefsAsync(db, list, ct);
        var rows = await (from u in db.Users.AsNoTracking()
                          where list.Contains(u.Id)
                          join j in db.JobTitles.AsNoTracking() on u.JobTitleId equals j.Id into jt
                          from j in jt.DefaultIfEmpty()
                          select new { u.Id, u.IsActive, En = j != null ? j.NameEn : null, Ar = j != null ? j.NameAr : null }).ToListAsync(ct);
        var away = await availability.GetUnavailableAsync(list, ct);
        return rows.Where(r => refs.ContainsKey(r.Id)).ToDictionary(r => r.Id, r => new KpiPerson(refs[r.Id], r.En, r.Ar,
            !away.ContainsKey(r.Id), away.TryGetValue(r.Id, out var until) ? until : null, !r.IsActive));
    }

    public static IEnumerable<T> ByName<T>(IEnumerable<T> rows, Func<T, KpiPerson> person) =>
        rows.OrderBy(r => person(r).User.FullNameEn, StringComparer.OrdinalIgnoreCase);

    /// <summary>Per-person capacity (X2) when one is in force, else the setting.</summary>
    public async Task<Dictionary<Guid, int>> CapacitiesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var today = await TodayAsync(ct);
        var list = ids.ToList();
        var rows = await db.KpiPersonCapacities.AsNoTracking()
            .Where(c => list.Contains(c.UserId) && (c.ValidUntil == null || c.ValidUntil >= today)).ToListAsync(ct);
        return rows.ToDictionary(c => c.UserId, c => (int)c.CapacityPoints);
    }

    public async Task<(KpiPeriod Period, Error? Error)> PeriodAsync(string? preset, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var s = await SettingsAsync(ct);
        var resolved = KpiMath.Resolve(preset, from, to, s.DefaultPeriod, await TodayAsync(ct));
        return resolved is { } r ? (new KpiPeriod(r.From, r.To, r.Preset), null) : (new KpiPeriod(default, default, ""), KpiErrors.PeriodInvalid);
    }

    public static KpiRate Rate(RateValue r) => new(r.Value, r.Base, r.FewRecords);

    public static KpiMedian Median(IReadOnlyCollection<double> values) =>
        new(Round(KpiMath.Median(values)), Round(KpiMath.Average(values)), values.Count);

    public static double? Round(double? v) => v is { } x ? Math.Round(x, 1, MidpointRounding.AwayFromZero) : null;
}

/// <summary>
/// 02-architecture A8: numbers kept in <see cref="IMemoryCache"/> per viewer (workload 60 s, performance / dashboard 5 min).
/// A viewer's copies are dropped when they write (redistribute, evaluation); settings, targets and capacity drop everyone's.
/// <c>Kpi:CacheEnabled</c> = false turns it off (integration tests read their own writes at once).
/// </summary>
internal sealed class KpiCache(IMemoryCache cache, IConfiguration configuration)
{
    public static readonly TimeSpan Workload = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan Numbers = TimeSpan.FromMinutes(5);

    private readonly bool _enabled = configuration.GetValue("Kpi:CacheEnabled", true);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, long> _versions = new();
    private long _generation;

    private string Key(Guid viewer, string key) =>
        $"kpi:{Interlocked.Read(ref _generation)}:{viewer:N}:{_versions.GetValueOrDefault(viewer)}:{key}";

    public bool TryGet<T>(Guid viewer, string key, out T? value)
    {
        value = default;
        return _enabled && cache.TryGetValue(Key(viewer, key), out value);
    }

    public void Set<T>(Guid viewer, string key, TimeSpan ttl, T value)
    {
        if (_enabled) cache.Set(Key(viewer, key), value, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl, Size = 1 });
    }

    public void Forget(Guid viewer) => _versions.AddOrUpdate(viewer, 1, (_, v) => v + 1);

    public void ForgetAll() => Interlocked.Increment(ref _generation);
}
