using API.Security;
using Application.Abstractions.Pagination;
using Application.DTOs.Correspondence;
using Application.DTOs.Routings;
using Application.DTOs.WorkItems;
using Application.Features.Correspondence;
using Application.Features.Routings;
using Application.Interfaces;
using Domain.Constants;
using Infrastructure.Authorization;

namespace API.Endpoints;

/// <summary>
/// /api/correspondence (feature 10, 05-api). Every route needs <c>correspondence.read</c>; the service applies visibility and
/// returns 404 for hidden letters. Writes are rate limited per user (<c>RateLimits:CorrespondenceWritesPerUserPerMinute</c>).
/// </summary>
internal sealed class CorrespondenceEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var read = new HasPermissionAttribute(Permissions.Correspondence.Read);
        var g = app.MapGroup("/api/correspondence").WithTags("Correspondence").RequireAuthorization().WithMetadata(read);

        g.MapGet("/meta", async (IQueryHandler<GetCorrespondenceMetaQuery, CorrespondenceMeta> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new GetCorrespondenceMetaQuery(), ct)))
            .WithSummary("Types, statuses, labels, default reply date and caller flags.").Produces<CorrespondenceMeta>();
        g.MapGet("/", ListAsync).WithSummary("Letters in a tab (mine, reply, all) with filters, search, sort and paging.")
            .Produces<PagedResult<LetterListItem>>().ProducesProblem(400);
        g.MapGet("/counts", async (IQueryHandler<CountLettersQuery, LetterCounts> h, CancellationToken ct) => Ok(await h.HandleAsync(new CountLettersQuery(), ct)))
            .WithSummary("Number of letters per tab.").Produces<LetterCounts>();
        g.MapPost("/", async ([FromBody] RegisterLetterRequest body, ICommandHandler<RegisterLetterCommand, RegisterLetterResponse> h, CancellationToken ct) =>
            {
                var r = await h.HandleAsync(new RegisterLetterCommand(body), ct);
                return r.IsSuccess ? Results.Created($"/api/correspondence/{r.Value.Reference}", r.Value) : r.ToProblem();
            }).WithMetadata(new HasPermissionAttribute(Permissions.Correspondence.Create)).RequireRateLimiting(RateLimitPolicies.CorrespondenceWrite)
            .WithSummary("Register a letter, or a reply to one (replyToId).")
            .Produces<RegisterLetterResponse>(201).ProducesProblem(400).ProducesProblem(403).ProducesProblem(409);
        g.MapGet("/{reference}", GetAsync).WithSummary("One letter by reference (COR-2026-0001), with allowed actions.")
            .Produces<LetterDetail>().ProducesProblem(404);
        g.MapGet("/{id:guid}/approvers", async (Guid id, IQueryHandler<GetLetterApproversQuery, IReadOnlyList<PersonOption>> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new GetLetterApproversQuery(id), ct))).WithSummary("People who can approve this letter.")
            .Produces<IReadOnlyList<PersonOption>>().ProducesProblem(403).ProducesProblem(404);
        g.MapGet("/{id:guid}/activity", async (Guid id, IQueryHandler<GetLetterActivityQuery, PagedResult<ActivityItem>> h, CancellationToken ct,
                int page = 1, int pageSize = 50) => Ok(await h.HandleAsync(new GetLetterActivityQuery(id, page, pageSize), ct)))
            .WithSummary("History, newest first.").Produces<PagedResult<ActivityItem>>().ProducesProblem(404);
        g.MapGet("/{id:guid}/routings", async (Guid id, IQueryHandler<GetRoutingHistoryQuery, PagedResult<RoutingHistoryRow>> h, CancellationToken ct,
                int page = 1, int pageSize = 50) =>
                Ok(await h.HandleAsync(new GetRoutingHistoryQuery(RoutingSubjectKinds.Correspondence, id, false, page, pageSize), ct)))
            .WithSummary("Forwarding history, newest first.").Produces<PagedResult<RoutingHistoryRow>>().ProducesProblem(404);

        var t = g.MapGroup("/{id:guid}").RequireRateLimiting(RateLimitPolicies.CorrespondenceWrite);
        t.MapPut("/", async (Guid id, [FromBody] UpdateLetterRequest body, ICommandHandler<UpdateLetterCommand, LetterVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new UpdateLetterCommand(id, body), ct))).WithSummary("Edit subject, party, their reference, date and summary.")
            .Produces<LetterVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPut("/reply-deadline", async (Guid id, [FromBody] ReplyDeadlineRequest body, ICommandHandler<SetReplyDeadlineCommand, LetterVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new SetReplyDeadlineCommand(id, body), ct))).WithSummary("Say whether a reply is needed and by when (a set date needs a reason to change).")
            .Produces<LetterVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/start", async (Guid id, [FromBody] VersionBody body, ICommandHandler<StartLetterCommand, LetterVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new StartLetterCommand(id, body.Version), ct))).WithSummary("Start handling a received letter.")
            .Produces<LetterVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/close", async (Guid id, [FromBody] ReasonRequest body, ICommandHandler<CloseLetterCommand, LetterVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new CloseLetterCommand(id, body), ct))).WithSummary("Close a received letter (a reason when the reply it needed was never sent).")
            .Produces<LetterVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/reopen", async (Guid id, [FromBody] ReopenLetterRequest body, ICommandHandler<ReopenLetterCommand, LetterVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new ReopenLetterCommand(id, body), ct))).WithSummary("Reopen a closed letter (correspondence.manage), with a new reply date or noReplyNeeded.")
            .Produces<LetterVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/cancel", async (Guid id, [FromBody] ReasonRequest body, ICommandHandler<CancelLetterCommand, LetterVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new CancelLetterCommand(id, body), ct))).WithSummary("Cancel an open letter; its number stays used.")
            .Produces<LetterVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPut("/responsible", async (Guid id, [FromBody] ChangeResponsibleRequest body, ICommandHandler<ChangeResponsibleCommand, LetterVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new ChangeResponsibleCommand(id, body), ct))).WithSummary("Give the letter to someone else (correspondence.manage).")
            .Produces<LetterVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/link", async (Guid id, [FromBody] LinkLetterRequest body, ICommandHandler<LinkLetterCommand, LetterVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new LinkLetterCommand(id, body), ct))).WithSummary("Link the letter and its replies to a work item, once.")
            .Produces<LetterVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/submit", async (Guid id, [FromBody] SubmitLetterRequest body, ICommandHandler<SubmitLetterCommand, LetterVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new SubmitLetterCommand(id, body), ct))).WithSummary("Submit for approval to one person.")
            .Produces<LetterVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/decide", async (Guid id, [FromBody] LetterDecisionRequest body, ICommandHandler<DecideLetterCommand, LetterVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new DecideLetterCommand(id, body), ct))).WithSummary("Approve, or return with a note (the approver).")
            .Produces<LetterVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/recall", async (Guid id, [FromBody] VersionBody body, ICommandHandler<RecallLetterCommand, LetterVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new RecallLetterCommand(id, body.Version), ct))).WithSummary("Back to draft from approval or after it.")
            .Produces<LetterVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/sent", async (Guid id, [FromBody] MarkSentRequest body, ICommandHandler<MarkLetterSentCommand, LetterVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new MarkLetterSentCommand(id, body), ct))).WithSummary("Mark as sent; the final answer marks the original as answered.")
            .Produces<LetterVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/archive", async (Guid id, [FromBody] ReasonRequest body, ICommandHandler<ArchiveLetterCommand, LetterVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new ArchiveLetterCommand(id, true, body), ct))).WithSummary("Archive a closed, sent or cancelled letter.")
            .Produces<LetterVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/unarchive", async (Guid id, [FromBody] ReasonRequest body, ICommandHandler<ArchiveLetterCommand, LetterVersionResponse> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new ArchiveLetterCommand(id, false, body), ct))).WithSummary("Restore a letter from the archive.")
            .Produces<LetterVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        t.MapPost("/follow-up", async (Guid id, [FromBody] LetterFollowUpRequest body, ICommandHandler<CreateLetterFollowUpCommand, LetterFollowUpResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new CreateLetterFollowUpCommand(id, body), ct)))
            .WithSummary("Create a follow-up task from the letter.").Produces<LetterFollowUpResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(409);

        // sections on the records
        app.MapGet("/api/work-items/{workItemId:guid}/correspondence", async (Guid workItemId,
                IQueryHandler<GetWorkItemLettersQuery, IReadOnlyList<LetterListItem>> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new GetWorkItemLettersQuery(workItemId), ct)))
            .WithTags("Correspondence").RequireAuthorization().WithMetadata(read, new HasPermissionAttribute(Permissions.WorkItems.Read))
            .WithSummary("Letters of the work item.").Produces<IReadOnlyList<LetterListItem>>().ProducesProblem(404);
        app.MapGet("/api/tasks/{taskId:guid}/correspondence", async (Guid taskId,
                IQueryHandler<GetTaskLettersQuery, IReadOnlyList<LetterListItem>> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new GetTaskLettersQuery(taskId), ct)))
            .WithTags("Correspondence").RequireAuthorization().WithMetadata(read, new HasPermissionAttribute(Permissions.Tasks.Read))
            .WithSummary("Letters linked to the task.").Produces<IReadOnlyList<LetterListItem>>().ProducesProblem(404);
    }

    public sealed record VersionBody(uint Version);

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();

    private static IReadOnlyList<string>? Csv(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static async Task<IResult> ListAsync(IQueryHandler<ListLettersQuery, PagedResult<LetterListItem>> h, CancellationToken ct,
        string? tab = null, string? type = null, string? status = null, Guid? responsibleId = null, Guid? workItemId = null, DateOnly? from = null,
        DateOnly? to = null, bool overdue = false, bool archived = false, string? q = null, string? sort = null, int page = 1, int pageSize = 25) =>
        Ok(await h.HandleAsync(new ListLettersQuery(new LetterListQuery(tab, type, Csv(status), responsibleId, workItemId, from, to, overdue, archived,
            q, sort, page, pageSize)), ct));

    private static async Task<IResult> GetAsync(string reference, IQueryHandler<GetLetterQuery, LetterDetail> h, HttpContext http, CancellationToken ct)
    {
        var r = await h.HandleAsync(new GetLetterQuery(reference), ct);
        if (r.IsFailure) return r.ToProblem();
        http.Response.Headers.CacheControl = "private, no-cache";
        return Results.Ok(r.Value);
    }
}

/// <summary>/api/correspondence/{id}/attachments: same streaming upload and strict download as work item, task and report files.</summary>
internal sealed class CorrespondenceAttachmentEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/correspondence/{id:guid}/attachments").WithTags("Correspondence attachments").RequireAuthorization()
            .WithMetadata(new HasPermissionAttribute(Permissions.Correspondence.Read));
        g.MapGet("/", async (Guid id, ICorrespondenceAttachmentService s, CancellationToken ct, bool includeRemoved = false) =>
            Ok(await s.ListAsync(id, includeRemoved, ct))).WithSummary("Files on the letter, with the upload limits.").Produces<AttachmentList>().ProducesProblem(404);
        g.MapPost("/", (Guid id, HttpContext http, ICorrespondenceAttachmentService s, CancellationToken ct) =>
                AttachmentHttp.UploadAsync(http, () => s.StartUploadAsync(id, ct), s.AddFileAsync, s.FinishUploadAsync, s.Abandon, ct))
            .RequireRateLimiting(RateLimitPolicies.AttachmentUpload).DisableAntiforgery()
            .WithSummary("Upload files (multipart: files, optional descriptions in the same order).")
            .Accepts<IFormFile>("multipart/form-data").Produces<UploadResult>().ProducesProblem(400).ProducesProblem(413).ProducesProblem(503);
        g.MapPatch("/{attachmentId:guid}", async (Guid id, Guid attachmentId, [FromBody] RenameAttachmentRequest body, ICorrespondenceAttachmentService s,
                CancellationToken ct) => Ok(await s.RenameAsync(id, attachmentId, body, ct))).RequireRateLimiting(RateLimitPolicies.CorrespondenceWrite)
            .WithSummary("Rename or describe a file.").Produces<AttachmentItem>().ProducesProblem(403);
        g.MapDelete("/{attachmentId:guid}", async (Guid id, Guid attachmentId, [FromBody] RemoveAttachmentRequest body, ICorrespondenceAttachmentService s,
                CancellationToken ct) =>
            {
                var r = await s.RemoveAsync(id, attachmentId, body.Reason ?? "", ct);
                return r.IsSuccess ? Results.NoContent() : r.ToProblem();
            }).RequireRateLimiting(RateLimitPolicies.CorrespondenceWrite)
            .WithSummary("Remove a file (kept for the restore period).").Produces(204).ProducesProblem(400).ProducesProblem(403);
        g.MapPost("/{attachmentId:guid}/restore", async (Guid id, Guid attachmentId, ICorrespondenceAttachmentService s, CancellationToken ct) =>
                Ok(await s.RestoreAsync(id, attachmentId, ct))).RequireRateLimiting(RateLimitPolicies.CorrespondenceWrite)
            .WithSummary("Restore a removed file.").Produces<AttachmentItem>().ProducesProblem(409);
        g.MapGet("/{attachmentId:guid}/content", async (Guid id, Guid attachmentId, HttpContext http, ICorrespondenceAttachmentService s, CancellationToken ct,
                string? disposition = null) =>
                AttachmentHttp.File(http, await s.ContentAsync(id, attachmentId, string.Equals(disposition, "inline", StringComparison.OrdinalIgnoreCase), ct)))
            .RequireRateLimiting(RateLimitPolicies.AttachmentDownload)
            .WithSummary("Download, or ?disposition=inline to preview a PDF or image.").Produces(200).ProducesProblem(404);
    }

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();
}
