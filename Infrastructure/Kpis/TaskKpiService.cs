using Application.Abstractions.Authentication;
using Application.Abstractions.Notifications;
using Application.DTOs.Admin;
using Application.DTOs.Kpis;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.Tasks;
using Infrastructure.WorkItems;

namespace Infrastructure.Kpis;

/// <summary>
/// Per-task KPI inputs (feature 08): excused delays (X11), time entries and timer (X12), evaluation (Q22) and blind
/// self-assessment (X13). Every call first applies task visibility (hidden ⇒ 404). One save per write; audit last.
/// </summary>
internal sealed class TaskKpiService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess itemAccess,
    ITaskAccess access,
    PermissionHolders holders,
    AppCalendar calendar,
    WorkingTimeStore workingTime,
    TaskLifecycle lifecycle,
    IPendingActionTracker tracker,
    IKpiRecorder kpis,
    IAuditService audit,
    KpiCache cache,
    TimeProvider time) : ITaskKpiService
{
    private const int MaxExcuseDeciders = 20;
    private Guid Me => currentUser.UserId;
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private WorkItemViewer Viewer => itemAccess.CurrentViewer;

    private sealed record Ctx(WorkTask Task, WorkItem? Item, TaskFacts Facts)
    {
        public string Confidentiality => Item?.Confidentiality ?? Domain.Constants.Confidentiality.Internal;
    }

    private async Task<Ctx?> LoadAsync(Guid taskId, CancellationToken ct, bool track = false)
    {
        if (!await access.Visible(db.Tasks.AsNoTracking(), Viewer).AnyAsync(t => t.Id == taskId, ct)) return null;
        var query = track ? db.Tasks.AsQueryable() : db.Tasks.AsNoTracking();
        var task = await query.Include(t => t.Participants).Include(t => t.Reviewers).AsSplitQuery().FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null) return null;
        WorkItem? item = task.WorkItemId is { } wi ? await db.WorkItems.AsNoTracking().Include(w => w.People).FirstOrDefaultAsync(w => w.Id == wi, ct) : null;
        var facts = new TaskFacts(task.Status, task.IsArchived || item?.IsArchived == true, task.IsStandalone, task.IsSubtask, false,
            task.CreatedById, task.AssigneeId, item?.OwnerId, item?.IsOnItem(Me) == true, task.IsParticipant(Me), task.IsInReviewGroup(Me),
            task.RequiresReview, false, item is not null && WorkItemStatuses.IsFinished(item.Status),
            await Routings.TaskDelegation.IsActiveDelegateAsync(db, task.Id, Me, ct));
        return new Ctx(task, item, facts);
    }

    private static bool ValidText(string? s, int min, int max) => s is not null && s.Trim().Length >= min && s.Trim().Length <= max;

    private async Task<UserReference?> RefAsync(Guid? id, CancellationToken ct) =>
        id is { } x && (await People.RefsAsync(db, [x], ct)).TryGetValue(x, out var r) ? r : null;

    // ── X11 excused delays ──

    private async Task<bool> IsLateAsync(WorkTask task, CancellationToken ct)
    {
        if (task.DueDate is not { } due) return false;
        if (task.Status == TaskStatuses.Done)
            return task.CompletedAtUtc is { } at && (await WorkingCalendarAsync(ct)).LocalDate(at) > due;
        return TaskStatuses.Active.Contains(task.Status) && await calendar.TodayAsync(ct) > due;
    }

    private WorkingTimeCalendar? _cal;
    private async Task<WorkingTimeCalendar> WorkingCalendarAsync(CancellationToken ct) =>
        _cal ??= await workingTime.CalendarAsync(ct);

    private bool CanDecideExcuse(Ctx c) => TaskPolicy.IsSupervisorOnItem(c.Facts, Viewer) || Viewer.Has(Permissions.Tasks.ExtendDeadline);

    private async Task<DelayExcuseState> ExcuseStateAsync(Ctx c, CancellationToken ct)
    {
        var x = await db.TaskDelayExcuses.AsNoTracking().FirstOrDefaultAsync(e => e.TaskId == c.Task.Id, ct);
        var late = await IsLateAsync(c.Task, ct);
        var canRequest = late && TaskPolicy.IsAssignee(c.Facts, Viewer) && !c.Facts.IsArchived && x is not { IsPending: true } && x is not { IsApproved: true }
                         && WithinExcuseWindow(c.Task);
        if (x is null) return new DelayExcuseState(late, canRequest, null);
        var refs = await People.RefsAsync(db, new[] { x.RequestedById, x.DecidedById ?? Guid.Empty }.Where(g => g != Guid.Empty), ct);
        return new DelayExcuseState(late, canRequest, new DelayExcuseDto(x.ReasonKind, x.Reason, refs.GetValueOrDefault(x.RequestedById),
            x.RequestedAtUtc, x.Decision, x.DecidedById is { } d ? refs.GetValueOrDefault(d) : null, x.DecidedAtUtc, x.Note,
            x.IsPending && x.RequestedById != Me && c.Task.AssigneeId != Me && CanDecideExcuse(c)));
    }

    private bool WithinExcuseWindow(WorkTask task) =>
        task.Status != TaskStatuses.Done || task.CompletedAtUtc is not { } at || Now <= at.AddDays(KpiLimits.ExcuseRequestDays);

    public async Task<Result<DelayExcuseState>> GetExcuseAsync(Guid taskId, CancellationToken ct = default)
    {
        var c = await LoadAsync(taskId, ct);
        return c is null ? TaskErrors.NotFound : await ExcuseStateAsync(c, ct);
    }

    public async Task<Result<DelayExcuseState>> RequestExcuseAsync(Guid taskId, DelayExcuseRequest r, CancellationToken ct = default)
    {
        if (!DelayExcuseReasons.IsValid(r.ReasonKind)) return KpiErrors.ReasonKindInvalid;
        if (!ValidText(r.Reason, KpiLimits.ReasonMin, KpiLimits.ReasonMax)) return KpiErrors.ReasonRequired;
        var c = await LoadAsync(taskId, ct);
        if (c is null) return TaskErrors.NotFound;
        if (!TaskPolicy.IsAssignee(c.Facts, Viewer)) return KpiErrors.ExcuseNotAllowed;
        if (c.Facts.IsArchived) return KpiErrors.TaskClosed;
        if (!await IsLateAsync(c.Task, ct)) return KpiErrors.ExcuseNotLate;
        if (!WithinExcuseWindow(c.Task)) return KpiErrors.ExcuseTooLate;

        var x = await db.TaskDelayExcuses.FirstOrDefaultAsync(e => e.TaskId == taskId, ct);
        if (x is { IsPending: true }) return KpiErrors.ExcusePending;
        if (x is { IsApproved: true }) return KpiErrors.ExcuseApproved;
        if (x is null) db.TaskDelayExcuses.Add(TaskDelayExcuse.Request(taskId, r.ReasonKind!, r.Reason!, Me, Now));
        else x.Renew(r.ReasonKind!, r.Reason!, Me, Now);

        var deciders = await DecidersAsync(c, ct);
        var (en, ar) = TaskTexts.PendingTitle(c.Task, c.Confidentiality);
        foreach (var who in deciders)
            await tracker.OpenAsync(new PendingActionRequest(KpiPendingKinds.ExcuseDelay, taskId.ToString(), c.Task.Reference,
                $"Excuse delay: {en}", $"احتساب تأخير: {ar}", TaskTexts.Link(c.Task.Reference), who, Me, c.Task.Priority, null), ct);
        lifecycle.Notify(c.Task, c.Confidentiality, NotificationTypes.TaskExcuseRequested, deciders, Me, ("reasonKind", r.ReasonKind!));
        await audit.LogAsync(AuditAction.TaskDelayExcuseRequested, AuditOutcome.Success, TaskTexts.EntityName, taskId.ToString(),
            $"Asked to excuse the delay of task {c.Task.Reference}.", newValues: new { c.Task.Reference, ReasonKind = r.ReasonKind }, ct: ct);
        return await ExcuseStateAsync(c, ct);
    }

    /// <summary>Supervisors on the item; otherwise (standalone, or none on the item) holders of tasks.extend_deadline who can see it.</summary>
    private async Task<IReadOnlyList<Guid>> DecidersAsync(Ctx c, CancellationToken ct)
    {
        var requester = Me;
        if (c.Item is { } item)
        {
            var onItem = item.People.Select(p => p.UserId).Where(u => u != requester && u != c.Task.AssigneeId).ToList();
            var supervisors = await holders.ActiveAmongAsync(Permissions.Reviews.Perform, onItem, ct);
            if (supervisors.Count > 0) return [.. supervisors.Take(MaxExcuseDeciders)];
        }
        var active = await db.Users.AsNoTracking().Where(u => u.IsActive && u.Id != requester).Select(u => u.Id).ToListAsync(ct);
        var extend = await holders.AmongAsync(Permissions.Tasks.ExtendDeadline, active, ct);
        extend.Remove(c.Task.AssigneeId ?? Guid.Empty);
        var visible = await access.WhoCanSeeAsync(c.Task.Id, extend, ct);
        return [.. visible.Take(MaxExcuseDeciders)];
    }

    public async Task<Result<DelayExcuseState>> DecideExcuseAsync(Guid taskId, DelayExcuseDecisionRequest r, CancellationToken ct = default)
    {
        if (r.Note is { Length: > KpiLimits.NoteMax }) return KpiErrors.NoteTooLong;
        var c = await LoadAsync(taskId, ct);
        if (c is null) return TaskErrors.NotFound;
        if (!CanDecideExcuse(c)) return KpiErrors.ExcuseNotAllowed;
        var x = await db.TaskDelayExcuses.FirstOrDefaultAsync(e => e.TaskId == taskId, ct);
        if (x is null) return KpiErrors.ExcuseNotFound;
        // Q38: never the requester (or the assignee): a decider can't excuse their own delay.
        if (x.RequestedById == Me || c.Task.AssigneeId == Me) return KpiErrors.ExcuseNotAllowed;
        var decided = x.Decide(r.Approve, Me, r.Note, Now);
        if (decided.IsFailure) return decided.Error;

        await tracker.ResolveAsync(KpiPendingKinds.ExcuseDelay, taskId.ToString(), Me, PendingActionOutcome.Acted, ct);
        await tracker.ResolveAllAsync(KpiPendingKinds.ExcuseDelay, taskId.ToString(), PendingActionOutcome.Cancelled, ct);
        if (r.Approve) await kpis.DelayExcusedAsync(taskId, ct);
        lifecycle.Notify(c.Task, c.Confidentiality, NotificationTypes.TaskExcuseDecided, [x.RequestedById], Me,
            ("decision", x.Decision!));
        try
        {
            await audit.LogAsync(AuditAction.TaskDelayExcuseDecided, AuditOutcome.Success, TaskTexts.EntityName, taskId.ToString(),
                $"Delay of task {c.Task.Reference}: {x.Decision}.", newValues: new { c.Task.Reference, x.Decision }, ct: ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return KpiErrors.ExcuseDecided;
        }
        return await ExcuseStateAsync(c, ct);
    }

    // ── X12 time ──

    private bool CanLog(Ctx c) =>
        !c.Facts.IsArchived && c.Task.Status != TaskStatuses.Cancelled && !c.Task.IsScheduled
        && (TaskPolicy.IsAssignee(c.Facts, Viewer) || c.Facts.ViewerIsParticipant);

    private bool Corrects => Viewer.Has(Permissions.Tasks.Assign);

    private bool CanEdit(TaskTimeEntry e) =>
        (e.UserId == Me && e.Source != TimeEntrySources.Migrated && Now <= e.CreatedAtUtc.AddDays(KpiLimits.TimeEntryEditDays)) || Corrects;

    private TimeEntryDto ToDto(TaskTimeEntry e, IReadOnlyDictionary<Guid, UserReference> refs) =>
        new(e.Id, refs.GetValueOrDefault(e.UserId), e.WorkDate, e.Minutes, e.StartedAtUtc, e.Note, e.Source, !e.IsRunning && CanEdit(e));

    public async Task<Result<TimeEntryList>> ListTimeAsync(Guid taskId, CancellationToken ct = default)
    {
        var c = await LoadAsync(taskId, ct);
        if (c is null) return TaskErrors.NotFound;
        var entries = await db.TaskTimeEntries.AsNoTracking().Where(e => e.TaskId == taskId)
            .OrderByDescending(e => e.WorkDate).ThenByDescending(e => e.CreatedAtUtc).ToListAsync(ct);
        var refs = await People.RefsAsync(db, entries.Select(e => e.UserId), ct);
        return new TimeEntryList([.. entries.Select(e => ToDto(e, refs))], entries.Sum(e => e.Minutes ?? 0), c.Task.EstimatedHours, CanLog(c));
    }

    private async Task<Result> ValidEntryAsync(TimeEntryRequest r, CancellationToken ct)
    {
        if (r.Minutes is < 1 or > KpiLimits.MinutesPerEntryMax) return KpiErrors.TimeInvalid;
        if (r.WorkDate > await calendar.TodayAsync(ct) || r.WorkDate < KpiPeriods.Earliest) return KpiErrors.TimeInvalid;
        if (r.Note is { Length: > KpiLimits.TimeNoteMax }) return KpiErrors.NoteTooLong;
        return Result.Success();
    }

    public async Task<Result<TimeEntryDto>> AddTimeAsync(Guid taskId, TimeEntryRequest r, CancellationToken ct = default)
    {
        var valid = await ValidEntryAsync(r, ct);
        if (valid.IsFailure) return valid.Error;
        var c = await LoadAsync(taskId, ct, track: true);
        if (c is null) return TaskErrors.NotFound;
        if (!CanLog(c)) return KpiErrors.TimeNotAllowed;
        var entry = TaskTimeEntry.Manual(taskId, Me, r.WorkDate, r.Minutes, r.Note, Now);
        db.TaskTimeEntries.Add(entry);
        await TaskTime.SyncAsync(db, c.Task, ct);
        await db.SaveChangesAsync(ct);
        return ToDto(entry, await People.RefsAsync(db, [Me], ct));
    }

    public async Task<Result<TimeEntryDto>> EditTimeAsync(Guid taskId, Guid entryId, TimeEntryRequest r, CancellationToken ct = default)
    {
        var valid = await ValidEntryAsync(r, ct);
        if (valid.IsFailure) return valid.Error;
        var c = await LoadAsync(taskId, ct, track: true);
        if (c is null) return TaskErrors.NotFound;
        var e = await db.TaskTimeEntries.FirstOrDefaultAsync(x => x.Id == entryId && x.TaskId == taskId, ct);
        if (e is null || e.IsRunning) return KpiErrors.TimeEntryNotFound;
        if (!CanEdit(e)) return e.UserId == Me ? KpiErrors.TimeEntryLocked : KpiErrors.TimeNotAllowed;
        if (c.Facts.IsArchived) return KpiErrors.TaskClosed;
        var before = new { e.WorkDate, e.Minutes };
        e.Edit(r.WorkDate, r.Minutes, r.Note, Now);
        await TaskTime.SyncAsync(db, c.Task, ct);
        if (e.UserId != Me)
            await audit.LogAsync(AuditAction.TimeEntryCorrected, AuditOutcome.Success, TaskTexts.EntityName, taskId.ToString(),
                $"Corrected a time entry on task {c.Task.Reference}.", oldValues: before, newValues: new { e.WorkDate, e.Minutes, e.UserId }, ct: ct);
        else await db.SaveChangesAsync(ct);
        return ToDto(e, await People.RefsAsync(db, [e.UserId], ct));
    }

    public async Task<Result> RemoveTimeAsync(Guid taskId, Guid entryId, CancellationToken ct = default)
    {
        var c = await LoadAsync(taskId, ct, track: true);
        if (c is null) return TaskErrors.NotFound;
        var e = await db.TaskTimeEntries.FirstOrDefaultAsync(x => x.Id == entryId && x.TaskId == taskId, ct);
        if (e is null) return KpiErrors.TimeEntryNotFound;
        if (!CanEdit(e)) return e.UserId == Me ? KpiErrors.TimeEntryLocked : KpiErrors.TimeNotAllowed;
        if (c.Facts.IsArchived) return KpiErrors.TaskClosed;
        db.TaskTimeEntries.Remove(e);
        await TaskTime.SyncAsync(db, c.Task, ct);
        if (e.UserId != Me)
            await audit.LogAsync(AuditAction.TimeEntryCorrected, AuditOutcome.Success, TaskTexts.EntityName, taskId.ToString(),
                $"Removed a time entry on task {c.Task.Reference}.", oldValues: new { e.WorkDate, e.Minutes, e.UserId }, ct: ct);
        else await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result<TimeEntryDto>> StartTimerAsync(Guid taskId, CancellationToken ct = default)
    {
        var c = await LoadAsync(taskId, ct);
        if (c is null) return TaskErrors.NotFound;
        if (!CanLog(c)) return KpiErrors.TimeNotAllowed;
        if (await db.TaskTimeEntries.AnyAsync(e => e.UserId == Me && e.Minutes == null, ct)) return KpiErrors.TimerRunning;
        var entry = TaskTimeEntry.StartTimer(taskId, Me, await calendar.TodayAsync(ct), Now);
        db.TaskTimeEntries.Add(entry);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return KpiErrors.TimerRunning; }   // ux_time_entries_running: a second tab raced us
        return ToDto(entry, await People.RefsAsync(db, [Me], ct));
    }

    public async Task<Result<TimeEntryDto>> StopTimerAsync(Guid taskId, CancellationToken ct = default)
    {
        // One's own running timer can always be stopped, even after losing access to the task (else no new timer could start).
        var e = await db.TaskTimeEntries.FirstOrDefaultAsync(x => x.TaskId == taskId && x.UserId == Me && x.Minutes == null, ct);
        if (e is null) return KpiErrors.TimerNotRunning;
        var task = await db.Tasks.FirstAsync(t => t.Id == taskId, ct);
        e.Stop(Now);
        await TaskTime.SyncAsync(db, task, ct);
        await db.SaveChangesAsync(ct);
        return ToDto(e, await People.RefsAsync(db, [Me], ct));
    }

    public async Task<RunningTimer?> MyTimerAsync(CancellationToken ct = default) =>
        await (from e in db.TaskTimeEntries.AsNoTracking()
               join t in db.Tasks.AsNoTracking() on e.TaskId equals t.Id
               where e.UserId == Me && e.Minutes == null
               select new RunningTimer(e.Id, t.Id, t.Reference, e.StartedAtUtc!.Value)).FirstOrDefaultAsync(ct);

    // ── evaluation (Q22) and self-assessment (X13) ──

    private bool SeesScores(Ctx c, TaskEvaluation? ev) =>
        c.Task.AssigneeId == Me || ev?.EvaluatorId == Me || Viewer.Has(Permissions.Performance.ViewTeam);

    private async Task<KpiSettings> SettingsAsync(CancellationToken ct) => await db.KpiSettings.AsNoTracking().FirstAsync(ct);

    private async Task<DateOnly?> SelfUntilAsync(WorkTask task, CancellationToken ct) =>
        task.Status == TaskStatuses.Done && task.CompletedAtUtc is { } at
            ? (await WorkingCalendarAsync(ct)).LocalDate(at).AddDays(KpiLimits.SelfAssessmentDays)
            : null;

    private async Task<TaskEvaluationDto> EvaluationDtoAsync(Ctx c, TaskEvaluation? ev, CancellationToken ct)
    {
        var settings = await SettingsAsync(ct);
        var today = await calendar.TodayAsync(ct);
        var done = c.Task.Status == TaskStatuses.Done && !c.Facts.IsArchived;
        var isAssignee = c.Task.AssigneeId == Me;
        var canEvaluate = done && !isAssignee && Viewer.Has(Permissions.Tasks.Evaluate) && ev is not { HasEvaluation: true };
        var canEdit = done && ev is { HasEvaluation: true } && ev.EvaluatorId == Me
                      && Now <= ev.EvaluatedAtUtc!.Value.AddDays(settings.EvaluationEditDays);
        var canRemove = ev is { HasEvaluation: true } && (canEdit || Viewer.Has(Permissions.Performance.ViewTeam));
        var until = await SelfUntilAsync(c.Task, ct);
        var windowOpen = until is { } u && today <= u;
        var canSelf = done && isAssignee && ev is not { HasSelf: true } && windowOpen;

        EvaluationScoresDto? evaluation = null, self = null;
        if (ev is not null && SeesScores(c, ev))
        {
            // Blind both ways (Q41): the assignee sees the evaluator's scores once they rated themselves or the window closed;
            // the evaluator (and team viewers) see the self scores once the evaluation is saved.
            if (ev.HasEvaluation && (!isAssignee || ev.HasSelf || !windowOpen))
                evaluation = new EvaluationScoresDto(ev.Accuracy!.Value, ev.Completeness!.Value, ev.Timeliness!.Value, ev.Professionalism!.Value,
                    ev.Responsiveness!.Value, ev.Average!.Value, ev.Note, ev.EvaluationUpdatedAtUtc ?? ev.EvaluatedAtUtc!.Value);
            if (ev.HasSelf && (isAssignee || ev.HasEvaluation))
                self = new EvaluationScoresDto(ev.SelfAccuracy!.Value, ev.SelfCompleteness!.Value, ev.SelfTimeliness!.Value,
                    ev.SelfProfessionalism!.Value, ev.SelfResponsiveness!.Value, ev.SelfAverage!.Value, ev.SelfNote, ev.SelfAtUtc!.Value);
        }
        var evaluator = ev is { HasEvaluation: true } && SeesScores(c, ev) ? await RefAsync(ev.EvaluatorId, ct) : null;
        return new TaskEvaluationDto(evaluator, evaluation, self, ev?.HasEvaluation == true, ev?.HasSelf == true, canEvaluate, canEdit, canRemove,
            canSelf, isAssignee ? until : null);
    }

    public async Task<Result<TaskEvaluationDto>> GetEvaluationAsync(Guid taskId, CancellationToken ct = default)
    {
        var c = await LoadAsync(taskId, ct);
        if (c is null) return TaskErrors.NotFound;
        var ev = await db.TaskEvaluations.AsNoTracking().FirstOrDefaultAsync(e => e.TaskId == taskId, ct);
        cache.Forget(Me);
        return await EvaluationDtoAsync(c, ev, ct);
    }

    private static EvaluationScores Scores(EvaluationRequest r) => new(r.Accuracy, r.Completeness, r.Timeliness, r.Professionalism, r.Responsiveness);

    public async Task<Result<TaskEvaluationDto>> EvaluateAsync(Guid taskId, EvaluationRequest r, CancellationToken ct = default)
    {
        if (r.Note is { Length: > KpiLimits.NoteMax }) return KpiErrors.NoteTooLong;
        if (!TaskEvaluation.ValidScores(Scores(r))) return KpiErrors.ScoresInvalid;
        var c = await LoadAsync(taskId, ct);
        if (c is null) return TaskErrors.NotFound;
        if (!Viewer.Has(Permissions.Tasks.Evaluate) || c.Task.AssigneeId == Me || c.Task.AssigneeId is null) return KpiErrors.EvaluationNotAllowed;
        if (c.Task.Status != TaskStatuses.Done) return KpiErrors.TaskNotDone;
        if (c.Facts.IsArchived) return KpiErrors.TaskClosed;

        var ev = await db.TaskEvaluations.FirstOrDefaultAsync(e => e.TaskId == taskId, ct);
        var editing = ev is { HasEvaluation: true };
        if (editing && ev!.EvaluatorId == Me && Now > ev.EvaluatedAtUtc!.Value.AddDays((await SettingsAsync(ct)).EvaluationEditDays))
            return KpiErrors.EvaluationLocked;
        if (ev is null)
        {
            ev = TaskEvaluation.Start(taskId, c.Task.AssigneeId.Value, Now);
            db.TaskEvaluations.Add(ev);
        }
        var done = ev.Evaluate(Me, Scores(r), r.Note, Now);
        if (done.IsFailure) return done.Error;
        await kpis.EvaluationChangedAsync(ev, taskId, ct);
        if (!editing)
            lifecycle.Notify(c.Task, c.Confidentiality, NotificationTypes.TaskEvaluated, [ev.AssigneeId], Me);
        try
        {
            await audit.LogAsync(editing ? AuditAction.TaskEvaluationChanged : AuditAction.TaskEvaluated, AuditOutcome.Success,
                TaskTexts.EntityName, taskId.ToString(), $"{(editing ? "Changed the evaluation of" : "Evaluated")} task {c.Task.Reference}.",
                newValues: new { c.Task.Reference, ev.Average }, ct: ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();   // two evaluators at once: the second loses
            return KpiErrors.EvaluationExists;
        }
        return await EvaluationDtoAsync(c, ev, ct);
    }

    public async Task<Result> RemoveEvaluationAsync(Guid taskId, EvaluationRemoveRequest r, CancellationToken ct = default)
    {
        var c = await LoadAsync(taskId, ct);
        if (c is null) return TaskErrors.NotFound;
        var ev = await db.TaskEvaluations.FirstOrDefaultAsync(e => e.TaskId == taskId, ct);
        if (ev is not { HasEvaluation: true }) return KpiErrors.EvaluationNotFound;
        var own = ev.EvaluatorId == Me && Now <= ev.EvaluatedAtUtc!.Value.AddDays((await SettingsAsync(ct)).EvaluationEditDays);
        if (!own)
        {
            if (!Viewer.Has(Permissions.Performance.ViewTeam)) return ev.EvaluatorId == Me ? KpiErrors.EvaluationLocked : KpiErrors.EvaluationNotAllowed;
            if (!ValidText(r.Reason, KpiLimits.ReasonMin, KpiLimits.ReasonMax)) return KpiErrors.ReasonRequired;
        }
        var removed = new { ev.EvaluatorId, ev.Average };
        ev.ClearEvaluation();
        if (ev.IsEmpty) db.TaskEvaluations.Remove(ev);
        await kpis.EvaluationChangedAsync(null, taskId, ct);
        await audit.LogAsync(AuditAction.TaskEvaluationDeleted, AuditOutcome.Success, TaskTexts.EntityName, taskId.ToString(),
            $"Removed the evaluation of task {c.Task.Reference}.", oldValues: removed, newValues: new { Reason = r.Reason?.Trim() }, ct: ct);
        cache.Forget(Me);
        return Result.Success();
    }

    public async Task<Result<TaskEvaluationDto>> AssessSelfAsync(Guid taskId, EvaluationRequest r, CancellationToken ct = default)
    {
        if (r.Note is { Length: > KpiLimits.NoteMax }) return KpiErrors.NoteTooLong;
        if (!TaskEvaluation.ValidScores(Scores(r))) return KpiErrors.ScoresInvalid;
        var c = await LoadAsync(taskId, ct);
        if (c is null) return TaskErrors.NotFound;
        if (c.Task.AssigneeId != Me) return KpiErrors.Forbidden;
        if (c.Task.Status != TaskStatuses.Done) return KpiErrors.TaskNotDone;
        if (c.Facts.IsArchived) return KpiErrors.TaskClosed;
        if (await SelfUntilAsync(c.Task, ct) is not { } until || await calendar.TodayAsync(ct) > until) return KpiErrors.SelfAssessmentClosed;

        var ev = await db.TaskEvaluations.FirstOrDefaultAsync(e => e.TaskId == taskId, ct);
        if (ev is null)
        {
            ev = TaskEvaluation.Start(taskId, Me, Now);
            db.TaskEvaluations.Add(ev);
        }
        var done = ev.AssessSelf(Me, Scores(r), r.Note, Now);
        if (done.IsFailure) return done.Error;
        try
        {
            await audit.LogAsync(AuditAction.TaskSelfAssessed, AuditOutcome.Success, TaskTexts.EntityName, taskId.ToString(),
                $"Rated own task {c.Task.Reference}.", newValues: new { c.Task.Reference }, ct: ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return KpiErrors.SelfAssessmentExists;
        }
        return await EvaluationDtoAsync(c, ev, ct);
    }
}

/// <summary>X12: <c>tasks.actual_hours</c> is the sum of the task's finished time entries, kept in the same unit of work.</summary>
internal static class TaskTime
{
    public static async Task SyncAsync(ApplicationDbContext db, WorkTask task, CancellationToken ct)
    {
        var minutes = await LoggedMinutesAsync(db, task.Id, ct);
        task.SyncLoggedHours(minutes);
    }

    /// <summary>Stored entries with this unit of work's adds, edits and removals applied.</summary>
    public static async Task<int> LoggedMinutesAsync(ApplicationDbContext db, Guid taskId, CancellationToken ct)
    {
        var tracked = db.ChangeTracker.Entries<TaskTimeEntry>().Where(e => e.Entity.TaskId == taskId).ToList();
        var trackedIds = tracked.Select(e => e.Entity.Id).ToList();
        var stored = await db.TaskTimeEntries.AsNoTracking()
            .Where(e => e.TaskId == taskId && e.Minutes != null && !trackedIds.Contains(e.Id)).SumAsync(e => e.Minutes!.Value, ct);
        return stored + tracked.Where(e => e.State != EntityState.Deleted && e.State != EntityState.Detached).Sum(e => e.Entity.Minutes ?? 0);
    }

    /// <summary>
    /// F06 "actual hours" on complete / effort (Q39): a higher number adds a manual entry for the difference (split per day
    /// limit); a lower one or none can't remove logged time, so the task keeps the logged sum.
    /// </summary>
    public static async Task ApplyActualHoursAsync(ApplicationDbContext db, WorkTask task, decimal? actualHours, Guid userId, DateOnly today,
        DateTime nowUtc, CancellationToken ct)
    {
        var logged = await LoggedMinutesAsync(db, task.Id, ct);
        var missing = actualHours is { } hours ? (int)Math.Round(hours * 60m) - logged : 0;
        while (missing > 0)
        {
            var chunk = Math.Min(missing, KpiLimits.MinutesPerEntryMax);
            db.TaskTimeEntries.Add(TaskTimeEntry.Manual(task.Id, userId, today, chunk, "Actual hours", nowUtc));
            missing -= chunk;
        }
        task.SyncLoggedHours(await LoggedMinutesAsync(db, task.Id, ct));
    }
}
