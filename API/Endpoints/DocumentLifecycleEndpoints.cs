using API.Security;
using Application.DTOs.Documents;
using Application.Features.Documents;
using Domain.Constants;
using Infrastructure.Authorization;

namespace API.Endpoints;

/// <summary>/api/documents: legal hold, archive and delete (feature 11, 03-design §8, §9). Each asks for its own permission.</summary>
internal sealed class DocumentLifecycleEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var legalHold = new HasPermissionAttribute(Permissions.Documents.LegalHold);
        var manage = new HasPermissionAttribute(Permissions.Documents.Manage);
        var delete = new HasPermissionAttribute(Permissions.Documents.Delete);
        var g = app.MapGroup("/api/documents").WithTags("Documents").RequireAuthorization().RequireRateLimiting(RateLimitPolicies.DocumentWrite);

        g.MapPost("/{id:guid}/hold", (Guid id, [FromBody] DocumentReasonRequest body, ICommandHandler<HoldDocumentCommand, DocumentSavedResponse> h, CancellationToken ct) =>
                HoldAsync(id, true, body, h, ct)).WithMetadata(legalHold).WithSummary("Place a legal hold, with a reason. Also on an archived document.")
            .Produces<DocumentSavedResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        g.MapPost("/{id:guid}/release", (Guid id, [FromBody] DocumentReasonRequest body, ICommandHandler<HoldDocumentCommand, DocumentSavedResponse> h, CancellationToken ct) =>
                HoldAsync(id, false, body, h, ct)).WithMetadata(legalHold).WithSummary("Release the legal hold, with a reason.")
            .Produces<DocumentSavedResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        g.MapPost("/hold-by-reference", ([FromBody] HoldByReferenceRequest body, ICommandHandler<HoldDocumentByReferenceCommand, HoldByReferenceResponse> h, CancellationToken ct) =>
                ByReferenceAsync(true, body, h, ct)).WithMetadata(legalHold).WithSummary("Place a legal hold on a document the caller can't open.")
            .Produces<HoldByReferenceResponse>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        g.MapPost("/release-by-reference", ([FromBody] HoldByReferenceRequest body, ICommandHandler<HoldDocumentByReferenceCommand, HoldByReferenceResponse> h, CancellationToken ct) =>
                ByReferenceAsync(false, body, h, ct)).WithMetadata(legalHold).WithSummary("Release the legal hold of a document the caller can't open.")
            .Produces<HoldByReferenceResponse>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);

        g.MapPost("/{id:guid}/archive", (Guid id, [FromBody] DocumentReasonRequest body, ICommandHandler<ArchiveDocumentCommand, DocumentSavedResponse> h, CancellationToken ct) =>
                ArchiveAsync(id, true, body, h, ct)).WithMetadata(manage).WithSummary("Archive a document, with a reason (read-only afterwards).")
            .Produces<DocumentSavedResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        g.MapPost("/{id:guid}/unarchive", (Guid id, [FromBody] DocumentReasonRequest body, ICommandHandler<ArchiveDocumentCommand, DocumentSavedResponse> h, CancellationToken ct) =>
                ArchiveAsync(id, false, body, h, ct)).WithMetadata(manage).WithSummary("Restore a document from the archive.")
            .Produces<DocumentSavedResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);

        g.MapGet("/{id:guid}/delete-preview", async (Guid id, IQueryHandler<GetDocumentDeletePreviewQuery, DocumentDeletePreview> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new GetDocumentDeletePreviewQuery(id), ct))).WithMetadata(delete).DisableRateLimiting()
            .WithSummary("What a permanent delete removes, from which day, and the legal hold.")
            .Produces<DocumentDeletePreview>().ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        g.MapDelete("/{id:guid}", async (Guid id, [FromBody] DeleteDocumentRequest body, ICommandHandler<DeleteDocumentCommand> h, CancellationToken ct) =>
            {
                var r = await h.HandleAsync(new DeleteDocumentCommand(id, body), ct);
                return r.IsSuccess ? Results.NoContent() : r.ToProblem();
            }).WithMetadata(delete)
            .WithSummary("Permanently delete an archived document after the waiting period: typed reference, password and reason.")
            .Produces(204).ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(423);
    }

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();

    private static async Task<IResult> HoldAsync(Guid id, bool hold, DocumentReasonRequest body, ICommandHandler<HoldDocumentCommand, DocumentSavedResponse> h,
        CancellationToken ct) => Ok(await h.HandleAsync(new HoldDocumentCommand(id, hold, body), ct));

    private static async Task<IResult> ByReferenceAsync(bool hold, HoldByReferenceRequest body,
        ICommandHandler<HoldDocumentByReferenceCommand, HoldByReferenceResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new HoldDocumentByReferenceCommand(hold, body), ct));

    private static async Task<IResult> ArchiveAsync(Guid id, bool archive, DocumentReasonRequest body,
        ICommandHandler<ArchiveDocumentCommand, DocumentSavedResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new ArchiveDocumentCommand(id, archive, body), ct));
}
