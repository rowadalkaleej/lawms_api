using Application.Interfaces;
using Infrastructure.Notifications;
using Infrastructure.Persistence;

namespace Infrastructure.Kpis;

/// <summary>The work item values a fact copies (level snapshot, category).</summary>
internal sealed record KpiItemInfo(string Level, Guid? CategoryId)
{
    public static readonly KpiItemInfo Standalone = new(Confidentiality.Internal, null);
}

/// <summary>How each fact is composed; shared by the live recorder and the backfill so both measure the same way.</summary>
internal static class KpiDrafts
{
    public static KpiFactDraft Assigned(WorkTask task, Guid user, DateTime at, WorkingTimeCalendar cal, KpiItemInfo item,
        string source = KpiFactSources.Live) =>
        new(KpiFactKinds.TaskAssigned, user, at, cal.LocalDate(at), KpiSubjectKinds.Task, task.Id, task.Id, task.WorkItemId, item.Level,
            item.CategoryId, task.TypeId, Priority: task.Priority, Complexity: task.Complexity, DueDate: task.DueDate, Source: source);

    public static KpiFactDraft Finished(WorkTask task, Guid user, DateTime at, DateTime assignedAt, bool excused, WorkingTimeCalendar cal,
        KpiItemInfo item, string source = KpiFactSources.Live)
    {
        var on = cal.LocalDate(at);
        var done = task.Status == TaskStatuses.Done;
        return new KpiFactDraft(KpiFactKinds.TaskFinished, user, at, on, KpiSubjectKinds.Task, task.Id, task.Id, task.WorkItemId,
            item.Level, item.CategoryId, task.TypeId,
            Outcome: done ? KpiOutcomes.Done : KpiOutcomes.Cancelled,
            Priority: task.Priority, Complexity: task.Complexity, DueDate: task.DueDate,
            OnTime: done ? KpiMath.OnTime(task.DueDate, on, excused) : null,
            Extended: task.DueDate is { } due && task.OriginalDueDate is { } first && due > first,
            Excused: done && excused ? true : null,
            WorkingMinutes: done ? cal.WorkingMinutesBetween(assignedAt, at) : null,
            Reviewed: task.RequiresReview, ReworkCount: task.ReworkCount,
            EstimatedHours: task.EstimatedHours, ActualHours: task.ActualHours, Source: source);
    }

    public static KpiFactDraft Review(WorkTask task, Guid reviewer, bool approved, DateTime submittedAt, DateTime decidedAt,
        WorkingTimeCalendar cal, KpiItemInfo item, string source = KpiFactSources.Live) =>
        new(KpiFactKinds.ReviewDecided, reviewer, decidedAt, cal.LocalDate(decidedAt), KpiSubjectKinds.Task, task.Id, task.Id, task.WorkItemId,
            item.Level, item.CategoryId, task.TypeId, Outcome: approved ? KpiOutcomes.Approved : KpiOutcomes.ChangesRequested,
            Priority: task.Priority, Complexity: task.Complexity, WorkingMinutes: cal.WorkingMinutesBetween(submittedAt, decidedAt), Source: source);

    public static KpiFactDraft Routing(Routing routing, DateTime at, WorkingTimeCalendar cal, KpiItemInfo item, string source = KpiFactSources.Live)
    {
        var on = cal.LocalDate(at);
        return new KpiFactDraft(KpiFactKinds.RoutingFinished, routing.ToUserId, at, on, KpiSubjectKinds.Routing, routing.Id,
            routing.SubjectId, routing.WorkItemId, item.Level, item.CategoryId,
            Outcome: routing.Status == RoutingStatuses.Completed ? KpiOutcomes.Completed : KpiOutcomes.Returned,
            Priority: routing.Priority, DueDate: routing.DueDate, OnTime: KpiMath.OnTime(routing.DueDate, on),
            WorkingMinutes: cal.WorkingMinutesBetween(routing.CreatedAtUtc, at),
            AcknowledgeMinutes: routing.AcknowledgedAtUtc is { } ack ? cal.WorkingMinutesBetween(routing.CreatedAtUtc, ack) : null,
            Purpose: routing.Purpose, Source: source);
    }

    public static readonly string[] AnsweredPurposes =
        [RoutingPurposes.Action, RoutingPurposes.Response, RoutingPurposes.Coordination, RoutingPurposes.Delegation];

    public static KpiFactDraft WorkItem(WorkItem item, DateTime at, WorkingTimeCalendar cal, string source = KpiFactSources.Live)
    {
        var on = cal.LocalDate(at);
        var closed = item.Status == WorkItemStatuses.Closed;
        return new KpiFactDraft(KpiFactKinds.WorkItemFinished, item.OwnerId, at, on, KpiSubjectKinds.WorkItem, item.Id, item.Id,
            item.Id, item.Confidentiality, item.CategoryId,
            Outcome: closed ? KpiOutcomes.Closed : KpiOutcomes.Cancelled, Priority: item.Priority, DueDate: item.DueDate,
            OnTime: closed ? KpiMath.OnTime(item.DueDate, on) : null,
            WorkingMinutes: closed ? cal.WorkingMinutesBetween(item.CreatedAtUtc, at) : null, Source: source);
    }
}

/// <summary>
/// Writes KPI facts in the caller's unit of work (02-architecture A1, §3.3). Facts of single kinds are replaced in place
/// (same id) so the unique index never sees two rows; nothing here saves.
/// </summary>
internal sealed class KpiRecorder(ApplicationDbContext db, WorkingTimeStore workingTime, TimeProvider time) : IKpiRecorder
{
    private WorkingTimeCalendar? _calendar;

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private async Task<WorkingTimeCalendar> CalendarAsync(CancellationToken ct) => _calendar ??= await workingTime.CalendarAsync(ct);

    private async Task<KpiItemInfo> ItemAsync(Guid? itemId, CancellationToken ct)
    {
        if (itemId is not { } id) return KpiItemInfo.Standalone;
        var local = db.WorkItems.Local.FirstOrDefault(w => w.Id == id);
        if (local is not null) return new KpiItemInfo(local.Confidentiality, local.CategoryId);
        var row = await db.WorkItems.AsNoTracking().Where(w => w.Id == id).Select(w => new { w.Confidentiality, w.CategoryId }).FirstOrDefaultAsync(ct);
        return row is null ? KpiItemInfo.Standalone : new KpiItemInfo(row.Confidentiality, row.CategoryId);
    }

    /// <summary>The tracked single fact of a subject, from this unit of work or the database.</summary>
    private async Task<KpiFact?> SingleAsync(string kind, Guid subjectId, CancellationToken ct) =>
        db.KpiFacts.Local.FirstOrDefault(f => f.Kind == kind && f.SubjectId == subjectId && db.Entry(f).State != EntityState.Deleted)
        ?? await db.KpiFacts.FirstOrDefaultAsync(f => f.Kind == kind && f.SubjectId == subjectId, ct);

    private async Task UpsertAsync(KpiFactDraft draft, CancellationToken ct)
    {
        var existing = await SingleAsync(draft.Kind, draft.SubjectId, ct);
        if (existing is null) db.KpiFacts.Add(KpiFact.Create(draft));
        else existing.Replace(draft);
    }

    private async Task RemoveAsync(string kind, Guid subjectId, CancellationToken ct)
    {
        var existing = await SingleAsync(kind, subjectId, ct);
        if (existing is not null) db.KpiFacts.Remove(existing);
    }

    // ── tasks ──

    public async Task TaskAssignedAsync(WorkTask task, CancellationToken ct = default)
    {
        if (task.AssigneeId is not { } user || task.IsScheduled) return;
        var cal = await CalendarAsync(ct);
        var now = Now;
        var day = cal.LocalDate(now);
        var exists = db.KpiFacts.Local.Any(f => f.Kind == KpiFactKinds.TaskAssigned && f.SubjectId == task.Id && f.UserId == user && f.OccurredOn == day)
                     || await db.KpiFacts.AnyAsync(f => f.Kind == KpiFactKinds.TaskAssigned && f.SubjectId == task.Id && f.UserId == user && f.OccurredOn == day, ct);
        if (exists) return;
        db.KpiFacts.Add(KpiFact.Create(KpiDrafts.Assigned(task, user, now, cal, await ItemAsync(task.WorkItemId, ct))));
    }

    public async Task TaskFinishedAsync(WorkTask task, CancellationToken ct = default)
    {
        if (task.AssigneeId is not { } user) return;
        if (task.Status is not (TaskStatuses.Done or TaskStatuses.Cancelled)) return;
        var cal = await CalendarAsync(ct);
        var at = task.Status == TaskStatuses.Done ? task.CompletedAtUtc ?? Now : Now;
        var excused = task.Status == TaskStatuses.Done
                      && await db.TaskDelayExcuses.AnyAsync(x => x.TaskId == task.Id && x.Decision == DelayExcuseDecisions.Approved, ct);
        var start = await AssignedAtAsync(task, user, ct);
        await UpsertAsync(KpiDrafts.Finished(task, user, at, start, excused, cal, await ItemAsync(task.WorkItemId, ct)), ct);
    }

    /// <summary>When the task became this person's work: the latest assignment fact, else its release / creation.</summary>
    private async Task<DateTime> AssignedAtAsync(WorkTask task, Guid user, CancellationToken ct)
    {
        var local = db.KpiFacts.Local.Where(f => f.Kind == KpiFactKinds.TaskAssigned && f.SubjectId == task.Id && f.UserId == user)
            .Select(f => (DateTime?)f.OccurredAtUtc).Max();
        var stored = await db.KpiFacts.Where(f => f.Kind == KpiFactKinds.TaskAssigned && f.SubjectId == task.Id && f.UserId == user)
            .MaxAsync(f => (DateTime?)f.OccurredAtUtc, ct);
        return new[] { local, stored }.Max() ?? task.ReleasedAtUtc ?? task.CreatedAtUtc;
    }

    public async Task TaskReopenedAsync(WorkTask task, CancellationToken ct = default)
    {
        await RemoveAsync(KpiFactKinds.TaskFinished, task.Id, ct);
        await RemoveAsync(KpiFactKinds.TaskEvaluated, task.Id, ct);
    }

    public async Task ReviewDecidedAsync(WorkTask task, Guid reviewerId, string decision, CancellationToken ct = default)
    {
        var cal = await CalendarAsync(ct);
        var now = Now;
        var submittedLocal = db.TaskActivities.Local.Where(a => a.TaskId == task.Id && a.Kind == TaskActivityKinds.ReviewSubmitted)
            .Select(a => (DateTime?)a.OccurredAtUtc).Max();
        var submittedStored = await db.TaskActivities.Where(a => a.TaskId == task.Id && a.Kind == TaskActivityKinds.ReviewSubmitted)
            .MaxAsync(a => (DateTime?)a.OccurredAtUtc, ct);
        var submitted = new[] { submittedLocal, submittedStored }.Max() ?? now;
        db.KpiFacts.Add(KpiFact.Create(KpiDrafts.Review(task, reviewerId, decision == ReviewDecisions.Approve, submitted, now, cal,
            await ItemAsync(task.WorkItemId, ct))));
    }

    // ── routings ──

    public async Task RoutingFinishedAsync(Routing routing, CancellationToken ct = default)
    {
        if (!KpiDrafts.AnsweredPurposes.Contains(routing.Purpose)) return;
        if (routing.Status is not (RoutingStatuses.Completed or RoutingStatuses.Returned)) return;
        var cal = await CalendarAsync(ct);
        await UpsertAsync(KpiDrafts.Routing(routing, routing.FinishedAtUtc ?? Now, cal, await ItemAsync(routing.WorkItemId, ct)), ct);
    }

    // ── work items ──

    public async Task WorkItemFinishedAsync(WorkItem item, CancellationToken ct = default)
    {
        if (item.Status is not (WorkItemStatuses.Closed or WorkItemStatuses.Cancelled)) return;
        var cal = await CalendarAsync(ct);
        await UpsertAsync(KpiDrafts.WorkItem(item, item.ClosedAtUtc ?? Now, cal), ct);
    }

    public Task WorkItemReopenedAsync(WorkItem item, CancellationToken ct = default) => RemoveAsync(KpiFactKinds.WorkItemFinished, item.Id, ct);

    // ── evaluation and excuses ──

    public async Task EvaluationChangedAsync(TaskEvaluation? evaluation, Guid taskId, CancellationToken ct = default)
    {
        if (evaluation is not { HasEvaluation: true })
        {
            await RemoveAsync(KpiFactKinds.TaskEvaluated, taskId, ct);
            return;
        }
        var task = db.Tasks.Local.FirstOrDefault(t => t.Id == taskId) ?? await db.Tasks.AsNoTracking().FirstAsync(t => t.Id == taskId, ct);
        var cal = await CalendarAsync(ct);
        var at = evaluation.EvaluatedAtUtc ?? Now;
        var item = await ItemAsync(task.WorkItemId, ct);
        await UpsertAsync(new KpiFactDraft(KpiFactKinds.TaskEvaluated, evaluation.AssigneeId, at, cal.LocalDate(at), KpiSubjectKinds.Task, taskId,
            taskId, task.WorkItemId, item.Level, item.CategoryId, task.TypeId, Priority: task.Priority, Complexity: task.Complexity,
            Score: evaluation.Average), ct);
    }

    public async Task DelayExcusedAsync(Guid taskId, CancellationToken ct = default)
    {
        var fact = await SingleAsync(KpiFactKinds.TaskFinished, taskId, ct);
        if (fact is { Outcome: KpiOutcomes.Done }) fact.MarkExcused();
    }

    // ── reports (X1 contract, filled by the Reports feature) ──

    public async Task ReportSubmittedAsync(Guid reportId, Guid authorId, Guid? workItemId, string level, DateOnly? dueDate, CancellationToken ct = default)
    {
        var cal = await CalendarAsync(ct);
        var now = Now;
        var item = await ItemAsync(workItemId, ct);
        db.KpiFacts.Add(KpiFact.Create(new KpiFactDraft(KpiFactKinds.ReportSubmitted, authorId, now, cal.LocalDate(now), KpiSubjectKinds.Report,
            reportId, reportId, workItemId, level, item.CategoryId, DueDate: dueDate, OnTime: KpiMath.OnTime(dueDate, cal.LocalDate(now)))));
    }

    public async Task ReportDecidedAsync(Guid reportId, Guid authorId, Guid? workItemId, string level, bool approved, short rounds,
        CancellationToken ct = default)
    {
        var cal = await CalendarAsync(ct);
        var now = Now;
        var item = await ItemAsync(workItemId, ct);
        db.KpiFacts.Add(KpiFact.Create(new KpiFactDraft(KpiFactKinds.ReportDecided, authorId, now, cal.LocalDate(now), KpiSubjectKinds.Report,
            reportId, reportId, workItemId, level, item.CategoryId, Outcome: approved ? KpiOutcomes.Approved : KpiOutcomes.ChangesRequested,
            ReworkCount: rounds)));
    }

    public async Task ReportStepDecidedAsync(Guid reportId, Guid? workItemId, string level, Guid approverId, bool approved, DateTime waitingSinceUtc,
        CancellationToken ct = default)
    {
        var cal = await CalendarAsync(ct);
        var now = Now;
        var item = await ItemAsync(workItemId, ct);
        db.KpiFacts.Add(KpiFact.Create(new KpiFactDraft(KpiFactKinds.ReviewDecided, approverId, now, cal.LocalDate(now), KpiSubjectKinds.Report,
            reportId, reportId, workItemId, level, item.CategoryId, Outcome: approved ? KpiOutcomes.Approved : KpiOutcomes.ChangesRequested,
            WorkingMinutes: cal.WorkingMinutesBetween(waitingSinceUtc, now))));
    }

    // ── letters (feature 10, 09 §4) ──

    public async Task LetterStepAsync(Letter letter, string kind, Guid userId, DateTime? sinceUtc = null, string? outcome = null,
        short? returns = null, CancellationToken ct = default)
    {
        var cal = await CalendarAsync(ct);
        var now = Now;
        var on = cal.LocalDate(now);
        var item = await ItemAsync(letter.WorkItemId, ct);
        var due = kind == KpiFactKinds.LetterAnswered ? letter.ReplyDueDate : null;
        db.KpiFacts.Add(KpiFact.Create(new KpiFactDraft(kind, userId, now, on, KpiSubjectKinds.Correspondence, letter.Id, letter.Id, letter.WorkItemId,
            Confidentiality.OfLetter(item.Level), item.CategoryId, Outcome: outcome, DueDate: due, OnTime: KpiMath.OnTime(due, on),
            WorkingMinutes: sinceUtc is { } since ? cal.WorkingMinutesBetween(since, now) : null, ReworkCount: returns)));
    }

    // ── delete (Q8) ──

    private IQueryable<KpiFact> OfItem(Guid workItemId) => db.KpiFacts.Where(f => f.WorkItemId == workItemId || f.RecordId == workItemId);

    private IQueryable<KpiFact> OfTasks(IReadOnlyCollection<Guid> taskIds)
    {
        var ids = taskIds.ToList();
        return db.KpiFacts.Where(f => ids.Contains(f.RecordId) || ids.Contains(f.SubjectId));
    }

    public Task<int> RemoveForWorkItemAsync(Guid workItemId, CancellationToken ct = default) => OfItem(workItemId).ExecuteDeleteAsync(ct);

    public Task<int> RemoveForTasksAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken ct = default) =>
        taskIds.Count == 0 ? Task.FromResult(0) : OfTasks(taskIds).ExecuteDeleteAsync(ct);

    public Task<int> RemoveForReportsAsync(IReadOnlyCollection<Guid> reportIds, CancellationToken ct = default) =>
        reportIds.Count == 0 ? Task.FromResult(0) : OfTasks(reportIds).ExecuteDeleteAsync(ct);

    public async Task<(int Facts, int People)> CountForReportsAsync(IReadOnlyCollection<Guid> reportIds, CancellationToken ct = default) =>
        await CountForTasksAsync(reportIds, ct);

    public async Task<(int Facts, int People)> CountForWorkItemAsync(Guid workItemId, CancellationToken ct = default)
    {
        var rows = await OfItem(workItemId).GroupBy(f => f.UserId).Select(g => g.Count()).ToListAsync(ct);
        return (rows.Sum(), rows.Count);
    }

    public async Task<(int Facts, int People)> CountForTasksAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken ct = default)
    {
        if (taskIds.Count == 0) return (0, 0);
        var rows = await OfTasks(taskIds).GroupBy(f => f.UserId).Select(g => g.Count()).ToListAsync(ct);
        return (rows.Sum(), rows.Count);
    }
}
