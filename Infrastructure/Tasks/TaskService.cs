using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Files;
using Application.Abstractions.Notifications;
using Application.DTOs.Admin;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Tasks;

/// <summary>
/// Task writes (03-design §5–§10, 09, §17). Order in every command: change → activity → publish → track → audit last
/// (<see cref="IAuditService.LogAsync"/> saves). Commands that may add people to a work item (T4) run in a transaction,
/// because that step audits (and so saves) first. A stale <c>version</c> gives 409.
/// </summary>
internal sealed class TaskService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess itemAccess,
    ITaskAccess taskAccess,
    PermissionHolders holders,
    TaskReferenceGenerator references,
    WorkItemSettingsStore itemSettings,
    AppCalendar calendar,
    WorkingTimeStore workingTime,
    TaskItemMembership membership,
    TaskLifecycle lifecycle,
    IEnumerable<ITaskLifecycleHook> taskHooks,
    IKpiRecorder kpis,
    IAvailabilityReader availability,
    IPendingActionTracker tracker,
    IAuditService audit,
    IPasswordConfirmation passwords,
    IEnumerable<IDeleteGuard> deleteGuards,
    Documents.DocumentRecordHooks documents,
    IAttachmentFileStore files,
    ILogger<TaskService> logger,
    TimeProvider time) : ITaskService
{
    private Guid Me => currentUser.UserId;
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private WorkItemViewer Viewer => itemAccess.CurrentViewer;

    /// <summary>A task loaded for a write, with its item (tracked, with people) and the policy facts for the caller.</summary>
    private sealed record Loaded(WorkTask Task, WorkItem? Item, TaskFacts Facts)
    {
        public string Confidentiality => Item?.Confidentiality ?? Domain.Constants.Confidentiality.Internal;
    }

    // ── create ──

    public async Task<Result<CreateTaskResponse>> CreateAsync(CreateTaskRequest r, CancellationToken ct = default)
    {
        if (!Viewer.Has(Permissions.Tasks.Create)) return TaskErrors.NotAllowed;
        if (!Priorities.IsValid(r.Priority) || !TaskComplexities.IsValid(r.Complexity))
            return Error.BadRequest("Task.Invalid", "Choose a priority and a complexity.");
        if (!await TypeIsActiveAsync(r.TypeId, ct)) return TaskErrors.TypeInactive;
        var checklist = (r.Checklist ?? []).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).ToList();
        if (checklist.Count > TaskLimits.MaxChecklist || checklist.Any(l => l.Length > TaskLimits.ChecklistTextMax))
            return TaskErrors.ChecklistTooLong;
        if (!TaskLimits.ValidHours(r.EstimatedHours)) return TaskErrors.HoursInvalid;

        var today = await calendar.TodayAsync(ct);
        var start = r.StartDate ?? today;
        if (r.DueDate is { } due0 && due0 < start) return TaskErrors.DueBeforeStart;

        // parent (one level) and work item
        WorkTask? parent = null;
        var workItemId = r.WorkItemId;
        if (r.ParentId is { } parentId)
        {
            parent = await taskAccess.Visible(db.Tasks, Viewer).FirstOrDefaultAsync(t => t.Id == parentId, ct);
            if (parent is null || !parent.IsOpen || parent.IsArchived) return TaskErrors.ParentInvalid;
            if (parent.IsSubtask) return TaskErrors.SubtaskDepth;
            if (workItemId is not null && workItemId != parent.WorkItemId) return TaskErrors.ParentInvalid;
            workItemId = parent.WorkItemId;
        }
        WorkItem? item = null;
        if (workItemId is { } itemId)
        {
            item = await itemAccess.Visible(db.WorkItems.Include(w => w.People), Viewer).FirstOrDefaultAsync(w => w.Id == itemId, ct);
            if (item is null) return TaskErrors.WorkItemNotFound;
            if (item.IsArchived || WorkItemStatuses.IsFinished(item.Status)) return TaskErrors.WorkItemNotOpen;
            if (!(item.RoleOf(Me) is WorkItemRoles.Owner or WorkItemRoles.Member || Viewer.Manages)) return TaskErrors.CreateNotAllowed;
        }

        // people (Q8, Q9)
        var canAssign = Viewer.Has(Permissions.Tasks.Assign) || item?.OwnerId == Me;
        var assignee = r.AssigneeId ?? (canAssign ? null : Me);
        if (assignee is { } a && a != Me)
        {
            if (!canAssign) return TaskErrors.AssignNotAllowed;
            if (!(await holders.ActiveAmongAsync(Permissions.Tasks.Read, [a], ct)).Contains(a)) return TaskErrors.AssigneeInvalid;
        }
        Guid? reviewer = r.RequiresReview ? r.ReviewerId : null;
        if (r.RequiresReview && item is null && reviewer is null) return TaskErrors.ReviewerRequired;
        if (reviewer is { } rv && (rv == assignee || !(await holders.ActiveAmongAsync(Permissions.Reviews.Perform, [rv], ct)).Contains(rv)))
            return TaskErrors.ReviewerInvalid;
        var participants = (r.ParticipantIds ?? []).Distinct().Where(p => p != assignee).ToList();
        if (participants.Count > TaskLimits.MaxParticipants) return TaskErrors.TooManyParticipants;
        if (participants.Count > 0 && (await holders.ActiveAmongAsync(Permissions.Tasks.Read, participants, ct)).Count != participants.Count)
            return TaskErrors.ParticipantInvalid;

        // repeat and schedule (03-design §10, 09 SC1 / SC12)
        if (r.Recurrence is { } rule)
        {
            if (r.DueDate is null) return TaskErrors.DueRequiredForRecurrence;
            if (!RecurrenceFrequencies.IsValid(rule.Frequency) || !RecurrenceFrequencies.IsValidDay(rule.Frequency, rule.DayValue)
                || (rule.EndsOn is { } end && end < r.DueDate) || parent is not null)
                return TaskErrors.RecurrenceInvalid;
            if (r.KeepHiddenUntilStart) return TaskErrors.ScheduleAndRepeat;
        }
        DateTime? releaseAt = null;
        if (parent is { IsScheduled: true })
            releaseAt = parent.ReleaseAtUtc;   // SC11: released with the parent
        else if (r.KeepHiddenUntilStart)
        {
            if (start <= today) return TaskErrors.ScheduleNeedsFutureStart;
            releaseAt = TaskClock.ReleaseAt(await workingTime.CalendarAsync(ct), start);
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var number = await references.NextAsync(today.Year, ct);
        var reference = WorkTask.FormatReference(today.Year, number);
        var people = new List<Guid>();
        if (assignee is { } p1) people.Add(p1);
        if (reviewer is { } p2) people.Add(p2);
        people.AddRange(participants);
        var added = await membership.EnsureAsync(item, people, r.ConfirmAddToWorkItem, Viewer, reference, ct);
        if (added.IsFailure) return added.Error;

        var task = WorkTask.Create(today.Year, number, new TaskDraft(r.Title, r.Description, r.TypeId, workItemId, parent?.Id, null, assignee,
            r.RequiresReview, reviewer, participants, r.Priority, r.Complexity, start, r.DueDate, r.EstimatedHours, checklist), Me, Now, releaseAt);
        db.Tasks.Add(task);
        if (r.Recurrence is { } rr)
        {
            var series = TaskSeries.Create(workItemId, rr.Frequency, rr.DayValue, r.DueDate!.Value, rr.EndsOn, Template(task), Me, Now);
            db.TaskSeries.Add(series);
            task.LinkSeries(series.Id);
        }
        Activity(task, task.IsScheduled ? TaskActivityKinds.Scheduled : TaskActivityKinds.Created,
            task.IsScheduled ? new { releaseAt } : new { });
        if (parent is not null)
            Activity(parent, TaskActivityKinds.SubtaskAdded, new { subtaskId = task.Id, reference = task.Reference });
        var conf = item?.Confidentiality ?? Confidentiality.Internal;
        if (!task.IsScheduled)
            await lifecycle.AnnounceAsync(task, conf, Me, ct);

        await audit.LogAsync(AuditAction.TaskCreated, AuditOutcome.Success, TaskTexts.EntityName, task.Id.ToString(),
            $"Created task {task.Reference}.", newValues: new
            {
                task.Reference, task.WorkItemId, task.ParentId, task.TypeId, task.Priority, task.AssigneeId, task.RequiresReview,
                task.ReviewerId, Participants = participants.Count, task.StartDate, task.DueDate, Scheduled = task.IsScheduled,
                Repeats = task.SeriesId is not null, AddedToWorkItem = added.Value,
            }, ct: ct);
        await tx.CommitAsync(ct);

        return new CreateTaskResponse(task.Id, task.Reference, task.Version, await TaskItemMembership.RefsAsync(db, added.Value, ct),
            await WarningsAsync(task, item, ct));
    }

    // ── edit ──

    public async Task<Result<TaskVersionResponse>> UpdateAsync(Guid id, UpdateTaskRequest r, CancellationToken ct = default)
    {
        if (!Priorities.IsValid(r.Priority) || !TaskComplexities.IsValid(r.Complexity))
            return Error.BadRequest("Task.Invalid", "Choose a priority and a complexity.");
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!TaskPolicy.IsManager(l.Facts, Viewer)) return TaskErrors.NotAllowed;
        var task = l.Task;
        if (r.TypeId != task.TypeId && !await TypeIsActiveAsync(r.TypeId, ct)) return TaskErrors.TypeInactive;
        if (task.IsScheduled && r.StartDate <= await calendar.TodayAsync(ct)) return TaskErrors.ScheduleNeedsFutureStart;

        var changes = new List<object>();
        void Track(string name, object? old, object? @new, bool hide = false)
        {
            if (!Equals(old, @new)) changes.Add(hide ? new { name, changed = true } : new { name, old, @new });
        }
        var newTitle = r.Title.Trim();
        var newDescription = string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim();
        Track("title", task.Title, newTitle);
        Track("description", task.Description, newDescription, hide: true);
        Track("typeId", task.TypeId, r.TypeId);
        Track("priority", task.Priority, r.Priority);
        Track("complexity", task.Complexity, r.Complexity);
        Track("startDate", task.StartDate, r.StartDate);
        if (changes.Count == 0) return new TaskVersionResponse(task.Version, [], []);

        var (oldPriority, oldTitle, oldStart) = (task.Priority, task.Title, task.StartDate);
        var updated = task.UpdateDetails(newTitle, newDescription, r.TypeId, r.Priority, r.Complexity, r.StartDate, Now);
        if (updated.IsFailure) return updated.Error;
        if (task.IsScheduled && oldStart != task.StartDate)
            task.Reschedule(TaskClock.ReleaseAt(await workingTime.CalendarAsync(ct), task.StartDate));
        Activity(task, TaskActivityKinds.DetailsChanged, new { fields = changes });
        if (oldPriority != task.Priority)
            foreach (var kind in TaskPendingKinds.TaskKinds)
                await tracker.ChangePriorityAsync(kind, task.Id.ToString(), task.Priority, ct);
        if (oldTitle != task.Title && l.Confidentiality == Confidentiality.Internal)
            await RetitlePendingAsync(task, l.Confidentiality, ct);

        return await SaveAsync(l, () => audit.LogAsync(AuditAction.TaskUpdated, AuditOutcome.Success, TaskTexts.EntityName, task.Id.ToString(),
            $"Changed task {task.Reference}.", newValues: new { task.Reference, Fields = changes }, ct: ct), ct);
    }

    // ── lifecycle (03-design §5) ──

    public async Task<Result<TaskVersionResponse>> StartAsync(Guid id, uint version, CancellationToken ct = default)
    {
        var (l, error) = await LoadForWorkAsync(id, version, ct);
        if (l is null) return error!;
        return await StatusAsync(l, null, t => t.Start(Now), async t =>
            await tracker.ResolveAllAsync(TaskPendingKinds.Start, t.Id.ToString(), PendingActionOutcome.Acted, ct), ct);
    }

    public async Task<Result<TaskVersionResponse>> CompleteAsync(Guid id, CompleteTaskRequest r, CancellationToken ct = default)
    {
        var (l, error) = await LoadForWorkAsync(id, r.Version, ct);
        if (l is null) return error!;
        var openSubtasks = await HasOpenSubtasksAsync(id, ct);
        var today = await calendar.TodayAsync(ct);
        var byDefault = TaskPolicy.CompletesWithoutReview(l.Facts, Viewer);
        return await StatusAsync(l, null, t => t.Complete(r.ActualHours, openSubtasks, Now, byDefault), async t =>
        {
            // Feature 08 X12: the hours given on complete become a time entry; actual hours stay the logged sum.
            await Kpis.TaskTime.ApplyActualHoursAsync(db, t, r.ActualHours, Me, today, Now, ct);
            await tracker.ResolveAllAsync(TaskPendingKinds.Start, t.Id.ToString(), PendingActionOutcome.Acted, ct);
            await tracker.ResolveAllAsync(TaskPendingKinds.Overdue, t.Id.ToString(), PendingActionOutcome.Acted, ct);
        }, ct, byDefault: byDefault);
    }

    public async Task<Result<TaskVersionResponse>> SubmitReviewAsync(Guid id, SubmitReviewRequest r, CancellationToken ct = default)
    {
        if (r.Note is { Length: > TaskLimits.ReasonMax }) return TaskErrors.NoteRequired;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (l, error) = await LoadForWorkAsync(id, r.Version, ct);
        if (l is null) return error!;
        var task = l.Task;
        var added = Result.Success<IReadOnlyList<Guid>>([]);
        if (r.ReviewerId is { } chosen && chosen != task.ReviewerId)
        {
            if (!await ValidReviewerAsync(chosen, task, ct)) return TaskErrors.ReviewerInvalid;
            added = await membership.EnsureAsync(l.Item, [chosen], r.ConfirmAddToWorkItem, Viewer, task.Reference, ct);
            if (added.IsFailure) return added.Error;
            var set = task.SetReview(true, chosen, Now);
            if (set.IsFailure) return set.Error;
        }
        var group = await ReviewGroupAsync(task, l.Item, ct);
        var from = task.Status;
        var submitted = task.SubmitForReview(group, Now);
        if (submitted.IsFailure) return submitted.Error;

        Activity(task, TaskActivityKinds.ReviewSubmitted, new { reviewers = task.Reviewers.Select(x => x.UserId), note = r.Note?.Trim() });
        var subject = task.Id.ToString();
        await tracker.ResolveAllAsync(TaskPendingKinds.Start, subject, PendingActionOutcome.Acted, ct);
        await tracker.ResolveAllAsync(TaskPendingKinds.Overdue, subject, PendingActionOutcome.Acted, ct);
        var (en, ar) = TaskTexts.PendingTitle(task, l.Confidentiality);
        foreach (var member in task.Reviewers)
            await tracker.OpenAsync(new PendingActionRequest(TaskPendingKinds.Review, subject, task.Reference, en, ar,
                TaskTexts.Link(task.Reference), member.UserId, Me, task.Priority, task.DueDate), ct);
        Notify(task, l.Confidentiality, NotificationTypes.TaskReviewRequested, [.. task.Reviewers.Select(x => x.UserId)]);

        var saved = await CommitAsync(() => audit.LogAsync(AuditAction.TaskStatusChanged, AuditOutcome.Success, TaskTexts.EntityName, subject,
            $"Task {task.Reference}: {from} → {task.Status}.", oldValues: new { Status = from },
            newValues: new { task.Status, Reviewers = task.Reviewers.Count }, ct: ct));
        if (saved.IsFailure) return saved.Error;
        await tx.CommitAsync(ct);
        return new TaskVersionResponse(task.Version, await TaskItemMembership.RefsAsync(db, added.Value, ct), []);
    }

    public async Task<Result<TaskVersionResponse>> WithdrawReviewAsync(Guid id, uint version, CancellationToken ct = default)
    {
        var (l, error) = await LoadForWorkAsync(id, version, ct);
        if (l is null) return error!;
        return await StatusAsync(l, null, t => t.WithdrawReview(Now), async t =>
            await tracker.ResolveAllAsync(TaskPendingKinds.Review, t.Id.ToString(), PendingActionOutcome.Cancelled, ct), ct, notify: false);
    }

    /// <summary>Any one member of the review group decides; the first decision wins (Q13).</summary>
    public async Task<Result<TaskVersionResponse>> ReviewAsync(Guid id, ReviewDecisionRequest r, CancellationToken ct = default)
    {
        if (!ReviewDecisions.IsValid(r.Decision)) return Error.BadRequest("Task.DecisionInvalid", "Choose approve or changes.");
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        var task = l.Task;
        if (task.IsArchived || l.Facts.IsArchived) return TaskErrors.Archived;
        if (task.Status != TaskStatuses.InReview) return TaskErrors.ReviewAlreadyDecided;
        if (!task.IsInReviewGroup(Me) && !Viewer.FullAccess) return TaskErrors.NotReviewer;
        if (r.Version != task.Version) return TaskErrors.Concurrency;
        db.Entry(task).Property(x => x.Version).OriginalValue = r.Version;

        var others = task.Reviewers.Select(x => x.UserId).Where(u => u != Me).ToList();
        var openSubtasks = r.Decision == ReviewDecisions.Approve && await HasOpenSubtasksAsync(id, ct);
        var decided = task.Decide(r.Decision, r.Note, Me, openSubtasks, Now, Viewer.FullAccess);
        if (decided.IsFailure) return decided.Error;

        var subject = task.Id.ToString();
        Activity(task, r.Decision == ReviewDecisions.Approve ? TaskActivityKinds.ReviewApproved : TaskActivityKinds.ChangesRequested,
            new { note = task.StatusReason });
        await tracker.ResolveAsync(TaskPendingKinds.Review, subject, Me, PendingActionOutcome.Acted, ct);
        await tracker.ResolveAllAsync(TaskPendingKinds.Review, subject, PendingActionOutcome.Cancelled, ct);
        if (task.Status == TaskStatuses.Done)
            await FinishedHooksAsync(task, ct);
        await kpis.ReviewDecidedAsync(task, Me, r.Decision, ct);   // feature 08: review turnaround
        var to = new List<Guid> { task.CreatedById };
        if (task.AssigneeId is { } assignee) to.Add(assignee);
        to.AddRange(others);
        Notify(task, l.Confidentiality, NotificationTypes.TaskReviewDecided, [.. to.Where(u => u != Me).Distinct()], ("decision", r.Decision));

        try
        {
            await audit.LogAsync(AuditAction.TaskReviewDecided, AuditOutcome.Success, TaskTexts.EntityName, subject,
                $"Review of task {task.Reference}: {r.Decision}.", newValues: new { task.Reference, Decision = r.Decision, task.ReworkCount }, ct: ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            var status = await db.Tasks.AsNoTracking().Where(t => t.Id == id).Select(t => t.Status).FirstOrDefaultAsync(ct);
            return status == TaskStatuses.InReview ? TaskErrors.Concurrency : TaskErrors.ReviewAlreadyDecided;
        }
        return new TaskVersionResponse(task.Version, [], []);
    }

    public async Task<Result<TaskVersionResponse>> HoldAsync(Guid id, ReasonRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Reason, TaskLimits.ReasonMin, TaskLimits.ReasonMax)) return TaskErrors.ReasonRequired;
        var (l, error) = await LoadForWorkAsync(id, r.Version, ct);
        if (l is null) return error!;
        return await StatusAsync(l, r.Reason, t => t.Hold(r.Reason!, Now), async t =>
        {
            await tracker.ResolveAllAsync(TaskPendingKinds.Start, t.Id.ToString(), PendingActionOutcome.Acted, ct);
            await tracker.ResolveAllAsync(TaskPendingKinds.Overdue, t.Id.ToString(), PendingActionOutcome.Cancelled, ct);
        }, ct);
    }

    public async Task<Result<TaskVersionResponse>> ResumeAsync(Guid id, uint version, CancellationToken ct = default)
    {
        var (l, error) = await LoadForWorkAsync(id, version, ct);
        if (l is null) return error!;
        return await StatusAsync(l, null, t => t.Resume(Now), _ => Task.CompletedTask, ct);
    }

    public async Task<Result<TaskVersionResponse>> ReopenAsync(Guid id, ReasonRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Reason, TaskLimits.ReasonMin, TaskLimits.ReasonMax)) return TaskErrors.ReasonRequired;
        var (l, error) = await LoadAsManagerAsync(id, r.Version, ct, allowFinished: true);
        if (l is null) return error!;
        if (l.Item is { } item && (item.IsArchived || WorkItemStatuses.IsFinished(item.Status))) return TaskErrors.WorkItemNotOpen;
        return await StatusAsync(l, r.Reason, t => t.Reopen(r.Reason!, Now), t => kpis.TaskReopenedAsync(t, ct), ct);
    }

    public async Task<Result<TaskVersionResponse>> CancelAsync(Guid id, ReasonRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Reason, TaskLimits.ReasonMin, TaskLimits.ReasonMax)) return TaskErrors.ReasonRequired;
        var (l, error) = await LoadAsManagerAsync(id, r.Version, ct);
        if (l is null) return error!;
        var wasScheduled = l.Task.IsScheduled;
        var reason = r.Reason!.Trim();
        // Cancelling a parent cancels its open subtasks with the same reason (03-design §9).
        var subtasks = await db.Tasks.Include(t => t.Reviewers).Where(t => t.ParentId == id && TaskStatuses.Open.Contains(t.Status)).ToListAsync(ct);
        foreach (var sub in subtasks)
        {
            if (sub.Cancel(reason, Now).IsFailure) continue;
            ActivityFor(sub.Id, TaskActivityKinds.StatusChanged, Me, new { to = sub.Status, reason, byParent = l.Task.Reference });
            foreach (var kind in TaskPendingKinds.TaskKinds)
                await tracker.ResolveAllAsync(kind, sub.Id.ToString(), PendingActionOutcome.Cancelled, ct);
            await FinishedHooksAsync(sub, ct);
        }
        return await StatusAsync(l, reason, t => t.Cancel(reason, Now), async t =>
        {
            foreach (var kind in TaskPendingKinds.TaskKinds)
                await tracker.ResolveAllAsync(kind, t.Id.ToString(), PendingActionOutcome.Cancelled, ct);
        }, ct, notify: !wasScheduled);   // SC6: nobody else knew about a scheduled task
    }

    public async Task<Result<TaskVersionResponse>> ReleaseAsync(Guid id, uint version, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsManagerAsync(id, version, ct);
        if (l is null) return error!;
        if (!l.Task.IsScheduled) return TaskErrors.InvalidTransition;
        var released = await lifecycle.ReleaseAsync(l.Task, l.Item?.Confidentiality ?? Confidentiality.Internal, Me, ct);
        if (released.IsFailure) return released.Error;
        return await SaveAsync(l, () => audit.LogAsync(AuditAction.TaskReleased, AuditOutcome.Success, TaskTexts.EntityName, l.Task.Id.ToString(),
            $"Released scheduled task {l.Task.Reference}.", newValues: new { l.Task.Reference, By = "user" }, ct: ct), ct);
    }

    private async Task<Result<TaskVersionResponse>> StatusAsync(Loaded l, string? reason, Func<WorkTask, Result> move, Func<WorkTask, Task> track,
        CancellationToken ct, bool notify = true, bool byDefault = false)
    {
        var task = l.Task;
        var from = task.Status;
        var moved = move(task);
        if (moved.IsFailure) return moved.Error;
        Activity(task, TaskActivityKinds.StatusChanged, byDefault
            ? new { from, to = task.Status, reason = reason?.Trim(), approvedByDefault = true }
            : new { from, to = task.Status, reason = reason?.Trim() });
        await track(task);
        if (TaskStatuses.IsFinished(task.Status))
            await FinishedHooksAsync(task, ct);
        if (notify)
            NotifyStatus(task, l.Confidentiality);
        return await SaveAsync(l, () => audit.LogAsync(AuditAction.TaskStatusChanged, AuditOutcome.Success, TaskTexts.EntityName, task.Id.ToString(),
            $"Task {task.Reference}: {from} → {task.Status}.", oldValues: new { Status = from },
            newValues: new { task.Status, Reason = reason?.Trim() }, ct: ct), ct);
    }

    // ── people ──

    public async Task<Result<TaskVersionResponse>> AssignAsync(Guid id, AssignTaskRequest r, CancellationToken ct = default)
    {
        if (r.Reason is { Length: > TaskLimits.ReasonMax }) return TaskErrors.ReasonRequired;
        // An inbox transfer (feature 07) calls this inside its own transaction: join it instead of starting a second one.
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        var task = l.Task;
        if (!TaskPolicy.CanReassign(l.Facts, Viewer)) return TaskErrors.AssignNotAllowed;
        var write = Writable(l);
        if (write.IsFailure) return write.Error;
        if (r.AssigneeId == task.AssigneeId) return new TaskVersionResponse(task.Version, [], []);
        if (r.AssigneeId is { } a && !(await holders.ActiveAmongAsync(Permissions.Tasks.Read, [a], ct)).Contains(a))
            return TaskErrors.AssigneeInvalid;
        var added = Result.Success<IReadOnlyList<Guid>>([]);
        if (r.AssigneeId is { } who)
        {
            added = await membership.EnsureAsync(l.Item, [who], r.ConfirmAddToWorkItem, Viewer, task.Reference, ct);
            if (added.IsFailure) return added.Error;
        }

        var previous = task.AssigneeId;
        var assigned = task.Assign(r.AssigneeId, Me, Now);
        if (assigned.IsFailure) return assigned.Error;
        Activity(task, TaskActivityKinds.Assigned, new { fromUserId = previous, toUserId = task.AssigneeId, reason = r.Reason?.Trim() });
        foreach (var hook in taskHooks)
            await hook.OnReassignedAsync(task, previous, tx is null, ct);
        if (!task.IsScheduled)
        {
            var subject = task.Id.ToString();
            if (previous is { } old)
            {
                await tracker.ResolveAsync(TaskPendingKinds.Start, subject, old, PendingActionOutcome.Reassigned, ct);
                await tracker.ResolveAsync(TaskPendingKinds.Overdue, subject, old, PendingActionOutcome.Reassigned, ct);
                if (old != Me) Notify(task, l.Confidentiality, NotificationTypes.TaskUnassigned, [old]);
            }
            if (task.AssigneeId is { } next && next != Me)
            {
                Notify(task, l.Confidentiality, NotificationTypes.TaskAssigned, [next]);
                if (task.Status == TaskStatuses.Todo)
                    await lifecycle.OpenStartAsync(task, l.Confidentiality, Me, ct);
            }
        }
        var saved = await CommitAsync(() => audit.LogAsync(AuditAction.TaskAssigned, AuditOutcome.Success, TaskTexts.EntityName, task.Id.ToString(),
            $"Task {task.Reference} assigned.", oldValues: new { AssigneeId = previous },
            newValues: new { task.AssigneeId, Reason = r.Reason?.Trim() }, ct: ct));
        if (saved.IsFailure) return saved.Error;
        if (tx is not null) await tx.CommitAsync(ct);
        return new TaskVersionResponse(task.Version, await TaskItemMembership.RefsAsync(db, added.Value, ct), await WarningsAsync(task, l.Item, ct));
    }

    public async Task<Result<TaskVersionResponse>> SetReviewerAsync(Guid id, SetReviewerRequest r, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (l, error) = await LoadAsManagerAsync(id, r.Version, ct);
        if (l is null) return error!;
        var task = l.Task;
        var reviewer = r.RequiresReview ? r.ReviewerId : null;
        if (r.RequiresReview && l.Item is null && reviewer is null) return TaskErrors.ReviewerRequired;
        if (reviewer is { } rv && rv != task.ReviewerId && !await ValidReviewerAsync(rv, task, ct)) return TaskErrors.ReviewerInvalid;
        if (r.RequiresReview == task.RequiresReview && reviewer == task.ReviewerId) return new TaskVersionResponse(task.Version, [], []);
        var added = Result.Success<IReadOnlyList<Guid>>([]);
        if (reviewer is { } who)
        {
            added = await membership.EnsureAsync(l.Item, [who], r.ConfirmAddToWorkItem, Viewer, task.Reference, ct);
            if (added.IsFailure) return added.Error;
        }
        var previous = task.ReviewerId;
        var set = task.SetReview(r.RequiresReview, reviewer, Now);
        if (set.IsFailure) return set.Error;
        Activity(task, TaskActivityKinds.ReviewerChanged, new { requiresReview = task.RequiresReview, fromUserId = previous, toUserId = task.ReviewerId });
        if (task.Status == TaskStatuses.InReview && previous != task.ReviewerId)
        {
            var subject = task.Id.ToString();
            var wasSupervisor = previous is { } p && task.Reviewers.Any(x => x.UserId == p && x.Source == TaskReviewerSources.ItemSupervisor);
            task.ReplaceChosenReviewer(previous, task.ReviewerId, Now);
            if (previous is { } old && !wasSupervisor)
                await tracker.ResolveAsync(TaskPendingKinds.Review, subject, old, PendingActionOutcome.Reassigned, ct);
            if (task.ReviewerId is { } next && task.IsInReviewGroup(next))
            {
                var (en, ar) = TaskTexts.PendingTitle(task, l.Confidentiality);
                await tracker.OpenAsync(new PendingActionRequest(TaskPendingKinds.Review, subject, task.Reference, en, ar,
                    TaskTexts.Link(task.Reference), next, Me, task.Priority, task.DueDate), ct);
                Notify(task, l.Confidentiality, NotificationTypes.TaskReviewRequested, [next]);
            }
        }
        var saved = await CommitAsync(() => audit.LogAsync(AuditAction.TaskUpdated, AuditOutcome.Success, TaskTexts.EntityName, task.Id.ToString(),
            $"Changed the review of task {task.Reference}.", newValues: new { task.Reference, task.RequiresReview, task.ReviewerId }, ct: ct));
        if (saved.IsFailure) return saved.Error;
        await tx.CommitAsync(ct);
        return new TaskVersionResponse(task.Version, await TaskItemMembership.RefsAsync(db, added.Value, ct), []);
    }

    /// <summary>Set, change or remove the due date: the creator and the supervisors on the item only (owner answer Q17).</summary>
    public async Task<Result<TaskVersionResponse>> SetDeadlineAsync(Guid id, DeadlineRequest r, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        var task = l.Task;
        if (!TaskPolicy.CanSetDeadline(l.Facts, Viewer)) return TaskErrors.DeadlineNotAllowed;
        var write = Writable(l);
        if (write.IsFailure) return write.Error;
        if (r.DueDate == task.DueDate) return new TaskVersionResponse(task.Version, [], []);
        var needsReason = task.DueDate is not null;
        if (needsReason && !ValidText(r.Reason, TaskLimits.ReasonMin, TaskLimits.ReasonMax)) return TaskErrors.ReasonRequired;
        if (r.DueDate is null && await db.TaskSeries.AnyAsync(s => s.Id == task.SeriesId && s.Active, ct))
            return TaskErrors.DueRequiredForRecurrence;

        var previous = task.DueDate;
        var set = task.SetDueDate(r.DueDate, Now);
        if (set.IsFailure) return set.Error;
        var reason = r.Reason?.Trim();
        Activity(task, TaskActivityKinds.DeadlineChanged, new { from = previous, to = task.DueDate, reason });
        var subject = task.Id.ToString();
        foreach (var kind in TaskPendingKinds.TaskKinds)
            await tracker.ChangeDueAsync(kind, subject, task.DueDate, ct);
        var today = await calendar.TodayAsync(ct);
        if (task.DueDate is null || task.DueDate >= today)
            await tracker.ResolveAllAsync(TaskPendingKinds.Overdue, subject, PendingActionOutcome.Cancelled, ct);
        if (!task.IsScheduled && task.AssigneeId is { } assignee && assignee != Me)
            Notify(task, l.Confidentiality, NotificationTypes.TaskDeadlineChanged, [assignee],
                ("due", task.DueDate?.ToString("yyyy-MM-dd") ?? ""), ("previous", previous?.ToString("yyyy-MM-dd") ?? ""));

        var saved = await SaveAsync(l, () => audit.LogAsync(AuditAction.TaskDeadlineChanged, AuditOutcome.Success, TaskTexts.EntityName, subject,
            $"Due date of task {task.Reference} changed.", oldValues: new { DueDate = previous },
            newValues: new { task.DueDate, Reason = reason }, ct: ct), ct);
        return saved.IsFailure ? saved.Error : saved.Value with { Warnings = await WarningsAsync(task, l.Item, ct) };
    }

    public async Task<Result<TaskVersionResponse>> SetParticipantsAsync(Guid id, ParticipantsRequest r, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (l, error) = await LoadAsManagerAsync(id, r.Version, ct);
        if (l is null) return error!;
        var task = l.Task;
        var wanted = (r.UserIds ?? []).Distinct().Where(u => u != task.AssigneeId).ToList();
        if (wanted.Count > TaskLimits.MaxParticipants) return TaskErrors.TooManyParticipants;
        var current = task.Participants.Select(p => p.UserId).ToHashSet();
        var newcomers = wanted.Where(u => !current.Contains(u)).ToList();
        if (newcomers.Count > 0 && (await holders.ActiveAmongAsync(Permissions.Tasks.Read, newcomers, ct)).Count != newcomers.Count)
            return TaskErrors.ParticipantInvalid;
        var added = await membership.EnsureAsync(l.Item, newcomers, r.ConfirmAddToWorkItem, Viewer, task.Reference, ct);
        if (added.IsFailure) return added.Error;

        var (plus, minus) = task.SetParticipants(wanted, Me, Now);
        if (plus.Count + minus.Count == 0) return new TaskVersionResponse(task.Version, [], []);
        Activity(task, TaskActivityKinds.ParticipantsChanged, new { added = plus, removed = minus });
        if (!task.IsScheduled)
            Notify(task, l.Confidentiality, NotificationTypes.TaskParticipantAdded, [.. plus.Where(u => u != Me)]);
        var saved = await CommitAsync(() => audit.LogAsync(AuditAction.TaskUpdated, AuditOutcome.Success, TaskTexts.EntityName, task.Id.ToString(),
            $"Changed the participants of task {task.Reference}.", newValues: new { task.Reference, Added = plus, Removed = minus }, ct: ct));
        if (saved.IsFailure) return saved.Error;
        await tx.CommitAsync(ct);
        return new TaskVersionResponse(task.Version, await TaskItemMembership.RefsAsync(db, added.Value, ct), []);
    }

    public async Task<Result<TaskVersionResponse>> SetEffortAsync(Guid id, EffortRequest r, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!(TaskPolicy.IsAssignee(l.Facts, Viewer) || TaskPolicy.IsManager(l.Facts, Viewer))) return TaskErrors.NotAllowed;
        if (l.Facts.IsArchived) return TaskErrors.Archived;
        var task = l.Task;
        var before = new { task.EstimatedHours, task.ActualHours };
        var set = task.SetEffort(r.EstimatedHours, r.ActualHours, Now);
        if (set.IsFailure) return set.Error;
        await Kpis.TaskTime.ApplyActualHoursAsync(db, task, r.ActualHours, Me, await calendar.TodayAsync(ct), Now, ct);   // feature 08 X12
        Activity(task, TaskActivityKinds.EffortChanged, new { before.EstimatedHours, before.ActualHours, estimated = task.EstimatedHours, actual = task.ActualHours });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return TaskErrors.Concurrency;
        }
        return new TaskVersionResponse(task.Version, [], []);
    }

    // ── checklist (activity only, no audit: volume) ──

    public async Task<Result<ChecklistItemDto>> AddChecklistAsync(Guid id, ChecklistAddRequest r, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (!TaskPolicy.AllowedActions(l.Facts, Viewer).Contains(TaskActions.ChecklistAdd)) return Denied(l);
        var addedLine = l.Task.AddChecklistLine(r.Text ?? "", Now);
        if (addedLine.IsFailure) return addedLine.Error;
        db.TaskChecklistItems.Add(addedLine.Value);
        Activity(l.Task, TaskActivityKinds.ChecklistChanged, new { added = addedLine.Value.Text });
        await db.SaveChangesAsync(ct);
        return await ChecklistDtoAsync(addedLine.Value, ct);
    }

    public async Task<Result<ChecklistItemDto>> UpdateChecklistAsync(Guid id, Guid itemId, ChecklistUpdateRequest r, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        var actions = TaskPolicy.AllowedActions(l.Facts, Viewer);
        TaskChecklistItem? line = null;
        if (r.Text is not null)
        {
            if (!actions.Contains(TaskActions.ChecklistEdit)) return Denied(l);
            var edited = l.Task.EditChecklistLine(itemId, r.Text, Now);
            if (edited.IsFailure) return edited.Error;
            line = edited.Value;
            Activity(l.Task, TaskActivityKinds.ChecklistChanged, new { renamed = line.Text });
        }
        if (r.Done is { } done)
        {
            if (!actions.Contains(TaskActions.ChecklistTick)) return Denied(l);
            var ticked = l.Task.TickChecklistLine(itemId, done, Me, Now);
            if (ticked.IsFailure) return ticked.Error;
            line = ticked.Value;
            Activity(l.Task, TaskActivityKinds.ChecklistChanged, done ? new { ticked = line.Text } : new { unticked = line.Text } as object);
        }
        if (line is null)
        {
            line = l.Task.Checklist.FirstOrDefault(c => c.Id == itemId);
            if (line is null) return TaskErrors.ChecklistItemNotFound;
            return await ChecklistDtoAsync(line, ct);
        }
        await db.SaveChangesAsync(ct);
        return await ChecklistDtoAsync(line, ct);
    }

    public async Task<Result> RemoveChecklistAsync(Guid id, Guid itemId, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (!TaskPolicy.AllowedActions(l.Facts, Viewer).Contains(TaskActions.ChecklistEdit)) return Denied(l);
        var removed = l.Task.RemoveChecklistLine(itemId, Now);
        if (removed.IsFailure) return removed.Error;
        Activity(l.Task, TaskActivityKinds.ChecklistChanged, new { removed = removed.Value.Text, wasDone = removed.Value.IsDone });
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result> ReorderChecklistAsync(Guid id, ChecklistOrderRequest r, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (!TaskPolicy.AllowedActions(l.Facts, Viewer).Contains(TaskActions.ChecklistEdit)) return Denied(l);
        var moved = l.Task.ReorderChecklist(r.ItemIds ?? [], Now);
        if (moved.IsFailure) return moved.Error;
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    // ── updates and comments ──

    public async Task<Result<UpdateItem>> PostUpdateAsync(Guid id, PostUpdateRequest r, CancellationToken ct = default)
    {
        if (!WorkItemUpdateKinds.IsValid(r.Kind) || !ValidText(r.Body, TaskLimits.ReasonMin, TaskLimits.UpdateMax))
            return Error.BadRequest("Task.UpdateInvalid", "Choose a kind and write 3 to 2,000 characters.");
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (!TaskPolicy.AllowedActions(l.Facts, Viewer).Contains(TaskActions.PostUpdate)) return Denied(l);
        var update = TaskUpdate.Create(id, r.Kind, r.Body, Me, Now);
        db.TaskUpdates.Add(update);
        Activity(l.Task, TaskActivityKinds.UpdatePosted, new { kind = update.Kind, updateId = update.Id });
        await db.SaveChangesAsync(ct);
        var author = (await People.RefsAsync(db, [Me], ct)).GetValueOrDefault(Me);
        return new UpdateItem(update.Id, update.Kind, update.Body, author, update.CreatedAtUtc);
    }

    public async Task<Result<CommentItem>> AddCommentAsync(Guid id, CommentRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Body, 1, TaskLimits.CommentMax)) return Error.BadRequest("Task.CommentInvalid", "Write 1 to 4,000 characters.");
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (!TaskPolicy.CanComment(l.Facts)) return l.Facts.IsArchived ? TaskErrors.Archived : TaskErrors.InvalidTransition;
        var mentions = (r.MentionedUserIds ?? []).Distinct().Where(u => u != Me).ToList();
        if (mentions.Count > TaskLimits.MaxMentions || !await AllCanSeeAsync(id, mentions, ct)) return TaskErrors.MentionInvalid;
        var comment = TaskComment.Create(id, Me, r.Body, mentions, Now);
        db.TaskComments.Add(comment);
        Notify(l.Task, l.Confidentiality, NotificationTypes.TaskMentioned, mentions);
        await db.SaveChangesAsync(ct);
        return await ToCommentAsync(comment, ct);
    }

    public async Task<Result<CommentItem>> EditCommentAsync(Guid id, Guid commentId, CommentRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Body, 1, TaskLimits.CommentMax)) return Error.BadRequest("Task.CommentInvalid", "Write 1 to 4,000 characters.");
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (l.Facts.IsArchived) return TaskErrors.Archived;
        var comment = await db.TaskComments.FirstOrDefaultAsync(c => c.Id == commentId && c.TaskId == id, ct);
        if (comment is null) return TaskErrors.CommentNotFound;
        if (comment.AuthorId != Me || comment.IsDeleted) return TaskErrors.CommentNotEditable;
        var mentions = (r.MentionedUserIds ?? []).Distinct().Where(u => u != Me).ToList();
        if (mentions.Count > TaskLimits.MaxMentions || !await AllCanSeeAsync(id, mentions, ct)) return TaskErrors.MentionInvalid;
        var before = comment.MentionedUserIds.ToHashSet();
        comment.Edit(r.Body, mentions, Now);
        Notify(l.Task, l.Confidentiality, NotificationTypes.TaskMentioned, [.. mentions.Where(m => !before.Contains(m))]);
        await db.SaveChangesAsync(ct);
        return await ToCommentAsync(comment, ct);
    }

    public async Task<Result> DeleteCommentAsync(Guid id, Guid commentId, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (l.Facts.IsArchived) return TaskErrors.Archived;
        var comment = await db.TaskComments.FirstOrDefaultAsync(c => c.Id == commentId && c.TaskId == id, ct);
        if (comment is null) return TaskErrors.CommentNotFound;
        if (comment.AuthorId != Me || comment.IsDeleted) return TaskErrors.CommentNotEditable;
        comment.Delete(Now);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    // ── series (03-design §10) ──

    public async Task<Result<SeriesResponse>> SetSeriesAsync(Guid id, SeriesRequest r, CancellationToken ct = default)
    {
        if (!RecurrenceFrequencies.IsValid(r.Frequency) || !RecurrenceFrequencies.IsValidDay(r.Frequency, r.DayValue))
            return TaskErrors.RecurrenceInvalid;
        var (l, error) = await LoadAsManagerAsync(id, null, ct);
        if (l is null) return error!;
        var task = l.Task;
        if (task.IsSubtask || task.IsScheduled) return TaskErrors.RecurrenceInvalid;
        if (task.DueDate is not { } due) return TaskErrors.DueRequiredForRecurrence;
        if (r.EndsOn is { } end && end < due) return TaskErrors.RecurrenceInvalid;

        var series = task.SeriesId is { } sid ? await db.TaskSeries.FirstOrDefaultAsync(s => s.Id == sid, ct) : null;
        if (series is null)
        {
            series = TaskSeries.Create(task.WorkItemId, r.Frequency, r.DayValue, due, r.EndsOn, Template(task), Me, Now);
            db.TaskSeries.Add(series);
            task.LinkSeries(series.Id);
        }
        else
        {
            var lastDue = await db.Tasks.Where(t => t.SeriesId == series.Id && t.DueDate != null).MaxAsync(t => t.DueDate, ct) ?? due;
            series.Change(r.Frequency, r.DayValue, lastDue, r.EndsOn, r.ApplyTemplateFromThisTask ? Template(task) : null, Now);
        }
        Activity(task, TaskActivityKinds.SeriesChanged, new { frequency = series.Frequency, day = series.DayValue, endsOn = series.EndsOn });
        var saved = await CommitAsync(() => audit.LogAsync(AuditAction.TaskSeriesChanged, AuditOutcome.Success, TaskTexts.EntityName, task.Id.ToString(),
            $"Repeat rule of task {task.Reference} set.", newValues: new { task.Reference, series.Frequency, series.DayValue, series.EndsOn }, ct: ct));
        return saved.IsFailure ? saved.Error : new SeriesResponse(series.Id, series.NextDueDate);
    }

    public async Task<Result> StopSeriesAsync(Guid id, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsManagerAsync(id, null, ct, allowFinished: true);
        if (l is null) return error!;
        var series = l.Task.SeriesId is { } sid ? await db.TaskSeries.FirstOrDefaultAsync(s => s.Id == sid, ct) : null;
        if (series is null || !series.Active) return TaskErrors.NoSeries;
        series.Stop(TaskSeriesStopReasons.Manual, Now);
        Activity(l.Task, TaskActivityKinds.SeriesChanged, new { stopped = true });
        return await CommitAsync(() => audit.LogAsync(AuditAction.TaskSeriesChanged, AuditOutcome.Success, TaskTexts.EntityName, l.Task.Id.ToString(),
            $"Stopped the repeat of task {l.Task.Reference}.", newValues: new { l.Task.Reference, Stopped = true }, ct: ct));
    }

    // ── archive and delete: standalone tasks only (03-design §17) ──

    public async Task<Result<TaskVersionResponse>> ArchiveAsync(Guid id, ReasonRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Reason, TaskLimits.ReasonMin, TaskLimits.ReasonMax)) return TaskErrors.ReasonRequired;
        if (!Viewer.Has(Permissions.Tasks.Archive)) return TaskErrors.NotAllowed;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (r.Version != l.Task.Version) return TaskErrors.Concurrency;
        var reason = r.Reason!.Trim();
        var archived = l.Task.Archive(reason, Me, Now);
        if (archived.IsFailure) return archived.Error;
        Activity(l.Task, TaskActivityKinds.Archived, new { reason });
        foreach (var hook in taskHooks)
            await hook.OnArchivedAsync(l.Task, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var saved = await SaveAsync(l, () => audit.LogAsync(AuditAction.TaskArchived, AuditOutcome.Success, TaskTexts.EntityName, l.Task.Id.ToString(),
            $"Archived task {l.Task.Reference}.", newValues: new { l.Task.Reference, l.Task.Status, Reason = reason }, ct: ct), ct);
        if (saved.IsFailure) return saved;
        await documents.OnTaskArchivedAsync(l.Task, ct);
        await tx.CommitAsync(ct);
        return saved;
    }

    public async Task<Result<TaskVersionResponse>> UnarchiveAsync(Guid id, ReasonRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Reason, TaskLimits.ReasonMin, TaskLimits.ReasonMax)) return TaskErrors.ReasonRequired;
        if (!Viewer.Has(Permissions.Tasks.Archive)) return TaskErrors.NotAllowed;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (r.Version != l.Task.Version) return TaskErrors.Concurrency;
        var restored = l.Task.Unarchive(Now);
        if (restored.IsFailure) return restored.Error;
        var reason = r.Reason!.Trim();
        Activity(l.Task, TaskActivityKinds.Unarchived, new { reason });
        return await SaveAsync(l, () => audit.LogAsync(AuditAction.TaskUnarchived, AuditOutcome.Success, TaskTexts.EntityName, l.Task.Id.ToString(),
            $"Restored task {l.Task.Reference} from the archive.", newValues: new { l.Task.Reference, Reason = reason }, ct: ct), ct);
    }

    /// <summary>Permanent delete of an archived standalone task (F05 D-rules): wait, typed reference, password, guards, tombstone.</summary>
    public Task<Result> DeleteAsync(Guid id, DeleteTaskRequest r, CancellationToken ct = default) =>
        documents.GuardedAsync(DocumentLinkKinds.Task, id, () => DeleteCoreAsync(id, r, ct), TaskErrors.DeleteBlocked, ct);

    private async Task<Result> DeleteCoreAsync(Guid id, DeleteTaskRequest r, CancellationToken ct)
    {
        if (!ValidText(r.Reason, TaskLimits.ReasonMin, TaskLimits.ReasonMax)) return TaskErrors.ReasonRequired;
        if (!KpiHistoryChoices.IsValid(r.KpiHistory)) return KpiErrors.HistoryChoiceInvalid;
        var kpiHistory = r.KpiHistory ?? KpiHistoryChoices.Keep;   // Q8: older clients keep the history
        if (!Viewer.Has(Permissions.Tasks.Delete)) return TaskErrors.NotAllowed;
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        var task = l.Task;
        if (!task.IsArchived) return TaskErrors.NotArchived;
        var settings = await itemSettings.GetAsync(ct);
        if (Now < task.ArchivedAtUtc!.Value.AddDays(settings.DeleteAfterArchiveDays))
            return TaskErrors.DeleteTooEarly(task.DeleteAvailableFrom(settings.DeleteAfterArchiveDays)!.Value);
        if (!string.Equals(r.ConfirmReference?.Trim(), task.Reference, StringComparison.OrdinalIgnoreCase))
        {
            await RejectDeleteAsync(task, "reference_mismatch", ct);
            return TaskErrors.ConfirmMismatch;
        }
        var check = await passwords.ConfirmAsync(Me, r.Password ?? "", ct);
        if (check != PasswordConfirmationResult.Confirmed)
        {
            await RejectDeleteAsync(task, check == PasswordConfirmationResult.LockedOut ? "locked_out" : "wrong_password", ct);
            return check == PasswordConfirmationResult.LockedOut ? AuthErrors.LockedOut(null) : TaskErrors.PasswordIncorrect;
        }
        var blockers = new List<string>();
        foreach (var guard in deleteGuards.Where(g => g.RecordKind == TaskTexts.SubjectKind))
            blockers.AddRange(await guard.BlockersAsync(task.Id, ct));
        if (blockers.Count > 0) return TaskErrors.DeleteBlocked(blockers);
        if (await documents.HasHiddenAsync(DocumentLinkKinds.Task, id, ct)) return DocumentErrors.HasHiddenDocuments;

        var reason = r.Reason!.Trim();
        var taskIds = await db.Tasks.Where(t => t.Id == id || t.ParentId == id).Select(t => t.Id).ToListAsync(ct);
        var subjectIds = taskIds.Select(t => t.ToString()).ToList();
        var attachments = await db.TaskAttachments.AsNoTracking().Where(a => taskIds.Contains(a.TaskId) && a.PurgedAtUtc == null)
            .Select(a => new { a.Sha256, a.SizeBytes, a.StorageKey }).ToListAsync(ct);
        var comments = await db.TaskComments.CountAsync(c => taskIds.Contains(c.TaskId), ct);
        var updates = await db.TaskUpdates.CountAsync(u => taskIds.Contains(u.TaskId), ct);
        var typeCode = await db.LookupItems.Where(x => x.Id == task.TypeId).Select(x => x.Code).FirstOrDefaultAsync(ct);
        var summary = JsonSerializer.Serialize(new
        {
            people = task.People().Distinct().Count(), comments, updates, subtasks = taskIds.Count - 1, attachments = attachments.Count,
            bytes = attachments.Sum(a => a.SizeBytes), files = attachments.Select(a => new { sha256 = a.Sha256, size = a.SizeBytes, key = a.StorageKey }),
        });
        var tombstone = DeletedRecord.ForTask(task, typeCode, summary, Me, reason, Now, attachments.Count > 0);
        var reference = task.Reference;

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            db.ChangeTracker.Clear();
            if (await documents.HasHiddenAsync(DocumentLinkKinds.Task, id, ct)) return DocumentErrors.HasHiddenDocuments;   // added since
            foreach (var hook in taskHooks)
                await hook.OnDeletingAsync(taskIds, reason, ct);
            await db.PendingActions.Where(p => subjectIds.Contains(p.SubjectId) && p.Kind.StartsWith("task.")).ExecuteDeleteAsync(ct);
            await db.Notifications.Where(n => n.SubjectKind == TaskTexts.SubjectKind && subjectIds.Contains(n.SubjectId!)).ExecuteDeleteAsync(ct);
            // Q8: the facts of the task, its subtasks and their routings go in this transaction, or stay.
            var kpiRemoved = kpiHistory == KpiHistoryChoices.Remove ? await kpis.RemoveForTasksAsync(taskIds, ct) : 0;
            var removed = await db.Tasks.Where(t => t.Id == id && t.ArchivedAtUtc != null).ExecuteDeleteAsync(ct);
            if (removed == 0) return TaskErrors.NotFound;
            tombstone.RecordKpiChoice(kpiHistory, kpiRemoved);
            db.DeletedRecords.Add(tombstone);
            await audit.LogAsync(AuditAction.TaskDeleted, AuditOutcome.Success, TaskTexts.EntityName, id.ToString(),
                $"Permanently deleted task {reference}.", newValues: new
                {
                    Reference = reference, Reason = reason, TombstoneId = tombstone.Id, Comments = comments, Updates = updates,
                    Attachments = attachments.Count, Bytes = attachments.Sum(a => a.SizeBytes), KpiHistory = kpiHistory,
                    KpiFactsRemoved = kpiRemoved,
                }, ct: ct);
            await tx.CommitAsync(ct);
        }

        var failed = 0;
        foreach (var a in attachments)
        {
            try { files.Delete(a.StorageKey); }
            catch (IOException e) { failed++; logger.LogWarning(e, "Could not delete file {Key} of a deleted task; the job will retry", a.StorageKey); }
        }
        if (attachments.Count > 0 && failed == 0)
        {
            tombstone.MarkFilesPurged(Now);
            await db.SaveChangesAsync(ct);
        }
        return Result.Success();
    }

    private Task RejectDeleteAsync(WorkTask task, string why, CancellationToken ct) =>
        audit.LogAsync(AuditAction.TaskDeleteRejected, AuditOutcome.Failure, TaskTexts.EntityName, task.Id.ToString(),
            $"Refused to delete task {task.Reference}.", newValues: new { task.Reference }, failureReason: why, ct: ct);

    // ── loading ──

    /// <summary>Loads the task (tracked, with checklist, participants, review group) and its item; invisible = 404.</summary>
    private async Task<(Loaded? Loaded, Error? Error)> LoadAsync(Guid id, uint? version, CancellationToken ct)
    {
        if (!await taskAccess.Visible(db.Tasks.AsNoTracking(), Viewer).AnyAsync(t => t.Id == id, ct))
            return (null, TaskErrors.NotFound);
        var task = await db.Tasks.Include(t => t.Checklist).Include(t => t.Participants).Include(t => t.Reviewers)
            .AsSplitQuery().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (task is null) return (null, TaskErrors.NotFound);
        WorkItem? item = null;
        if (task.WorkItemId is { } itemId)
            item = await db.WorkItems.Include(w => w.People).FirstOrDefaultAsync(w => w.Id == itemId, ct);
        if (version is { } v)
            db.Entry(task).Property(x => x.Version).OriginalValue = v;
        var settings = await itemSettings.GetAsync(ct);
        var hasSeries = task.SeriesId is { } sid && await db.TaskSeries.AnyAsync(s => s.Id == sid && s.Active, ct);
        var facts = new TaskFacts(task.Status, task.IsArchived || item?.IsArchived == true, task.IsStandalone, task.IsSubtask, hasSeries,
            task.CreatedById, task.AssigneeId, item?.OwnerId, item?.IsOnItem(Me) == true, task.IsParticipant(Me), task.IsInReviewGroup(Me),
            task.RequiresReview, settings.AttachmentsEnabled, item is not null && WorkItemStatuses.IsFinished(item.Status),
            await Routings.TaskDelegation.IsActiveDelegateAsync(db, task.Id, Me, ct));
        return (new Loaded(task, item, facts), null);
    }

    /// <summary>Assignee or task manager; open; not archived; version checked.</summary>
    private async Task<(Loaded? Loaded, Error? Error)> LoadForWorkAsync(Guid id, uint version, CancellationToken ct)
    {
        var (l, error) = await LoadAsync(id, version, ct);
        if (l is null) return (null, error);
        if (!(TaskPolicy.IsAssignee(l.Facts, Viewer) || TaskPolicy.IsManager(l.Facts, Viewer))) return (null, TaskErrors.NotAllowed);
        if (l.Facts.IsArchived) return (null, TaskErrors.Archived);
        if (l.Task.IsScheduled) return (null, TaskErrors.InvalidTransition);
        if (version != l.Task.Version) return (null, TaskErrors.Concurrency);
        return (l, null);
    }

    /// <summary>Task manager; writable (open unless <paramref name="allowFinished"/>); version checked when given.</summary>
    private async Task<(Loaded? Loaded, Error? Error)> LoadAsManagerAsync(Guid id, uint? version, CancellationToken ct, bool allowFinished = false)
    {
        var (l, error) = await LoadAsync(id, version, ct);
        if (l is null) return (null, error);
        if (!TaskPolicy.IsManager(l.Facts, Viewer)) return (null, TaskErrors.NotAllowed);
        if (l.Facts.IsArchived) return (null, TaskErrors.Archived);
        if (!allowFinished && !l.Task.IsOpen) return (null, TaskErrors.InvalidTransition);
        if (version is { } v && v != l.Task.Version) return (null, TaskErrors.Concurrency);
        return (l, null);
    }

    private async Task FinishedHooksAsync(WorkTask task, CancellationToken ct)
    {
        foreach (var hook in taskHooks)
            await hook.OnFinishedAsync(task, ct);
    }

    private static Result Writable(Loaded l) =>
        l.Facts.IsArchived ? TaskErrors.Archived : l.Task.IsOpen ? Result.Success() : TaskErrors.InvalidTransition;

    private static Error Denied(Loaded l) =>
        l.Facts.IsArchived ? TaskErrors.Archived : !l.Task.IsOpen && l.Task.Status != TaskStatuses.Done ? TaskErrors.InvalidTransition : TaskErrors.NotAllowed;

    // ── helpers ──

    /// <summary>People on the item holding reviews.perform (automatic) + the chosen reviewer (03-design §7).</summary>
    private async Task<IReadOnlyList<(Guid UserId, string Source)>> ReviewGroupAsync(WorkTask task, WorkItem? item, CancellationToken ct)
    {
        var group = new List<(Guid, string)>();
        // The assignee and an active delegate (feature 07, 03-design §7) never review the task they work on.
        var delegate_ = await Routings.TaskDelegation.ActiveDelegateAsync(db, task.Id, ct);
        if (item is not null)
        {
            var supervisors = await holders.ActiveAmongAsync(Permissions.Reviews.Perform, [.. item.People.Select(p => p.UserId)], ct);
            group.AddRange(supervisors.Where(u => u != task.AssigneeId && u != delegate_).Select(u => (u, TaskReviewerSources.ItemSupervisor)));
        }
        if (task.ReviewerId is { } chosen && group.All(g => g.Item1 != chosen))
            group.Add((chosen, TaskReviewerSources.Chosen));
        return group;
    }

    private async Task<bool> ValidReviewerAsync(Guid reviewer, WorkTask task, CancellationToken ct) =>
        reviewer != task.AssigneeId && (await holders.ActiveAmongAsync(Permissions.Reviews.Perform, [reviewer], ct)).Contains(reviewer);

    private Task<bool> HasOpenSubtasksAsync(Guid id, CancellationToken ct) =>
        db.Tasks.AnyAsync(t => t.ParentId == id && TaskStatuses.Open.Contains(t.Status), ct);

    private Task<bool> TypeIsActiveAsync(Guid typeId, CancellationToken ct) =>
        db.LookupItems.AnyAsync(l => l.Id == typeId && l.ListKey == LookupLists.TaskTypes && l.IsActive, ct);

    private async Task<bool> AllCanSeeAsync(Guid taskId, List<Guid> userIds, CancellationToken ct) =>
        userIds.Count == 0 || (await taskAccess.WhoCanSeeAsync(taskId, userIds, ct)).Count == userIds.Count;

    private async Task<IReadOnlyList<string>> WarningsAsync(WorkTask task, WorkItem? item, CancellationToken ct)
    {
        var warnings = new List<string>();
        if (task.AssigneeId is { } a && (await availability.GetUnavailableAsync([a], ct)).ContainsKey(a))
            warnings.Add("assignee_not_available");
        if (item is not null && task.DueDate is { } due && due > item.DueDate)
            warnings.Add("due_after_work_item_due");
        return warnings;
    }

    private static string Template(WorkTask t) => JsonSerializer.Serialize(new TaskTemplate(t.Title, t.Description, t.TypeId, t.AssigneeId,
        t.ReviewerId, t.RequiresReview, t.Priority, t.Complexity, t.EstimatedHours, [.. t.Checklist.OrderBy(c => c.Position).Select(c => c.Text)],
        [.. t.Participants.Select(p => p.UserId)], t.DueDate is { } d ? d.DayNumber - t.StartDate.DayNumber : 0), TaskTexts.Json);

    private void Activity(WorkTask task, string kind, object data) => ActivityFor(task.Id, kind, Me, data);

    private void ActivityFor(Guid taskId, string kind, Guid? actor, object data) =>
        db.TaskActivities.Add(TaskActivity.Create(taskId, kind, actor, TaskTexts.Data(data), Now));

    private void Notify(WorkTask task, string confidentiality, string type, IReadOnlyCollection<Guid> userIds, params (string Key, string Value)[] extra) =>
        lifecycle.Notify(task, confidentiality, type, userIds, Me, extra);

    /// <summary>Assignee, creator and assigner, not the actor (03-design §13).</summary>
    private void NotifyStatus(WorkTask task, string confidentiality)
    {
        var to = new List<Guid> { task.CreatedById };
        if (task.AssigneeId is { } a) to.Add(a);
        if (task.AssignedById is { } b) to.Add(b);
        Notify(task, confidentiality, NotificationTypes.TaskStatusChanged, [.. to.Where(u => u != Me).Distinct()], ("status", task.Status));
    }

    private async Task RetitlePendingAsync(WorkTask task, string confidentiality, CancellationToken ct)
    {
        var subject = task.Id.ToString();
        var (en, ar) = TaskTexts.PendingTitle(task, confidentiality);
        var open = await db.PendingActions.Where(p => p.SubjectId == subject && p.ResolvedAtUtc == null && p.Kind.StartsWith("task.")).ToListAsync(ct);
        foreach (var p in open)
            p.Retitle(en, ar);
    }

    private async Task<Result<TaskVersionResponse>> SaveAsync(Loaded l, Func<Task> auditLast, CancellationToken ct)
    {
        var saved = await CommitAsync(auditLast);
        return saved.IsFailure ? saved.Error : new TaskVersionResponse(l.Task.Version, [], []);
    }

    private async Task<Result> CommitAsync(Func<Task> auditLast)
    {
        try
        {
            await auditLast();
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return TaskErrors.Concurrency;
        }
    }

    private async Task<ChecklistItemDto> ChecklistDtoAsync(TaskChecklistItem c, CancellationToken ct)
    {
        UserReference? by = null;
        if (c.DoneById is { } id) by = (await People.RefsAsync(db, [id], ct)).GetValueOrDefault(id);
        return new ChecklistItemDto(c.Id, c.Position, c.Text, c.IsDone, by, c.DoneAtUtc);
    }

    private async Task<CommentItem> ToCommentAsync(TaskComment c, CancellationToken ct)
    {
        var refs = await People.RefsAsync(db, [c.AuthorId, .. c.MentionedUserIds], ct);
        return new CommentItem(c.Id, refs.GetValueOrDefault(c.AuthorId), c.Body,
            [.. c.MentionedUserIds.Where(refs.ContainsKey).Select(m => refs[m])], c.CreatedAtUtc, c.EditedAtUtc, c.IsDeleted, !c.IsDeleted, !c.IsDeleted);
    }

    private static bool ValidText(string? value, int min, int max) =>
        value is not null && value.Trim().Length >= min && value.Trim().Length <= max;
}
