using Application.DTOs.Documents;

namespace Application.Interfaces;

/// <summary>Legal hold, archive and delete (03-design §8, §9).</summary>
public partial interface IDocumentService
{
    Task<Result<DocumentSavedResponse>> PlaceHoldAsync(Guid id, DocumentReasonRequest request, CancellationToken ct = default);
    Task<Result<DocumentSavedResponse>> ReleaseHoldAsync(Guid id, DocumentReasonRequest request, CancellationToken ct = default);

    /// <summary>LH9: works without seeing the document, and tells nothing about it.</summary>
    Task<Result<HoldByReferenceResponse>> HoldByReferenceAsync(HoldByReferenceRequest request, bool hold, CancellationToken ct = default);

    Task<Result<DocumentSavedResponse>> ArchiveAsync(Guid id, DocumentReasonRequest request, CancellationToken ct = default);
    Task<Result<DocumentSavedResponse>> UnarchiveAsync(Guid id, DocumentReasonRequest request, CancellationToken ct = default);
    Task<Result<DocumentDeletePreview>> DeletePreviewAsync(Guid id, CancellationToken ct = default);
    Task<Result> DeleteAsync(Guid id, DeleteDocumentRequest request, CancellationToken ct = default);
}
