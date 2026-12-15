using System.Text.Json;
using Application.DTOs.Admin;

namespace Application.DTOs.WorkItems;

// Feature 05 work items (05-api §3). Person fields are UserReference (feature 03 D9: gender + photo version).

public sealed record LabeledOption(string Key, string NameEn, string NameAr);

public sealed record CategoryRef(Guid Id, string Code, string NameEn, string NameAr, string? Color, bool IsActive);

public sealed record WorkItemProgress(int Done, int Total);

public sealed record WorkItemListItem(
    Guid Id, string Reference, string Title, CategoryRef Category, UserReference Owner,
    string Priority, string Confidentiality, string Status, DateOnly StartDate, DateOnly DueDate, bool IsOverdue,
    WorkItemProgress? Progress, DateTime UpdatedAt, bool IsArchived);

public sealed record WorkItemPersonDto(UserReference User, string Role, bool IsAvailable, DateTime AddedAt);

public sealed record ClosureRequestDto(
    Guid Id, string Status, UserReference RequestedBy, UserReference Approver, string Outcome, string? ExceptionReason,
    DateTime RequestedAt, string? DecisionNote);

public sealed record UpdateRequestDto(Guid Id, UserReference RequestedBy, string? Message, DateTime RequestedAt);

public sealed record WorkItemArchiveInfo(DateTime ArchivedAt, UserReference? ArchivedBy, string? Reason, DateOnly DeleteAvailableFrom);

public sealed record WorkItemDetail(
    Guid Id, string Reference, uint Version, string Title, string? Description, CategoryRef Category,
    string Priority, string Confidentiality, string Status, DateOnly StartDate, DateOnly DueDate, bool IsOverdue,
    UserReference Owner, UserReference CreatedBy, DateTime CreatedAt, DateTime? UpdatedAt,
    IReadOnlyList<WorkItemPersonDto> People,
    string? StatusReason, string? Outcome, string? ExceptionReason, DateTime? ClosedAt, UserReference? ClosedBy,
    ClosureRequestDto? ClosureRequest, IReadOnlyList<UpdateRequestDto> OpenUpdateRequests,
    WorkItemArchiveInfo? Archive, string? MyRole,
    IReadOnlyList<string> AllowedActions, IReadOnlyList<string> Warnings);

public sealed record CreateWorkItemRequest(
    string Title, string? Description, Guid CategoryId, Guid OwnerId, IReadOnlyList<Guid>? MemberIds, IReadOnlyList<Guid>? ViewerIds,
    string Priority, string Confidentiality, DateOnly? StartDate, DateOnly? DueDate);

public sealed record CreateWorkItemResponse(Guid Id, string Reference, IReadOnlyList<string> Warnings);

public sealed record UpdateWorkItemRequest(
    string Title, string? Description, Guid CategoryId, string Priority, DateOnly StartDate, DateOnly DueDate, uint Version);

public sealed record VersionRequest(uint Version);

public sealed record ReasonRequest(string? Reason, uint Version);

public sealed record VersionResponse(uint Version, IReadOnlyList<string> Warnings);

public sealed record CloseWorkItemRequest(string Outcome, string? ExceptionReason, Guid? ApproverId, uint Version);

public sealed record CloseWorkItemResponse(string Status, uint Version);

public sealed record ClosureDecisionRequest(string? Note);

public sealed record TransferWorkItemRequest(Guid NewOwnerId, string Reason, uint Version);

/// <summary>Replaces members and viewers. <c>RemoveCreator</c> removes the creator's access (Q4, restricted items, reason needed).</summary>
public sealed record SetPeopleRequest(
    IReadOnlyList<Guid>? Members, IReadOnlyList<Guid>? Viewers, string? RemovalReason, bool RemoveCreator, uint Version);

public sealed record ChangeConfidentialityRequest(string Confidentiality, string? Reason, uint Version);

public sealed record ActivityItem(Guid Id, string Kind, UserReference? Actor, DateTime OccurredAt, JsonElement Data);

public sealed record UpdateItem(Guid Id, string Kind, string Body, UserReference? Author, DateTime CreatedAt);

public sealed record PostUpdateRequest(string Kind, string Body);

public sealed record RequestUpdateRequest(string? Message);

public sealed record CommentItem(
    Guid Id, UserReference? Author, string? Body, IReadOnlyList<UserReference> Mentions, DateTime CreatedAt, DateTime? EditedAt,
    bool IsDeleted, bool CanEdit, bool CanDelete);

public sealed record CommentRequest(string Body, IReadOnlyList<Guid>? MentionedUserIds);

public sealed record PersonOption(UserReference User, string? JobTitleEn, string? JobTitleAr, bool IsAvailable);

public sealed record WorkItemMeta(
    IReadOnlyList<LabeledOption> Statuses, IReadOnlyList<LabeledOption> Priorities, IReadOnlyList<LabeledOption> ConfidentialityLevels,
    IReadOnlyList<LabeledOption> UpdateKinds, string ClosureApproval, int DefaultDueDays, DateOnly Today,
    bool AttachmentsEnabled, int MaxPeople);

public sealed record WorkItemCounts(int Active, int Mine, int InReview, int OnHold, int Closed, int All, int Archived);

public sealed record WorkItemListQuery(
    string? Tab = null, string? Q = null, IReadOnlyList<Guid>? CategoryId = null, IReadOnlyList<string>? Status = null,
    IReadOnlyList<string>? Priority = null, IReadOnlyList<string>? Confidentiality = null, Guid? OwnerId = null,
    DateOnly? DueFrom = null, DateOnly? DueTo = null, bool? Overdue = null, string? Sort = null, int Page = 1, int PageSize = 25);

public sealed record MyClosureRequestItem(
    Guid Id, Guid WorkItemId, string Reference, string? Title, string Confidentiality, UserReference RequestedBy, DateTime RequestedAt,
    string Outcome);

/// <summary>Work item settings (03-design §12, 09 §7, 11 §4).</summary>
public sealed record WorkItemSettingsDto(
    string ClosureApproval, int DefaultDueDays, int RestrictedViewAuditMinutes,
    bool AttachmentsEnabled, int AttachmentMaxFileMb, int AttachmentMaxFilesPerUpload, int AttachmentItemQuotaMb,
    IReadOnlyList<string> AttachmentDisabledKinds, int AttachmentKeepRemovedDays, int DeleteAfterArchiveDays,
    DateTime? UpdatedAt, UserReference? UpdatedBy);

public sealed record UpdateWorkItemSettingsRequest(
    string ClosureApproval, int DefaultDueDays, int RestrictedViewAuditMinutes,
    bool AttachmentsEnabled, int AttachmentMaxFileMb, int AttachmentMaxFilesPerUpload, int AttachmentItemQuotaMb,
    IReadOnlyList<string>? AttachmentDisabledKinds, int AttachmentKeepRemovedDays, int DeleteAfterArchiveDays);
