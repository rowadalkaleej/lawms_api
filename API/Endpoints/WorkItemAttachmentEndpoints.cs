using System.Text;
using API.Security;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Constants;
using Domain.Errors;
using Infrastructure.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace API.Endpoints;

/// <summary>
/// /api/work-items/{id}/attachments (feature 05, 09 §8). Uploads are streamed part by part (no form buffering) with a
/// request size cap from the settings; downloads stream the file from disk with strict headers (09 §6).
/// </summary>
internal sealed class WorkItemAttachmentEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var read = new HasPermissionAttribute(Permissions.WorkItems.Read);
        var g = app.MapGroup("/api/work-items/{id:guid}/attachments").WithTags("Work item attachments").RequireAuthorization().WithMetadata(read);

        g.MapGet("/", ListAsync).WithSummary("Files on the item, with the limits for uploads.").Produces<AttachmentList>().ProducesProblem(404);
        g.MapPost("/", UploadAsync).RequireRateLimiting(RateLimitPolicies.AttachmentUpload).DisableAntiforgery()
            .WithSummary("Upload files (multipart: files, optional descriptions in the same order). Each file is accepted or refused on its own.")
            .Accepts<IFormFile>("multipart/form-data").Produces<UploadResult>().ProducesProblem(400).ProducesProblem(413).ProducesProblem(503);
        g.MapPatch("/{attachmentId:guid}", RenameAsync).RequireRateLimiting(RateLimitPolicies.WorkItemWrite)
            .WithSummary("Rename (the extension stays) or describe a file.").Produces<AttachmentItem>().ProducesProblem(400).ProducesProblem(403);
        g.MapDelete("/{attachmentId:guid}", RemoveAsync).RequireRateLimiting(RateLimitPolicies.WorkItemWrite)
            .WithSummary("Remove a file (kept for the restore period).").Produces(204).ProducesProblem(400).ProducesProblem(403);
        g.MapPost("/{attachmentId:guid}/restore", RestoreAsync).RequireRateLimiting(RateLimitPolicies.WorkItemWrite)
            .WithSummary("Restore a removed file (owner / manage).").Produces<AttachmentItem>().ProducesProblem(409);
        g.MapGet("/{attachmentId:guid}/content", ContentAsync).RequireRateLimiting(RateLimitPolicies.AttachmentDownload)
            .WithSummary("Download, or ?disposition=inline to preview a PDF or image.").Produces(200).Produces(304).ProducesProblem(404);

        app.MapGet("/api/admin/attachments/storage", async (IWorkItemAttachmentService s, CancellationToken ct) => Results.Ok(await s.StorageAsync(ct)))
            .WithTags("Work item attachments").RequireAuthorization()
            .WithMetadata(new HasPermissionAttribute(Permissions.Configuration.Manage))
            .WithSummary("Attachment storage use, pending scans and scanner health.").Produces<AttachmentStorageInfo>();
    }

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();

    private static async Task<IResult> ListAsync(Guid id, IWorkItemAttachmentService s, CancellationToken ct, bool includeRemoved = false) =>
        Ok(await s.ListAsync(id, includeRemoved, ct));

    private static Task<IResult> UploadAsync(Guid id, HttpContext http, IWorkItemAttachmentService s, CancellationToken ct) =>
        AttachmentHttp.UploadAsync(http, () => s.StartUploadAsync(id, ct), s.AddFileAsync, s.FinishUploadAsync, s.Abandon, ct);

    private static async Task<IResult> RenameAsync(Guid id, Guid attachmentId, [FromBody] RenameAttachmentRequest request,
        IWorkItemAttachmentService s, CancellationToken ct) => Ok(await s.RenameAsync(id, attachmentId, request, ct));

    private static async Task<IResult> RemoveAsync(Guid id, Guid attachmentId, [FromBody] RemoveAttachmentRequest request,
        IWorkItemAttachmentService s, CancellationToken ct)
    {
        var r = await s.RemoveAsync(id, attachmentId, request.Reason ?? "", ct);
        return r.IsSuccess ? Results.NoContent() : r.ToProblem();
    }

    private static async Task<IResult> RestoreAsync(Guid id, Guid attachmentId, IWorkItemAttachmentService s, CancellationToken ct) =>
        Ok(await s.RestoreAsync(id, attachmentId, ct));

    private static async Task<IResult> ContentAsync(Guid id, Guid attachmentId, HttpContext http, IWorkItemAttachmentService s,
        CancellationToken ct, string? disposition = null) =>
        AttachmentHttp.File(http, await s.ContentAsync(id, attachmentId, string.Equals(disposition, "inline", StringComparison.OrdinalIgnoreCase), ct));

}

/// <summary>Upload and download plumbing shared by work item and task files (feature 06, 10 TA5).</summary>
internal static class AttachmentHttp
{
    /// <summary>Streams a multipart upload part by part into the service's session (09 F1: request cap from the session).</summary>
    public static async Task<IResult> UploadAsync(HttpContext http, Func<Task<Result<UploadSession>>> start,
        Func<UploadSession, string, Stream, CancellationToken, Task> add,
        Func<UploadSession, IReadOnlyList<string?>, CancellationToken, Task<Result<UploadResult>>> finish, Action<UploadSession> abandon,
        CancellationToken ct)
    {
        if (!MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var mediaType)
            || !mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            return Result.Failure(AttachmentErrors.NoFiles).ToProblem();
        var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 200)
            return Result.Failure(AttachmentErrors.NoFiles).ToProblem();
        var started = await start();
        if (started.IsFailure) return started.ToProblem();
        var session = started.Value;

        // F1: cap the whole request before reading it (files × size + 1 MB for the rest).
        var cap = session.MaxFiles * session.Rules.MaxBytes + 1024 * 1024;
        if (http.Request.ContentLength > cap)
            return Result.Failure(AttachmentErrors.RequestTooLarge).ToProblem();
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = cap;

        var descriptions = new List<string?>();
        try
        {
            var reader = new MultipartReader(boundary, http.Request.Body) { HeadersLengthLimit = 16 * 1024 };
            while (await reader.ReadNextSectionAsync(ct) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase))
                    continue;
                var field = HeaderUtilities.RemoveQuotes(disposition.Name).Value;
                if (disposition.IsFileDisposition() && field is "files" or "files[]" or "file")
                {
                    var name = HeaderUtilities.RemoveQuotes(disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName).Value ?? "";
                    await add(session, name, section.Body, ct);
                }
                else if (field is "descriptions" or "descriptions[]" or "description")
                {
                    using var text = new StreamReader(section.Body, Encoding.UTF8);
                    var buffer = new char[WorkItemLimits.AttachmentDescriptionMax + 1];
                    var n = await text.ReadBlockAsync(buffer, ct);
                    descriptions.Add(n == 0 ? null : new string(buffer, 0, n));
                }
            }
            var done = await finish(session, descriptions, ct);
            return done.IsSuccess ? Results.Ok(done.Value) : done.ToProblem();
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            abandon(session);
            return Result.Failure(AttachmentErrors.RequestTooLarge).ToProblem();
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            abandon(session);
            return Result.Failure(AttachmentErrors.NoFiles).ToProblem();
        }
        catch
        {
            abandon(session);
            throw;
        }
    }

    /// <summary>Streams a stored file with strict headers (09 §6); confidential files are never cached.</summary>
    public static IResult File(HttpContext http, Result<AttachmentContent> r)
    {
        if (r.IsFailure) return r.ToProblem();
        var file = r.Value;

        var headers = http.Response.Headers;
        var cd = new ContentDispositionHeaderValue(file.Inline ? "inline" : "attachment")
        {
            FileName = AsciiFallback(file.FileName),
            FileNameStar = file.FileName,
        };
        headers.ContentDisposition = cd.ToString();
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "sandbox; default-src 'none'; img-src 'self'; style-src 'unsafe-inline'; frame-ancestors 'self'";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        if (file.Inline)
            http.Items[SecurityHeadersMiddleware.AllowSameOriginFrame] = true;
        headers.CacheControl = file.IsInternal ? "private, max-age=0, must-revalidate" : "private, no-store";
        var etag = file.IsInternal ? new EntityTagHeaderValue($"\"{file.Sha256}\"") : null;
        return Results.File(file.PhysicalPath, file.ContentType, fileDownloadName: null, lastModified: null, entityTag: etag,
            enableRangeProcessing: true);
    }

    private static string AsciiFallback(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
            sb.Append(ch is >= ' ' and <= '~' and not '"' and not '\\' and not '%' ? ch : '_');
        return sb.ToString();
    }
}
