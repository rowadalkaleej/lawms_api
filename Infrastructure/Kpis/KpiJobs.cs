using System.Globalization;
using Application.Abstractions.Notifications;
using Application.DTOs.Kpis;
using Application.Interfaces;
using Microsoft.Extensions.Hosting;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Kpis;

/// <summary>
/// X4 weekly digest and X5 load / overdue alerts (09-added-features). The digest is computed per recipient with
/// <b>their</b> rights (rule V), so nobody learns about records they can't see. Alerts use the person's total load (Q10)
/// and only say "high load" / "N overdue tasks", never which records.
/// </summary>
internal sealed class KpiJobRunner(
    ApplicationDbContext db,
    IServiceScopeFactory scopes,
    KpiScope scope,
    PermissionHolders holders,
    WorkingTimeStore workingTime,
    INotificationPublisher publisher,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<KpiJobRunner> logger) : IKpiJobRunner
{
    private static readonly string[] LoadStatuses = [TaskStatuses.Todo, TaskStatuses.InProgress, TaskStatuses.InReview];
    private static readonly string[] ReviewKinds = [TaskPendingKinds.Review, WorkItemPendingKinds.ClosureApproval];

    /// <summary>Rates compared in the digest ("KPIs that dropped by ≥ 10 points vs the previous 4 weeks").</summary>
    private static readonly (string Code, Func<PerformanceKpis, KpiRate> Rate)[] Rates =
    [
        (KpiCatalog.CompletionRate, k => k.CompletionRate),
        (KpiCatalog.OnTimeRate, k => k.OnTimeRate),
        (KpiCatalog.FirstPassRate, k => k.FirstPassRate),
        (KpiCatalog.RoutingOnTime, k => k.RoutingOnTimeRate),
        (KpiCatalog.ItemsOnTime, k => k.ItemsOnTimeRate),
        (KpiCatalog.EffortAccuracy, k => k.EffortAccuracy),
    ];

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    // ── X4 digest ──

    public async Task<int> DigestAsync(bool force = false, IReadOnlyCollection<Guid>? only = null, CancellationToken ct = default)
    {
        var settings = await scope.SettingsAsync(ct);
        if (!settings.DigestEnabled) return 0;
        var cal = await workingTime.CalendarAsync(ct);
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(Now, DateTimeKind.Utc), cal.Zone);
        var today = DateOnly.FromDateTime(local);
        var weekStartDay = (DayOfWeek)Math.Clamp(configuration.GetValue("Kpi:DigestWeekStart", (int)DayOfWeek.Sunday), 0, 6);
        var weekStart = today.AddDays(-(((int)today.DayOfWeek - (int)weekStartDay + 7) % 7));
        if (!force)
        {
            var first = Enumerable.Range(0, 7).Select(weekStart.AddDays).FirstOrDefault(cal.IsWorkingDate);
            if (first == default || today < first) return 0;
            // From the digest hour of the first working day; a job that was down catches up later in the same week.
            if (today == first && local.Hour < Math.Clamp(configuration.GetValue("Kpi:DigestHour", 8), 0, 23)) return 0;
        }

        var active = await db.Users.AsNoTracking().Where(u => u.IsActive).Select(u => u.Id).ToListAsync(ct);
        var team = await holders.AmongAsync(Permissions.Performance.ViewTeam, active, ct);
        var load = await holders.AmongAsync(Permissions.Workload.View, active, ct);
        var recipients = team.Union(load).Where(u => only is null || only.Contains(u)).ToList();
        var week = weekStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var sent = 0;
        foreach (var user in recipients)
        {
            var key = $"kpi-digest:{week}:{user:N}";
            if (await db.NotificationEvents.AsNoTracking().AnyAsync(e => e.Type == NotificationTypes.KpiWeeklyDigest && e.DedupeKey == key, ct))
                continue;
            try
            {
                var parameters = await DigestForAsync(user, today, cal, ct);
                if (parameters is null) continue;
                publisher.Publish(new NotificationRequest(NotificationTypes.KpiWeeklyDigest, RecipientSpec.User(user), null, null, parameters, key));
                await db.SaveChangesAsync(ct);
                sent++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "Could not build the weekly KPI digest for user {UserId}", user);
            }
        }
        return sent;
    }

    /// <summary>The recipient's own numbers: a fresh DI scope acting as them, so every query applies their rights.</summary>
    private async Task<Dictionary<string, string>?> DigestForAsync(Guid user, DateOnly today, WorkingTimeCalendar cal, CancellationToken ct)
    {
        await using var s = scopes.CreateAsyncScope();
        var sp = s.ServiceProvider;
        var permissions = await sp.GetRequiredService<IEffectivePermissionService>().ResolveAsync(user, ct);
        var me = sp.GetRequiredService<KpiScope>();
        me.ActAs(new WorkItemViewer(user, permissions));
        var p = new Dictionary<string, string>();
        var inv = CultureInfo.InvariantCulture;

        if (me.CanViewWorkload && (await sp.GetRequiredService<IWorkloadService>().TeamAsync(ct)) is { IsSuccess: true } w)
        {
            var rows = w.Value.Rows;
            var over = rows.Where(r => r.LoadLevel == LoadLevels.High).OrderByDescending(r => r.LoadPercent).ToList();
            var late = rows.Where(r => r.Overdue > 0).OrderByDescending(r => r.Overdue).ToList();
            p["load"] = "1";
            p["over"] = over.Count.ToString(inv);
            p["overEn"] = Names(over.Select(r => $"{r.Person.User.FullNameEn} ({r.LoadPercent}%)"));
            p["overAr"] = Names(over.Select(r => $"{r.Person.User.FullNameAr} ({r.LoadPercent}%)"));
            p["overdue"] = late.Sum(r => r.Overdue).ToString(inv);
            p["overdueEn"] = Names(late.Select(r => $"{r.Person.User.FullNameEn} ({r.Overdue})"));
            p["overdueAr"] = Names(late.Select(r => $"{r.Person.User.FullNameAr} ({r.Overdue})"));
            p["routings"] = (await me.CountableRoutings(null).CountAsync(r =>
                (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction) && r.DueDate != null && r.DueDate < today, ct)).ToString(inv);
        }

        if (me.CanViewTeam)
        {
            var perf = sp.GetRequiredService<IPerformanceService>();
            var min = (await me.SettingsAsync(ct)).MinRecords;
            var recent = await perf.TeamAsync(null, today.AddDays(-7), today.AddDays(-1), ct);
            var before = await perf.TeamAsync(null, today.AddDays(-35), today.AddDays(-8), ct);
            if (recent.IsSuccess && before.IsSuccess)
            {
                var dropped = new List<(string Code, int Now, int Before)>();
                foreach (var (code, rate) in Rates)
                {
                    var now = Pooled(recent.Value.Rows.Select(r => rate(r.Kpis)));
                    var then = Pooled(before.Value.Rows.Select(r => rate(r.Kpis)));
                    if (now.Base >= min && then.Base >= min && then.Value - now.Value >= KpiLimits.DigestDropPoints)
                        dropped.Add((code, now.Value, then.Value));
                }
                var names = KpiCatalog.All.ToDictionary(k => k.Code);
                p["team"] = "1";
                p["dropped"] = dropped.Count.ToString(inv);
                p["droppedEn"] = Names(dropped.Select(d => $"{names[d.Code].NameEn} {d.Before}% → {d.Now}%"));
                p["droppedAr"] = Names(dropped.Select(d => $"{names[d.Code].NameAr} {d.Before}% ← {d.Now}%"));
            }
            p["reviews"] = (await ReviewsWaitingAsync(me, today, cal, ct)).ToString(inv);
        }
        return p.Count == 0 ? null : p;
    }

    /// <summary>Reviews and closure approvals open for more than 2 working days, on records the recipient can see.</summary>
    private async Task<int> ReviewsWaitingAsync(KpiScope me, DateOnly today, WorkingTimeCalendar cal, CancellationToken ct)
    {
        var day = today;
        for (var n = 0; n < KpiLimits.DigestReviewWaitWorkingDays; )
        {
            day = day.AddDays(-1);
            if (cal.IsWorkingDate(day)) n++;
            if (today.DayNumber - day.DayNumber > 60) break;
        }
        var cutoff = TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), cal.Zone);
        var waiting = await db.PendingActions.AsNoTracking()
            .Where(a => a.ResolvedAtUtc == null && ReviewKinds.Contains(a.Kind) && a.OpenedAtUtc < cutoff)
            .Select(a => new { a.Kind, a.SubjectId }).Distinct().ToListAsync(ct);
        var taskIds = waiting.Where(a => a.Kind == TaskPendingKinds.Review).Select(a => Guid.TryParse(a.SubjectId, out var g) ? g : Guid.Empty).ToList();
        var itemIds = waiting.Where(a => a.Kind != TaskPendingKinds.Review).Select(a => Guid.TryParse(a.SubjectId, out var g) ? g : Guid.Empty).ToList();
        var tasks = taskIds.Count == 0 ? 0 : await me.VisibleTasks(null).CountAsync(t => taskIds.Contains(t.Id), ct);
        var items = itemIds.Count == 0 ? 0 : await me.VisibleItems(null).CountAsync(w => itemIds.Contains(w.Id), ct);
        return tasks + items;
    }

    private static (int Value, int Base) Pooled(IEnumerable<KpiRate> rates)
    {
        var withValue = rates.Where(r => r.Value is not null && r.Base > 0).ToList();
        var total = withValue.Sum(r => r.Base);
        return total == 0 ? (0, 0) : ((int)Math.Round(withValue.Sum(r => r.Value!.Value * (double)r.Base) / total, MidpointRounding.AwayFromZero), total);
    }

    /// <summary>At most 8 names, then "+N".</summary>
    private static string Names(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count <= 8 ? string.Join(", ", list) : string.Join(", ", list.Take(8)) + $" +{list.Count - 8}";
    }

    // ── X5 alerts ──

    public async Task<int> AlertsAsync(CancellationToken ct = default)
    {
        var cal = await workingTime.CalendarAsync(ct);
        var today = cal.LocalDate(Now);
        if (!cal.IsWorkingDate(today)) return 0;
        var s = await scope.SettingsAsync(ct);
        var people = await scope.WorkPeopleAsync(ct);
        if (people.Count == 0) return 0;

        // Totals over ALL work (Q10): these numbers are about the person, never about records.
        var open = await db.Tasks.AsNoTracking()
            .Where(t => t.AssigneeId != null && people.Contains(t.AssigneeId.Value) && t.ArchivedAtUtc == null && LoadStatuses.Contains(t.Status))
            .GroupBy(t => new { t.AssigneeId, t.Complexity })
            .Select(g => new
            {
                g.Key.AssigneeId, g.Key.Complexity, N = g.Count(),
                Overdue = g.Count(t => (t.Status == TaskStatuses.Todo || t.Status == TaskStatuses.InProgress) && t.DueDate < today),
            }).ToListAsync(ct);
        var capacities = await scope.CapacitiesAsync(people, ct);
        var watchers = await holders.ActiveAmongAsync(Permissions.Workload.View,
            await db.Users.AsNoTracking().Where(u => u.IsActive).Select(u => u.Id).ToListAsync(ct), ct);
        if (watchers.Count == 0) return 0;

        var day = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var alerts = new List<(string Type, Guid Person, string Key, Dictionary<string, string> P)>();
        foreach (var person in people)
        {
            var mine = open.Where(o => o.AssigneeId == person).ToList();
            int Cx(string c) => mine.Where(o => o.Complexity == c).Sum(o => o.N);
            var points = KpiMath.LoadPoints(s, Cx(TaskComplexities.Simple), Cx(TaskComplexities.Moderate), Cx(TaskComplexities.Complex));
            var capacity = capacities.TryGetValue(person, out var c) ? c : s.CapacityPoints;
            var percent = KpiMath.LoadPercent(points, capacity);
            if (KpiMath.LoadLevel(s, percent) == LoadLevels.High)
                alerts.Add((NotificationTypes.KpiOverloaded, person, $"kpi-overloaded:{person:N}:{day}",
                    new() { ["percent"] = Math.Min(percent, 9999).ToString(CultureInfo.InvariantCulture), ["points"] = points.ToString(CultureInfo.InvariantCulture),
                            ["capacity"] = capacity.ToString(CultureInfo.InvariantCulture) }));
            var overdue = mine.Sum(o => o.Overdue);
            if (overdue >= s.OverdueAlertCount)
                alerts.Add((NotificationTypes.KpiOverdueThreshold, person, $"kpi-overdue:{person:N}:{day}",
                    new() { ["count"] = overdue.ToString(CultureInfo.InvariantCulture) }));
        }
        if (alerts.Count == 0) return 0;

        var keys = alerts.Select(a => a.Key).ToList();
        var done = (await db.NotificationEvents.AsNoTracking().Where(e => e.DedupeKey != null && keys.Contains(e.DedupeKey))
            .Select(e => e.DedupeKey!).ToListAsync(ct)).ToHashSet();
        var todo = alerts.Where(a => !done.Contains(a.Key)).ToList();
        if (todo.Count == 0) return 0;
        var names = await People.RefsAsync(db, [.. todo.Select(a => a.Person).Distinct()], ct);
        foreach (var a in todo)
        {
            if (!names.TryGetValue(a.Person, out var name)) continue;
            a.P["nameEn"] = name.FullNameEn;
            a.P["nameAr"] = name.FullNameAr;
            a.P["person"] = a.Person.ToString();
            // The person never gets an alert about their own load (09 X5).
            var to = watchers.Where(w => w != a.Person).ToList();
            if (to.Count == 0) continue;
            publisher.Publish(new NotificationRequest(a.Type, RecipientSpec.Users(to), null, null, a.P, a.Key));
        }
        await db.SaveChangesAsync(ct);
        return todo.Count;
    }
}

/// <summary>Runs the alerts every <c>Kpi:AlertIntervalMinutes</c> (15) and checks the digest each run. Off when <c>Kpi:JobsEnabled</c> is false.</summary>
internal sealed class KpiJobs(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider time, ILogger<KpiJobs> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Kpi:JobsEnabled", true))
            return;
        var interval = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("Kpi:AlertIntervalMinutes", 15), 1, 1440));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var runner = scope.ServiceProvider.GetRequiredService<IKpiJobRunner>();
                await runner.AlertsAsync(stoppingToken);
                await runner.DigestAsync(false, null, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The KPI job failed; it will run again later");
            }
            try { await Task.Delay(interval, time, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
