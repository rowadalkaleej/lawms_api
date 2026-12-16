using Domain.Errors;
using Application.DTOs.Kpis;
using Application.Interfaces;
using Infrastructure.Persistence;

namespace Infrastructure.Kpis;

/// <summary>
/// Performance KPIs for a period (03-design §6.2) from the facts, filtered by rule V, plus a few live numbers (overdue now,
/// pending reviews, open tasks due in the period). One fact read per call; the math runs in memory per person.
/// </summary>
internal sealed class PerformanceService(ApplicationDbContext db, KpiScope scope, IAuditService audit) : IPerformanceService
{
    private sealed record F(
        Guid UserId, string Kind, DateOnly On, string? Outcome, bool? OnTime, DateOnly? DueDate, bool? Extended, bool? Excused,
        int? WorkingMinutes, bool? Reviewed, short? ReworkCount, decimal? Estimated, decimal? Actual, decimal? Score, Guid RecordId);

    // ── definitions ──

    public async Task<KpiDefinitions> DefinitionsAsync(CancellationToken ct = default)
    {
        var s = await scope.SettingsAsync(ct);
        var targets = await db.KpiTargets.AsNoTracking().ToDictionaryAsync(t => t.KpiCode, ct);
        return new KpiDefinitions(
            [.. KpiCatalog.All.Select(k => new KpiDefinitionDto(k.Code, k.Group, k.NameEn, k.NameAr, k.DefinitionEn, k.DefinitionAr, k.Direction, k.Unit,
                k.Available, targets.GetValueOrDefault(k.Code)?.Target, targets.GetValueOrDefault(k.Code)?.WarnMargin))],
            [.. KpiPeriods.All.Select(p => new KpiOption(p.Key, p.NameEn, p.NameAr))], s.DefaultPeriod, s.MinRecords, s.GoodRatePercent, s.WarnRatePercent,
            s.CapacityPoints, s.LightBelowPercent, s.HighAbovePercent, s.DueSoonDays,
            [.. LoadLevels.All.Select(p => new KpiOption(p.Key, p.NameEn, p.NameAr))],
            [.. EvaluationCriteria.All.Select(p => new KpiOption(p.Key, p.NameEn, p.NameAr))],
            [.. DelayExcuseReasons.All.Select(p => new KpiOption(p.Key, p.NameEn, p.NameAr))],
            scope.CanViewTeam, scope.CanViewWorkload, scope.CanViewDashboard, scope.Viewer.Has(Permissions.Tasks.Evaluate));
    }

    // ── me / person / team ──

    public Task<Result<PersonPerformance>> MeAsync(string? preset, DateOnly? from, DateOnly? to, CancellationToken ct = default) =>
        PersonAsync(scope.Me, preset, from, to, ct);

    public async Task<Result<PersonPerformance>> PersonAsync(Guid userId, string? preset, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var denied = await scope.CheckPersonAsync(userId, Permissions.Performance.ViewTeam, ct);
        if (denied is not null) return denied;
        var (period, error) = await scope.PeriodAsync(preset, from, to, ct);
        if (error is not null) return error;
        var kpis = (await ComputeAsync([userId], period, userId, withSelfGap: true, ct))[userId];
        var team = await ComputeAsync(await scope.WorkPeopleAsync(ct), period, null, withSelfGap: false, ct);
        var person = (await scope.PeopleAsync([userId], ct))[userId];
        if (userId != scope.Me)   // Q27: looking at someone else's page is audited (not the team table)
            await audit.LogAsync(AuditAction.PerformanceViewed, AuditOutcome.Success, "Performance", userId.ToString(),
                $"Viewed the performance of {person.User.FullNameEn}.", newValues: new { period.From, period.To }, ct: ct);
        return new PersonPerformance(period, person, kpis, userId == scope.Me, Benchmarks(team.Values));
    }

    public async Task<Result<PerformanceTeam>> TeamAsync(string? preset, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        if (!scope.CanViewTeam) return KpiErrors.Forbidden;
        var (period, error) = await scope.PeriodAsync(preset, from, to, ct);
        if (error is not null) return error;
        var people = await scope.WorkPeopleAsync(ct);
        // People inactive now with facts in the period stay listed, marked inactive (K12).
        var withFacts = await db.KpiFacts.AsNoTracking().Where(f => f.OccurredOn >= period.From && f.OccurredOn <= period.To)
            .Select(f => f.UserId).Distinct().ToListAsync(ct);
        var ids = people.Union(withFacts).ToList();
        var kpis = await ComputeAsync(ids, period, null, withSelfGap: false, ct);
        var persons = await scope.PeopleAsync(ids, ct);
        var rows = ids.Where(persons.ContainsKey).Select(id => new PerformanceRow(persons[id], kpis[id]));
        var active = persons.Where(x => !x.Value.Inactive).Select(x => x.Key).ToHashSet();
        return new PerformanceTeam(period, [.. KpiScope.ByName(rows, r => r.Person)], Benchmarks(kpis.Where(k => active.Contains(k.Key)).Select(k => k.Value)));
    }

    /// <summary>X15: median of the people's values per KPI, hidden when fewer than 3 people have one (Q42).</summary>
    private static Dictionary<string, double> Benchmarks(IEnumerable<PerformanceKpis> rows)
    {
        var list = rows.ToList();
        var values = new Dictionary<string, IEnumerable<double?>>
        {
            [KpiCatalog.Assigned] = list.Select(k => (double?)k.Assigned),
            [KpiCatalog.Completed] = list.Select(k => (double?)k.Completed),
            [KpiCatalog.CompletionRate] = list.Select(k => (double?)k.CompletionRate.Value),
            [KpiCatalog.OnTimeRate] = list.Select(k => (double?)k.OnTimeRate.Value),
            [KpiCatalog.CompletionDays] = list.Select(k => k.CompletionDays.Median),
            [KpiCatalog.ReviewTurnaround] = list.Select(k => k.ReviewTurnaroundHours.Median),
            [KpiCatalog.FirstPassRate] = list.Select(k => (double?)k.FirstPassRate.Value),
            [KpiCatalog.RoutingResponse] = list.Select(k => k.RoutingResponseHours.Median),
            [KpiCatalog.RoutingOnTime] = list.Select(k => (double?)k.RoutingOnTimeRate.Value),
            [KpiCatalog.ItemsOnTime] = list.Select(k => (double?)k.ItemsOnTimeRate.Value),
            [KpiCatalog.EffortAccuracy] = list.Select(k => (double?)k.EffortAccuracy.Value),
            [KpiCatalog.Quality] = list.Select(k => k.Quality.Median),
        };
        var result = new Dictionary<string, double>();
        foreach (var (code, raw) in values)
        {
            var have = raw.Where(v => v is not null).Select(v => v!.Value).ToList();
            if (have.Count >= KpiLimits.BenchmarkMinPeople) result[code] = KpiScope.Round(KpiMath.Median(have))!.Value;
        }
        return result;
    }

    private async Task<Dictionary<Guid, PerformanceKpis>> ComputeAsync(IReadOnlyCollection<Guid> ids, KpiPeriod p, Guid? self, bool withSelfGap,
        CancellationToken ct)
    {
        var list = ids.ToList();
        var s = await scope.SettingsAsync(ct);
        var cal = await scope.CalendarAsync(ct);
        var today = await scope.TodayAsync(ct);
        var dayMinutes = Math.Max(1, cal.AverageWorkingDayMinutes);

        var facts = await scope.Countable(db.KpiFacts.AsNoTracking(), self)
            .Where(f => list.Contains(f.UserId) && f.OccurredOn >= p.From && f.OccurredOn <= p.To)
            .Select(f => new F(f.UserId, f.Kind, f.OccurredOn, f.Outcome, f.OnTime, f.DueDate, f.Extended, f.Excused, f.WorkingMinutes, f.Reviewed,
                f.ReworkCount, f.EstimatedHours, f.ActualHours, f.Score, f.RecordId))
            .ToListAsync(ct);
        // Completion rate: done tasks DUE in the period (done any time) + open tasks due in the period (current assignee).
        var dueDone = await scope.Countable(db.KpiFacts.AsNoTracking(), self)
            .Where(f => list.Contains(f.UserId) && f.Kind == KpiFactKinds.TaskFinished && f.Outcome == KpiOutcomes.Done
                        && f.DueDate >= p.From && f.DueDate <= p.To)
            .GroupBy(f => f.UserId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var tasks = scope.VisibleTasks(self).Where(t => t.AssigneeId != null && list.Contains(t.AssigneeId.Value) && t.ArchivedAtUtc == null);
        var dueOpen = await tasks.Where(t => TaskStatuses.Open.Contains(t.Status) && t.Status != TaskStatuses.Scheduled && t.DueDate >= p.From && t.DueDate <= p.To)
            .GroupBy(t => t.AssigneeId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var overdue = await tasks.Where(t => (t.Status == TaskStatuses.Todo || t.Status == TaskStatuses.InProgress) && t.DueDate < today)
            .GroupBy(t => t.AssigneeId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var pending = await db.PendingActions.AsNoTracking()
            .Where(x => list.Contains(x.AssigneeUserId) && x.ResolvedAtUtc == null && x.Kind == TaskPendingKinds.Review)
            .GroupBy(x => x.AssigneeUserId).Select(g => new { g.Key, N = g.Count(), Oldest = g.Min(x => x.OpenedAtUtc) })
            .ToDictionaryAsync(x => x.Key, ct);
        // X12: hours logged in the period on tasks the viewer may see.
        var visibleIds = scope.VisibleTasks(self).Select(t => t.Id);
        var hours = await db.TaskTimeEntries.AsNoTracking()
            .Where(e => list.Contains(e.UserId) && e.Minutes != null && e.WorkDate >= p.From && e.WorkDate <= p.To && visibleIds.Contains(e.TaskId))
            .GroupBy(e => e.UserId).Select(g => new { g.Key, M = g.Sum(e => e.Minutes!.Value) }).ToDictionaryAsync(x => x.Key, x => x.M, ct);
        Dictionary<Guid, double> gaps = [];
        if (withSelfGap)
        {
            var evaluated = facts.Where(f => f.Kind == KpiFactKinds.TaskEvaluated).Select(f => f.RecordId).ToList();
            var pairs = await db.TaskEvaluations.AsNoTracking()
                .Where(e => evaluated.Contains(e.TaskId) && e.EvaluatorId != null && e.SelfAtUtc != null).ToListAsync(ct);
            gaps = pairs.GroupBy(e => e.AssigneeId).ToDictionary(g => g.Key, g => g.Average(e => (double)(e.SelfAverage!.Value - e.Average!.Value)));
        }

        var result = new Dictionary<Guid, PerformanceKpis>();
        foreach (var id in list)
        {
            var mine = facts.Where(f => f.UserId == id).ToList();
            var finished = mine.Where(f => f.Kind == KpiFactKinds.TaskFinished && f.Outcome == KpiOutcomes.Done).ToList();
            var withDue = finished.Where(f => f.DueDate is not null).ToList();
            var reviewedDone = finished.Where(f => f.Reviewed == true).ToList();
            var reviews = mine.Where(f => f.Kind == KpiFactKinds.ReviewDecided && f.WorkingMinutes is not null).Select(f => f.WorkingMinutes!.Value / 60d).ToList();
            var routings = mine.Where(f => f.Kind == KpiFactKinds.RoutingFinished).ToList();
            var routingDue = routings.Where(f => f.DueDate is not null).ToList();
            var items = mine.Where(f => f.Kind == KpiFactKinds.WorkItemFinished && f.Outcome == KpiOutcomes.Closed).ToList();
            var itemsDue = items.Where(f => f.DueDate is not null).ToList();
            var effort = finished.Where(f => f.Estimated is > 0 && f.Actual is not null).ToList();
            var quality = mine.Where(f => f.Kind == KpiFactKinds.TaskEvaluated && f.Score is not null).Select(f => (double)f.Score!.Value).ToList();
            var doneDue = dueDone.GetValueOrDefault(id);
            var pendingNow = pending.GetValueOrDefault(id);

            result[id] = new PerformanceKpis(
                Assigned: mine.Count(f => f.Kind == KpiFactKinds.TaskAssigned),
                Completed: finished.Count,
                CompletionRate: KpiScope.Rate(KpiMath.Rate(doneDue, doneDue + dueOpen.GetValueOrDefault(id), s.MinRecords)),
                OnTimeRate: KpiScope.Rate(KpiMath.Rate(withDue.Count(f => f.OnTime == true), withDue.Count, s.MinRecords)),
                Extended: withDue.Count(f => f.Extended == true),
                WithoutDeadline: finished.Count - withDue.Count,
                Excused: finished.Count(f => f.Excused == true),
                OverdueNow: overdue.GetValueOrDefault(id),
                CompletionDays: KpiScope.Median([.. finished.Where(f => f.WorkingMinutes is not null).Select(f => f.WorkingMinutes!.Value / (double)dayMinutes)]),
                ReviewTurnaroundHours: KpiScope.Median(reviews),
                PendingReviewsNow: pendingNow?.N ?? 0,
                OldestPendingReviewHours: pendingNow is null ? null
                    : KpiScope.Round(cal.WorkingMinutesBetween(pendingNow.Oldest, scope.Now) / 60d),
                FirstPassRate: KpiScope.Rate(KpiMath.Rate(reviewedDone.Count(f => (f.ReworkCount ?? 0) == 0), reviewedDone.Count, s.MinRecords)),
                AvgRework: reviewedDone.Count == 0 ? null : KpiScope.Round(reviewedDone.Average(f => (double)(f.ReworkCount ?? 0))),
                RoutingResponseHours: KpiScope.Median([.. routings.Where(f => f.WorkingMinutes is not null).Select(f => f.WorkingMinutes!.Value / 60d)]),
                RoutingOnTimeRate: KpiScope.Rate(KpiMath.Rate(routingDue.Count(f => f.OnTime == true), routingDue.Count, s.MinRecords)),
                ItemsClosed: items.Count,
                ItemsOnTimeRate: KpiScope.Rate(KpiMath.Rate(itemsDue.Count(f => f.OnTime == true), itemsDue.Count, s.MinRecords)),
                EffortAccuracy: effort.Count == 0 ? new KpiRate(null, 0, false)
                    : new KpiRate((int)Math.Round(effort.Sum(f => f.Actual!.Value) * 100m / effort.Sum(f => f.Estimated!.Value), MidpointRounding.AwayFromZero),
                        effort.Count, effort.Count < s.MinRecords),
                HoursLogged: Math.Round(hours.GetValueOrDefault(id) / 60m, 1),
                Quality: KpiScope.Median(quality) with { Median = KpiScope.Round(KpiMath.Average(quality)) },
                SelfGap: gaps.TryGetValue(id, out var gap) ? KpiScope.Round(gap) : null);
        }
        return result;
    }

    // ── trend and records ──

    public async Task<Result<PerformanceTrend>> TrendAsync(Guid userId, int months, CancellationToken ct = default)
    {
        var denied = await scope.CheckPersonAsync(userId, Permissions.Performance.ViewTeam, ct);
        if (denied is not null) return denied;
        months = Math.Clamp(months, 1, 24);
        var today = await scope.TodayAsync(ct);
        var first = new DateOnly(today.Year, today.Month, 1).AddMonths(-(months - 1));
        var dayMinutes = Math.Max(1, (await scope.CalendarAsync(ct)).AverageWorkingDayMinutes);
        var facts = await scope.Countable(db.KpiFacts.AsNoTracking(), userId)
            .Where(f => f.UserId == userId && f.OccurredOn >= first && f.OccurredOn <= today)
            .Select(f => new { f.Kind, f.OccurredOn, f.Outcome, f.OnTime, f.DueDate, f.WorkingMinutes, f.Score }).ToListAsync(ct);
        var points = new List<TrendPoint>();
        for (var m = first; m <= today; m = m.AddMonths(1))
        {
            var end = m.AddMonths(1);
            var inMonth = facts.Where(f => f.OccurredOn >= m && f.OccurredOn < end).ToList();
            var done = inMonth.Where(f => f.Kind == KpiFactKinds.TaskFinished && f.Outcome == KpiOutcomes.Done).ToList();
            var withDue = done.Where(f => f.DueDate is not null).ToList();
            var quality = inMonth.Where(f => f.Kind == KpiFactKinds.TaskEvaluated && f.Score is not null).Select(f => (double)f.Score!.Value).ToList();
            points.Add(new TrendPoint($"{m:yyyy-MM}", inMonth.Count(f => f.Kind == KpiFactKinds.TaskAssigned), done.Count,
                KpiMath.Rate(withDue.Count(f => f.OnTime == true), withDue.Count, 1).Value,
                KpiScope.Round(KpiMath.Median([.. done.Where(f => f.WorkingMinutes is not null).Select(f => f.WorkingMinutes!.Value / (double)dayMinutes)])),
                KpiScope.Round(KpiMath.Median([.. inMonth.Where(f => f.Kind == KpiFactKinds.ReviewDecided && f.WorkingMinutes is not null)
                    .Select(f => f.WorkingMinutes!.Value / 60d)])),
                KpiScope.Round(KpiMath.Average(quality))));
        }
        return new PerformanceTrend(points);
    }

    public async Task<Result<Application.Abstractions.Pagination.PagedResult<PerformanceRecord>>> RecordsAsync(Guid userId, string? kpi, string? preset,
        DateOnly? from, DateOnly? to, int page, CancellationToken ct = default, int pageSize = 50)
    {
        var denied = await scope.CheckPersonAsync(userId, Permissions.Performance.ViewTeam, ct);
        if (denied is not null) return denied;
        if (!KpiCatalog.IsValid(kpi)) return Error.BadRequest("Kpi.Unknown", "Unknown KPI.");
        var (period, error) = await scope.PeriodAsync(preset, from, to, ct);
        if (error is not null) return error;
        var (kind, outcome) = kpi switch
        {
            KpiCatalog.Assigned => (KpiFactKinds.TaskAssigned, null),
            KpiCatalog.ReviewTurnaround => (KpiFactKinds.ReviewDecided, null),
            KpiCatalog.RoutingResponse or KpiCatalog.RoutingOnTime => (KpiFactKinds.RoutingFinished, null),
            KpiCatalog.ItemsClosed or KpiCatalog.ItemsOnTime => (KpiFactKinds.WorkItemFinished, KpiOutcomes.Closed),
            KpiCatalog.Quality => (KpiFactKinds.TaskEvaluated, null),
            _ => (KpiFactKinds.TaskFinished, (string?)KpiOutcomes.Done),
        };
        page = Math.Max(1, page);
        var size = Math.Clamp(pageSize, 1, KpiLimits.MaxExportRows + 1);
        var q = scope.Countable(db.KpiFacts.AsNoTracking(), userId)
            .Where(f => f.UserId == userId && f.Kind == kind && f.OccurredOn >= period.From && f.OccurredOn <= period.To);
        if (outcome is not null) q = q.Where(f => f.Outcome == outcome);
        if (kpi is KpiCatalog.OnTimeRate or KpiCatalog.ItemsOnTime or KpiCatalog.RoutingOnTime) q = q.Where(f => f.DueDate != null);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(f => f.OccurredAtUtc).Skip((page - 1) * size).Take(size).ToListAsync(ct);

        var taskIds = rows.Where(f => f.SubjectKind == KpiSubjectKinds.Task).Select(f => f.RecordId).ToList();
        var itemIds = rows.Where(f => f.SubjectKind == KpiSubjectKinds.WorkItem).Select(f => f.RecordId).ToList();
        var routingIds = rows.Where(f => f.SubjectKind == KpiSubjectKinds.Routing).Select(f => f.SubjectId).ToList();
        var tasks = await scope.VisibleTasks(userId).Where(t => taskIds.Contains(t.Id)).Select(t => new { t.Id, t.Reference, t.Title })
            .ToDictionaryAsync(t => t.Id, ct);
        var items = await scope.VisibleItems(userId).Where(w => itemIds.Contains(w.Id)).Select(w => new { w.Id, w.Reference, w.Title })
            .ToDictionaryAsync(w => w.Id, ct);
        var routings = await db.Routings.AsNoTracking().Where(r => routingIds.Contains(r.Id)).Select(r => new { r.Id, r.Reference })
            .ToDictionaryAsync(r => r.Id, ct);
        var list = rows.Select(f =>
        {
            string? reference = null, title = null, link = null;
            if (f.SubjectKind == KpiSubjectKinds.Task && tasks.TryGetValue(f.RecordId, out var t))
                (reference, title, link) = (t.Reference, t.Title, $"/tasks/{t.Reference}");
            else if (f.SubjectKind == KpiSubjectKinds.WorkItem && items.TryGetValue(f.RecordId, out var w))
                (reference, title, link) = (w.Reference, w.Title, $"/work-items/{w.Reference}");
            else if (f.SubjectKind == KpiSubjectKinds.Routing && routings.TryGetValue(f.SubjectId, out var r))
                (reference, link) = (r.Reference, $"/inbox/{r.Reference}");   // routings open for their parties only (F07)
            double? value = f.Kind == KpiFactKinds.TaskEvaluated ? (double?)f.Score : f.WorkingMinutes is { } wm ? Math.Round(wm / 60d, 1) : null;
            return new PerformanceRecord(f.Kind, reference, title, link, f.OccurredOn, f.Outcome, f.OnTime, f.DueDate, value);
        }).ToList();
        return new Application.Abstractions.Pagination.PagedResult<PerformanceRecord>(list, page, size, total);
    }
}
