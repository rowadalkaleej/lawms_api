using Application.DTOs.Admin;
using Application.DTOs.WorkItems;

namespace Application.DTOs.Tasks;

// Feature 06 tasks, board and calendar (05-api §1–§5, 09 §7, 10 §4). Person fields are UserReference (avatar everywhere).

/// <summary>The work item a task or event belongs to. <c>Title</c> is null when the viewer may not see it (never happens for visible tasks).</summary>
public sealed record WorkItemRef(Guid Id, string Reference, string? Title, string Confidentiality, string Status);

public sealed record TaskRef(Guid Id, string Reference, string Title, string Status);

public sealed record ChecklistProgress(int Done, int Total);

public sealed record ChecklistItemDto(Guid Id, int Position, string Text, bool Done, UserReference? DoneBy, DateTime? DoneAt);

public sealed record SeriesInfo(Guid Id, string Frequency, int DayValue, DateOnly NextDueDate, DateOnly? EndsOn, bool Active, string? StoppedReason);

public sealed record TaskListItem(
    Guid Id, string Reference, string Title, string Status, string Priority, string Complexity, CategoryRef Type, WorkItemRef? WorkItem,
    string Confidentiality, UserReference? Assignee, UserReference? Reviewer, bool RequiresReview, DateOnly StartDate, DateOnly? DueDate,
    bool Overdue, DateTime? CompletedAt, bool IsSubtask, int OpenSubtasks, ChecklistProgress Checklist, bool Recurring,
    DateTime? ReleaseAt, bool IsArchived, uint Version);

/// <param name="Documents">Documents that go with the task and its subtasks when it is deleted (feature 11), counting those the caller can open.</param>
public sealed record TaskArchiveInfo(DateTime ArchivedAt, UserReference? ArchivedBy, string? Reason, DateOnly DeleteAvailableFrom, int Documents = 0);

public sealed record TaskDetail(
    Guid Id, string Reference, string Title, string? Description, string Status, string Priority, string Complexity, CategoryRef Type,
    WorkItemRef? WorkItem, string Confidentiality, TaskRef? Parent, UserReference? Assignee, UserReference? AssignedBy,
    UserReference? Reviewer, IReadOnlyList<UserReference> ReviewGroup, UserReference? ReviewedBy, bool RequiresReview, int ReworkCount,
    IReadOnlyList<UserReference> Participants, DateOnly StartDate, DateOnly? DueDate, DateOnly? OriginalDueDate, bool Overdue,
    decimal? EstimatedHours, decimal? ActualHours, string? StatusReason, DateTime? CompletedAt, UserReference CreatedBy, DateTime CreatedAt,
    DateTime? UpdatedAt, IReadOnlyList<ChecklistItemDto> Checklist, IReadOnlyList<TaskListItem> Subtasks, SeriesInfo? Series,
    DateTime? ReleaseAt, DateTime? ReleasedAt, int AttachmentCount, int CommentCount, TaskArchiveInfo? Archive,
    IReadOnlyList<string> AllowedActions, IReadOnlyList<string> Warnings, uint Version)
{
    /// <summary>Feature 09: the report this follow-up task came from, when the viewer can see that report.</summary>
    public TaskSourceReport? SourceReport { get; init; }

    /// <summary>Feature 10: the letter this follow-up task came from, when the caller may see it.</summary>
    public TaskSourceCorrespondence? SourceCorrespondence { get; init; }
}

/// <summary>Feature 09 (05-api §3): report and recommendation number a follow-up task came from.</summary>
public sealed record TaskSourceCorrespondence(Guid Id, string Reference, string Subject);

public sealed record TaskSourceReport(Guid Id, string Reference, string Title, int? RecommendationNumber);

public sealed record RecurrenceRequest(string Frequency, int DayValue, DateOnly? EndsOn);

public sealed record CreateTaskRequest(
    string Title, string? Description, Guid TypeId, Guid? WorkItemId, Guid? ParentId, Guid? AssigneeId, bool RequiresReview,
    Guid? ReviewerId, IReadOnlyList<Guid>? ParticipantIds, string Priority, string Complexity, DateOnly? StartDate, DateOnly? DueDate,
    decimal? EstimatedHours, IReadOnlyList<string>? Checklist, RecurrenceRequest? Recurrence, bool KeepHiddenUntilStart,
    bool ConfirmAddToWorkItem);

public sealed record CreateTaskResponse(
    Guid Id, string Reference, uint Version, IReadOnlyList<UserReference> AddedToWorkItem, IReadOnlyList<string> Warnings);

public sealed record UpdateTaskRequest(
    string Title, string? Description, Guid TypeId, string Priority, string Complexity, DateOnly StartDate, uint Version);

public sealed record TaskVersionResponse(uint Version, IReadOnlyList<UserReference> AddedToWorkItem, IReadOnlyList<string> Warnings);

public sealed record CompleteTaskRequest(decimal? ActualHours, uint Version);

public sealed record SubmitReviewRequest(Guid? ReviewerId, string? Note, uint Version, bool ConfirmAddToWorkItem = false);

public sealed record ReviewDecisionRequest(string Decision, string? Note, uint Version);

public sealed record AssignTaskRequest(Guid? AssigneeId, string? Reason, uint Version, bool ConfirmAddToWorkItem = false);

public sealed record SetReviewerRequest(bool RequiresReview, Guid? ReviewerId, uint Version, bool ConfirmAddToWorkItem = false);

/// <summary><c>DueDate</c> null removes the date; a reason is needed unless setting the first date (Q17).</summary>
public sealed record DeadlineRequest(DateOnly? DueDate, string? Reason, uint Version);

public sealed record ParticipantsRequest(IReadOnlyList<Guid>? UserIds, uint Version, bool ConfirmAddToWorkItem = false);

public sealed record EffortRequest(decimal? EstimatedHours, decimal? ActualHours, uint Version);

public sealed record ChecklistAddRequest(string Text);

public sealed record ChecklistUpdateRequest(string? Text, bool? Done);

public sealed record ChecklistOrderRequest(IReadOnlyList<Guid> ItemIds);

public sealed record SeriesRequest(string Frequency, int DayValue, DateOnly? EndsOn, bool ApplyTemplateFromThisTask);

public sealed record SeriesResponse(Guid SeriesId, DateOnly NextDueDate);

public sealed record TaskReviewersDto(IReadOnlyList<PersonOption> Automatic, IReadOnlyList<PersonOption> Candidates);

public sealed record DeleteTaskRequest(string? Reason, string? ConfirmReference, string? Password, string? KpiHistory = null);

public sealed record TaskMeta(
    IReadOnlyList<LabeledOption> Statuses, IReadOnlyList<LabeledOption> Priorities, IReadOnlyList<LabeledOption> Complexities,
    IReadOnlyList<LabeledOption> UpdateKinds, IReadOnlyList<LabeledOption> RecurrenceOptions, IReadOnlyList<LabeledOption> EventTypes,
    IReadOnlyList<CategoryRef> Types, bool DefaultRequiresReview, int BoardDoneDays, DateOnly Today, bool CanReadAll, bool CanAssign,
    bool CanCreate, bool CanArchive, bool CanDelete, bool AttachmentsEnabled, int MaxParticipants, int MaxChecklist);

public sealed record TaskCounts(int Mine, int Created, int Review, int MyItems, int Participating, int Overdue, int? Unassigned,
    int? Scheduled, int? All);

/// <param name="CategoryId">Category of the task's work item; standalone tasks have none and do not match.</param>
/// <param name="Overdue">Active tasks past their due date, like the <c>overdue</c> scope but for everyone in the chosen scope.</param>
/// <param name="Unassigned">Tasks without an assignee, in any status.</param>
/// <param name="DueWithin">Active tasks due from today up to this many days ahead (included).</param>
/// <param name="CompletedFrom">First completion day, in the working time zone, like the dashboard's period. A completion period also finds
/// tasks finished long ago, without <paramref name="IncludeOldDone"/>.</param>
/// <param name="CompletedTo">Last completion day (included).</param>
public sealed record TaskListQuery(
    string? Scope = null, IReadOnlyList<string>? Status = null, IReadOnlyList<string>? Priority = null, IReadOnlyList<Guid>? TypeId = null,
    IReadOnlyList<string>? Complexity = null, string? AssigneeId = null, string? WorkItemId = null, DateOnly? DueFrom = null,
    DateOnly? DueTo = null, bool? NoDueDate = null, string? Q = null, string? GroupBy = null, string? Sort = null,
    bool IncludeOldDone = false, bool Archived = false, int Page = 1, int PageSize = 25, IReadOnlyList<Guid>? CategoryId = null,
    bool? Overdue = null, bool? Unassigned = null, int? DueWithin = null, DateOnly? CompletedFrom = null, DateOnly? CompletedTo = null);

public sealed record TaskBoardQuery(
    string? Scope = null, string? AssigneeId = null, string? WorkItemId = null, IReadOnlyList<string>? Priority = null,
    IReadOnlyList<Guid>? TypeId = null, string? Q = null, bool ShowOnHold = false, int PerColumn = 50, string? Column = null, int After = 0);

public sealed record TaskCard(
    Guid Id, string Reference, string Title, uint Version, string Status, string Priority, string Complexity, WorkItemRef? WorkItem,
    UserReference? Assignee, bool RequiresReview, DateOnly? DueDate, bool Overdue, ChecklistProgress Checklist, int Subtasks, int Comments,
    int Attachments, bool Recurring, bool IsSubtask, IReadOnlyList<string> AllowedMoves);

public sealed record BoardColumn(string Status, int Total, IReadOnlyList<TaskCard> Cards, bool HasMore, DateOnly? Since);

public sealed record TaskBoard(IReadOnlyList<BoardColumn> Columns);

public sealed record TaskSettingsDto(
    int DueSoonWorkingDays, int BoardDoneDays, int RecurrenceLeadDays, bool DefaultRequiresReview, DateTime? UpdatedAt, UserReference? UpdatedBy);

public sealed record UpdateTaskSettingsRequest(int DueSoonWorkingDays, int BoardDoneDays, int RecurrenceLeadDays, bool DefaultRequiresReview);

/// <summary>Task numbers shown on a work item (05-api §1.3).</summary>
public sealed record WorkItemTaskCounts(int Open, int Overdue, int Done, int Total);

// ── calendar (05-api §1.2, §4) ──

public sealed record CalendarQuery(DateOnly From, DateOnly To, string? Scope = null, IReadOnlyList<string>? Kinds = null, Guid? WorkItemId = null);

public sealed record CalendarEntry(
    string Kind, Guid Id, string? Reference, string Title, DateOnly Date, TimeOnly? Start, TimeOnly? End, string? Priority, string? Status,
    bool Overdue, string Confidentiality, string? Link, string? Type = null, string? Verification = null, bool Recurring = false,
    bool Cancelled = false, string? WorkItemReference = null, bool Scheduled = false);

public sealed record NonWorkingEntry(DateOnly Date, bool Weekend, string? LabelEn, string? LabelAr);

public sealed record CalendarRange(DateOnly From, DateOnly To, IReadOnlyList<CalendarEntry> Entries, IReadOnlyList<NonWorkingEntry> NonWorking);

public sealed record CalendarEventDetail(
    Guid Id, string Type, string Title, DateOnly Date, TimeOnly? Start, TimeOnly? End, WorkItemRef? WorkItem,
    IReadOnlyList<UserReference> Invitees, string? LocationNote, string? SourceNote, UserReference? Verifier, string? Verification,
    DateTime? VerifiedAt, string? VerificationNote, string? Frequency, int? DayValue, DateOnly? RepeatUntil, string Status,
    string? CancelReason, UserReference CreatedBy, DateTime CreatedAt, IReadOnlyList<string> AllowedActions, uint Version);

public sealed record CreateEventRequest(
    string Type, string Title, DateOnly Date, TimeOnly? Start, TimeOnly? End, Guid? WorkItemId, IReadOnlyList<Guid>? InviteeIds,
    string? LocationNote, string? SourceNote, Guid? VerifierId, RecurrenceRequest? Recurrence, bool ConfirmAddToWorkItem = false);

public sealed record UpdateEventRequest(
    string Title, DateOnly Date, TimeOnly? Start, TimeOnly? End, IReadOnlyList<Guid>? InviteeIds, string? LocationNote, string? SourceNote,
    Guid? VerifierId, RecurrenceRequest? Recurrence, uint Version, bool ConfirmAddToWorkItem = false);

public sealed record CreateEventResponse(Guid Id, uint Version, IReadOnlyList<UserReference> AddedToWorkItem);

public sealed record UpdateEventResponse(uint Version, bool VerificationReset, IReadOnlyList<UserReference> AddedToWorkItem);

public sealed record VerifyEventRequest(string Decision, string? Note, uint Version);
