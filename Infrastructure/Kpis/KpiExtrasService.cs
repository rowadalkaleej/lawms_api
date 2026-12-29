using Application.DTOs.Kpis;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Persistence;

namespace Infrastructure.Kpis;

/// <summary>
/// Added KPI features (09-added-features): X2 per-person capacity, X3 targets, X7 overview, X8 forecast, X9 candidates,
/// X10 category / task type KPIs, X16 routing report, X14 summary audit. Rule V on every number; levels from all work.
/// </summary>
internal sealed class KpiExtrasService(
    ApplicationDbContext db,
    KpiScope scope,
    IWorkloadService workload,
    IWorkItemAccess itemAccess,
    IAuditService audit) : IKpiExtrasService
{
    private static readonly string[] Load = [TaskStatuses.Todo, TaskStatuses.InProgress, TaskStatuses.InReview];

    // ── X2 capacity ──

    public async Task<Result<PersonCapacity>> SetCapacityAsync(Guid userId, CapacityRequest r, CancellationToken ct = default)
    {
        if (!scope.CanViewWorkload) return KpiErrors.Forbidden;
        var today = await scope.TodayAsync(ct);
        if (r.CapacityPoints is < 0 or > 200 || r.Reason is null || r.Reason.Trim().Length < KpiLimits.ReasonMin
            || r.Reason.Trim().Length > KpiLimits.CapacityReasonMax || r.ValidUntil < today)
            return KpiErrors.CapacityInvalid;
        if (!await db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.IsActive, ct)) return KpiErrors.PersonNotFound;
        var row = await db.KpiPersonCapacities.FirstOrDefaultAsync(c => c.UserId == userId, ct);
        var before = row is null ? null : new { row.CapacityPoints, row.Reason, row.ValidUntil };
        if (row is null)
        {
            row = KpiPersonCapacity.Create(userId, scope.Me, scope.Now);
            db.KpiPersonCapacities.Add(row);
        }
        row.Set(r.CapacityPoints, r.Reason, r.ValidUntil, scope.Me, scope.Now);
        await audit.LogAsync(AuditAction.KpiCapacityChanged, AuditOutcome.Success, "KpiCapacity", userId.ToString(),
            "Changed a person's capacity.", oldValues: before, newValues: new { r.CapacityPoints, Reason = r.Reason.Trim(), r.ValidUntil }, ct: ct);
        scope.Cache.ForgetAll();
        return new PersonCapacity(userId, row.CapacityPoints, row.Reason, row.ValidUntil, (await scope.SettingsAsync(ct)).CapacityPoints);
    }

    public async Task<Result> ClearCapacityAsync(Guid userId, CancellationToken ct = default)
    {
        if (!scope.CanViewWorkload) return KpiErrors.Forbidden;
        var row = await db.KpiPersonCapacities.FirstOrDefaultAsync(c => c.UserId == userId, ct);
        if (row is null) return Result.Success();
        db.KpiPersonCapacities.Remove(row);
        await audit.LogAsync(AuditAction.KpiCapacityChanged, AuditOutcome.Success, "KpiCapacity", userId.ToString(),
            "Removed a person's own capacity.", oldValues: new { row.CapacityPoints, row.Reason, row.ValidUntil }, ct: ct);
        scope.Cache.ForgetAll();
        return Result.Success();
    }

    public async Task<PersonCapacity?> CapacityAsync(Guid userId, CancellationToken ct = default)
    {
        var row = await db.KpiPersonCapacities.AsNoTracking().FirstOrDefaultAsync(c => c.UserId == userId, ct);
        return row is null || !scope.CanViewWorkload ? null
            : new PersonCapacity(userId, row.CapacityPoints, row.Reason, row.ValidUntil, (await scope.SettingsAsync(ct)).CapacityPoints);
    }

    // ── X3 targets ──

    public async Task<IReadOnlyList<KpiTargetDto>> TargetsAsync(CancellationToken ct = default) =>
        await db.KpiTargets.AsNoTracking().OrderBy(t => t.KpiCode)
            .Select(t => new KpiTargetDto(t.KpiCode, t.Target, t.Direction, t.WarnMargin, t.UpdatedAtUtc)).ToListAsync(ct);

    public async Task<Result<IReadOnlyList<KpiTargetDto>>> SetTargetsAsync(KpiTargetsRequest r, CancellationToken ct = default)
    {
        if (!scope.CanViewTeam) return KpiErrors.Forbidden;
        var inputs = r.Targets ?? [];
        if (inputs.Count == 0 || inputs.Select(i => i.KpiCode).Distinct().Count() != inputs.Count) return KpiErrors.TargetInvalid;
        foreach (var i in inputs)
        {
            if (!KpiCatalog.IsValid(i.KpiCode)) return KpiErrors.TargetInvalid;
            if (i.Target is { } t && !KpiTarget.Valid(KpiCatalog.Get(i.KpiCode), t, i.WarnMargin)) return KpiErrors.TargetInvalid;
        }
        var codes = inputs.Select(i => i.KpiCode).ToList();
        var rows = await db.KpiTargets.Where(t => codes.Contains(t.KpiCode)).ToDictionaryAsync(t => t.KpiCode, ct);
        var before = rows.Values.Select(t => new { t.KpiCode, t.Target, t.WarnMargin }).ToList();
        foreach (var i in inputs)
        {
            rows.TryGetValue(i.KpiCode, out var row);
            if (i.Target is not { } target)
            {
                if (row is not null) db.KpiTargets.Remove(row);
                continue;
            }
            if (row is null) db.KpiTargets.Add(KpiTarget.Create(i.KpiCode, target, KpiCatalog.Get(i.KpiCode).Direction, i.WarnMargin, scope.Me, scope.Now));
            else row.Update(target, i.WarnMargin, scope.Me, scope.Now);
        }
        await audit.LogAsync(AuditAction.KpiTargetChanged, AuditOutcome.Success, "KpiTarget", null, "Changed KPI targets.",
            oldValues: before, newValues: inputs, ct: ct);
        scope.Cache.ForgetAll();
        return Result.Success<IReadOnlyList<KpiTargetDto>>(await TargetsAsync(ct));
    }

    // ── X8 forecast ──

    public async Task<Result<WorkloadForecast>> ForecastAsync(int weeks, CancellationToken ct = default)
    {
        if (!scope.CanViewWorkload) return KpiErrors.Forbidden;
        weeks = Math.Clamp(weeks, 1, 8);
        var s = await scope.SettingsAsync(ct);
        var cal = await scope.CalendarAsync(ct);
        var today = await scope.TodayAsync(ct);
        // Weeks start on the first working weekday on or before today (Sunday in the default Saudi week).
        var start = today.AddDays(-(int)today.DayOfWeek);
        var starts = Enumerable.Range(0, weeks).Select(i => start.AddDays(7 * i)).ToList();
        var people = await scope.WorkPeopleAsync(ct);
        var capacities = await scope.CapacitiesAsync(people, ct);
        // Colour from all work (Q10); the grid shows points only, never hidden titles.
        var rows = await db.Tasks.AsNoTracking()
            .Where(t => t.AssigneeId != null && people.Contains(t.AssigneeId.Value) && t.ArchivedAtUtc == null && Load.Contains(t.Status))
            .Select(t => new { User = t.AssigneeId!.Value, t.Complexity, t.DueDate }).ToListAsync(ct);
        int Weight(string c) => c == TaskComplexities.Simple ? s.WeightSimple : c == TaskComplexities.Complex ? s.WeightComplex : s.WeightModerate;
        var persons = await scope.PeopleAsync(people, ct);
        var result = new List<ForecastRow>();
        foreach (var id in people.Where(persons.ContainsKey))
        {
            var mine = rows.Where(r => r.User == id).ToList();
            var capacity = capacities.TryGetValue(id, out var c) ? c : s.CapacityPoints;
            var cells = starts.Select(w =>
            {
                var points = mine.Where(r => r.DueDate >= w && r.DueDate < w.AddDays(7)).Sum(r => Weight(r.Complexity));
                var workDays = Enumerable.Range(0, 7).Count(d => cal.IsWorkingDate(w.AddDays(d)));
                var weekly = (int)Math.Round(capacity * workDays / 5m, MidpointRounding.AwayFromZero);
                return new ForecastCell(w, points, weekly, KpiMath.LoadLevel(s, KpiMath.LoadPercent(points, weekly)));
            }).ToList();
            result.Add(new ForecastRow(persons[id], cells, mine.Where(r => r.DueDate is null).Sum(r => Weight(r.Complexity)),
                mine.Where(r => r.DueDate < start).Sum(r => Weight(r.Complexity))));
        }
        return new WorkloadForecast(starts, [.. KpiScope.ByName(result, r => r.Person)]);
    }

    // ── X9 candidates ──

    public async Task<Result<IReadOnlyList<AssignCandidate>>> CandidatesAsync(Guid? taskId, Guid? workItemId, CancellationToken ct = default)
    {
        if (!scope.CanViewWorkload) return KpiErrors.Forbidden;
        Guid? itemId = workItemId;
        if (taskId is { } tid)
        {
            var task = await scope.VisibleTasks(null).Where(t => t.Id == tid).Select(t => new { t.WorkItemId }).FirstOrDefaultAsync(ct);
            if (task is null) return TaskErrors.NotFound;
            itemId = task.WorkItemId;
        }
        WorkItem? item = null;
        if (itemId is { } iid)
        {
            item = await itemAccess.Visible(db.WorkItems.AsNoTracking(), scope.Viewer).Include(w => w.People).FirstOrDefaultAsync(w => w.Id == iid, ct);
            if (item is null) return WorkItemErrors.NotFound;
        }
        var people = await scope.WorkPeopleAsync(ct);
        var s = await scope.SettingsAsync(ct);
        var capacities = await scope.CapacitiesAsync(people, ct);
        var load = await db.Tasks.AsNoTracking()
            .Where(t => t.AssigneeId != null && people.Contains(t.AssigneeId.Value) && t.ArchivedAtUtc == null && Load.Contains(t.Status))
            .GroupBy(t => new { t.AssigneeId, t.Complexity }).Select(g => new { g.Key.AssigneeId, g.Key.Complexity, N = g.Count() }).ToListAsync(ct);
        var persons = await scope.PeopleAsync(people, ct);
        var list = new List<AssignCandidate>();
        foreach (var id in people.Where(persons.ContainsKey))
        {
            int Cx(string c) => load.Where(l => l.AssigneeId == id && l.Complexity == c).Sum(l => l.N);
            var points = KpiMath.LoadPoints(s, Cx(TaskComplexities.Simple), Cx(TaskComplexities.Moderate), Cx(TaskComplexities.Complex));
            var percent = KpiMath.LoadPercent(points, capacities.TryGetValue(id, out var c) ? c : s.CapacityPoints);
            // T4: on a restricted item, people not on it are flagged (they would be added on confirm).
            var onItem = item is null || item.Confidentiality == Confidentiality.Internal || item.IsOnItem(id);
            list.Add(new AssignCandidate(persons[id], Math.Min(percent, 9999), KpiMath.LoadLevel(s, percent), onItem));
        }
        return Result.Success<IReadOnlyList<AssignCandidate>>([.. list.OrderBy(c => c.LoadPercent).ThenBy(c => c.Person.User.FullNameEn)]);
    }

    // ── X10 categories and task types ──

    private sealed record CatFact(string Kind, Guid? CategoryId, Guid? TaskTypeId, bool? OnTime, DateOnly? DueDate, int? WorkingMinutes);

    private sealed record OpenRow(Guid TypeId, Guid? CategoryId);

    public async Task<Result<CategoryKpis>> CategoriesAsync(string? preset, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        if (!scope.CanViewDashboard) return KpiErrors.Forbidden;
        var (period, error) = await scope.PeriodAsync(preset, from, to, ct);
        if (error is not null) return error;
        var s = await scope.SettingsAsync(ct);
        var dayMinutes = Math.Max(1, (await scope.CalendarAsync(ct)).AverageWorkingDayMinutes);
        var facts = await scope.Countable(db.KpiFacts.AsNoTracking(), null)
            .Where(f => f.OccurredOn >= period.From && f.OccurredOn <= period.To
                        && ((f.Kind == KpiFactKinds.TaskFinished && f.Outcome == KpiOutcomes.Done) || f.Kind == KpiFactKinds.ReviewDecided))
            .Select(f => new CatFact(f.Kind, f.CategoryId, f.TaskTypeId, f.OnTime, f.DueDate, f.WorkingMinutes)).ToListAsync(ct);
        var open = await scope.CountableTasks(null).Where(t => t.ArchivedAtUtc == null && Load.Contains(t.Status))
            .GroupJoin(db.WorkItems.AsNoTracking(), t => t.WorkItemId, w => w.Id, (t, w) => new { t.TypeId, Items = w })
            .SelectMany(x => x.Items.DefaultIfEmpty(), (x, w) => new OpenRow(x.TypeId, w != null ? (Guid?)w.CategoryId : null))
            .ToListAsync(ct);
        var ids = facts.Select(f => f.CategoryId).Concat(facts.Select(f => f.TaskTypeId)).Concat(open.Select(o => o.CategoryId))
            .Concat(open.Select(o => (Guid?)o.TypeId)).OfType<Guid>().Distinct().ToList();
        var labels = await db.LookupItems.AsNoTracking().Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => (l.NameEn, l.NameAr), ct);

        List<CategoryKpiRow> Build(string kind, IEnumerable<Guid?> keys, Func<CatFact, Guid?> factKey, Func<OpenRow, Guid?> openKey)
        {
            var rows = new List<CategoryKpiRow>();
            foreach (var key in keys.Distinct())
            {
                var done = facts.Where(f => f.Kind == KpiFactKinds.TaskFinished && factKey(f) == key).ToList();
                var withDue = done.Where(f => f.DueDate is not null).ToList();
                var reviews = facts.Where(f => f.Kind == KpiFactKinds.ReviewDecided && factKey(f) == key && f.WorkingMinutes is not null)
                    .Select(f => f.WorkingMinutes!.Value / 60d).ToList();
                var (en, ar) = key is { } k && labels.TryGetValue(k, out var l) ? l : ("Standalone", "مستقلة");
                rows.Add(new CategoryKpiRow(kind, key, en, ar, done.Count, KpiScope.Rate(KpiMath.Rate(withDue.Count(f => f.OnTime == true), withDue.Count, s.MinRecords)),
                    KpiScope.Round(KpiMath.Median([.. done.Where(f => f.WorkingMinutes is not null).Select(f => f.WorkingMinutes!.Value / (double)dayMinutes)])),
                    KpiScope.Round(KpiMath.Median(reviews)), open.Count(o => openKey(o) == key)));
            }
            return [.. rows.OrderByDescending(r => r.Completed + r.OpenNow)];
        }

        var categories = Build("category", facts.Where(f => f.Kind == KpiFactKinds.TaskFinished).Select(f => f.CategoryId).Concat(open.Select(o => o.CategoryId)),
            f => f.CategoryId, o => o.CategoryId);
        var types = Build("task_type", facts.Select(f => f.TaskTypeId).Concat(open.Select(o => (Guid?)o.TypeId)).Where(k => k is not null),
            f => f.TaskTypeId, o => o.TypeId);
        return new CategoryKpis(period, categories, types);
    }

    // ── X16 routing report ──

    public async Task<Result<RoutingReport>> RoutingReportAsync(string? preset, DateOnly? from, DateOnly? to, Guid? onlyUser, CancellationToken ct = default)
    {
        if (onlyUser is null && !scope.CanViewTeam) return KpiErrors.Forbidden;
        var (period, error) = await scope.PeriodAsync(preset, from, to, ct);
        if (error is not null) return error;
        var s = await scope.SettingsAsync(ct);
        var today = await scope.TodayAsync(ct);
        var people = onlyUser is { } me ? [me] : await scope.WorkPeopleAsync(ct);
        var facts = await scope.Countable(db.KpiFacts.AsNoTracking(), onlyUser)
            .Where(f => f.Kind == KpiFactKinds.RoutingFinished && people.Contains(f.UserId) && f.OccurredOn >= period.From && f.OccurredOn <= period.To)
            .Select(f => new { f.UserId, f.Outcome, f.OnTime, f.DueDate, f.WorkingMinutes, f.AcknowledgeMinutes, f.Purpose }).ToListAsync(ct);
        var open = await scope.CountableRoutings(onlyUser)
            .Where(r => people.Contains(r.ToUserId) && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction)
                        && r.Purpose != RoutingPurposes.Information)
            .GroupBy(r => r.ToUserId).Select(g => new { g.Key, N = g.Count(), Overdue = g.Count(r => r.DueDate < today) })
            .ToDictionaryAsync(x => x.Key, ct);
        var persons = await scope.PeopleAsync(people, ct);
        var rows = people.Where(persons.ContainsKey).Select(id =>
        {
            var mine = facts.Where(f => f.UserId == id).ToList();
            var withDue = mine.Where(f => f.DueDate is not null).ToList();
            var returned = mine.Count(f => f.Outcome == KpiOutcomes.Returned);
            return new RoutingReportRow(persons[id], mine.Count - returned, returned,
                KpiScope.Median([.. mine.Where(f => f.AcknowledgeMinutes is not null).Select(f => f.AcknowledgeMinutes!.Value / 60d)]),
                KpiScope.Median([.. mine.Where(f => f.WorkingMinutes is not null).Select(f => f.WorkingMinutes!.Value / 60d)]),
                KpiScope.Rate(KpiMath.Rate(withDue.Count(f => f.OnTime == true), withDue.Count, s.MinRecords)),
                KpiScope.Rate(KpiMath.Rate(returned, mine.Count, s.MinRecords)),
                open.GetValueOrDefault(id)?.N ?? 0, open.GetValueOrDefault(id)?.Overdue ?? 0,
                mine.GroupBy(f => f.Purpose ?? "").ToDictionary(g => g.Key, g => g.Count()));
        });
        return new RoutingReport(period, [.. KpiScope.ByName(rows, r => r.Person)]);
    }

    // ── letters (feature 10, 09 §4) ──

    private sealed record LetterFact(Guid UserId, string Kind, string? Outcome, bool? OnTime, DateOnly? DueDate, int? WorkingMinutes, short? ReworkCount);

    public async Task<Result<LetterReport>> LetterReportAsync(string? preset, DateOnly? from, DateOnly? to, Guid? onlyUser, CancellationToken ct = default)
    {
        if (onlyUser is null && !scope.CanViewTeam) return KpiErrors.Forbidden;
        var (period, error) = await scope.PeriodAsync(preset, from, to, ct);
        if (error is not null) return error;
        var s = await scope.SettingsAsync(ct);
        var today = await scope.TodayAsync(ct);
        var facts = await scope.Countable(db.KpiFacts.AsNoTracking(), onlyUser)
            .Where(f => f.SubjectKind == KpiSubjectKinds.Correspondence && f.OccurredOn >= period.From && f.OccurredOn <= period.To
                        && (onlyUser == null || f.UserId == onlyUser))
            .Select(f => new LetterFact(f.UserId, f.Kind, f.Outcome, f.OnTime, f.DueDate, f.WorkingMinutes, f.ReworkCount)).ToListAsync(ct);
        var overdue = await scope.CountableLetters(onlyUser)
            .Where(l => l.ReplyRequired && l.AnsweredAtUtc == null && l.ReplyDueDate < today && l.ArchivedAtUtc == null
                        && (l.Status == CorrespondenceStatuses.Registered || l.Status == CorrespondenceStatuses.InProgress)
                        && (onlyUser == null || l.ResponsibleId == onlyUser))
            .GroupBy(l => l.ResponsibleId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var people = (onlyUser is { } me ? [me] : await scope.WorkPeopleAsync(ct)).Union(facts.Select(f => f.UserId)).Union(overdue.Keys).ToList();
        var persons = await scope.PeopleAsync(people, ct);

        LetterReportRow Row(KpiPerson? person, IReadOnlyCollection<LetterFact> mine, int late)
        {
            List<LetterFact> Of(string kind) => [.. mine.Where(f => f.Kind == kind)];
            KpiMedian Hours(IEnumerable<LetterFact> f) => KpiScope.Median([.. f.Where(x => x.WorkingMinutes is not null).Select(x => x.WorkingMinutes!.Value / 60d)]);
            var answered = Of(KpiFactKinds.LetterAnswered);
            var due = answered.Where(f => f.DueDate is not null).ToList();
            var decided = Of(KpiFactKinds.ReviewDecided);
            var approved = Of(KpiFactKinds.LetterApproved);
            var sent = Of(KpiFactKinds.LetterSent);
            return new LetterReportRow(person, Of(KpiFactKinds.LetterStarted).Count, Hours(Of(KpiFactKinds.LetterStarted)), answered.Count, Hours(answered),
                KpiScope.Rate(KpiMath.Rate(due.Count(f => f.OnTime == true), due.Count, s.MinRecords)), decided.Count, Hours(decided),
                approved.Count, approved.Sum(f => (int)(f.ReworkCount ?? 0)), sent.Count, Hours(sent),
                Of(KpiFactKinds.LetterDeadlineChanged).Count, Of(KpiFactKinds.LetterReopened).Count, late);
        }

        var byPerson = facts.ToLookup(f => f.UserId);
        var rows = people.Where(persons.ContainsKey).Select(id => Row(persons[id], [.. byPerson[id]], overdue.GetValueOrDefault(id)));
        return new LetterReport(period, Row(null, facts, overdue.Values.Sum()), [.. KpiScope.ByName(rows, r => r.Person!)]);
    }

    // ── X7 overview ──

    public async Task<OverviewKpis> OverviewAsync(CancellationToken ct = default)
    {
        var s = await scope.SettingsAsync(ct);
        var today = await scope.TodayAsync(ct);
        var me = scope.Me;
        var load = (await workload.MeAsync(ct)).Value;
        var soon = today.AddDays(s.DueSoonDays);
        var dueSoon = await db.Tasks.AsNoTracking().CountAsync(t => t.AssigneeId == me && t.ArchivedAtUtc == null
            && (t.Status == TaskStatuses.Todo || t.Status == TaskStatuses.InProgress) && t.DueDate >= today && t.DueDate <= soon, ct);
        var from = today.AddDays(-89);
        var onTime = await db.KpiFacts.AsNoTracking()
            .Where(f => f.UserId == me && f.Kind == KpiFactKinds.TaskFinished && f.Outcome == KpiOutcomes.Done && f.DueDate != null && f.OccurredOn >= from)
            .GroupBy(f => 1).Select(g => new { N = g.Count(), On = g.Count(f => f.OnTime == true) }).FirstOrDefaultAsync(ct);
        var target = await db.KpiTargets.AsNoTracking().Where(t => t.KpiCode == KpiCatalog.OnTimeRate).Select(t => (decimal?)t.Target).FirstOrDefaultAsync(ct);
        string[] reviewKinds = [TaskPendingKinds.Review, WorkItemPendingKinds.ClosureApproval];
        var reviews = await db.PendingActions.AsNoTracking().CountAsync(p => p.AssigneeUserId == me && p.ResolvedAtUtc == null && reviewKinds.Contains(p.Kind), ct);
        OverviewTeam? team = null;
        if (scope.CanViewWorkload || scope.CanViewTeam)
        {
            var rows = (await workload.TeamAsync(ct)) is { IsSuccess: true } t ? t.Value.Rows : [];
            // Not the sum of the rows: they need workload.view and leave out tasks without an assignee or of deactivated people.
            var overdue = await scope.CountableTasks(null)
                .CountAsync(x => x.ArchivedAtUtc == null && TaskStatuses.Active.Contains(x.Status) && x.DueDate < today, ct);
            team = new OverviewTeam(rows.Count(r => r.LoadLevel == LoadLevels.High), overdue,
                await db.PendingActions.AsNoTracking().CountAsync(p => p.ResolvedAtUtc == null && reviewKinds.Contains(p.Kind), ct));
        }
        int? reports = null;
        if (scope.Viewer.Has(Permissions.Reports.Read))
            reports = await db.Reports.AsNoTracking().CountAsync(r => r.ArchivedAtUtc == null
                && (r.Status == ReportStatuses.Draft || r.Status == ReportStatuses.InApproval)
                && db.ReportPeople.Any(p => p.ReportId == r.Id && p.UserId == me
                                            && (p.Role == ReportPersonRoles.Author || p.Role == ReportPersonRoles.Contributor)), ct);
        return new OverviewKpis(load, dueSoon, s.DueSoonDays, KpiScope.Rate(KpiMath.Rate(onTime?.On ?? 0, onTime?.N ?? 0, s.MinRecords)), target,
            reviews, team)
        {
            MyReportsInPreparation = reports,
        };
    }

    // ── X14 summary (audit only) ──

    public async Task<Result> SummaryGeneratedAsync(Guid userId, SummaryGeneratedRequest r, CancellationToken ct = default)
    {
        if (!scope.CanViewTeam) return KpiErrors.Forbidden;
        if (r.From > r.To || r.From < KpiPeriods.Earliest) return KpiErrors.PeriodInvalid;
        if (!await db.Users.AsNoTracking().AnyAsync(u => u.Id == userId, ct)) return KpiErrors.PersonNotFound;
        await audit.LogAsync(AuditAction.PerformanceSummaryGenerated, AuditOutcome.Success, "Performance", userId.ToString(),
            "Generated a performance summary.", newValues: new { r.From, r.To }, ct: ct);
        return Result.Success();
    }
}
