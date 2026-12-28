using Application.DTOs.Admin;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;

namespace Application.DTOs.Correspondence;

// Feature 10 correspondence (05-api). Person fields are UserReference (avatar everywhere). Versions are xmin values.

// ── meta and list ──

public sealed record CorrespondenceMeta(
    IReadOnlyList<LabeledOption> Types, IReadOnlyList<LabeledOption> Directions, IReadOnlyList<LabeledOption> Statuses, DateOnly Today,
    DateOnly DefaultReplyDate, bool CanCreate, bool CanManage, int MaxAttachments);

public sealed record LetterListQuery(
    string? Tab = null, string? Type = null, IReadOnlyList<string>? Status = null, Guid? ResponsibleId = null, Guid? WorkItemId = null,
    DateOnly? From = null, DateOnly? To = null, bool Overdue = false, bool Archived = false, string? Q = null, string? Sort = null,
    int Page = 1, int PageSize = 25);

public sealed record LetterCounts(int Mine, int Reply, int All);

public sealed record LetterListItem(
    Guid Id, string Reference, string Type, string Direction, string Status, string Subject, string Party, DateOnly LetterDate,
    UserReference? Responsible, string Confidentiality, bool ReplyRequired, DateOnly? ReplyDueDate, bool Overdue, bool IsReply,
    string? WorkItemReference, bool IsArchived);

// ── detail ──

public sealed record LetterRef(Guid Id, string Reference, string Subject, string Type, string Direction, string Status);

/// <summary>The reply we owe on a received letter.</summary>
public sealed record LetterReplyInfo(bool Required, DateOnly? DueDate, bool Overdue, DateTime? AnsweredAtUtc);

/// <summary>Approval of a letter we send. <c>LastNote</c> is the approver's note while the letter is back in draft.</summary>
public sealed record LetterApprovalInfo(
    bool Required, UserReference? Approver, DateTime? WaitingSinceUtc, DateTime? ApprovedAtUtc, string? LastNote,
    bool ByDefault = false);

public sealed record LetterFollowUp(Guid Id, string Reference, string Title, string Status, UserReference? Assignee, DateOnly? DueDate);

public sealed record LetterArchiveInfo(DateTime AtUtc, UserReference? By, string? Reason);

public sealed record LetterDetail(
    Guid Id, string Reference, string Type, string Direction, string Status, string Subject, string Party, string? PartyReference,
    DateOnly LetterDate, string? Summary, string Confidentiality, UserReference? Responsible, UserReference? CreatedBy, DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc, WorkItemRef? WorkItem, TaskRef? Task, LetterRef? ReplyTo, IReadOnlyList<LetterRef> Replies, LetterReplyInfo Reply,
    LetterApprovalInfo Approval, DateOnly? SentOn, string? StatusReason, IReadOnlyList<LetterFollowUp> FollowUps, int AttachmentsCount,
    LetterArchiveInfo? Archived, IReadOnlyList<string> AllowedActions, uint Version);

// ── writes ──

/// <summary>Register a letter or a reply. With <c>ReplyToId</c> the work item and task must be empty: they come from the original.</summary>
public sealed record RegisterLetterRequest(
    string Type, string? Direction, string Subject, string Party, string? PartyReference, DateOnly LetterDate, string? Summary,
    Guid? ResponsibleId = null, Guid? WorkItemId = null, Guid? TaskId = null, Guid? ReplyToId = null, bool ReplyRequired = false,
    DateOnly? ReplyDueDate = null);

public sealed record RegisterLetterResponse(Guid Id, string Reference, uint Version);

public sealed record UpdateLetterRequest(
    string Subject, string Party, string? PartyReference, DateOnly LetterDate, string? Summary, uint Version);

public sealed record ReplyDeadlineRequest(bool ReplyRequired, DateOnly? ReplyDueDate, string? Reason, uint Version);

/// <summary>Reopen: a new reply date, or <c>NoReplyNeeded</c>. Exactly one of the two.</summary>
public sealed record ReopenLetterRequest(string? Reason, DateOnly? ReplyDueDate, bool NoReplyNeeded, uint Version);

public sealed record ChangeResponsibleRequest(Guid UserId, string? Reason, uint Version);

/// <summary>No approver: only for the department manager, whose letters are approved by default (feature 11, 09 §4).</summary>
public sealed record SubmitLetterRequest(Guid? ApproverId, uint Version);

public sealed record LetterDecisionRequest(string Decision, string? Note, uint Version);

/// <summary>Empty <c>SentOn</c> = today. <c>FinalAnswer</c> only matters on a reply (Q12).</summary>
public sealed record MarkSentRequest(DateOnly? SentOn, bool? FinalAnswer, uint Version);

public sealed record LinkLetterRequest(Guid WorkItemId, Guid? TaskId, bool ConfirmAddToWorkItem, uint Version);

/// <summary>
/// Follow-up task (03-design §10). Default work item: the letter's. It must be restricted, because tasks elsewhere are
/// open to everyone.
/// </summary>
public sealed record LetterFollowUpRequest(
    string? Title = null, string? Description = null, Guid? WorkItemId = null, Guid? TypeId = null,
    Guid? AssigneeId = null, DateOnly? DueDate = null, string? Priority = null, string? Complexity = null, bool RequiresReview = false,
    bool ConfirmAddToWorkItem = false);

public sealed record LetterFollowUpResponse(Guid TaskId, string TaskReference);

public sealed record LetterVersionResponse(uint Version, IReadOnlyList<UserReference> AddedToWorkItem);
