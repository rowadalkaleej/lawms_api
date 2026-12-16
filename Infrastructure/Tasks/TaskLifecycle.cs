using Application.Interfaces;
using Domain.Errors;
using Application.Abstractions.Notifications;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Tasks;

/// <summary>
/// Effects shared by task create, release (user or job) and recurrence: "the task now exists for its people"
/// (03-design §5, 09 SC5). Adds rows to the unit of work and does not save.
/// </summary>
internal sealed class TaskLifecycle(
    ApplicationDbContext db,
    INotificationPublisher publisher,
    IPendingActionTracker tracker,
    IKpiRecorder kpis,
    TimeProvider time)
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary><c>task.assigned</c> to the assignee, <c>task.participant_added</c> to participants, the start pending action.</summary>
    public async Task AnnounceAsync(WorkTask task, string confidentiality, Guid? actorId, CancellationToken ct)
    {
        await kpis.TaskAssignedAsync(task, ct);   // feature 08: the task is now this person's work
        if (task.AssigneeId is { } a && a != actorId)
        {
            Notify(task, confidentiality, NotificationTypes.TaskAssigned, [a], actorId);
            if (task.Status == TaskStatuses.Todo)
                await OpenStartAsync(task, confidentiality, actorId, ct);
        }
        var participants = task.Participants.Select(p => p.UserId).Where(u => u != actorId).ToList();
        if (participants.Count > 0)
            Notify(task, confidentiality, NotificationTypes.TaskParticipantAdded, participants, actorId);
    }

    /// <summary>The assignee's "start this task" item in "Needs your action" (03-design §13, any priority).</summary>
    public Task OpenStartAsync(WorkTask task, string confidentiality, Guid? actorId, CancellationToken ct)
    {
        if (task.AssigneeId is not { } assignee)
            return Task.CompletedTask;
        var (en, ar) = TaskTexts.PendingTitle(task, confidentiality);
        return tracker.OpenAsync(new PendingActionRequest(TaskPendingKinds.Start, task.Id.ToString(), task.Reference, en, ar,
            TaskTexts.Link(task.Reference), assignee, actorId ?? task.AssignedById ?? task.CreatedById, task.Priority, task.DueDate), ct);
    }

    /// <summary>
    /// Release a scheduled task (09 SC5, SC9, SC10). People who lost access to a confidential / restricted item block it
    /// (the creator is told when the job tried); an inactive assignee is dropped and the task released unassigned.
    /// </summary>
    public async Task<Result> ReleaseAsync(WorkTask task, string confidentiality, Guid? actorId, CancellationToken ct)
    {
        if (!task.IsScheduled)
            return TaskErrors.InvalidTransition;

        if (task.WorkItemId is { } itemId)
        {
            var item = await db.WorkItems.Include(w => w.People).FirstOrDefaultAsync(w => w.Id == itemId, ct);
            var missing = item is null ? [] : TaskItemMembership.Missing(item, task.People());
            if (missing.Count > 0)
            {
                if (actorId is null && !await FailureAlreadyToldAsync(task, ct))
                {
                    Notify(task, confidentiality, NotificationTypes.TaskReleaseFailed, [task.CreatedById], null, ("reason", "people_not_on_item"));
                    db.TaskActivities.Add(TaskActivity.Create(task.Id, TaskActivityKinds.ReleaseFailed, null,
                        TaskTexts.Data(new { reason = "people_not_on_item", people = missing }), Now));
                }
                return TaskErrors.PersonNotOnItem(missing, false);
            }
        }

        string? note = null;
        if (task.AssigneeId is { } assignee && !await db.Users.AnyAsync(u => u.Id == assignee && u.IsActive, ct))
        {
            task.Assign(null, actorId ?? task.CreatedById, Now);
            note = "assignee_inactive";
            db.TaskActivities.Add(TaskActivity.Create(task.Id, TaskActivityKinds.Assigned, actorId,
                TaskTexts.Data(new { fromUserId = assignee, toUserId = (Guid?)null, reason = note }), Now));
        }

        var released = task.Release(Now);
        if (released.IsFailure)
            return released;
        db.TaskActivities.Add(TaskActivity.Create(task.Id, TaskActivityKinds.Released, actorId,
            TaskTexts.Data(new { by = actorId is null ? "schedule" : "user" }), Now));
        await AnnounceAsync(task, confidentiality, actorId, ct);
        if (note is not null)
            Notify(task, confidentiality, NotificationTypes.TaskReleaseFailed, [task.CreatedById], null, ("reason", note));
        if (actorId != task.CreatedById)
            Notify(task, confidentiality, NotificationTypes.TaskReleased, [task.CreatedById], actorId);

        // Subtasks scheduled with their parent are released with it (09 SC11).
        var subtasks = await db.Tasks.Include(t => t.Participants).Include(t => t.Reviewers).Include(t => t.Checklist)
            .Where(t => t.ParentId == task.Id && t.Status == TaskStatuses.Scheduled).ToListAsync(ct);
        foreach (var sub in subtasks)
            await ReleaseAsync(sub, confidentiality, actorId, ct);
        return Result.Success();
    }

    /// <summary>The job tells the creator once per scheduled release time, not every run.</summary>
    private Task<bool> FailureAlreadyToldAsync(WorkTask task, CancellationToken ct)
    {
        var since = task.ReleaseAtUtc ?? DateTime.MinValue;
        return db.TaskActivities.AnyAsync(a => a.TaskId == task.Id && a.Kind == TaskActivityKinds.ReleaseFailed && a.OccurredAtUtc >= since, ct);
    }

    /// <summary>Publish a task notification; repeated status / file notices fold into one (dedupe keys).</summary>
    public void Notify(WorkTask task, string confidentiality, string type, IReadOnlyCollection<Guid> userIds, Guid? actorId,
        params (string Key, string Value)[] extra)
    {
        var to = userIds.Distinct().ToList();
        if (to.Count == 0)
            return;
        var dedupe = type switch
        {
            NotificationTypes.TaskStatusChanged => $"task:{task.Id}:status",
            NotificationTypes.TaskAttachmentAdded => $"task:{task.Id}:files",
            _ => null,
        };
        publisher.Publish(new NotificationRequest(type, RecipientSpec.Users(to), actorId, TaskTexts.Subject(task),
            TaskTexts.Params(task, confidentiality, extra), dedupe));
    }
}
