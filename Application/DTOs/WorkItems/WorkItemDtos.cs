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

/// <param name="Documents">Documents that go with the item when it is deleted (feature 11), counting those the caller can open.</param>
public sealed record WorkItemArchiveInfo(DateTime ArchivedAt, UserReference? ArchivedBy, string? Reason, DateOnly DeleteAvailableFrom, int Documents = 0);

public sealed record WorkItemDetail(
    Guid Id, string Reference, uint Version, string Title, string? Description, CategoryRef Category,
    string Priority, string Confidentiality, string Status, DateOnly StartDate, DateOnly DueDate, bool IsOverdue,
    UserReference Owner, UserReference CreatedBy, DateTime CreatedAt, DateTime? UpdatedAt,
    IReadOnlyList<WorkItemPersonDto> People,
    string? StatusReason, string? Outcome, string? ExceptionReason, DateTime? ClosedAt, UserReference? ClosedBy,
    ClosureRequestDto? ClosureRequest, IReadOnlyList<UpdateRequestDto> OpenUpdateRequests,
    WorkItemArchiveInfo? Archive, string? MyRole,
    IReadOnlyList<string> AllowedActions, IReadOnlyList<string> Warnings,
    Application.DTOs.Tasks.WorkItemTaskCounts? TaskCounts = null);

public sealed record CreateWorkItemRequest(
    string Title, string? Description, Guid CategoryId, Guid OwnerId, IReadOnlyList<Guid>? MemberIds, IReadOnlyList<Guid>? ViewerIds,
    string Priority, string Confidentiality, DateOnly? StartDate, DateOnly? DueDate, bool OnlyMe = false);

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

/// <summary>Making an item restricted needs people: the ones it has, <c>MemberIds</c>, or <c>OnlyMe</c> (feature 11, 09 RR1).</summary>
public sealed record ChangeConfidentialityRequest(string Confidentiality, string? Reason, uint Version, IReadOnlyList<Guid>? MemberIds = null,
    bool OnlyMe = false);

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

/// <param name="ClosedFrom">First closing day, in the working time zone, like the dashboard's period; items never closed do not match.</param>
/// <param name="ClosedTo">Last closing day (included).</param>
public sealed record WorkItemListQuery(
    string? Tab = null, string? Q = null, IReadOnlyList<Guid>? CategoryId = null, IReadOnlyList<string>? Status = null,
    IReadOnlyList<string>? Priority = null, IReadOnlyList<string>? Confidentiality = null, Guid? OwnerId = null,
    DateOnly? DueFrom = null, DateOnly? DueTo = null, DateOnly? ClosedFrom = null, DateOnly? ClosedTo = null, bool? Overdue = null,
    string? Sort = null, int Page = 1, int PageSize = 25);

public sealed record MyClosureRequestItem(
    Guid Id, Guid WorkItemId, string Reference, string? Title, string Confidentiality, UserReference RequestedBy, DateTime RequestedAt,
    string Outcome);

/// <summary>Work item settings (03-design §12, 09 §7, 11 §4).</summary>
public sealed record WorkItemSettingsDto(
    string ClosureApproval, int DefaultDueDays,
    bool AttachmentsEnabled, int AttachmentMaxFileMb, int AttachmentMaxFilesPerUpload, int AttachmentItemQuotaMb,
    IReadOnlyList<string> AttachmentDisabledKinds, int AttachmentKeepRemovedDays, int DeleteAfterArchiveDays,
    DateTime? UpdatedAt, UserReference? UpdatedBy);

public sealed record UpdateWorkItemSettingsRequest(
    string ClosureApproval, int DefaultDueDays,
    bool AttachmentsEnabled, int AttachmentMaxFileMb, int AttachmentMaxFilesPerUpload, int AttachmentItemQuotaMb,
    IReadOnlyList<string>? AttachmentDisabledKinds, int AttachmentKeepRemovedDays, int DeleteAfterArchiveDays);

// ── attachments (09 §8) ──

public sealed record AttachmentItem(
    Guid Id, string Name, string Kind, long SizeBytes, string Sha256, string? Description, string ScanStatus,
    UserReference? UploadedBy, DateTime UploadedAt, bool CanDownload, bool CanPreview, bool CanRename, bool CanRemove, bool CanRestore,
    DateTime? RemovedAt, UserReference? RemovedBy, string? RemovalReason);

/// <summary>What the client may send, so it can pre-check files (the server stays the authority).</summary>
public sealed record AttachmentLimits(
    bool Enabled, IReadOnlyList<string> AllowedExtensions, long MaxFileBytes, int MaxFilesPerUpload, int MaxActiveFiles,
    long QuotaBytes, long UsedBytes, int ActiveFiles);

public sealed record AttachmentList(IReadOnlyList<AttachmentItem> Items, AttachmentLimits Limits, bool CanAttach);

public sealed record UploadRejection(string FileName, string Code, string Message);

public sealed record UploadResult(IReadOnlyList<AttachmentItem> Accepted, IReadOnlyList<UploadRejection> Rejected);

public sealed record RenameAttachmentRequest(string? Name, string? Description);

public sealed record RemoveAttachmentRequest(string? Reason);

/// <summary>A file ready to stream: never loaded in memory (send-file, range requests).</summary>
public sealed record AttachmentContent(string PhysicalPath, string ContentType, string FileName, string Sha256, bool IsInternal, bool Inline);

public sealed record AttachmentStorageInfo(
    long UsedBytes, long FreeBytes, long TotalBytes, int StoredFiles, int ActiveFiles, int RemovedFiles, int PendingScans,
    string ScannerMode, bool ScannerReachable);

/// <summary>One upload request in progress (09 §8): files are validated as they stream in, then committed together.</summary>
public sealed class UploadSession
{
    /// <summary>The work item the files go to, or (feature 06) the work item of the task, if any.</summary>
    public Guid WorkItemId { get; init; }

    /// <summary>Feature 06: set when the files go to a task.</summary>
    public Guid TaskId { get; init; }

    /// <summary>Feature 09: set when the files go to a report.</summary>
    public Guid ReportId { get; init; }

    /// <summary>Feature 10: set when the files go to a letter.</summary>
    public Guid LetterId { get; init; }

    public required Abstractions.Files.FileRules Rules { get; init; }
    public required int MaxFiles { get; init; }
    public int Seen { get; set; }
    public List<(int Index, Abstractions.Files.ValidatedFile File)> Valid { get; } = [];
    public List<UploadRejection> Rejected { get; } = [];
    public List<(string FileName, string? Signature)> Infected { get; } = [];
}

// ── archive and delete (11) ──

/// <summary>DELETE /work-items/{id}: reason, the typed reference and the user's password (step-up, D8).</summary>
public sealed record DeleteWorkItemRequest(string? Reason, string? ConfirmReference, string? Password, string? KpiHistory = null);

public sealed record DeletedFile(string Sha256, long Size);

/// <param name="DeletedWith">Reference of the record a document was deleted with (feature 11).</param>
public sealed record DeletedRecordSummary(int People, int Comments, int Updates, int Attachments, long Bytes, IReadOnlyList<DeletedFile> Files,
    string? DeletedWith = null);

public sealed record DeletedRecordItem(
    Guid Id, string RecordKind, string Reference, string? Title, string Confidentiality, DateTime DeletedAt, UserReference? DeletedBy,
    string DeleteReason, bool FilesPurged);

public sealed record DeletedRecordDetail(
    Guid Id, string RecordKind, Guid RecordId, string Reference, string? Title, string Confidentiality, string? CategoryCode,
    DateTime CreatedAt, UserReference? CreatedBy, DateTime ArchivedAt, UserReference? ArchivedBy, string ArchiveReason,
    DateTime DeletedAt, UserReference? DeletedBy, string DeleteReason, DateTime? FilesPurgedAt, DeletedRecordSummary Summary);

public sealed record DeletedRecordQuery(string? Kind, DateOnly? From, DateOnly? To, string? Q, int Page = 1, int PageSize = 25);
