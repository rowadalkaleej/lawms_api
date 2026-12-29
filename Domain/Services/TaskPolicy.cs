namespace Domain.Services;

/// <summary>What the task policy needs to know about one task (03-design §6). <c>IsArchived</c> = the task or its item.</summary>
public sealed record TaskFacts(
    string Status, bool IsArchived, bool IsStandalone, bool IsSubtask, bool HasActiveSeries, Guid CreatedById, Guid? AssigneeId,
    Guid? ItemOwnerId, bool ViewerOnItem, bool ViewerIsParticipant, bool ViewerInReviewGroup, bool RequiresReview,
    bool AttachmentsEnabled, bool ItemFinished = false, bool ViewerIsActiveDelegate = false);

/// <summary>
/// Who may do what on a task (03-design §5–§7, 09 SC3, 10 TA3). The server returns the action keys so the web never
/// re-implements the rules; the services re-check the same functions before acting. The viewer is the
/// <see cref="WorkItemViewer"/> built from the token.
/// </summary>
public static class TaskPolicy
{
    /// <summary>Task manager: creator, tasks.assign holder, owner of the task's item, work_items.manage holder (item tasks).</summary>
    public static bool IsManager(TaskFacts t, WorkItemViewer v) =>
        t.CreatedById == v.UserId
        || v.Has(Constants.Permissions.Tasks.Assign)
        || (t.ItemOwnerId is { } owner && owner == v.UserId)
        || (!t.IsStandalone && v.Manages);

    /// <summary>Gives the task to someone else: tasks.assign holders and the item's owner (Q8).</summary>
    public static bool CanReassign(TaskFacts t, WorkItemViewer v) =>
        v.Has(Constants.Permissions.Tasks.Assign) || (t.ItemOwnerId is { } owner && owner == v.UserId);

    /// <summary>A person on the task's work item holding reviews.perform (owner answer Q13).</summary>
    public static bool IsSupervisorOnItem(TaskFacts t, WorkItemViewer v) =>
        !t.IsStandalone && t.ViewerOnItem && v.Has(Constants.Permissions.Reviews.Perform);

    /// <summary>Scheduled tasks are seen only by their managers and the item's supervisors (09 SC3).</summary>
    public static bool CanSeeScheduled(TaskFacts t, WorkItemViewer v) => IsManager(t, v) || IsSupervisorOnItem(t, v);

    /// <summary>Set / change / remove the due date: the creator and the supervisors on the item only (owner answer Q17).</summary>
    public static bool CanSetDeadline(TaskFacts t, WorkItemViewer v) => t.CreatedById == v.UserId || IsSupervisorOnItem(t, v);

    /// <summary>
    /// The assignee, or the person the task is delegated to while the delegation is open (feature 07, 03-design §7, C2):
    /// the delegate gets the assignee's work actions; reassign, cancel, reopen, due date and reviewer stay with managers.
    /// </summary>
    public static bool IsAssignee(TaskFacts t, WorkItemViewer v) => t.AssigneeId == v.UserId || t.ViewerIsActiveDelegate;

    /// <summary>The department manager's own task is done when they complete it, also when it asks for a review (feature 11, 09 §4).</summary>
    public static bool CompletesWithoutReview(TaskFacts t, WorkItemViewer v) => t.RequiresReview && v.FullAccess && t.AssigneeId == v.UserId;

    /// <summary>Upload files (10 TA3): assignee, participants, review group while in review, managers; task open.</summary>
    public static bool CanAttach(TaskFacts t, WorkItemViewer v) =>
        t.AttachmentsEnabled && !t.IsArchived && TaskStatuses.IsOpen(t.Status)
        && (IsAssignee(t, v) || t.ViewerIsParticipant || t.ViewerInReviewGroup || IsManager(t, v));

    public static bool CanPostUpdate(TaskFacts t, WorkItemViewer v) =>
        !t.IsArchived && t.Status != TaskStatuses.Cancelled && (IsAssignee(t, v) || t.ViewerIsParticipant || IsManager(t, v));

    public static bool CanComment(TaskFacts t) => !t.IsArchived && t.Status != TaskStatuses.Cancelled;

    public static IReadOnlyList<string> AllowedActions(TaskFacts t, WorkItemViewer v)
    {
        var a = new List<string>();
        var manager = IsManager(t, v);
        if (t.IsArchived)
        {
            if (t.IsStandalone && v.Has(Constants.Permissions.Tasks.Archive)) a.Add(TaskActions.Unarchive);
            if (t.IsStandalone && v.Has(Constants.Permissions.Tasks.Delete)) a.Add(TaskActions.Delete);
            return a;
        }

        var worker = IsAssignee(t, v) || manager;
        var open = TaskStatuses.IsOpen(t.Status);
        var scheduled = t.Status == TaskStatuses.Scheduled;

        if (manager && open) a.Add(TaskActions.Edit);
        if (scheduled && manager) a.Add(TaskActions.Release);
        if (worker && !scheduled)
        {
            switch (t.Status)
            {
                case TaskStatuses.Todo:
                    if (t.AssigneeId is not null) a.Add(TaskActions.Start);
                    if (!t.RequiresReview || CompletesWithoutReview(t, v)) a.Add(TaskActions.Complete);
                    a.Add(TaskActions.Hold);
                    break;
                case TaskStatuses.InProgress:
                    if (t.RequiresReview) a.Add(TaskActions.SubmitReview);
                    if (!t.RequiresReview || CompletesWithoutReview(t, v)) a.Add(TaskActions.Complete);
                    a.Add(TaskActions.Hold);
                    break;
                case TaskStatuses.InReview:
                    a.Add(TaskActions.WithdrawReview);
                    break;
                case TaskStatuses.OnHold:
                    a.Add(TaskActions.Resume);
                    break;
            }
        }
        if (t.Status == TaskStatuses.InReview && (t.ViewerInReviewGroup || v.FullAccess))
            a.AddRange([TaskActions.Approve, TaskActions.RequestChanges]);
        if (manager && t.Status == TaskStatuses.Done) a.Add(TaskActions.Reopen);
        if (manager && open) a.Add(TaskActions.Cancel);
        if (open && CanReassign(t, v)) a.Add(TaskActions.Reassign);
        if (open && manager) a.AddRange([TaskActions.ChangeReviewer, TaskActions.Participants, TaskActions.ChecklistEdit]);
        if (open && CanSetDeadline(t, v)) a.Add(TaskActions.ChangeDeadline);
        if (open && worker && !scheduled) a.Add(TaskActions.ChecklistTick);
        if (open && (worker || manager)) a.Add(TaskActions.ChecklistAdd);
        if (open && !t.IsSubtask && (t.AssigneeId == v.UserId || manager) && !t.ItemFinished && v.Has(Constants.Permissions.Tasks.Create)) a.Add(TaskActions.AddSubtask);
        if (CanPostUpdate(t, v) && !scheduled) a.Add(TaskActions.PostUpdate);
        if (CanComment(t)) a.Add(TaskActions.Comment);
        if (worker && t.Status != TaskStatuses.Cancelled) a.Add(TaskActions.Effort);
        if (manager && open && !scheduled && !t.IsSubtask) a.Add(TaskActions.Series);
        if (manager && t.HasActiveSeries) a.Add(TaskActions.StopSeries);
        if (CanAttach(t, v)) a.Add(TaskActions.Attach);
        if (DocumentPolicy.CanAddTo(DocumentLinkKinds.Task, t.Status, t.IsArchived, false, v)) a.Add(TaskActions.AddDocument);
        if (t.IsStandalone && TaskStatuses.IsFinished(t.Status) && v.Has(Constants.Permissions.Tasks.Archive)) a.Add(TaskActions.Archive);
        return a;
    }

    /// <summary>
    /// Board columns a card may be dropped on (02-architecture §3.3), from the allowed actions. The server still
    /// judges the move when it arrives.
    /// </summary>
    public static IReadOnlyList<string> AllowedMoves(string status, IReadOnlyList<string> actions)
    {
        var moves = new List<string>();
        void When(string action, string to)
        {
            if (actions.Contains(action) && !moves.Contains(to)) moves.Add(to);
        }
        switch (status)
        {
            case TaskStatuses.Todo:
                When(TaskActions.Start, TaskStatuses.InProgress);
                When(TaskActions.Complete, TaskStatuses.Done);
                When(TaskActions.Hold, TaskStatuses.OnHold);
                break;
            case TaskStatuses.InProgress:
                When(TaskActions.SubmitReview, TaskStatuses.InReview);
                When(TaskActions.Complete, TaskStatuses.Done);
                When(TaskActions.Hold, TaskStatuses.OnHold);
                break;
            case TaskStatuses.InReview:
                When(TaskActions.Approve, TaskStatuses.Done);
                When(TaskActions.WithdrawReview, TaskStatuses.InProgress);
                When(TaskActions.RequestChanges, TaskStatuses.InProgress);
                break;
            case TaskStatuses.OnHold:
                When(TaskActions.Resume, TaskStatuses.InProgress);
                break;
            case TaskStatuses.Done:
                When(TaskActions.Reopen, TaskStatuses.InProgress);
                break;
        }
        return moves;
    }
}
