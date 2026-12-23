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
    /// <summary>Counts per person, kind, outcome and "has a due date", summed in SQL (03-design §14: no fact rows in memory).</summary>
    private sealed record Agg(Guid UserId, string Kind, string? Outcome, bool HasDue, int N, int OnTime, int Extended, int Excused, int Reviewed,
        int FirstPass, int Rework, int Effort, decimal Estimated, decimal Actual, int ReportFirstPass);

    /// <summary>One value behind a median: 1 completion minutes, 2 review minutes, 3 routing minutes, 4 quality score.</summary>
    private sealed record V(Guid UserId, int What, double Value);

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
        var span = $"{period.From:yyyyMMdd}-{period.To:yyyyMMdd}";
        var kpis = await scope.CachedValueAsync($"perf-person:{userId:N}:{span}", KpiCache.Numbers,
            async () => (await ComputeAsync([userId], period, userId, withSelfGap: true, ct))[userId]);
        var benchmarks = await scope.CachedValueAsync($"perf-bench:{span}", KpiCache.Numbers,
            async () => Benchmarks((await ComputeAsync(await scope.WorkPeopleAsync(ct), period, null, withSelfGap: false, ct)).Values));
        var person = (await scope.PeopleAsync([userId], ct))[userId];
        if (userId != scope.Me)   // Q27: looking at someone else's page is audited (not the team table)
            await audit.LogAsync(AuditAction.PerformanceViewed, AuditOutcome.Success, "Performance", userId.ToString(),
                $"Viewed the performance of {person.User.FullNameEn}.", newValues: new { period.From, period.To }, ct: ct);
        return new PersonPerformance(period, person, kpis, userId == scope.Me, benchmarks);
    }

    public async Task<Result<PerformanceTeam>> TeamAsync(string? preset, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        if (!scope.CanViewTeam) return KpiErrors.Forbidden;
        var (period, error) = await scope.PeriodAsync(preset, from, to, ct);
        if (error is not null) return error;
        return await scope.CachedAsync($"perf-team:{period.From:yyyyMMdd}-{period.To:yyyyMMdd}", KpiCache.Numbers, () => TeamCoreAsync(period, ct));
    }

    private async Task<Result<PerformanceTeam>> TeamCoreAsync(KpiPeriod period, CancellationToken ct)
    {
        var people = await scope.WorkPeopleAsync(ct);
        // People inactive now with facts in the period stay listed, marked inactive (K12): the fact pass adds them.
        var kpis = await ComputeAsync(people, period, null, withSelfGap: false, ct, anyoneWithFacts: true);
        var ids = kpis.Keys.ToList();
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
            [KpiCatalog.ReportsSubmitted] = list.Select(k => (double?)k.ReportsSubmitted),
            [KpiCatalog.ReportsApproved] = list.Select(k => (double?)k.ReportsApproved),
            [KpiCatalog.ReportFirstPass] = list.Select(k => (double?)k.ReportFirstPassRate?.Value),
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
        CancellationToken ct, bool anyoneWithFacts = false)
    {
        var list = ids.ToList();
        var s = await scope.SettingsAsync(ct);
        var cal = await scope.CalendarAsync(ct);
        var today = await scope.TodayAsync(ct);
        var dayMinutes = Math.Max(1, cal.AverageWorkingDayMinutes);

        var inPeriod = scope.Countable(db.KpiFacts.AsNoTracking(), self).Where(f => f.OccurredOn >= p.From && f.OccurredOn <= p.To);
        if (!anyoneWithFacts) inPeriod = inPeriod.Where(f => list.Contains(f.UserId));
        var aggs = (await inPeriod
            .GroupBy(f => new { f.UserId, f.Kind, f.Outcome, HasDue = f.DueDate != null })
            .Select(g => new Agg(g.Key.UserId, g.Key.Kind, g.Key.Outcome, g.Key.HasDue, g.Count(),
                g.Count(f => f.OnTime == true), g.Count(f => f.Extended == true), g.Count(f => f.Excused == true),
                g.Count(f => f.Reviewed == true), g.Count(f => f.Reviewed == true && (f.ReworkCount ?? 0) == 0),
                g.Sum(f => f.Reviewed == true ? (int)(f.ReworkCount ?? 0) : 0),
                g.Count(f => f.EstimatedHours > 0 && f.ActualHours != null),
                g.Sum(f => f.EstimatedHours > 0 && f.ActualHours != null ? f.EstimatedHours!.Value : 0m),
                g.Sum(f => f.EstimatedHours > 0 && f.ActualHours != null ? f.ActualHours!.Value : 0m),
                g.Count(f => f.Kind == KpiFactKinds.ReportDecided && (f.ReworkCount ?? 0) == 0)))
            .ToListAsync(ct)).ToLookup(a => a.UserId);
        // Values behind the medians, one array per person and measure (array_agg): far fewer rows to read than one per fact.
        var values = (await inPeriod
            .Where(f => (f.Kind == KpiFactKinds.TaskFinished && f.Outcome == KpiOutcomes.Done && f.WorkingMinutes != null)
                        || ((f.Kind == KpiFactKinds.ReviewDecided || f.Kind == KpiFactKinds.RoutingFinished) && f.WorkingMinutes != null)
                        || (f.Kind == KpiFactKinds.TaskEvaluated && f.Score != null))
            .Select(f => new
            {
                f.UserId,
                What = f.Kind == KpiFactKinds.TaskFinished ? 1 : f.Kind == KpiFactKinds.ReviewDecided ? 2 : f.Kind == KpiFactKinds.RoutingFinished ? 3 : 4,
                Value = f.Kind == KpiFactKinds.TaskEvaluated ? (int)(f.Score!.Value * 100) : f.WorkingMinutes!.Value,
            })
            .GroupBy(f => new { f.UserId, f.What })
            .Select(g => new { g.Key.UserId, g.Key.What, Values = EF.Functions.ArrayAgg(g.Select(f => f.Value)) })
            .ToListAsync(ct))
            .SelectMany(g => g.Values.Select(v => new V(g.UserId, g.What, g.What == 4 ? v / 100d : v)))
            .ToLookup(v => v.UserId);
        if (anyoneWithFacts)
            list = [.. list.Union(aggs.Select(g => g.Key))];
        // Completion rate: done tasks DUE in the period (done any time) + open tasks due in the period (current assignee).
        var dueDone = await scope.Countable(db.KpiFacts.AsNoTracking(), self)
            .Where(f => list.Contains(f.UserId) && f.Kind == KpiFactKinds.TaskFinished && f.Outcome == KpiOutcomes.Done
                        && f.DueDate >= p.From && f.DueDate <= p.To)
            .GroupBy(f => f.UserId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var tasks = scope.CountableTasks(self).Where(t => t.AssigneeId != null && list.Contains(t.AssigneeId.Value) && t.ArchivedAtUtc == null);
        var dueOpen = await tasks.Where(t => TaskStatuses.Open.Contains(t.Status) && t.Status != TaskStatuses.Scheduled && t.DueDate >= p.From && t.DueDate <= p.To)
            .GroupBy(t => t.AssigneeId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var overdue = await tasks.Where(t => (t.Status == TaskStatuses.Todo || t.Status == TaskStatuses.InProgress) && t.DueDate < today)
            .GroupBy(t => t.AssigneeId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var pending = await db.PendingActions.AsNoTracking()
            .Where(x => list.Contains(x.AssigneeUserId) && x.ResolvedAtUtc == null && x.Kind == TaskPendingKinds.Review)
            .GroupBy(x => x.AssigneeUserId).Select(g => new { g.Key, N = g.Count(), Oldest = g.Min(x => x.OpenedAtUtc) })
            .ToDictionaryAsync(x => x.Key, ct);
        // X12: hours logged in the period on tasks the viewer may count.
        var visibleIds = scope.CountableTasks(self).Select(t => t.Id);
        var hours = await db.TaskTimeEntries.AsNoTracking()
            .Where(e => list.Contains(e.UserId) && e.Minutes != null && e.WorkDate >= p.From && e.WorkDate <= p.To && visibleIds.Contains(e.TaskId))
            .GroupBy(e => e.UserId).Select(g => new { g.Key, M = g.Sum(e => e.Minutes!.Value) }).ToDictionaryAsync(x => x.Key, x => x.M, ct);
        Dictionary<Guid, double> gaps = [];
        if (withSelfGap)
        {
            var evaluated = await inPeriod.Where(f => f.Kind == KpiFactKinds.TaskEvaluated).Select(f => f.RecordId).ToListAsync(ct);
            var pairs = await db.TaskEvaluations.AsNoTracking()
                .Where(e => evaluated.Contains(e.TaskId) && e.EvaluatorId != null && e.SelfAtUtc != null).ToListAsync(ct);
            gaps = pairs.GroupBy(e => e.AssigneeId).ToDictionary(g => g.Key, g => g.Average(e => (double)(e.SelfAverage!.Value - e.Average!.Value)));
        }

        var result = new Dictionary<Guid, PerformanceKpis>();
        foreach (var id in list)
        {
            var mine = aggs[id].ToList();
            var finished = mine.Where(a => a.Kind == KpiFactKinds.TaskFinished && a.Outcome == KpiOutcomes.Done).ToList();
            var withDue = finished.Where(a => a.HasDue).ToList();
            var routingDue = mine.Where(a => a.Kind == KpiFactKinds.RoutingFinished && a.HasDue).ToList();
            var items = mine.Where(a => a.Kind == KpiFactKinds.WorkItemFinished && a.Outcome == KpiOutcomes.Closed).ToList();
            var itemsDue = items.Where(a => a.HasDue).ToList();
            var reviewedDone = finished.Sum(a => a.Reviewed);
            var effortN = finished.Sum(a => a.Effort);
            var estimated = finished.Sum(a => a.Estimated);
            var v = values[id].ToList();
            List<double> Of(int what, double divide) => [.. v.Where(x => x.What == what).Select(x => x.Value / divide)];
            var quality = Of(4, 1);
            var finishedN = finished.Sum(a => a.N);
            var withDueN = withDue.Sum(a => a.N);
            var doneDue = dueDone.GetValueOrDefault(id);
            var pendingNow = pending.GetValueOrDefault(id);
            // Feature 09 (Q28): submitted = first submit of each version; approved = last step approved; first pass = approved with no return.
            var reportsApproved = mine.Where(a => a.Kind == KpiFactKinds.ReportDecided && a.Outcome == KpiOutcomes.Approved).ToList();

            result[id] = new PerformanceKpis(
                Assigned: mine.Where(a => a.Kind == KpiFactKinds.TaskAssigned).Sum(a => a.N),
                Completed: finishedN,
                CompletionRate: KpiScope.Rate(KpiMath.Rate(doneDue, doneDue + dueOpen.GetValueOrDefault(id), s.MinRecords)),
                OnTimeRate: KpiScope.Rate(KpiMath.Rate(withDue.Sum(a => a.OnTime), withDueN, s.MinRecords)),
                Extended: withDue.Sum(a => a.Extended),
                WithoutDeadline: finishedN - withDueN,
                Excused: finished.Sum(a => a.Excused),
                OverdueNow: overdue.GetValueOrDefault(id),
                CompletionDays: KpiScope.Median(Of(1, dayMinutes)),
                ReviewTurnaroundHours: KpiScope.Median(Of(2, 60)),
                PendingReviewsNow: pendingNow?.N ?? 0,
                OldestPendingReviewHours: pendingNow is null ? null
                    : KpiScope.Round(cal.WorkingMinutesBetween(pendingNow.Oldest, scope.Now) / 60d),
                FirstPassRate: KpiScope.Rate(KpiMath.Rate(finished.Sum(a => a.FirstPass), reviewedDone, s.MinRecords)),
                AvgRework: reviewedDone == 0 ? null : KpiScope.Round(finished.Sum(a => a.Rework) / (double)reviewedDone),
                RoutingResponseHours: KpiScope.Median(Of(3, 60)),
                RoutingOnTimeRate: KpiScope.Rate(KpiMath.Rate(routingDue.Sum(a => a.OnTime), routingDue.Sum(a => a.N), s.MinRecords)),
                ItemsClosed: items.Sum(a => a.N),
                ItemsOnTimeRate: KpiScope.Rate(KpiMath.Rate(itemsDue.Sum(a => a.OnTime), itemsDue.Sum(a => a.N), s.MinRecords)),
                EffortAccuracy: effortN == 0 || estimated <= 0 ? new KpiRate(null, 0, false)
                    : new KpiRate((int)Math.Round(finished.Sum(a => a.Actual) * 100m / estimated, MidpointRounding.AwayFromZero),
                        effortN, effortN < s.MinRecords),
                HoursLogged: Math.Round(hours.GetValueOrDefault(id) / 60m, 1),
                Quality: KpiScope.Median(quality) with { Median = KpiScope.Round(KpiMath.Average(quality)) },
                SelfGap: gaps.TryGetValue(id, out var gap) ? KpiScope.Round(gap) : null,
                ReportsSubmitted: mine.Where(a => a.Kind == KpiFactKinds.ReportSubmitted).Sum(a => a.N),
                ReportsApproved: reportsApproved.Sum(a => a.N),
                ReportFirstPassRate: KpiScope.Rate(KpiMath.Rate(reportsApproved.Sum(a => a.ReportFirstPass), reportsApproved.Sum(a => a.N), s.MinRecords)));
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
            KpiCatalog.ReportsSubmitted => (KpiFactKinds.ReportSubmitted, null),
            KpiCatalog.ReportsApproved or KpiCatalog.ReportFirstPass => (KpiFactKinds.ReportDecided, KpiOutcomes.Approved),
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
        // A row of a record the viewer is not assigned to stays without reference, title and link.
        var seesRoutings = userId == scope.Me ? db.Routings.AsNoTracking() : scope.VisibleRoutings();
        var routings = await seesRoutings.Where(r => routingIds.Contains(r.Id)).Select(r => new { r.Id, r.Reference })
            .ToDictionaryAsync(r => r.Id, ct);
        var letterIds = rows.Where(f => f.SubjectKind == KpiSubjectKinds.Correspondence).Select(f => f.SubjectId).ToList();
        var letters = await scope.VisibleLetters().Where(l => letterIds.Contains(l.Id)).Select(l => new { l.Id, l.Reference, l.Subject })
            .ToDictionaryAsync(l => l.Id, ct);
        var reportIds = rows.Where(f => f.SubjectKind == KpiSubjectKinds.Report).Select(f => f.RecordId).ToList();
        var reports = await scope.VisibleReports(userId).Where(x => reportIds.Contains(x.Id)).Select(x => new { x.Id, x.Reference, x.Title })
            .ToDictionaryAsync(x => x.Id, ct);
        var list = rows.Select(f =>
        {
            string? reference = null, title = null, link = null;
            if (f.SubjectKind == KpiSubjectKinds.Task && tasks.TryGetValue(f.RecordId, out var t))
                (reference, title, link) = (t.Reference, t.Title, $"/tasks/{t.Reference}");
            else if (f.SubjectKind == KpiSubjectKinds.WorkItem && items.TryGetValue(f.RecordId, out var w))
                (reference, title, link) = (w.Reference, w.Title, $"/work-items/{w.Reference}");
            else if (f.SubjectKind == KpiSubjectKinds.Report && reports.TryGetValue(f.RecordId, out var rp))
                (reference, title, link) = (rp.Reference, rp.Title, $"/reports/{rp.Reference}");
            else if (f.SubjectKind == KpiSubjectKinds.Correspondence && letters.TryGetValue(f.SubjectId, out var l))
                (reference, title, link) = (l.Reference, l.Subject, $"/correspondence/{l.Reference}");
            else if (f.SubjectKind == KpiSubjectKinds.Routing && routings.TryGetValue(f.SubjectId, out var r))
                (reference, link) = (r.Reference, $"/inbox/{r.Reference}");   // routings open for their parties only (F07)
            double? value = f.Kind == KpiFactKinds.TaskEvaluated ? (double?)f.Score : f.WorkingMinutes is { } wm ? Math.Round(wm / 60d, 1) : null;
            return new PerformanceRecord(f.Kind, reference, title, link, f.OccurredOn, f.Outcome, f.OnTime, f.DueDate, value);
        }).ToList();
        return new Application.Abstractions.Pagination.PagedResult<PerformanceRecord>(list, page, size, total);
    }
}
