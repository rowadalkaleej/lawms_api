using Application.Abstractions.Pagination;
using Application.DTOs.Documents;
using Application.DTOs.WorkItems;
using Domain.Entities;
using Domain.Services;

namespace Application.Interfaces;

/// <summary>
/// Document visibility (feature 11, 03-design §4, 09 §2–§3). The only place the rule lives: list, counts, search, detail, files,
/// record sections, notifications and deletes all start here.
/// </summary>
public interface IDocumentAccess
{
    IQueryable<Document> Visible(IQueryable<Document> documents, WorkItemViewer viewer);

    /// <summary>The people among <paramref name="userIds"/> who are active and may open the document.</summary>
    Task<IReadOnlySet<Guid>> WhoCanSeeAsync(Guid documentId, IEnumerable<Guid> userIds, CancellationToken ct = default);

    /// <summary>The active people assigned to a record: whom a document "for the record's people" is open to.</summary>
    Task<IReadOnlySet<Guid>> RecordPeopleAsync(DocumentLink record, CancellationToken ct = default);

    /// <summary>The people among <paramref name="userIds"/> who can be named on a document: active and not denied.</summary>
    Task<IReadOnlySet<Guid>> WhoCanBeNamedAsync(IEnumerable<Guid> userIds, CancellationToken ct = default);
}

/// <summary>
/// Document writes (03-design §3–§9). One transaction per call, under the document's row lock:
/// change → activity → publish → audit last.
/// </summary>
public partial interface IDocumentService
{
    /// <summary>Checks the caller may add documents and returns the rules for the file.</summary>
    Task<Result<DocumentUpload>> StartUploadAsync(CancellationToken ct = default);

    /// <summary>Checks the caller may add a version to this document and returns the rules for the file.</summary>
    Task<Result<DocumentUpload>> StartVersionUploadAsync(Guid id, CancellationToken ct = default);

    /// <summary>Checks one streamed file and keeps it in quarantine, or notes why it was refused.</summary>
    Task AddFileAsync(DocumentUpload upload, string fileName, Stream content, CancellationToken ct = default);

    /// <summary>Deletes the quarantine file of an upload that was not saved. Safe to call always.</summary>
    void Abandon(DocumentUpload upload);

    Task<Result<CreateDocumentResponse>> CreateAsync(DocumentUpload upload, CreateDocumentRequest request, CancellationToken ct = default);
    Task<Result<CreateDocumentResponse>> CreateFromAttachmentAsync(CreateDocumentFromAttachmentRequest request, CancellationToken ct = default);
    Task<Result<AddDocumentVersionResponse>> AddVersionAsync(DocumentUpload upload, int basedOn, string? note, CancellationToken ct = default);
    Task<Result<AttachmentContent>> ContentAsync(Guid id, int number, bool inline, CancellationToken ct = default);

    Task<Result<DocumentSavedResponse>> UpdateAsync(Guid id, UpdateDocumentRequest request, CancellationToken ct = default);
    Task<Result<DocumentSavedResponse>> LinkAsync(Guid id, LinkDocumentRequest request, CancellationToken ct = default);
    Task<Result<DocumentSavedResponse>> SetPeopleAsync(Guid id, SetDocumentPeopleRequest request, CancellationToken ct = default);
    Task<Result<DocumentSavedResponse>> ChangeLevelAsync(Guid id, ChangeDocumentLevelRequest request, CancellationToken ct = default);

    /// <summary>Gives a document with no active assigned person to someone else, without opening it (feature 11, C12).</summary>
    Task<Result> HandOverAsync(string reference, Guid newPersonId, string reason, CancellationToken ct = default);
    Task<Result<DocumentSavedResponse>> ApproveAsync(Guid id, int number, uint version, CancellationToken ct = default);
    Task<Result<DocumentSavedResponse>> UnapproveAsync(Guid id, int number, DocumentReasonRequest request, CancellationToken ct = default);
    Task<Result<DocumentSavedResponse>> WithdrawAsync(Guid id, int number, DocumentReasonRequest request, CancellationToken ct = default);
}

/// <summary>Document reads (05-api). Every query starts from <see cref="IDocumentAccess.Visible"/>.</summary>
public interface IDocumentQueryService
{
    Task<DocumentMeta> MetaAsync(CancellationToken ct = default);
    Task<Result<PagedResult<DocumentListItem>>> ListAsync(DocumentListQuery query, CancellationToken ct = default);
    Task<DocumentCounts> CountsAsync(CancellationToken ct = default);
    Task<Result<DocumentDetail>> GetAsync(string reference, CancellationToken ct = default);
    Task<Result<PagedResult<ActivityItem>>> ActivityAsync(Guid id, int page, int pageSize, CancellationToken ct = default);
    Task<Result<DocumentPeopleOptions>> PeopleAsync(string? q, string? linkKind, Guid? linkId, CancellationToken ct = default);

    /// <summary>Documents of a work item, task, report or letter the caller can open, the first 100 and how many there are. On a work item also those of its tasks, reports and letters.</summary>
    Task<Result<RecordDocuments>> ForRecordAsync(string linkKind, Guid recordId, CancellationToken ct = default);
}
