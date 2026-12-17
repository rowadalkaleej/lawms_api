using API.Security;
using Application.Abstractions.Pagination;
using Application.DTOs.Reports;
using Application.DTOs.WorkItems;
using Application.Features.Reports;
using Application.Interfaces;
using Domain.Constants;
using Infrastructure.Authorization;

namespace API.Endpoints;

/// <summary>
/// /api/reports (feature 09, 05-api, 09 §5). Every route needs <c>reports.read</c>; the service applies report visibility and
/// returns 404 for hidden reports. Writes are rate limited per user (<c>RateLimits:ReportWritesPerUserPerMinute</c>).
/// </summary>
internal sealed class ReportEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var read = new HasPermissionAttribute(Permissions.Reports.Read);
        var g = app.MapGroup("/api/reports").WithTags("Reports").RequireAuthorization().WithMetadata(read);

        g.MapGet("/meta", async (IQueryHandler<GetReportMetaQuery, ReportMeta> h, CancellationToken ct) => Ok(await h.HandleAsync(new GetReportMetaQuery(), ct)))
            .WithSummary("Statuses, levels, standard sections, active templates, report types and caller flags.").Produces<ReportMeta>();
        g.MapGet("/", ListAsync).WithSummary("Reports in a tab (mine, decide, all, approved) with filters, sort and paging.")
            .Produces<PagedResult<ReportListItem>>().ProducesProblem(400);
        g.MapGet("/counts", async (IQueryHandler<CountReportsQuery, ReportCounts> h, CancellationToken ct) => Ok(await h.HandleAsync(new CountReportsQuery(), ct)))
            .WithSummary("Counts per tab.").Produces<ReportCounts>();
        g.MapPost("/", async ([FromBody] CreateReportRequest body, ICommandHandler<CreateReportCommand, CreateReportResponse> h, CancellationToken ct) =>
            {
                var r = await h.HandleAsync(new CreateReportCommand(body), ct);
                return r.IsSuccess ? Results.Created($"/api/reports/{r.Value.Reference}", r.Value) : r.ToProblem();
            }).WithMetadata(new HasPermissionAttribute(Permissions.Reports.Create)).RequireRateLimiting(RateLimitPolicies.ReportWrite)
            .WithSummary("Create a report from a template (standalone, on a work item, or from a task).")
            .Produces<CreateReportResponse>(201).ProducesProblem(400).ProducesProblem(403);
        g.MapGet("/{reference}", GetAsync).WithSummary("One report by reference (RPT-2026-0001), with allowed actions.")
            .Produces<ReportDetail>().ProducesProblem(404);

        var t = g.MapGroup("/{id:guid}").RequireRateLimiting(RateLimitPolicies.ReportWrite);
        // content and people
        t.MapPatch("/", async (Guid id, [FromBody] UpdateReportRequest body, ICommandHandler<UpdateReportCommand, ReportVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new UpdateReportCommand(id, body), ct))).WithSummary("Edit the header (draft).")
            .Produces<ReportVersionResponse>().ProducesProblem(400).ProducesProblem(409);
        t.MapPut("/sections/{key}", async (Guid id, string key, [FromBody] SaveSectionRequest body,
                ICommandHandler<SaveReportSectionCommand, SectionSavedResponse> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new SaveReportSectionCommand(id, key, body), ct)))
            .WithSummary("Save one section with its own version; a conflict returns the other person's text.")
            .Produces<SectionSavedResponse>().ProducesProblem(400).ProducesProblem(409);
        t.MapPut("/recommendations", async (Guid id, [FromBody] RecommendationsRequest body,
                ICommandHandler<SaveRecommendationsCommand, RecommendationsResponse> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new SaveRecommendationsCommand(id, body), ct)))
            .WithSummary("Replace the ordered recommendations (ids keep follow-up links).").Produces<RecommendationsResponse>().ProducesProblem(400);
        t.MapPut("/people", async (Guid id, [FromBody] ReportPeopleRequest body, ICommandHandler<SetReportPeopleCommand, ReportVersionResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new SetReportPeopleCommand(id, body), ct)))
            .WithSummary("Replace contributors and readers.").Produces<ReportVersionResponse>().ProducesProblem(400).ProducesProblem(409);
        t.MapPost("/author", async (Guid id, [FromBody] ChangeAuthorRequest body, ICommandHandler<ChangeReportAuthorCommand, ReportVersionResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new ChangeReportAuthorCommand(id, body), ct)))
            .WithSummary("Give the report to another author (reports.manage).").Produces<ReportVersionResponse>().ProducesProblem(400).ProducesProblem(403);
        t.MapPost("/confidentiality", async (Guid id, [FromBody] ReportLevelRequest body, ICommandHandler<RaiseReportLevelCommand, ReportVersionResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new RaiseReportLevelCommand(id, body), ct)))
            .WithSummary("Raise the report's confidentiality (stricter only).").Produces<ReportVersionResponse>().ProducesProblem(400);

        // approval (09 §5)
        t.MapGet("/submit/options", async (Guid id, IQueryHandler<GetSubmitOptionsQuery, SubmitOptions> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new GetSubmitOptionsQuery(id), ct))).WithSummary("Steps with the people the author can pick, empty sections, attachments.")
            .Produces<SubmitOptions>().ProducesProblem(403);
        t.MapPost("/submit", async (Guid id, [FromBody] SubmitReportRequest body, ICommandHandler<SubmitReportCommand, ReportVersionResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new SubmitReportCommand(id, body), ct)))
            .WithSummary("Submit for approval: {approvers: {position: userId}}.").Produces<ReportVersionResponse>().ProducesProblem(400).ProducesProblem(409);
        t.MapPost("/finalise", async (Guid id, [FromBody] VersionBody body, ICommandHandler<FinaliseReportCommand, ReportVersionResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new FinaliseReportCommand(id, body.Version), ct)))
            .WithSummary("Approve a report whose template has no steps.").Produces<ReportVersionResponse>().ProducesProblem(409);
        t.MapPost("/decide", async (Guid id, [FromBody] ReportDecisionRequest body, ICommandHandler<DecideReportCommand, ReportVersionResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new DecideReportCommand(id, body), ct)))
            .WithSummary("Approve or return for changes (the current step's approver).").Produces<ReportVersionResponse>().ProducesProblem(400).ProducesProblem(403);
        t.MapPost("/recall", async (Guid id, [FromBody] VersionBody body, ICommandHandler<RecallReportCommand, ReportVersionResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new RecallReportCommand(id, body.Version), ct)))
            .WithSummary("Take the report back from approval.").Produces<ReportVersionResponse>().ProducesProblem(409);
        t.MapPost("/approver", async (Guid id, [FromBody] ChangeApproverRequest body, ICommandHandler<ChangeReportApproverCommand, ReportVersionResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new ChangeReportApproverCommand(id, body), ct)))
            .WithSummary("Change the approver of the current step.").Produces<ReportVersionResponse>().ProducesProblem(400).ProducesProblem(409);
        t.MapGet("/approval-history", async (Guid id, IQueryHandler<GetReportHistoryQuery, IReadOnlyList<ApprovalHistoryItem>> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new GetReportHistoryQuery(id), ct))).WithSummary("Approval history.").Produces<IReadOnlyList<ApprovalHistoryItem>>();

        // versions, issue, distribution, cancel
        t.MapPost("/revise", async (Guid id, [FromBody] ReasonRequest body, ICommandHandler<ReviseReportCommand, ReportVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new ReviseReportCommand(id, body), ct))).WithSummary("Start version n+1; version n stays in force.")
            .Produces<ReportVersionResponse>().ProducesProblem(409);
        t.MapPost("/discard-revision", async (Guid id, [FromBody] VersionBody body, ICommandHandler<DiscardReportRevisionCommand, ReportVersionResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new DiscardReportRevisionCommand(id, body.Version), ct)))
            .WithSummary("Drop the revision draft and go back to the version in force.").Produces<ReportVersionResponse>().ProducesProblem(409);
        t.MapPost("/issue", async (Guid id, [FromBody] IssueReportRequest body, ICommandHandler<IssueReportCommand, ReportVersionResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new IssueReportCommand(id, body), ct)))
            .WithSummary("Issue the approved version, optionally sending it for information.").Produces<ReportVersionResponse>().ProducesProblem(400);
        t.MapPost("/distribute", async (Guid id, [FromBody] DistributeReportRequest body, ICommandHandler<DistributeReportCommand, DistributeResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new DistributeReportCommand(id, body), ct)))
            .WithSummary("Send an approved or issued report for information.").Produces<DistributeResponse>().ProducesProblem(400);
        t.MapPost("/cancel", async (Guid id, [FromBody] ReasonRequest body, ICommandHandler<CancelReportCommand, ReportVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new CancelReportCommand(id, body), ct))).WithSummary("Cancel a report that was never approved.")
            .Produces<ReportVersionResponse>().ProducesProblem(409);
        t.MapGet("/versions", async (Guid id, IQueryHandler<GetReportVersionsQuery, IReadOnlyList<ReportVersionItem>> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new GetReportVersionsQuery(id), ct))).WithSummary("Versions.").Produces<IReadOnlyList<ReportVersionItem>>();
        t.MapGet("/versions/{version:int}", async (Guid id, int version, IQueryHandler<GetReportVersionQuery, ReportVersionDetail> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new GetReportVersionQuery(id, version), ct))).WithSummary("The frozen snapshot of one version.")
            .Produces<ReportVersionDetail>().ProducesProblem(404);

        // follow-up, activity, comments, print
        t.MapPost("/recommendations/{recommendationId:guid}/follow-up", async (Guid id, Guid recommendationId, [FromBody] FollowUpRequest body,
                ICommandHandler<CreateReportFollowUpCommand, FollowUpResponse> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new CreateReportFollowUpCommand(id, recommendationId, body), ct)))
            .WithSummary("Create the follow-up task of a recommendation.").Produces<FollowUpResponse>().ProducesProblem(400).ProducesProblem(409);
        t.MapGet("/activity", async (Guid id, IQueryHandler<GetReportActivityQuery, PagedResult<ActivityItem>> h, CancellationToken ct, int page = 1,
                int pageSize = 50) => Ok(await h.HandleAsync(new GetReportActivityQuery(id, page, pageSize), ct)))
            .WithSummary("History, newest first.").Produces<PagedResult<ActivityItem>>();
        t.MapGet("/comments", async (Guid id, IQueryHandler<GetReportCommentsQuery, PagedResult<CommentItem>> h, CancellationToken ct, int page = 1,
                int pageSize = 100) => Ok(await h.HandleAsync(new GetReportCommentsQuery(id, page, pageSize), ct)))
            .WithSummary("Comments, oldest first.").Produces<PagedResult<CommentItem>>();
        t.MapPost("/comments", async (Guid id, [FromBody] CommentRequest body, ICommandHandler<AddReportCommentCommand, CommentItem> h, CancellationToken ct) =>
            {
                var r = await h.HandleAsync(new AddReportCommentCommand(id, body), ct);
                return r.IsSuccess ? Results.Created($"/api/reports/{id}/comments", r.Value) : r.ToProblem();
            }).WithSummary("Comment, with mentions.").Produces<CommentItem>(201).ProducesProblem(400);
        t.MapPut("/comments/{commentId:guid}", async (Guid id, Guid commentId, [FromBody] CommentRequest body,
                ICommandHandler<EditReportCommentCommand, CommentItem> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new EditReportCommentCommand(id, commentId, body), ct)))
            .WithSummary("Edit my comment.").Produces<CommentItem>().ProducesProblem(403);
        t.MapDelete("/comments/{commentId:guid}", async (Guid id, Guid commentId, ICommandHandler<DeleteReportCommentCommand> h, CancellationToken ct) =>
            NoContent(await h.HandleAsync(new DeleteReportCommentCommand(id, commentId), ct))).WithSummary("Delete my comment.").Produces(204);
        t.MapGet("/mentionable", async (Guid id, IQueryHandler<GetReportMentionableQuery, IReadOnlyList<PersonOption>> h, CancellationToken ct,
                string? q = null) => Ok(await h.HandleAsync(new GetReportMentionableQuery(id, q), ct)))
            .WithSummary("People who can see the report.").Produces<IReadOnlyList<PersonOption>>();
        t.MapPost("/print-log", async (Guid id, [FromBody] PrintBody? body, ICommandHandler<LogReportPrintCommand> h, CancellationToken ct) =>
            NoContent(await h.HandleAsync(new LogReportPrintCommand(id, body?.Version), ct)))
            .WithSummary("The print page reports that a confidential report was printed (audit).").Produces(204);

        // archive and delete
        t.MapPost("/archive", async (Guid id, [FromBody] ReasonRequest body, ICommandHandler<ArchiveReportCommand, ReportVersionResponse> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new ArchiveReportCommand(id, true, body), ct)))
            .WithMetadata(new HasPermissionAttribute(Permissions.Reports.Archive))
            .WithSummary("Archive an issued or cancelled report.").Produces<ReportVersionResponse>().ProducesProblem(409);
        t.MapPost("/unarchive", async (Guid id, [FromBody] ReasonRequest body, ICommandHandler<ArchiveReportCommand, ReportVersionResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new ArchiveReportCommand(id, false, body), ct)))
            .WithMetadata(new HasPermissionAttribute(Permissions.Reports.Archive))
            .WithSummary("Restore a report from the archive.").Produces<ReportVersionResponse>().ProducesProblem(409);
        g.MapGet("/{id:guid}/delete-preview", async (Guid id, IQueryHandler<GetReportDeletePreviewQuery, ReportDeletePreview> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new GetReportDeletePreviewQuery(id), ct)))
            .WithMetadata(new HasPermissionAttribute(Permissions.Reports.Delete))
            .WithSummary("What a permanent delete removes.").Produces<ReportDeletePreview>().ProducesProblem(409);
        g.MapPost("/{id:guid}/delete", async (Guid id, [FromBody] DeleteReportRequest body, ICommandHandler<DeleteReportCommand> h, CancellationToken ct) =>
                NoContent(await h.HandleAsync(new DeleteReportCommand(id, body), ct)))
            .WithMetadata(new HasPermissionAttribute(Permissions.Reports.Delete)).RequireRateLimiting(RateLimitPolicies.WorkItemDelete)
            .WithSummary("Permanently delete an archived report: reason, typed reference, password and the KPI history choice.")
            .Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(423);

        // records (05-api)
        app.MapGet("/api/work-items/{workItemId:guid}/reports", async (Guid workItemId, IQueryHandler<GetWorkItemReportsQuery, IReadOnlyList<ReportListItem>> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new GetWorkItemReportsQuery(workItemId), ct)))
            .WithTags("Reports").RequireAuthorization().WithMetadata(read, new HasPermissionAttribute(Permissions.WorkItems.Read))
            .WithSummary("Reports of the work item that I can see.").Produces<IReadOnlyList<ReportListItem>>().ProducesProblem(400);
        app.MapGet("/api/tasks/{taskId:guid}/reports", async (Guid taskId, IQueryHandler<GetTaskReportsQuery, IReadOnlyList<ReportListItem>> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new GetTaskReportsQuery(taskId), ct)))
            .WithTags("Reports").RequireAuthorization().WithMetadata(read, new HasPermissionAttribute(Permissions.Tasks.Read))
            .WithSummary("Reports prepared from the task that I can see.").Produces<IReadOnlyList<ReportListItem>>().ProducesProblem(400);

        // templates
        var tpl = app.MapGroup("/api/report-templates").WithTags("Report templates").RequireAuthorization()
            .WithMetadata(new HasPermissionAttribute(Permissions.ReportTemplates.Manage));
        tpl.MapGet("/", async (IQueryHandler<ListReportTemplatesQuery, IReadOnlyList<ReportTemplateListItem>> h, CancellationToken ct,
                bool includeInactive = false) => Ok(await h.HandleAsync(new ListReportTemplatesQuery(includeInactive), ct)))
            .WithSummary("Templates with report counts.").Produces<IReadOnlyList<ReportTemplateListItem>>();
        tpl.MapGet("/{id:guid}", async (Guid id, IQueryHandler<GetReportTemplateQuery, ReportTemplateDetail> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new GetReportTemplateQuery(id), ct))).WithSummary("One template.").Produces<ReportTemplateDetail>().ProducesProblem(404);
        var tw = tpl.MapGroup("").RequireRateLimiting(RateLimitPolicies.ReportWrite);
        tw.MapPost("/", async ([FromBody] SaveReportTemplateRequest body, ICommandHandler<CreateReportTemplateCommand, ReportTemplateDetail> h,
                CancellationToken ct) =>
            {
                var r = await h.HandleAsync(new CreateReportTemplateCommand(body), ct);
                return r.IsSuccess ? Results.Created($"/api/report-templates/{r.Value.Id}", r.Value) : r.ToProblem();
            }).WithSummary("Create a template.").Produces<ReportTemplateDetail>(201).ProducesProblem(400).ProducesProblem(409);
        tw.MapPut("/{id:guid}", async (Guid id, [FromBody] SaveReportTemplateRequest body, ICommandHandler<UpdateReportTemplateCommand, ReportTemplateDetail> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new UpdateReportTemplateCommand(id, body), ct)))
            .WithSummary("Replace a template (existing reports keep their copy).").Produces<ReportTemplateDetail>().ProducesProblem(400).ProducesProblem(409);
        tw.MapPost("/{id:guid}/activation", async (Guid id, [FromBody] TemplateActivationRequest body,
                ICommandHandler<SetReportTemplateActiveCommand, ReportTemplateDetail> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new SetReportTemplateActiveCommand(id, body), ct)))
            .WithSummary("Activate or deactivate a template.").Produces<ReportTemplateDetail>().ProducesProblem(409);
        tw.MapPost("/{id:guid}/copy", async (Guid id, ICommandHandler<CopyReportTemplateCommand, ReportTemplateDetail> h, CancellationToken ct) =>
            {
                var r = await h.HandleAsync(new CopyReportTemplateCommand(id), ct);
                return r.IsSuccess ? Results.Created($"/api/report-templates/{r.Value.Id}", r.Value) : r.ToProblem();
            }).WithSummary("Duplicate as a new inactive template.").Produces<ReportTemplateDetail>(201).ProducesProblem(404);

        // settings
        var settings = app.MapGroup("/api/admin/report-settings").WithTags("Reports").RequireAuthorization()
            .WithMetadata(new HasPermissionAttribute(Permissions.Configuration.Manage));
        settings.MapGet("/", async (IQueryHandler<GetReportSettingsQuery, ReportSettingsDto> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new GetReportSettingsQuery(), ct))).WithSummary("Report settings.").Produces<ReportSettingsDto>();
        settings.MapPut("/", async ([FromBody] UpdateReportSettingsRequest body, ICommandHandler<UpdateReportSettingsCommand, ReportSettingsDto> h,
            CancellationToken ct) => Ok(await h.HandleAsync(new UpdateReportSettingsCommand(body), ct)))
            .WithSummary("Change report settings.").Produces<ReportSettingsDto>().ProducesProblem(400);
    }

    public sealed record VersionBody(uint Version);

    public sealed record PrintBody(int? Version);

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();
    private static IResult NoContent(Result r) => r.IsSuccess ? Results.NoContent() : r.ToProblem();

    private static IReadOnlyList<string>? Csv(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static async Task<IResult> ListAsync(IQueryHandler<ListReportsQuery, PagedResult<ReportListItem>> h, CancellationToken ct,
        string? tab = null, string? status = null, Guid? typeId = null, Guid? workItemId = null, Guid? authorId = null, DateOnly? from = null,
        DateOnly? to = null, string? q = null, bool includeArchived = false, string? sort = null, int page = 1, int pageSize = 25) =>
        Ok(await h.HandleAsync(new ListReportsQuery(new ReportListQuery(tab, Csv(status), typeId, workItemId, authorId, from, to, q, includeArchived,
            sort, page, pageSize)), ct));

    private static async Task<IResult> GetAsync(string reference, IQueryHandler<GetReportQuery, ReportDetail> h, HttpContext http, CancellationToken ct)
    {
        var r = await h.HandleAsync(new GetReportQuery(reference), ct);
        if (r.IsFailure) return r.ToProblem();
        // Same as work items (F05 D2): the answer depends on who asks, so the ETag is a hash of this caller's answer.
        http.Response.Headers.CacheControl = "private, no-cache";
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(r.Value,
            http.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions);
        var etag = "W/\"" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(json).AsSpan(0, 16)) + "\"";
        http.Response.Headers.ETag = etag;
        if (http.Request.Headers.IfNoneMatch.Any(v => v is not null && v.Split(',').Any(x => x.Trim() == etag)))
            return Results.StatusCode(StatusCodes.Status304NotModified);
        return Results.Bytes(json, "application/json; charset=utf-8");
    }
}

/// <summary>/api/reports/{id}/attachments: same streaming upload and strict download as work item and task files.</summary>
internal sealed class ReportAttachmentEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/reports/{id:guid}/attachments").WithTags("Report attachments").RequireAuthorization()
            .WithMetadata(new HasPermissionAttribute(Permissions.Reports.Read));
        g.MapGet("/", async (Guid id, IReportAttachmentService s, CancellationToken ct, bool includeRemoved = false) =>
            Ok(await s.ListAsync(id, includeRemoved, ct))).WithSummary("Files on the report, with the upload limits.").Produces<AttachmentList>().ProducesProblem(404);
        g.MapPost("/", (Guid id, HttpContext http, IReportAttachmentService s, CancellationToken ct) =>
                AttachmentHttp.UploadAsync(http, () => s.StartUploadAsync(id, ct), s.AddFileAsync, s.FinishUploadAsync, s.Abandon, ct))
            .RequireRateLimiting(RateLimitPolicies.AttachmentUpload).DisableAntiforgery()
            .WithSummary("Upload files (multipart: files, optional descriptions in the same order).")
            .Accepts<IFormFile>("multipart/form-data").Produces<UploadResult>().ProducesProblem(400).ProducesProblem(413).ProducesProblem(503);
        g.MapPatch("/{attachmentId:guid}", async (Guid id, Guid attachmentId, [FromBody] RenameAttachmentRequest body, IReportAttachmentService s,
                CancellationToken ct) => Ok(await s.RenameAsync(id, attachmentId, body, ct))).RequireRateLimiting(RateLimitPolicies.ReportWrite)
            .WithSummary("Rename or describe a file.").Produces<AttachmentItem>().ProducesProblem(403);
        g.MapDelete("/{attachmentId:guid}", async (Guid id, Guid attachmentId, [FromBody] RemoveAttachmentRequest body, IReportAttachmentService s,
                CancellationToken ct) =>
            {
                var r = await s.RemoveAsync(id, attachmentId, body.Reason ?? "", ct);
                return r.IsSuccess ? Results.NoContent() : r.ToProblem();
            }).RequireRateLimiting(RateLimitPolicies.ReportWrite)
            .WithSummary("Remove a file (kept for the restore period).").Produces(204).ProducesProblem(400).ProducesProblem(403);
        g.MapPost("/{attachmentId:guid}/restore", async (Guid id, Guid attachmentId, IReportAttachmentService s, CancellationToken ct) =>
                Ok(await s.RestoreAsync(id, attachmentId, ct))).RequireRateLimiting(RateLimitPolicies.ReportWrite)
            .WithSummary("Restore a removed file (author side).").Produces<AttachmentItem>().ProducesProblem(409);
        g.MapGet("/{attachmentId:guid}/content", async (Guid id, Guid attachmentId, HttpContext http, IReportAttachmentService s, CancellationToken ct,
                string? disposition = null) =>
                AttachmentHttp.File(http, await s.ContentAsync(id, attachmentId, string.Equals(disposition, "inline", StringComparison.OrdinalIgnoreCase), ct)))
            .RequireRateLimiting(RateLimitPolicies.AttachmentDownload)
            .WithSummary("Download, or ?disposition=inline to preview a PDF or image.").Produces(200).ProducesProblem(404);
    }

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();
}
