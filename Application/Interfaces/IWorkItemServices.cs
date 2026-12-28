using Application.Abstractions.Pagination;
using Application.DTOs.WorkItems;
using Domain.Entities;
using Domain.Services;

namespace Application.Interfaces;

/// <summary>
/// The single visibility rule for work items (A1, W8). Every list, count, search, detail, notification and pending
/// action goes through it. Later modules (tasks, reports, documents) inherit it through <see cref="VisibleIds"/>.
/// </summary>
public interface IWorkItemAccess
{
    /// <summary>The viewer built from the current user's token (A3).</summary>
    WorkItemViewer CurrentViewer { get; }

    /// <summary>Items the viewer may see, evaluated in SQL (A2).</summary>
    IQueryable<WorkItem> Visible(IQueryable<WorkItem> items, WorkItemViewer viewer);

    /// <summary>Ids of items the viewer may see, for later modules to join on.</summary>
    IQueryable<Guid> VisibleIds(WorkItemViewer viewer);

    /// <summary>
    /// Ids of items the viewer may NOT see (the complement of <see cref="VisibleIds"/>): only non-internal items, read from the
    /// partial index <c>ix_work_items_confidentiality</c>. For rows that always reference an existing item (tasks, events)
    /// <c>NOT IN (hidden)</c> gives the same answer as <c>IN (visible)</c> and avoids scanning every item per query.
    /// </summary>
    IQueryable<Guid> HiddenIds(WorkItemViewer viewer);

    /// <summary>
    /// The people among <paramref name="userIds"/> who are active and may see the item (another user's permissions are read from the
    /// database). On a restricted item: its people, also without the module's read permission unless it is denied, and the manager.
    /// </summary>
    Task<IReadOnlySet<Guid>> WhoCanSeeAsync(Guid workItemId, IEnumerable<Guid> userIds, CancellationToken ct = default);
}

/// <summary>
/// Open work that should block closing (A8). Registered by later modules (tasks, feature 06); none exist yet, so
/// closing never needs an exception reason today.
/// </summary>
public interface IWorkItemCloseGuard
{
    Task<IReadOnlyList<string>> BlockingWorkAsync(Guid workItemId, CancellationToken ct = default);
}

/// <summary>Feature 09 (03-design §11, Q26): records that must be finished before their work item can be archived.</summary>
public interface IWorkItemArchiveGuard
{
    Task<IReadOnlyList<string>> BlockingArchiveAsync(Guid workItemId, CancellationToken ct = default);
}

/// <summary>Writes on work items (03-design §5–§10). Each call is one commit: change → publish → track → audit last.</summary>
public interface IWorkItemService
{
    Task<Result<CreateWorkItemResponse>> CreateAsync(CreateWorkItemRequest request, CancellationToken ct = default);
    Task<Result<VersionResponse>> UpdateAsync(Guid id, UpdateWorkItemRequest request, CancellationToken ct = default);
    Task<Result<VersionResponse>> StartAsync(Guid id, uint version, CancellationToken ct = default);
    Task<Result<VersionResponse>> HoldAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<VersionResponse>> ResumeAsync(Guid id, uint version, CancellationToken ct = default);
    Task<Result<VersionResponse>> CancelAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<VersionResponse>> ReopenAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<CloseWorkItemResponse>> CloseAsync(Guid id, CloseWorkItemRequest request, CancellationToken ct = default);
    Task<Result> ApproveClosureAsync(Guid id, string? note, CancellationToken ct = default);
    Task<Result> RejectClosureAsync(Guid id, string note, CancellationToken ct = default);
    Task<Result> WithdrawClosureAsync(Guid id, CancellationToken ct = default);
    Task<Result<VersionResponse>> TransferAsync(Guid id, TransferWorkItemRequest request, CancellationToken ct = default);

    /// <summary>For <see cref="IHandoverService"/> only: works without seeing the item, when its owner has left.</summary>
    Task<Result> HandOverAsync(string reference, Guid newOwnerId, string reason, CancellationToken ct = default);
    Task<Result<VersionResponse>> SetPeopleAsync(Guid id, SetPeopleRequest request, CancellationToken ct = default);
    Task<Result<VersionResponse>> ChangeConfidentialityAsync(Guid id, ChangeConfidentialityRequest request, CancellationToken ct = default);
    Task<Result<UpdateItem>> PostUpdateAsync(Guid id, PostUpdateRequest request, CancellationToken ct = default);
    Task<Result> RequestUpdateAsync(Guid id, string? message, CancellationToken ct = default);
    Task<Result<CommentItem>> AddCommentAsync(Guid id, CommentRequest request, CancellationToken ct = default);
    Task<Result<CommentItem>> EditCommentAsync(Guid id, Guid commentId, CommentRequest request, CancellationToken ct = default);
    Task<Result> DeleteCommentAsync(Guid id, Guid commentId, CancellationToken ct = default);
    Task<Result<VersionResponse>> ArchiveAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<VersionResponse>> UnarchiveAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result> DeleteAsync(Guid id, DeleteWorkItemRequest request, CancellationToken ct = default);
}

/// <summary>
/// Lets a later module block a permanent delete (11 D12), e.g. a document under legal hold. Returns the reasons, or none.
/// </summary>
public interface IDeleteGuard
{
    string RecordKind { get; }
    Task<IReadOnlyList<string>> BlockersAsync(Guid recordId, CancellationToken ct = default);
}

/// <summary>Tombstones of permanently deleted records (11 §4), for holders of work_items.delete or audit.read.</summary>
public interface IDeletedRecordQueryService
{
    Task<PagedResult<DeletedRecordItem>> ListAsync(DeletedRecordQuery query, CancellationToken ct = default);
    Task<Result<DeletedRecordDetail>> GetAsync(Guid id, CancellationToken ct = default);
}

/// <summary>Reads (projections, AsNoTracking). Every query goes through <see cref="IWorkItemAccess"/>.</summary>
public interface IWorkItemQueryService
{
    Task<WorkItemMeta> MetaAsync(CancellationToken ct = default);
    Task<PagedResult<WorkItemListItem>> ListAsync(WorkItemListQuery query, CancellationToken ct = default);
    Task<WorkItemCounts> CountsAsync(WorkItemListQuery query, CancellationToken ct = default);
    Task<Result<WorkItemDetail>> GetAsync(string reference, CancellationToken ct = default);
    Task<Result<PagedResult<ActivityItem>>> ActivityAsync(Guid id, int page, int pageSize, CancellationToken ct = default);
    Task<Result<PagedResult<UpdateItem>>> UpdatesAsync(Guid id, int page, int pageSize, CancellationToken ct = default);
    Task<Result<PagedResult<CommentItem>>> CommentsAsync(Guid id, int page, int pageSize, CancellationToken ct = default);
    Task<Result<IReadOnlyList<PersonOption>>> MentionableAsync(Guid id, string? q, CancellationToken ct = default);
    Task<Result<IReadOnlyList<PersonOption>>> ClosureApproversAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<MyClosureRequestItem>> MyClosureRequestsAsync(CancellationToken ct = default);
}

/// <summary>People picker for any signed-in user (A12): active users only, no admin data.</summary>
public interface IPeopleQueryService
{
    Task<IReadOnlyList<PersonOption>> SearchAsync(string? q, string? permission, IReadOnlyList<Guid>? ids, int take, CancellationToken ct = default);
}

public interface IWorkItemSettingsService
{
    Task<WorkItemSettingsDto> GetAsync(CancellationToken ct = default);
    Task<Result<WorkItemSettingsDto>> UpdateAsync(UpdateWorkItemSettingsRequest request, CancellationToken ct = default);
}

/// <summary>Work item attachments (09): same visibility as the item, hard validation, files on the server disk.</summary>
public interface IWorkItemAttachmentService
{
    Task<Result<AttachmentList>> ListAsync(Guid workItemId, bool includeRemoved, CancellationToken ct = default);

    /// <summary>Checks the caller may attach and returns the rules for this upload.</summary>
    Task<Result<UploadSession>> StartUploadAsync(Guid workItemId, CancellationToken ct = default);

    /// <summary>Validates one streamed file into quarantine (or records why it was refused).</summary>
    Task AddFileAsync(UploadSession session, string fileName, Stream content, CancellationToken ct = default);

    /// <summary>Quota, duplicates and free space under a lock on the item, then moves the files in and saves.</summary>
    Task<Result<UploadResult>> FinishUploadAsync(UploadSession session, IReadOnlyList<string?> descriptions, CancellationToken ct = default);

    /// <summary>Deletes quarantine files of an upload that did not finish.</summary>
    void Abandon(UploadSession session);

    Task<Result<AttachmentItem>> RenameAsync(Guid workItemId, Guid attachmentId, RenameAttachmentRequest request, CancellationToken ct = default);
    Task<Result> RemoveAsync(Guid workItemId, Guid attachmentId, string reason, CancellationToken ct = default);
    Task<Result<AttachmentItem>> RestoreAsync(Guid workItemId, Guid attachmentId, CancellationToken ct = default);
    Task<Result<AttachmentContent>> ContentAsync(Guid workItemId, Guid attachmentId, bool inline, CancellationToken ct = default);
    Task<AttachmentStorageInfo> StorageAsync(CancellationToken ct = default);
}
