using System.Globalization;
using System.Text;
using System.Text.Json;
using API.Security;
using Application.Abstractions.Pagination;
using Application.DTOs.Documents;
using Application.DTOs.WorkItems;
using Application.DTOs.Routings;
using Application.Features.Documents;
using Application.Features.Routings;
using Application.Interfaces;
using Domain.Constants;
using Domain.Errors;
using Infrastructure.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace API.Endpoints;

/// <summary>
/// /api/documents (feature 11, 05-api). The list, counts and meta need <c>documents.read</c>. So do the reads of one document, but
/// being assigned to it is enough (<c>AssignedRecordHandler</c>, 09 RC5). Writes ask for their own permission and the service applies
/// visibility: a hidden document answers like a missing one. Writes are rate limited per user
/// (<c>RateLimits:DocumentWritesPerUserPerMinute</c>), uploads and downloads with the limits of attachments.
/// </summary>
internal sealed class DocumentEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var read = new HasPermissionAttribute(Permissions.Documents.Read);
        var create = new HasPermissionAttribute(Permissions.Documents.Create);
        var approve = new HasPermissionAttribute(Permissions.Approvals.Perform);
        // What the person who added a document or uploaded a version may do; the service decides who that is.
        var acts = new HasAnyPermissionAttribute(Permissions.Documents.Read, Permissions.Documents.Create, Permissions.Documents.Manage);
        var g = app.MapGroup("/api/documents").WithTags("Documents").RequireAuthorization();

        var r = g.MapGroup("").WithMetadata(read);
        r.MapGet("/meta", async (IQueryHandler<GetDocumentMetaQuery, DocumentMeta> h, CancellationToken ct) => Ok(await h.HandleAsync(new GetDocumentMetaQuery(), ct)))
            .WithSummary("Categories, limits, allowed file types and caller flags.").Produces<DocumentMeta>();
        r.MapGet("/", ListAsync).WithSummary("Documents the caller can open: tabs all and mine, filters, search, sort and paging.")
            .Produces<PagedResult<DocumentListItem>>().ProducesProblem(400);
        r.MapGet("/counts", async (IQueryHandler<CountDocumentsQuery, DocumentCounts> h, CancellationToken ct) => Ok(await h.HandleAsync(new CountDocumentsQuery(), ct)))
            .WithSummary("Number of documents per tab.").Produces<DocumentCounts>();
        r.MapGet("/{reference}", GetAsync).WithSummary("One document by reference (DOC-2026-0001) with its versions and allowed actions.")
            .Produces<DocumentDetail>().ProducesProblem(403).ProducesProblem(404);
        r.MapGet("/{id:guid}/activity", async (Guid id, IQueryHandler<GetDocumentActivityQuery, PagedResult<ActivityItem>> h, CancellationToken ct,
                int page = 1, int pageSize = 50) => Ok(await h.HandleAsync(new GetDocumentActivityQuery(id, page, pageSize), ct)))
            .WithSummary("History, newest first.").Produces<PagedResult<ActivityItem>>().ProducesProblem(403).ProducesProblem(404);
        r.MapGet("/{id:guid}/routings", async (Guid id, IQueryHandler<GetRoutingHistoryQuery, PagedResult<RoutingHistoryRow>> h, CancellationToken ct,
                int page = 1, int pageSize = 50) =>
                Ok(await h.HandleAsync(new GetRoutingHistoryQuery(RoutingSubjectKinds.Document, id, false, page, pageSize), ct)))
            .WithSummary("Who the document was sent to, newest first.").Produces<PagedResult<RoutingHistoryRow>>().ProducesProblem(403).ProducesProblem(404);
        r.MapGet("/{id:guid}/versions/{number:int}/content", async (Guid id, int number, HttpContext http, IDocumentService s, CancellationToken ct,
                string? disposition = null) =>
                AttachmentHttp.File(http, await s.ContentAsync(id, number, string.Equals(disposition, "inline", StringComparison.OrdinalIgnoreCase), ct)))
            .RequireRateLimiting(RateLimitPolicies.AttachmentDownload)
            .WithSummary("Download a version, or ?disposition=inline to preview a PDF or image.").Produces(200).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);

        g.MapGet("/people", async (IQueryHandler<GetDocumentPeopleQuery, DocumentPeopleOptions> h, CancellationToken ct, string? q = null, string? linkKind = null,
                Guid? linkId = null, Guid? documentId = null) => Ok(await h.HandleAsync(new GetDocumentPeopleQuery(q, linkKind, linkId), ct)))
            .WithMetadata(new HasAnyPermissionAttribute(Permissions.Documents.Create, Permissions.Documents.Manage))
            .WithSummary("People who can be named on a document; someone who can't is marked, without the reason.")
            // documentId only decides about access, before the handler runs: DocumentPeoplePickerHandler.
            .WithDescription("Without documents.create or documents.manage, documentId must name a document whose people the caller may change.")
            .Produces<DocumentPeopleOptions>().ProducesProblem(400).ProducesProblem(403);

        // files
        g.MapPost("/", CreateAsync).WithMetadata(create).RequireRateLimiting(RateLimitPolicies.AttachmentUpload).DisableAntiforgery()
            .WithSummary("Add a document with its first version (multipart: data as JSON, one file).")
            .Accepts<IFormFile>("multipart/form-data").Produces<CreateDocumentResponse>(201).ProducesProblem(400).ProducesProblem(403).ProducesProblem(409).ProducesProblem(413).ProducesProblem(503);
        g.MapPost("/from-attachment", async ([FromBody] CreateDocumentFromAttachmentRequest body,
                ICommandHandler<CreateDocumentFromAttachmentCommand, CreateDocumentResponse> h, CancellationToken ct) =>
                Created(await h.HandleAsync(new CreateDocumentFromAttachmentCommand(body), ct)))
            .WithMetadata(create).RequireRateLimiting(RateLimitPolicies.AttachmentUpload)
            .WithSummary("Save a copy of an attachment as a document on the same record.")
            .Produces<CreateDocumentResponse>(201).ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        g.MapPost("/{id:guid}/versions", AddVersionAsync).WithMetadata(create).RequireRateLimiting(RateLimitPolicies.AttachmentUpload).DisableAntiforgery()
            .WithSummary("Add a version (multipart: basedOn, note, one file).")
            .Accepts<IFormFile>("multipart/form-data").Produces<AddDocumentVersionResponse>(201).ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(413).ProducesProblem(503);

        var t = g.MapGroup("/{id:guid}").RequireRateLimiting(RateLimitPolicies.DocumentWrite);
        t.MapPut("/", async (Guid id, [FromBody] UpdateDocumentRequest body, ICommandHandler<UpdateDocumentCommand, DocumentSavedResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new UpdateDocumentCommand(id, body), ct))).WithMetadata(create).WithSummary("Edit title, category and description.")
            .Produces<DocumentSavedResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/link", async (Guid id, [FromBody] LinkDocumentRequest body, ICommandHandler<LinkDocumentCommand, DocumentSavedResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new LinkDocumentCommand(id, body), ct))).WithMetadata(create).WithSummary("Link the document to one record, once.")
            .Produces<DocumentSavedResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPut("/people", async (Guid id, [FromBody] SetDocumentPeopleRequest body, ICommandHandler<SetDocumentPeopleCommand, DocumentSavedResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new SetDocumentPeopleCommand(id, body), ct))).WithMetadata(acts).WithSummary("Replace the named people and say who the document is for.")
            .Produces<DocumentSavedResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPut("/confidentiality", async (Guid id, [FromBody] ChangeDocumentLevelRequest body, ICommandHandler<ChangeDocumentLevelCommand, DocumentSavedResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new ChangeDocumentLevelCommand(id, body), ct))).WithMetadata(acts)
            .WithSummary("Make the document restricted (who is it for?) or internal (with a reason).")
            .Produces<DocumentSavedResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/versions/{number:int}/approve", async (Guid id, int number, [FromBody] DocumentVersionBody body,
                ICommandHandler<ApproveDocumentVersionCommand, DocumentSavedResponse> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new ApproveDocumentVersionCommand(id, number, body.Version), ct))).WithMetadata(approve)
            .WithSummary("Mark a version as approved.").Produces<DocumentSavedResponse>().ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/versions/{number:int}/unapprove", async (Guid id, int number, [FromBody] DocumentReasonRequest body,
                ICommandHandler<UnapproveDocumentVersionCommand, DocumentSavedResponse> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new UnapproveDocumentVersionCommand(id, number, body), ct))).WithMetadata(approve)
            .WithSummary("Remove the approved mark, with a reason.").Produces<DocumentSavedResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/versions/{number:int}/withdraw", async (Guid id, int number, [FromBody] DocumentReasonRequest body,
                ICommandHandler<WithdrawDocumentVersionCommand, DocumentSavedResponse> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new WithdrawDocumentVersionCommand(id, number, body), ct))).WithMetadata(acts)
            .WithSummary("Withdraw a wrong version, with a reason. The file is kept.")
            .Produces<DocumentSavedResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);

        // sections on the records: both visibilities
        Section(app, "/api/work-items/{workItemId:guid}/documents", Permissions.WorkItems.Read, "Documents of the work item and of its tasks, reports and letters.",
            (Guid workItemId, IQueryHandler<GetRecordDocumentsQuery, RecordDocuments> h, HttpContext http, CancellationToken ct) => SectionAsync(http, DocumentLinkKinds.WorkItem, workItemId, h, ct));
        Section(app, "/api/tasks/{taskId:guid}/documents", Permissions.Tasks.Read, "Documents linked to the task.",
            (Guid taskId, IQueryHandler<GetRecordDocumentsQuery, RecordDocuments> h, HttpContext http, CancellationToken ct) => SectionAsync(http, DocumentLinkKinds.Task, taskId, h, ct));
        Section(app, "/api/reports/{id:guid}/documents", Permissions.Reports.Read, "Documents linked to the report.",
            (Guid id, IQueryHandler<GetRecordDocumentsQuery, RecordDocuments> h, HttpContext http, CancellationToken ct) => SectionAsync(http, DocumentLinkKinds.Report, id, h, ct));
        Section(app, "/api/correspondence/{id:guid}/documents", Permissions.Correspondence.Read, "Documents linked to the letter.",
            (Guid id, IQueryHandler<GetRecordDocumentsQuery, RecordDocuments> h, HttpContext http, CancellationToken ct) => SectionAsync(http, DocumentLinkKinds.Correspondence, id, h, ct));
    }

    private static void Section(IEndpointRouteBuilder app, string route, string permission, string summary, Delegate handler) =>
        app.MapGet(route, handler)
            .WithTags("Documents").RequireAuthorization().WithMetadata(new HasPermissionAttribute(Permissions.Documents.Read), new HasPermissionAttribute(permission))
            .WithSummary(summary).WithDescription("The first 100. The header X-Total-Count says how many the caller can open.").Produces<IReadOnlyList<DocumentListItem>>().ProducesProblem(403).ProducesProblem(404);

    /// <summary>The body is the list itself, so how many there are beyond the first 100 goes in a header.</summary>
    private static async Task<IResult> SectionAsync(HttpContext http, string kind, Guid id, IQueryHandler<GetRecordDocumentsQuery, RecordDocuments> h, CancellationToken ct)
    {
        var r = await h.HandleAsync(new GetRecordDocumentsQuery(kind, id), ct);
        if (r.IsFailure) return r.ToProblem();
        http.Response.Headers["X-Total-Count"] = r.Value.Total.ToString(CultureInfo.InvariantCulture);
        return Results.Ok(r.Value.Items);
    }

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();

    private static IResult Created(Result<CreateDocumentResponse> r) =>
        r.IsSuccess ? Results.Created($"/api/documents/{r.Value.Reference}", r.Value) : r.ToProblem();

    private static async Task<IResult> ListAsync(IQueryHandler<ListDocumentsQuery, PagedResult<DocumentListItem>> h, CancellationToken ct,
        string? tab = null, Guid? categoryId = null, string? linkedTo = null, Guid? workItemId = null, bool? onHold = null, bool? approved = null,
        DateOnly? from = null, DateOnly? to = null, bool archived = false, string? q = null, string? sort = null, int page = 1, int pageSize = 25) =>
        Ok(await h.HandleAsync(new ListDocumentsQuery(new DocumentListQuery(tab, categoryId, linkedTo, workItemId, onHold, approved, from, to, archived, q,
            sort, page, pageSize)), ct));

    private static async Task<IResult> GetAsync(string reference, IQueryHandler<GetDocumentQuery, DocumentDetail> h, HttpContext http, CancellationToken ct)
    {
        var r = await h.HandleAsync(new GetDocumentQuery(reference), ct);
        if (r.IsFailure) return r.ToProblem();
        http.Response.Headers.CacheControl = "private, no-cache";
        return Results.Ok(r.Value);
    }

    private static Task<IResult> CreateAsync(HttpContext http, IDocumentService s, ICommandHandler<CreateDocumentCommand, CreateDocumentResponse> h,
        IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json, CancellationToken ct) =>
        DocumentHttp.UploadAsync(http, s, s.StartUploadAsync, async (upload, fields) =>
        {
            CreateDocumentRequest? data = null;
            try { data = fields.TryGetValue("data", out var text) ? JsonSerializer.Deserialize<CreateDocumentRequest>(text, json.Value.SerializerOptions) : null; }
            catch (JsonException) { }   // answered below, like a missing part
            return data is null
                ? Result.Failure(new ValidationError([Error.BadRequest("data", "Send the details of the document as JSON in the part \"data\".")])).ToProblem()
                : Created(await h.HandleAsync(new CreateDocumentCommand(upload, data), ct));
        }, ct);

    private static Task<IResult> AddVersionAsync(Guid id, HttpContext http, IDocumentService s,
        ICommandHandler<AddDocumentVersionCommand, AddDocumentVersionResponse> h, CancellationToken ct) =>
        DocumentHttp.UploadAsync(http, s, c => s.StartVersionUploadAsync(id, c), async (upload, fields) =>
        {
            var basedOn = int.TryParse(fields.GetValueOrDefault("basedOn"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : (int?)null;
            var r = await h.HandleAsync(new AddDocumentVersionCommand(upload, basedOn, fields.GetValueOrDefault("note")), ct);
            return r.IsSuccess ? Results.Created($"/api/documents/{id}/versions/{r.Value.Number}/content", r.Value) : r.ToProblem();
        }, ct);
}

/// <summary>Streams one file and a few text parts, in any order. The quarantine file is always given up when the document was not saved.</summary>
internal static class DocumentHttp
{
    /// <summary>Longest text part: the JSON of a new document with 50 people and a full description fits several times.</summary>
    private const int MaxFieldLength = 64 * 1024;

    public static async Task<IResult> UploadAsync(HttpContext http, IDocumentService documents, Func<CancellationToken, Task<Result<DocumentUpload>>> start,
        Func<DocumentUpload, IReadOnlyDictionary<string, string>, Task<IResult>> save, CancellationToken ct)
    {
        if (!MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var mediaType)
            || !mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value is not { Length: > 0 and <= 200 } boundary)
            return Result.Failure(DocumentErrors.FileRequired).ToProblem();
        var started = await start(ct);
        if (started.IsFailure) return started.ToProblem();
        var upload = started.Value;

        var cap = upload.Rules.MaxBytes + 1024 * 1024;
        if (http.Request.ContentLength > cap) return Result.Failure(AttachmentErrors.RequestTooLarge).ToProblem();
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = cap;

        try
        {
            var fields = await ReadAsync(http, documents, upload, boundary, ct);
            return fields.IsSuccess ? await save(upload, fields.Value) : fields.ToProblem();
        }
        finally
        {
            documents.Abandon(upload);
        }
    }

    private static async Task<Result<IReadOnlyDictionary<string, string>>> ReadAsync(HttpContext http, IDocumentService documents, DocumentUpload upload,
        string boundary, CancellationToken ct)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var reader = new MultipartReader(boundary, http.Request.Body) { HeadersLengthLimit = 16 * 1024 };
            while (await reader.ReadNextSectionAsync(ct) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                    || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (disposition.IsFileDisposition())
                {
                    var name = HeaderUtilities.RemoveQuotes(disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName).Value ?? "";
                    await documents.AddFileAsync(upload, name, section.Body, ct);
                }
                else if (HeaderUtilities.RemoveQuotes(disposition.Name).Value is { Length: > 0 } field && fields.Count < 10)
                {
                    using var text = new StreamReader(section.Body, Encoding.UTF8);
                    var buffer = new char[MaxFieldLength + 1];
                    var n = await text.ReadBlockAsync(buffer, ct);
                    if (n > MaxFieldLength) return AttachmentErrors.RequestTooLarge;
                    fields[field] = new string(buffer, 0, n);
                }
            }
            return Result.Success<IReadOnlyDictionary<string, string>>(fields);
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return AttachmentErrors.RequestTooLarge;
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            return DocumentErrors.FileRequired;
        }
    }
}
