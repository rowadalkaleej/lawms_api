using Application.DTOs.Documents;
using Application.Interfaces;

namespace Application.Features.Documents;

// Feature 11: legal hold, archive and delete (05-api). A missing reason has its own code (Document.ReasonRequired), so the service checks it.

public sealed record HoldDocumentCommand(Guid Id, bool Hold, DocumentReasonRequest Request) : ICommand<DocumentSavedResponse>;

internal sealed class HoldDocumentCommandHandler(IDocumentService s) : ICommandHandler<HoldDocumentCommand, DocumentSavedResponse>
{
    public Task<Result<DocumentSavedResponse>> HandleAsync(HoldDocumentCommand c, CancellationToken ct = default) =>
        c.Hold ? s.PlaceHoldAsync(c.Id, c.Request, ct) : s.ReleaseHoldAsync(c.Id, c.Request, ct);
}

public sealed record HoldDocumentByReferenceCommand(bool Hold, HoldByReferenceRequest Request) : ICommand<HoldByReferenceResponse>;

internal sealed class HoldDocumentByReferenceCommandHandler(IDocumentService s) : ICommandHandler<HoldDocumentByReferenceCommand, HoldByReferenceResponse>
{
    public Task<Result<HoldByReferenceResponse>> HandleAsync(HoldDocumentByReferenceCommand c, CancellationToken ct = default) =>
        s.HoldByReferenceAsync(c.Request, c.Hold, ct);
}

public sealed record ArchiveDocumentCommand(Guid Id, bool Archive, DocumentReasonRequest Request) : ICommand<DocumentSavedResponse>;

internal sealed class ArchiveDocumentCommandHandler(IDocumentService s) : ICommandHandler<ArchiveDocumentCommand, DocumentSavedResponse>
{
    public Task<Result<DocumentSavedResponse>> HandleAsync(ArchiveDocumentCommand c, CancellationToken ct = default) =>
        c.Archive ? s.ArchiveAsync(c.Id, c.Request, ct) : s.UnarchiveAsync(c.Id, c.Request, ct);
}

public sealed record GetDocumentDeletePreviewQuery(Guid Id) : IQuery<DocumentDeletePreview>;

internal sealed class GetDocumentDeletePreviewQueryHandler(IDocumentService s) : IQueryHandler<GetDocumentDeletePreviewQuery, DocumentDeletePreview>
{
    public Task<Result<DocumentDeletePreview>> HandleAsync(GetDocumentDeletePreviewQuery c, CancellationToken ct = default) => s.DeletePreviewAsync(c.Id, ct);
}

public sealed record DeleteDocumentCommand(Guid Id, DeleteDocumentRequest Request) : ICommand;

internal sealed class DeleteDocumentCommandHandler(IDocumentService s) : ICommandHandler<DeleteDocumentCommand>
{
    public Task<Result> HandleAsync(DeleteDocumentCommand c, CancellationToken ct = default) => s.DeleteAsync(c.Id, c.Request, ct);
}
