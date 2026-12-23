using Domain.Services;
using Domain.Errors;

namespace Domain.Entities;

/// <summary>What a new task is made of (03-design §16). The service has already checked people and permissions.</summary>
public sealed record TaskDraft(
    string Title, string? Description, Guid TypeId, Guid? WorkItemId, Guid? ParentId, Guid? SeriesId,
    Guid? AssigneeId, bool RequiresReview, Guid? ReviewerId, IReadOnlyCollection<Guid> ParticipantIds,
    string Priority, string Complexity, DateOnly StartDate, DateOnly? DueDate, decimal? EstimatedHours,
    IReadOnlyList<string> Checklist);

/// <summary>
/// A piece of work (feature 06). Named <c>WorkTask</c> because <c>Task</c> clashes with <see cref="System.Threading.Tasks.Task"/>
/// (02-architecture A1). Lives on a work item or stands alone; its visibility is the item's (A2). State changes return
/// <see cref="Result"/>; the services add activity, notifications, pending actions and audit around them.
/// </summary>
public sealed class WorkTask
{
    private readonly List<TaskChecklistItem> _checklist = [];
    private readonly List<TaskParticipant> _participants = [];
    private readonly List<TaskReviewer> _reviewers = [];

    public Guid Id { get; private set; }
    public string Reference { get; private set; } = string.Empty;
    public int ReferenceYear { get; private set; }
    public int ReferenceNumber { get; private set; }
    public Guid? WorkItemId { get; private set; }
    public Guid? ParentId { get; private set; }
    public Guid? SeriesId { get; private set; }

    /// <summary>Feature 09: the report (and recommendation) this follow-up task came from. Cleared when the report is deleted.</summary>
    public Guid? SourceReportId { get; private set; }
    public Guid? SourceRecommendationId { get; private set; }

    /// <summary>Feature 10: the letter this follow-up task came from. Cleared when the letter is deleted with its work item.</summary>
    public Guid? SourceCorrespondenceId { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public Guid TypeId { get; private set; }
    public string Priority { get; private set; } = Priorities.Medium;
    public string Complexity { get; private set; } = TaskComplexities.Moderate;
    public string Status { get; private set; } = TaskStatuses.Todo;
    public DateTime? ReleaseAtUtc { get; private set; }
    public DateTime? ReleasedAtUtc { get; private set; }
    public Guid? AssigneeId { get; private set; }
    public Guid? AssignedById { get; private set; }
    public bool RequiresReview { get; private set; }
    public Guid? ReviewerId { get; private set; }
    public Guid? ReviewedById { get; private set; }
    public short ReworkCount { get; private set; }
    public DateOnly StartDate { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public DateOnly? OriginalDueDate { get; private set; }
    public decimal? EstimatedHours { get; private set; }
    public decimal? ActualHours { get; private set; }
    public string? StatusReason { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public Guid CreatedById { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }
    public DateTime? ArchivedAtUtc { get; private set; }
    public Guid? ArchivedById { get; private set; }
    public string? ArchiveReason { get; private set; }

    /// <summary>PostgreSQL <c>xmin</c> (A13): optimistic concurrency.</summary>
    public uint Version { get; private set; }

    public IReadOnlyList<TaskChecklistItem> Checklist => _checklist;
    public IReadOnlyList<TaskParticipant> Participants => _participants;

    /// <summary>The review group snapshot while in review (03-design §7). Empty otherwise.</summary>
    public IReadOnlyList<TaskReviewer> Reviewers => _reviewers;

    public bool IsArchived => ArchivedAtUtc is not null;
    public bool IsStandalone => WorkItemId is null;
    public bool IsSubtask => ParentId is not null;
    public bool IsScheduled => Status == TaskStatuses.Scheduled;
    public bool IsOpen => TaskStatuses.IsOpen(Status);
    public bool ChecklistComplete => _checklist.All(c => c.IsDone);

    private WorkTask() { }

    /// <param name="releaseAtUtc">Set to keep the task hidden until then (09): the task starts as <c>scheduled</c>.</param>
    public static WorkTask Create(int year, int number, TaskDraft d, Guid createdById, DateTime nowUtc, DateTime? releaseAtUtc = null)
    {
        var task = new WorkTask
        {
            Id = Guid.CreateVersion7(),
            ReferenceYear = year,
            ReferenceNumber = number,
            Reference = FormatReference(year, number),
            WorkItemId = d.WorkItemId,
            ParentId = d.ParentId,
            SeriesId = d.SeriesId,
            Title = d.Title.Trim(),
            Description = Clean(d.Description),
            TypeId = d.TypeId,
            Priority = d.Priority,
            Complexity = d.Complexity,
            Status = releaseAtUtc is null ? TaskStatuses.Todo : TaskStatuses.Scheduled,
            ReleaseAtUtc = releaseAtUtc,
            AssigneeId = d.AssigneeId,
            AssignedById = d.AssigneeId is null ? null : createdById,
            RequiresReview = d.RequiresReview,
            ReviewerId = d.ReviewerId,
            StartDate = d.StartDate,
            DueDate = d.DueDate,
            OriginalDueDate = d.DueDate,
            EstimatedHours = d.EstimatedHours,
            CreatedById = createdById,
            CreatedAtUtc = nowUtc,
        };
        short position = 0;
        foreach (var line in d.Checklist.Where(l => !string.IsNullOrWhiteSpace(l)))
            task._checklist.Add(TaskChecklistItem.Create(task.Id, position++, line));
        foreach (var userId in d.ParticipantIds.Distinct().Where(u => u != d.AssigneeId))
            task._participants.Add(TaskParticipant.Create(task.Id, userId, createdById, nowUtc));
        return task;
    }

    /// <summary>Feature 09 follow-up (RP11): set once, right after creation.</summary>
    public void LinkReport(Guid reportId, Guid recommendationId)
    {
        SourceReportId = reportId;
        SourceRecommendationId = recommendationId;
    }

    /// <summary>Feature 10 follow-up (Q17): set once, right after creation.</summary>
    public void LinkCorrespondence(Guid letterId) => SourceCorrespondenceId = letterId;

    public static string FormatReference(int year, int number) =>
        $"TSK-{year}-{number.ToString("00000", System.Globalization.CultureInfo.InvariantCulture)}";

    // ── guards ──

    /// <summary>Edits are allowed while the task is open and not archived (03-design §5).</summary>
    public Result CanChange() => IsArchived ? TaskErrors.Archived : IsOpen ? Result.Success() : TaskErrors.InvalidTransition;

    public bool IsParticipant(Guid userId) => _participants.Any(p => p.UserId == userId);

    public bool IsInReviewGroup(Guid userId) => Status == TaskStatuses.InReview && _reviewers.Any(r => r.UserId == userId);

    /// <summary>Everyone the task names: assignee, specific reviewer, participants (T4 checks these against the item).</summary>
    public IEnumerable<Guid> People()
    {
        if (AssigneeId is { } a) yield return a;
        if (ReviewerId is { } r) yield return r;
        foreach (var p in _participants) yield return p.UserId;
    }

    /// <summary>Overdue = active (to do / in progress), a due date, and the due date before today (03-design §8).</summary>
    public bool IsOverdue(DateOnly today) => TaskStatuses.IsActive(Status) && DueDate is { } due && due < today;

    // ── details ──

    public Result UpdateDetails(string title, string? description, Guid typeId, string priority, string complexity, DateOnly startDate, DateTime nowUtc)
    {
        var ok = CanChange();
        if (ok.IsFailure) return ok;
        if (DueDate is { } due && due < startDate) return TaskErrors.DueBeforeStart;
        Title = title.Trim();
        Description = Clean(description);
        TypeId = typeId;
        Priority = priority;
        Complexity = complexity;
        StartDate = startDate;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>Set, change or remove the due date (Q17). <see cref="OriginalDueDate"/> keeps the first date ever set.</summary>
    public Result SetDueDate(DateOnly? due, DateTime nowUtc)
    {
        var ok = CanChange();
        if (ok.IsFailure) return ok;
        if (due is { } d && d < StartDate) return TaskErrors.DueBeforeStart;
        DueDate = due;
        OriginalDueDate ??= due;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>Feature 08 X12: actual hours follow the logged time entries (rounded to 0.1 h; none ⇒ null).</summary>
    public void SyncLoggedHours(int minutes) =>
        ActualHours = minutes <= 0 ? null : Math.Min(Math.Round(minutes / 60m, 1, MidpointRounding.AwayFromZero), 9999.9m);

    public Result SetEffort(decimal? estimated, decimal? actual, DateTime nowUtc)
    {
        if (IsArchived) return TaskErrors.Archived;
        if (Status == TaskStatuses.Cancelled) return TaskErrors.InvalidTransition;
        if (!TaskLimits.ValidHours(estimated) || !TaskLimits.ValidHours(actual)) return TaskErrors.HoursInvalid;
        EstimatedHours = estimated;
        ActualHours = actual;
        Touch(nowUtc);
        return Result.Success();
    }

    // ── people ──

    /// <summary>Reassign or unassign (null). The new assignee leaves the participants and can't be the specific reviewer.</summary>
    public Result Assign(Guid? assigneeId, Guid by, DateTime nowUtc)
    {
        var ok = CanChange();
        if (ok.IsFailure) return ok;
        if (assigneeId is not null && assigneeId == ReviewerId) return TaskErrors.ReviewerInvalid;
        if (assigneeId is not null && IsInReviewGroup(assigneeId.Value)) return TaskErrors.ReviewerInvalid;
        AssigneeId = assigneeId;
        AssignedById = assigneeId is null ? null : by;
        _participants.RemoveAll(p => p.UserId == assigneeId);
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>Whether a review is needed and the optional specific reviewer (03-design §7).</summary>
    public Result SetReview(bool requiresReview, Guid? reviewerId, DateTime nowUtc)
    {
        var ok = CanChange();
        if (ok.IsFailure) return ok;
        if (reviewerId is not null && reviewerId == AssigneeId) return TaskErrors.ReviewerInvalid;
        if (Status == TaskStatuses.InReview && !requiresReview) return TaskErrors.InvalidTransition;
        RequiresReview = requiresReview;
        ReviewerId = requiresReview ? reviewerId : null;
        Touch(nowUtc);
        return Result.Success();
    }

    public (IReadOnlyList<Guid> Added, IReadOnlyList<Guid> Removed) SetParticipants(IReadOnlyCollection<Guid> userIds, Guid by, DateTime nowUtc)
    {
        var wanted = userIds.Distinct().Where(u => u != AssigneeId).ToHashSet();
        var removed = _participants.Where(p => !wanted.Contains(p.UserId)).Select(p => p.UserId).ToList();
        _participants.RemoveAll(p => !wanted.Contains(p.UserId));
        var added = new List<Guid>();
        foreach (var u in wanted.Where(u => _participants.All(p => p.UserId != u)))
        {
            _participants.Add(TaskParticipant.Create(Id, u, by, nowUtc));
            added.Add(u);
        }
        if (added.Count + removed.Count > 0) Touch(nowUtc);
        return (added, removed);
    }

    // ── checklist (03-design §9): row-level changes, the task row (and its version) is not touched (A13) ──

    public Result<TaskChecklistItem> AddChecklistLine(string text, DateTime nowUtc)
    {
        var ok = CanChange();
        if (ok.IsFailure) return ok.Error;
        if (_checklist.Count >= TaskLimits.MaxChecklist || !ValidLine(text)) return TaskErrors.ChecklistTooLong;
        var position = _checklist.Count == 0 ? (short)0 : (short)(_checklist.Max(c => c.Position) + 1);
        var item = TaskChecklistItem.Create(Id, position, text);
        _checklist.Add(item);
        return item;
    }

    public Result<TaskChecklistItem> EditChecklistLine(Guid itemId, string text, DateTime nowUtc)
    {
        var ok = CanChange();
        if (ok.IsFailure) return ok.Error;
        var item = _checklist.FirstOrDefault(c => c.Id == itemId);
        if (item is null) return TaskErrors.ChecklistItemNotFound;
        if (!ValidLine(text)) return TaskErrors.ChecklistTooLong;
        item.Rename(text);
        return item;
    }

    public Result<TaskChecklistItem> TickChecklistLine(Guid itemId, bool done, Guid by, DateTime nowUtc)
    {
        var ok = CanChange();
        if (ok.IsFailure) return ok.Error;
        var item = _checklist.FirstOrDefault(c => c.Id == itemId);
        if (item is null) return TaskErrors.ChecklistItemNotFound;
        item.Tick(done, by, nowUtc);
        return item;
    }

    public Result<TaskChecklistItem> RemoveChecklistLine(Guid itemId, DateTime nowUtc)
    {
        var ok = CanChange();
        if (ok.IsFailure) return ok.Error;
        var item = _checklist.FirstOrDefault(c => c.Id == itemId);
        if (item is null) return TaskErrors.ChecklistItemNotFound;
        _checklist.Remove(item);
        return item;
    }

    public Result ReorderChecklist(IReadOnlyList<Guid> itemIds, DateTime nowUtc)
    {
        var ok = CanChange();
        if (ok.IsFailure) return ok;
        if (itemIds.Count != _checklist.Count || itemIds.Distinct().Count() != itemIds.Count || itemIds.Any(id => _checklist.All(c => c.Id != id)))
            return TaskErrors.ChecklistItemNotFound;
        for (short i = 0; i < itemIds.Count; i++)
            _checklist.First(c => c.Id == itemIds[i]).MoveTo(i);
        return Result.Success();
    }

    // ── lifecycle (03-design §5, 09 §3) ──

    /// <summary>Scheduled → to do (09 SC5). The service checks SC9 / SC10 first.</summary>
    public Result Release(DateTime nowUtc)
    {
        if (IsArchived) return TaskErrors.Archived;
        if (Status != TaskStatuses.Scheduled) return TaskErrors.InvalidTransition;
        Status = TaskStatuses.Todo;
        ReleasedAtUtc = nowUtc;
        ReleaseAtUtc = null;
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>New release time after the start date or the working time changed.</summary>
    public void Reschedule(DateTime releaseAtUtc)
    {
        if (Status == TaskStatuses.Scheduled) ReleaseAtUtc = releaseAtUtc;
    }

    public Result Start(DateTime nowUtc)
    {
        if (AssigneeId is null) return TaskErrors.AssigneeRequired;
        return Move([TaskStatuses.Todo], TaskStatuses.InProgress, null, nowUtc);
    }

    public Result Complete(decimal? actualHours, bool hasOpenSubtasks, DateTime nowUtc, bool withoutReview = false)
    {
        if (IsArchived) return TaskErrors.Archived;
        if (Status is not (TaskStatuses.Todo or TaskStatuses.InProgress)) return TaskErrors.InvalidTransition;
        if (RequiresReview && !withoutReview) return TaskErrors.ReviewRequired;
        if (!ChecklistComplete) return TaskErrors.ChecklistIncomplete;
        if (hasOpenSubtasks) return TaskErrors.OpenSubtasks;
        if (!TaskLimits.ValidHours(actualHours)) return TaskErrors.HoursInvalid;
        if (actualHours is not null) ActualHours = actualHours;
        Finish(nowUtc);
        return Result.Success();
    }

    /// <summary>In progress → in review with the group snapshot (03-design §7). The group must not be empty.</summary>
    public Result SubmitForReview(IReadOnlyCollection<(Guid UserId, string Source)> group, DateTime nowUtc)
    {
        if (IsArchived) return TaskErrors.Archived;
        if (Status != TaskStatuses.InProgress) return TaskErrors.InvalidTransition;
        if (!RequiresReview) return TaskErrors.ReviewNotRequired;
        if (!ChecklistComplete) return TaskErrors.ChecklistIncomplete;
        var members = group.Where(g => g.UserId != AssigneeId).DistinctBy(g => g.UserId).ToList();
        if (members.Count == 0) return TaskErrors.ReviewerRequired;
        _reviewers.Clear();
        foreach (var (userId, source) in members)
            _reviewers.Add(TaskReviewer.Create(Id, userId, source, nowUtc));
        Status = TaskStatuses.InReview;
        StatusReason = null;
        ReviewedById = null;
        Touch(nowUtc);
        return Result.Success();
    }

    public Result WithdrawReview(DateTime nowUtc)
    {
        var moved = Move([TaskStatuses.InReview], TaskStatuses.InProgress, null, nowUtc);
        if (moved.IsSuccess) _reviewers.Clear();
        return moved;
    }

    /// <summary>Approve (→ done) or ask for changes (→ in progress, rework +1). Any one member decides (Q13).</summary>
    public Result Decide(string decision, string? note, Guid by, bool hasOpenSubtasks, DateTime nowUtc, bool anyDecider = false)
    {
        if (IsArchived) return TaskErrors.Archived;
        if (Status != TaskStatuses.InReview) return TaskErrors.ReviewAlreadyDecided;
        if (!anyDecider && _reviewers.All(r => r.UserId != by)) return TaskErrors.NotReviewer;
        if (decision == ReviewDecisions.Approve)
        {
            if (hasOpenSubtasks) return TaskErrors.OpenSubtasks;
            StatusReason = Clean(note);
            Finish(nowUtc);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(note) || note.Trim().Length < TaskLimits.ReasonMin || note.Trim().Length > TaskLimits.ReasonMax)
                return TaskErrors.NoteRequired;
            Status = TaskStatuses.InProgress;
            StatusReason = note.Trim();
            ReworkCount++;
        }
        ReviewedById = by;
        _reviewers.Clear();
        Touch(nowUtc);
        return Result.Success();
    }

    /// <summary>The specific reviewer changed while in review: old one leaves the group, new one joins.</summary>
    public void ReplaceChosenReviewer(Guid? oldReviewer, Guid? newReviewer, DateTime nowUtc)
    {
        if (Status != TaskStatuses.InReview) return;
        if (oldReviewer is { } o)
            _reviewers.RemoveAll(r => r.UserId == o && r.Source == TaskReviewerSources.Chosen);
        if (newReviewer is { } n && _reviewers.All(r => r.UserId != n))
            _reviewers.Add(TaskReviewer.Create(Id, n, TaskReviewerSources.Chosen, nowUtc));
    }

    /// <summary>A person lost access to the item: they leave an open review group (03-design §7).</summary>
    public bool RemoveFromReviewGroup(Guid userId) => _reviewers.RemoveAll(r => r.UserId == userId) > 0;

    public Result Hold(string reason, DateTime nowUtc) =>
        Move([TaskStatuses.Todo, TaskStatuses.InProgress], TaskStatuses.OnHold, reason, nowUtc);

    public Result Resume(DateTime nowUtc) => Move([TaskStatuses.OnHold], TaskStatuses.InProgress, null, nowUtc);

    public Result Reopen(string reason, DateTime nowUtc)
    {
        var moved = Move([TaskStatuses.Done], TaskStatuses.InProgress, reason, nowUtc);
        if (moved.IsSuccess) CompletedAtUtc = null;
        return moved;
    }

    public Result Cancel(string reason, DateTime nowUtc)
    {
        var moved = Move([TaskStatuses.Scheduled, TaskStatuses.Todo, TaskStatuses.InProgress, TaskStatuses.InReview, TaskStatuses.OnHold],
            TaskStatuses.Cancelled, reason, nowUtc);
        if (moved.IsSuccess)
        {
            _reviewers.Clear();
            ReleaseAtUtc = null;
        }
        return moved;
    }

    private void Finish(DateTime nowUtc)
    {
        Status = TaskStatuses.Done;
        CompletedAtUtc = nowUtc;
        Touch(nowUtc);
    }

    private Result Move(string[] from, string to, string? reason, DateTime nowUtc)
    {
        if (IsArchived) return TaskErrors.Archived;
        if (!from.Contains(Status)) return TaskErrors.InvalidTransition;
        Status = to;
        StatusReason = Clean(reason);
        Touch(nowUtc);
        return Result.Success();
    }

    // ── series ──

    public void LinkSeries(Guid? seriesId) => SeriesId = seriesId;

    // ── archive (standalone only, 03-design §17) ──

    public Result Archive(string reason, Guid by, DateTime nowUtc)
    {
        if (IsArchived) return TaskErrors.Archived;
        if (!IsStandalone || !TaskStatuses.IsFinished(Status)) return TaskErrors.ArchiveNotAllowed;
        ArchivedAtUtc = nowUtc;
        ArchivedById = by;
        ArchiveReason = reason.Trim();
        Touch(nowUtc);
        return Result.Success();
    }

    public Result Unarchive(DateTime nowUtc)
    {
        if (!IsArchived) return TaskErrors.NotArchived;
        ArchivedAtUtc = null;
        ArchivedById = null;
        ArchiveReason = null;
        Touch(nowUtc);
        return Result.Success();
    }

    public DateOnly? DeleteAvailableFrom(int daysAfterArchive) =>
        ArchivedAtUtc is { } at ? DateOnly.FromDateTime(at.AddDays(daysAfterArchive)) : null;

    private void Touch(DateTime nowUtc) => UpdatedAtUtc = nowUtc;

    private static bool ValidLine(string? text) => !string.IsNullOrWhiteSpace(text) && text.Trim().Length <= TaskLimits.ChecklistTextMax;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed class TaskChecklistItem
{
    public Guid Id { get; private set; }
    public Guid TaskId { get; private set; }
    public short Position { get; private set; }
    public string Text { get; private set; } = string.Empty;
    public bool IsDone { get; private set; }
    public Guid? DoneById { get; private set; }
    public DateTime? DoneAtUtc { get; private set; }

    private TaskChecklistItem() { }

    public static TaskChecklistItem Create(Guid taskId, short position, string text) => new()
    {
        Id = Guid.CreateVersion7(), TaskId = taskId, Position = position, Text = text.Trim(),
    };

    internal void Rename(string text) => Text = text.Trim();

    internal void MoveTo(short position) => Position = position;

    internal void Tick(bool done, Guid by, DateTime nowUtc)
    {
        IsDone = done;
        DoneById = done ? by : null;
        DoneAtUtc = done ? nowUtc : null;
    }
}

public sealed class TaskParticipant
{
    public Guid TaskId { get; private set; }
    public Guid UserId { get; private set; }
    public Guid AddedById { get; private set; }
    public DateTime AddedAtUtc { get; private set; }

    private TaskParticipant() { }

    public static TaskParticipant Create(Guid taskId, Guid userId, Guid addedById, DateTime nowUtc) => new()
    {
        TaskId = taskId, UserId = userId, AddedById = addedById, AddedAtUtc = nowUtc,
    };
}

/// <summary>A member of a task's review group while it is in review (03-design §7, owner answer Q13).</summary>
public sealed class TaskReviewer
{
    public Guid TaskId { get; private set; }
    public Guid UserId { get; private set; }
    public string Source { get; private set; } = TaskReviewerSources.ItemSupervisor;
    public DateTime AddedAtUtc { get; private set; }

    private TaskReviewer() { }

    public static TaskReviewer Create(Guid taskId, Guid userId, string source, DateTime nowUtc) => new()
    {
        TaskId = taskId, UserId = userId, Source = source, AddedAtUtc = nowUtc,
    };
}

/// <summary>One line of a task's history. <see cref="ActorId"/> null = the system (job, work item hook).</summary>
public sealed class TaskActivity
{
    public Guid Id { get; private set; }
    public Guid TaskId { get; private set; }
    public string Kind { get; private set; } = string.Empty;
    public Guid? ActorId { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
    public string Data { get; private set; } = "{}";

    private TaskActivity() { }

    public static TaskActivity Create(Guid taskId, string kind, Guid? actorId, string dataJson, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(), TaskId = taskId, Kind = kind, ActorId = actorId, Data = dataJson, OccurredAtUtc = nowUtc,
    };
}

public sealed class TaskUpdate
{
    public Guid Id { get; private set; }
    public Guid TaskId { get; private set; }
    public string Kind { get; private set; } = WorkItemUpdateKinds.Update;
    public string Body { get; private set; } = string.Empty;
    public Guid AuthorId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private TaskUpdate() { }

    public static TaskUpdate Create(Guid taskId, string kind, string body, Guid authorId, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(), TaskId = taskId, Kind = kind, Body = body.Trim(), AuthorId = authorId, CreatedAtUtc = nowUtc,
    };
}

/// <summary>A comment on a task. Deleting keeps a "comment deleted" line (F05 Q14).</summary>
public sealed class TaskComment
{
    public Guid Id { get; private set; }
    public Guid TaskId { get; private set; }
    public Guid AuthorId { get; private set; }
    public string? Body { get; private set; }
    public Guid[] MentionedUserIds { get; private set; } = [];
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? EditedAtUtc { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }

    public bool IsDeleted => DeletedAtUtc is not null;

    private TaskComment() { }

    public static TaskComment Create(Guid taskId, Guid authorId, string body, IEnumerable<Guid> mentions, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(), TaskId = taskId, AuthorId = authorId, Body = body.Trim(),
        MentionedUserIds = [.. mentions.Distinct()], CreatedAtUtc = nowUtc,
    };

    public void Edit(string body, IEnumerable<Guid> mentions, DateTime nowUtc)
    {
        Body = body.Trim();
        MentionedUserIds = [.. mentions.Distinct()];
        EditedAtUtc = nowUtc;
    }

    public void Delete(DateTime nowUtc)
    {
        Body = null;
        MentionedUserIds = [];
        DeletedAtUtc = nowUtc;
    }
}

/// <summary>The template a repeating task copies into each new occurrence (03-design §10).</summary>
public sealed record TaskTemplate(
    string Title, string? Description, Guid TypeId, Guid? AssigneeId, Guid? ReviewerId, bool RequiresReview,
    string Priority, string Complexity, decimal? EstimatedHours, IReadOnlyList<string> Checklist, IReadOnlyList<Guid> ParticipantIds,
    int DurationDays);

/// <summary>A repeating task (03-design §10): the rule, the template and the next due date. Occurrences are real tasks.</summary>
public sealed class TaskSeries
{
    public Guid Id { get; private set; }
    public Guid? WorkItemId { get; private set; }
    public string Frequency { get; private set; } = RecurrenceFrequencies.Weekly;
    public short DayValue { get; private set; }
    public DateOnly NextDueDate { get; private set; }
    public DateOnly? EndsOn { get; private set; }
    public string Template { get; private set; } = "{}";
    public bool Active { get; private set; } = true;
    public string? StoppedReason { get; private set; }
    public Guid CreatedById { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    private TaskSeries() { }

    /// <param name="firstDue">The due date of the task that starts the series; the next occurrence is the first match after it.</param>
    public static TaskSeries Create(Guid? workItemId, string frequency, int day, DateOnly firstDue, DateOnly? endsOn, string templateJson,
        Guid createdById, DateTime nowUtc)
    {
        var series = new TaskSeries
        {
            Id = Guid.CreateVersion7(), WorkItemId = workItemId, Frequency = frequency, DayValue = (short)day,
            NextDueDate = Recurrence.Next(frequency, day, firstDue), EndsOn = endsOn, Template = templateJson,
            CreatedById = createdById, CreatedAtUtc = nowUtc,
        };
        if (endsOn is { } end && series.NextDueDate > end)
            series.Stop(TaskSeriesStopReasons.Ended, nowUtc);
        return series;
    }

    public bool IsDue(DateOnly today, int leadDays) => Active && NextDueDate.AddDays(-leadDays) <= today;

    /// <summary>Moves to the next occurrence; stops when past the end date.</summary>
    public void Advance(DateTime nowUtc)
    {
        NextDueDate = Recurrence.Next(Frequency, DayValue, NextDueDate);
        UpdatedAtUtc = nowUtc;
        if (EndsOn is { } end && NextDueDate > end)
            Stop(TaskSeriesStopReasons.Ended, nowUtc);
    }

    /// <summary>"Edit series": future occurrences only (03-design §10).</summary>
    public void Change(string frequency, int day, DateOnly lastDue, DateOnly? endsOn, string? templateJson, DateTime nowUtc)
    {
        Frequency = frequency;
        DayValue = (short)day;
        EndsOn = endsOn;
        NextDueDate = Recurrence.Next(frequency, day, lastDue);
        if (templateJson is not null) Template = templateJson;
        Active = true;
        StoppedReason = null;
        UpdatedAtUtc = nowUtc;
        if (EndsOn is { } end && NextDueDate > end)
            Stop(TaskSeriesStopReasons.Ended, nowUtc);
    }

    public bool Stop(string reason, DateTime nowUtc)
    {
        if (!Active) return false;
        Active = false;
        StoppedReason = reason;
        UpdatedAtUtc = nowUtc;
        return true;
    }
}

/// <summary>The single task settings row (03-design §20).</summary>
public sealed class TaskSettings
{
    public const int SingletonId = 1;

    public int Id { get; private set; } = SingletonId;
    public short DueSoonWorkingDays { get; private set; } = 2;
    public short BoardDoneDays { get; private set; } = 14;
    public short RecurrenceLeadDays { get; private set; } = 7;
    public bool DefaultRequiresReview { get; private set; }
    public Guid? UpdatedById { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    public static TaskSettings Default() => new();

    public static bool InRange(int dueSoon, int boardDone, int lead) =>
        dueSoon is >= 0 and <= 10 && boardDone is >= 1 and <= 90 && lead is >= 1 and <= 60;

    public void Update(int dueSoon, int boardDone, int lead, bool defaultRequiresReview, Guid by, DateTime nowUtc)
    {
        DueSoonWorkingDays = (short)dueSoon;
        BoardDoneDays = (short)boardDone;
        RecurrenceLeadDays = (short)lead;
        DefaultRequiresReview = defaultRequiresReview;
        UpdatedById = by;
        UpdatedAtUtc = nowUtc;
    }
}

/// <summary>A due-soon / overdue notice already sent for one due date (T16): sent once, restart-safe.</summary>
public sealed class TaskDeadlineNotice
{
    public const string DueSoon = "due_soon";
    public const string Overdue = "overdue";

    public Guid TaskId { get; private set; }
    public string Step { get; private set; } = DueSoon;
    public DateOnly DueDate { get; private set; }
    public DateTime SentAtUtc { get; private set; }

    private TaskDeadlineNotice() { }

    public static TaskDeadlineNotice Create(Guid taskId, string step, DateOnly dueDate, DateTime nowUtc) => new()
    {
        TaskId = taskId, Step = step, DueDate = dueDate, SentAtUtc = nowUtc,
    };
}

/// <summary>A file on a task (10). Same columns as <see cref="WorkItemAttachment"/>.</summary>
public sealed class TaskAttachment
{
    public Guid Id { get; private set; }
    public Guid TaskId { get; private set; }
    public string OriginalName { get; private set; } = string.Empty;
    public string Extension { get; private set; } = string.Empty;
    public string Kind { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public long SizeBytes { get; private set; }
    public string Sha256 { get; private set; } = string.Empty;
    public string StorageKey { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public string ScanStatus { get; private set; } = WorkItemAttachment.ScanClean;
    public string? ScanEngine { get; private set; }
    public DateTime? ScannedAtUtc { get; private set; }
    public Guid UploadedById { get; private set; }
    public DateTime UploadedAtUtc { get; private set; }
    public DateTime? RemovedAtUtc { get; private set; }
    public Guid? RemovedById { get; private set; }
    public string? RemovalReason { get; private set; }
    public DateTime? PurgedAtUtc { get; private set; }

    public bool IsRemoved => RemovedAtUtc is not null;

    private TaskAttachment() { }

    public static TaskAttachment Create(Guid id, Guid taskId, string originalName, string extension, string kind, string contentType, long size,
        string sha256, string storageKey, string? description, string scanStatus, string? scanEngine, Guid uploadedById, DateTime nowUtc) => new()
    {
        Id = id, TaskId = taskId, OriginalName = originalName, Extension = extension, Kind = kind, ContentType = contentType,
        SizeBytes = size, Sha256 = sha256, StorageKey = storageKey,
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
        ScanStatus = scanStatus, ScanEngine = scanEngine, ScannedAtUtc = scanStatus == WorkItemAttachment.ScanClean ? nowUtc : null,
        UploadedById = uploadedById, UploadedAtUtc = nowUtc,
    };

    public void Rename(string? name, string? description, bool changeDescription)
    {
        if (name is not null) OriginalName = name;
        if (changeDescription) Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
    }

    public void Remove(Guid by, string reason, DateTime nowUtc)
    {
        RemovedAtUtc = nowUtc;
        RemovedById = by;
        RemovalReason = reason.Trim();
    }

    public void Restore()
    {
        RemovedAtUtc = null;
        RemovedById = null;
        RemovalReason = null;
    }

    public void MarkPurged(DateTime nowUtc) => PurgedAtUtc = nowUtc;

    public void MarkScanned(string engine, DateTime nowUtc)
    {
        ScanStatus = WorkItemAttachment.ScanClean;
        ScanEngine = engine;
        ScannedAtUtc = nowUtc;
    }
}
