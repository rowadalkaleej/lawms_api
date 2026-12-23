using Application.Abstractions.Pagination;
using Application.DTOs.Correspondence;
using Application.DTOs.WorkItems;
using Domain.Entities;
using Domain.Services;

namespace Application.Interfaces;

/// <summary>
/// Letter visibility (feature 10, 09 §1): <c>correspondence.read</c> and assigned to the letter. The only place the rule lives.
/// </summary>
public interface ICorrespondenceAccess
{
    IQueryable<Letter> Visible(IQueryable<Letter> letters, WorkItemViewer viewer);

    /// <summary>The people among <paramref name="userIds"/> who are active, hold correspondence.read and may see the letter.</summary>
    Task<IReadOnlySet<Guid>> WhoCanSeeAsync(Guid letterId, IEnumerable<Guid> userIds, CancellationToken ct = default);

    /// <summary>
    /// The people among <paramref name="userIds"/> who may be assigned to a letter on this work item: active, reading letters, and
    /// on the item when it is confidential or restricted.
    /// </summary>
    Task<IReadOnlySet<Guid>> WhoCanBeAssignedAsync(Guid? workItemId, IEnumerable<Guid> userIds, CancellationToken ct = default);
}

/// <summary>Letter writes (03-design §5–§10, §13). One commit per call: change → activity → publish → track → audit last.</summary>
public interface ICorrespondenceService
{
    Task<Result<RegisterLetterResponse>> RegisterAsync(RegisterLetterRequest request, CancellationToken ct = default);
    Task<Result<LetterVersionResponse>> UpdateAsync(Guid id, UpdateLetterRequest request, CancellationToken ct = default);
    Task<Result<LetterVersionResponse>> SetReplyDeadlineAsync(Guid id, ReplyDeadlineRequest request, CancellationToken ct = default);
    Task<Result<LetterVersionResponse>> StartAsync(Guid id, uint version, CancellationToken ct = default);
    Task<Result<LetterVersionResponse>> CloseAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<LetterVersionResponse>> ReopenAsync(Guid id, ReopenLetterRequest request, CancellationToken ct = default);
    Task<Result<LetterVersionResponse>> CancelAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<LetterVersionResponse>> ChangeResponsibleAsync(Guid id, ChangeResponsibleRequest request, CancellationToken ct = default);

    /// <summary>For <see cref="IHandoverService"/> only: works without seeing the letter, when its responsible person has left.</summary>
    Task<Result> HandOverAsync(string reference, Guid newResponsibleId, string reason, CancellationToken ct = default);
    Task<Result<LetterVersionResponse>> LinkAsync(Guid id, LinkLetterRequest request, CancellationToken ct = default);
    Task<Result<IReadOnlyList<PersonOption>>> ApproversAsync(Guid id, CancellationToken ct = default);
    Task<Result<LetterVersionResponse>> SubmitAsync(Guid id, SubmitLetterRequest request, CancellationToken ct = default);
    Task<Result<LetterVersionResponse>> DecideAsync(Guid id, LetterDecisionRequest request, CancellationToken ct = default);
    Task<Result<LetterVersionResponse>> RecallAsync(Guid id, uint version, CancellationToken ct = default);
    Task<Result<LetterVersionResponse>> MarkSentAsync(Guid id, MarkSentRequest request, CancellationToken ct = default);
    Task<Result<LetterFollowUpResponse>> CreateFollowUpAsync(Guid id, LetterFollowUpRequest request, CancellationToken ct = default);
    Task<Result<LetterVersionResponse>> ArchiveAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<LetterVersionResponse>> UnarchiveAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
}

public interface ICorrespondenceQueryService
{
    Task<CorrespondenceMeta> MetaAsync(CancellationToken ct = default);
    Task<Result<PagedResult<LetterListItem>>> ListAsync(LetterListQuery query, CancellationToken ct = default);
    Task<LetterCounts> CountsAsync(CancellationToken ct = default);
    Task<Result<LetterDetail>> GetAsync(string reference, CancellationToken ct = default);
    Task<Result<PagedResult<ActivityItem>>> ActivityAsync(Guid id, int page, int pageSize, CancellationToken ct = default);
    Task<Result<IReadOnlyList<LetterListItem>>> ForWorkItemAsync(Guid workItemId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<LetterListItem>>> ForTaskAsync(Guid taskId, CancellationToken ct = default);
}

/// <summary>Files on letters (03-design §9): the shared attachment pipeline, locked from submit on.</summary>
public interface ICorrespondenceAttachmentService
{
    Task<Result<AttachmentList>> ListAsync(Guid letterId, bool includeRemoved, CancellationToken ct = default);
    Task<Result<AttachmentContent>> ContentAsync(Guid letterId, Guid attachmentId, bool inline, CancellationToken ct = default);
    Task<Result<UploadSession>> StartUploadAsync(Guid letterId, CancellationToken ct = default);
    Task AddFileAsync(UploadSession session, string fileName, Stream content, CancellationToken ct = default);
    Task<Result<UploadResult>> FinishUploadAsync(UploadSession session, IReadOnlyList<string?> descriptions, CancellationToken ct = default);
    void Abandon(UploadSession session);
    Task<Result<AttachmentItem>> RenameAsync(Guid letterId, Guid attachmentId, RenameAttachmentRequest request, CancellationToken ct = default);
    Task<Result> RemoveAsync(Guid letterId, Guid attachmentId, string reason, CancellationToken ct = default);
    Task<Result<AttachmentItem>> RestoreAsync(Guid letterId, Guid attachmentId, CancellationToken ct = default);
}

/// <summary>Deadline steps of the correspondence job; tests call them directly.</summary>
public interface ICorrespondenceJobRunner
{
    Task<int> DueSoonAsync(CancellationToken ct = default);

    /// <summary>Overdue notices, and the "Needs your action" entry of every overdue letter that has none.</summary>
    Task<int> OverdueAsync(CancellationToken ct = default);
}
