using API.Security;
using Application.Abstractions.Pagination;
using Application.DTOs.WorkItems;
using Application.Features.WorkItems;
using Domain.Constants;
using Infrastructure.Authorization;

namespace API.Endpoints;

/// <summary>
/// /api/work-items (feature 05, 05-api §1). Every route needs <c>work_items.read</c>; the service then applies the
/// visibility rule (not visible = 404, W10) and owner / manage checks. Writes are rate limited per user.
/// </summary>
internal sealed class WorkItemEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var read = new HasPermissionAttribute(Permissions.WorkItems.Read);
        var g = app.MapGroup("/api/work-items").WithTags("Work items").RequireAuthorization();

        g.MapGet("/meta", MetaAsync).WithMetadata(read)
            .WithSummary("Statuses, priorities, levels, update kinds with labels, and the settings the UI needs.").Produces<WorkItemMeta>();
        g.MapGet("/", ListAsync).WithMetadata(read)
            .WithSummary("Visible work items: tab, search, filters, sort, paging.").Produces<PagedResult<WorkItemListItem>>().ProducesProblem(400);
        g.MapGet("/counts", CountsAsync).WithMetadata(read)
            .WithSummary("Tab counts for the same filters.").Produces<WorkItemCounts>().ProducesProblem(400);
        g.MapGet("/closure-requests/mine", MyClosureRequestsAsync).WithMetadata(read, new HasPermissionAttribute(Permissions.Approvals.Perform))
            .WithSummary("Closure requests waiting for my decision.").Produces<IReadOnlyList<MyClosureRequestItem>>();
        g.MapPost("/", CreateAsync).WithMetadata(read, new HasPermissionAttribute(Permissions.WorkItems.Create))
            .RequireRateLimiting(RateLimitPolicies.WorkItemWrite)
            .WithSummary("Register a work item.").Produces<CreateWorkItemResponse>(201).ProducesProblem(400);
        g.MapGet("/{reference}", GetAsync).WithMetadata(read)
            .WithSummary("One work item by reference (WI-2026-0041), with allowed actions.").Produces<WorkItemDetail>().ProducesProblem(404);

        var item = g.MapGroup("/{id:guid}").WithMetadata(read).RequireRateLimiting(RateLimitPolicies.WorkItemWrite);
        item.MapPut("/", UpdateAsync).WithSummary("Edit details (owner / manage).").Produces<VersionResponse>().ProducesProblem(400).ProducesProblem(409);
        foreach (var action in new[] { WorkItemActions.Start, WorkItemActions.Hold, WorkItemActions.Resume, WorkItemActions.Cancel, WorkItemActions.Reopen })
            item.MapPost("/" + action, (Guid id, [FromBody] ReasonRequest body, ICommandHandler<ChangeWorkItemStatusCommand, VersionResponse> h,
                    CancellationToken ct) => StatusAsync(id, action, body, h, ct))
                .WithSummary($"Status: {action} (owner / manage).").Produces<VersionResponse>().ProducesProblem(400).ProducesProblem(409);
        item.MapPost("/close", CloseAsync)
            .WithSummary("Close, or ask the chosen approver when approval applies.").Produces<CloseWorkItemResponse>().ProducesProblem(400).ProducesProblem(409);
        item.MapGet("/closure-approvers", ApproversAsync).WithSummary("People who may approve closing this item.")
            .Produces<IReadOnlyList<PersonOption>>().ProducesProblem(404);
        item.MapPost("/closure-request/approve", (Guid id, [FromBody] ClosureDecisionRequest body, ICommandHandler<DecideClosureCommand> h,
                CancellationToken ct) => DecideAsync(id, ClosureRequestStatuses.Approved, body.Note, h, ct))
            .WithSummary("Approve closing (the chosen approver).").Produces(204).ProducesProblem(403).ProducesProblem(409);
        item.MapPost("/closure-request/reject", (Guid id, [FromBody] ClosureDecisionRequest body, ICommandHandler<DecideClosureCommand> h,
                CancellationToken ct) => DecideAsync(id, ClosureRequestStatuses.Rejected, body.Note, h, ct))
            .WithSummary("Reject closing with a note (the chosen approver).").Produces(204).ProducesProblem(403).ProducesProblem(409);
        item.MapPost("/closure-request/withdraw", (Guid id, ICommandHandler<DecideClosureCommand> h, CancellationToken ct) =>
                DecideAsync(id, ClosureRequestStatuses.Withdrawn, null, h, ct))
            .WithSummary("Withdraw the closure request (owner / manage).").Produces(204).ProducesProblem(409);
        item.MapPost("/transfer", TransferAsync).WithMetadata(new HasPermissionAttribute(Permissions.WorkItems.Transfer))
            .WithSummary("Transfer ownership; the previous owner stays as a member.").Produces<VersionResponse>().ProducesProblem(400).ProducesProblem(409);
        item.MapPut("/people", PeopleAsync).WithSummary("Replace members and viewers (owner / manage).")
            .Produces<VersionResponse>().ProducesProblem(400).ProducesProblem(409);
        item.MapPut("/confidentiality", ConfidentialityAsync).WithSummary("Change the level; lowering needs a reason.")
            .Produces<VersionResponse>().ProducesProblem(400).ProducesProblem(409);
        item.MapGet("/activity", ActivityAsync).WithSummary("History of the item, newest first.").Produces<PagedResult<ActivityItem>>().ProducesProblem(404);
        item.MapGet("/updates", UpdatesAsync).WithSummary("Progress updates, newest first.").Produces<PagedResult<UpdateItem>>().ProducesProblem(404);
        item.MapPost("/updates", PostUpdateAsync).WithSummary("Post a progress update, obstacle or delay reason.")
            .Produces<UpdateItem>(201).ProducesProblem(400).ProducesProblem(403);
        item.MapPost("/update-requests", RequestUpdateAsync).WithMetadata(new HasPermissionAttribute(Permissions.WorkItems.Manage))
            .WithSummary("Ask the owner for an update.").Produces(201).ProducesProblem(400).ProducesProblem(409);
        item.MapGet("/comments", CommentsAsync).WithSummary("Comments, oldest first.").Produces<PagedResult<CommentItem>>().ProducesProblem(404);
        item.MapPost("/comments", AddCommentAsync).WithSummary("Comment, with mentions.").Produces<CommentItem>(201).ProducesProblem(400);
        item.MapPut("/comments/{commentId:guid}", EditCommentAsync).WithSummary("Edit my comment.").Produces<CommentItem>().ProducesProblem(403);
        item.MapDelete("/comments/{commentId:guid}", DeleteCommentAsync).WithSummary("Delete my comment.").Produces(204).ProducesProblem(403);
        item.MapPost("/archive", (Guid id, [FromBody] ReasonRequest body, ICommandHandler<ArchiveWorkItemCommand, VersionResponse> h,
                CancellationToken ct) => ArchiveAsync(id, true, body, h, ct))
            .WithMetadata(new HasPermissionAttribute(Permissions.WorkItems.Archive))
            .WithSummary("Archive a closed or cancelled item (read-only afterwards).").Produces<VersionResponse>().ProducesProblem(400).ProducesProblem(409);
        item.MapPost("/unarchive", (Guid id, [FromBody] ReasonRequest body, ICommandHandler<ArchiveWorkItemCommand, VersionResponse> h,
                CancellationToken ct) => ArchiveAsync(id, false, body, h, ct))
            .WithMetadata(new HasPermissionAttribute(Permissions.WorkItems.Archive))
            .WithSummary("Restore from the archive, back to its status.").Produces<VersionResponse>().ProducesProblem(400).ProducesProblem(409);
        g.MapDelete("/{id:guid}", DeleteAsync).WithMetadata(read, new HasPermissionAttribute(Permissions.WorkItems.Delete))
            .RequireRateLimiting(RateLimitPolicies.WorkItemDelete)
            .WithSummary("Permanently delete an archived item after the waiting period: reason, typed reference and password.")
            .Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(423);
        item.MapGet("/mentionable", MentionableAsync).WithSummary("People who can see the item (for mentions).")
            .Produces<IReadOnlyList<PersonOption>>().ProducesProblem(404);
    }

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();

    private static async Task<IResult> ArchiveAsync(Guid id, bool archive, ReasonRequest body,
        ICommandHandler<ArchiveWorkItemCommand, VersionResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new ArchiveWorkItemCommand(id, archive, body.Reason, body.Version), ct));

    private static async Task<IResult> DeleteAsync(Guid id, [FromBody] DeleteWorkItemRequest body, ICommandHandler<DeleteWorkItemCommand> h,
        CancellationToken ct)
    {
        var r = await h.HandleAsync(new DeleteWorkItemCommand(id, body), ct);
        return r.IsSuccess ? Results.NoContent() : r.ToProblem();
    }

    private static async Task<IResult> MetaAsync(IQueryHandler<GetWorkItemMetaQuery, WorkItemMeta> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new GetWorkItemMetaQuery(), ct));

    private static WorkItemListQuery Query(string? tab, string? q, Guid[]? categoryId, string[]? status, string[]? priority,
        string[]? confidentiality, Guid? ownerId, DateOnly? dueFrom, DateOnly? dueTo, DateOnly? closedFrom, DateOnly? closedTo, bool? overdue,
        string? sort, int? page, int? pageSize) =>
        new(tab, q, categoryId, status, priority, confidentiality, ownerId, dueFrom, dueTo, closedFrom, closedTo, overdue, sort, page ?? 1,
            pageSize ?? 25);

    private static async Task<IResult> ListAsync(IQueryHandler<ListWorkItemsQuery, PagedResult<WorkItemListItem>> h, CancellationToken ct,
        string? tab = null, string? q = null, [FromQuery] Guid[]? categoryId = null, [FromQuery] string[]? status = null,
        [FromQuery] string[]? priority = null, [FromQuery] string[]? confidentiality = null, Guid? ownerId = null, DateOnly? dueFrom = null,
        DateOnly? dueTo = null, DateOnly? closedFrom = null, DateOnly? closedTo = null, bool? overdue = null, string? sort = null,
        int? page = null, int? pageSize = null) =>
        Ok(await h.HandleAsync(new ListWorkItemsQuery(Query(tab, q, categoryId, status, priority, confidentiality, ownerId, dueFrom, dueTo,
            closedFrom, closedTo, overdue, sort, page, pageSize)), ct));

    private static async Task<IResult> CountsAsync(IQueryHandler<CountWorkItemsQuery, WorkItemCounts> h, CancellationToken ct,
        string? q = null, [FromQuery] Guid[]? categoryId = null, [FromQuery] string[]? status = null,
        [FromQuery] string[]? priority = null, [FromQuery] string[]? confidentiality = null, Guid? ownerId = null, DateOnly? dueFrom = null,
        DateOnly? dueTo = null, DateOnly? closedFrom = null, DateOnly? closedTo = null, bool? overdue = null) =>
        Ok(await h.HandleAsync(new CountWorkItemsQuery(Query(null, q, categoryId, status, priority, confidentiality, ownerId, dueFrom, dueTo,
            closedFrom, closedTo, overdue, null, 1, 25)), ct));

    private static async Task<IResult> MyClosureRequestsAsync(IQueryHandler<GetMyClosureRequestsQuery, IReadOnlyList<MyClosureRequestItem>> h,
        CancellationToken ct) => Ok(await h.HandleAsync(new GetMyClosureRequestsQuery(), ct));

    private static async Task<IResult> CreateAsync([FromBody] CreateWorkItemRequest request,
        ICommandHandler<CreateWorkItemCommand, CreateWorkItemResponse> h, CancellationToken ct)
    {
        var r = await h.HandleAsync(new CreateWorkItemCommand(request), ct);
        return r.IsSuccess ? Results.Created($"/api/work-items/{r.Value.Reference}", r.Value) : r.ToProblem();
    }

    private static async Task<IResult> GetAsync(string reference, IQueryHandler<GetWorkItemQuery, WorkItemDetail> h, HttpContext http,
        CancellationToken ct)
    {
        var r = await h.HandleAsync(new GetWorkItemQuery(reference), ct);
        if (r.IsFailure) return r.ToProblem();
        // The answer depends on who asks (allowed actions): private, revalidated every time. The ETag is a hash of
        // this caller's answer, not the row version, because names, photos, availability and permissions change it too (P12).
        http.Response.Headers.CacheControl = "private, no-cache";
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(r.Value,
            http.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions);
        var etag = "W/\"" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(json).AsSpan(0, 16)) + "\"";
        http.Response.Headers.ETag = etag;
        if (http.Request.Headers.IfNoneMatch.Any(v => v is not null && v.Split(',').Any(t => t.Trim() == etag)))
            return Results.StatusCode(StatusCodes.Status304NotModified);
        return Results.Bytes(json, "application/json; charset=utf-8");
    }

    private static async Task<IResult> UpdateAsync(Guid id, [FromBody] UpdateWorkItemRequest request,
        ICommandHandler<UpdateWorkItemCommand, VersionResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new UpdateWorkItemCommand(id, request), ct));

    private static async Task<IResult> StatusAsync(Guid id, string action, ReasonRequest body,
        ICommandHandler<ChangeWorkItemStatusCommand, VersionResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new ChangeWorkItemStatusCommand(id, action, body.Reason, body.Version), ct));

    private static async Task<IResult> CloseAsync(Guid id, [FromBody] CloseWorkItemRequest request,
        ICommandHandler<CloseWorkItemCommand, CloseWorkItemResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new CloseWorkItemCommand(id, request), ct));

    private static async Task<IResult> ApproversAsync(Guid id, IQueryHandler<GetClosureApproversQuery, IReadOnlyList<PersonOption>> h,
        CancellationToken ct) => Ok(await h.HandleAsync(new GetClosureApproversQuery(id), ct));

    private static async Task<IResult> DecideAsync(Guid id, string decision, string? note, ICommandHandler<DecideClosureCommand> h, CancellationToken ct)
    {
        var r = await h.HandleAsync(new DecideClosureCommand(id, decision, note), ct);
        return r.IsSuccess ? Results.NoContent() : r.ToProblem();
    }

    private static async Task<IResult> TransferAsync(Guid id, [FromBody] TransferWorkItemRequest request,
        ICommandHandler<TransferWorkItemCommand, VersionResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new TransferWorkItemCommand(id, request), ct));

    private static async Task<IResult> PeopleAsync(Guid id, [FromBody] SetPeopleRequest request,
        ICommandHandler<SetWorkItemPeopleCommand, VersionResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new SetWorkItemPeopleCommand(id, request), ct));

    private static async Task<IResult> ConfidentialityAsync(Guid id, [FromBody] ChangeConfidentialityRequest request,
        ICommandHandler<ChangeConfidentialityCommand, VersionResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new ChangeConfidentialityCommand(id, request), ct));

    private static async Task<IResult> ActivityAsync(Guid id, IQueryHandler<GetWorkItemActivityQuery, PagedResult<ActivityItem>> h,
        CancellationToken ct, int page = 1, int pageSize = 50) => Ok(await h.HandleAsync(new GetWorkItemActivityQuery(id, page, pageSize), ct));

    private static async Task<IResult> UpdatesAsync(Guid id, IQueryHandler<GetWorkItemUpdatesQuery, PagedResult<UpdateItem>> h,
        CancellationToken ct, int page = 1, int pageSize = 20) => Ok(await h.HandleAsync(new GetWorkItemUpdatesQuery(id, page, pageSize), ct));

    private static async Task<IResult> PostUpdateAsync(Guid id, [FromBody] PostUpdateRequest request,
        ICommandHandler<PostWorkItemUpdateCommand, UpdateItem> h, CancellationToken ct)
    {
        var r = await h.HandleAsync(new PostWorkItemUpdateCommand(id, request), ct);
        return r.IsSuccess ? Results.Created($"/api/work-items/{id}/updates", r.Value) : r.ToProblem();
    }

    private static async Task<IResult> RequestUpdateAsync(Guid id, [FromBody] RequestUpdateRequest request,
        ICommandHandler<RequestWorkItemUpdateCommand> h, CancellationToken ct)
    {
        var r = await h.HandleAsync(new RequestWorkItemUpdateCommand(id, request.Message), ct);
        return r.IsSuccess ? Results.StatusCode(StatusCodes.Status201Created) : r.ToProblem();
    }

    private static async Task<IResult> CommentsAsync(Guid id, IQueryHandler<GetWorkItemCommentsQuery, PagedResult<CommentItem>> h,
        CancellationToken ct, int page = 1, int pageSize = 100) => Ok(await h.HandleAsync(new GetWorkItemCommentsQuery(id, page, pageSize), ct));

    private static async Task<IResult> AddCommentAsync(Guid id, [FromBody] CommentRequest request,
        ICommandHandler<AddWorkItemCommentCommand, CommentItem> h, CancellationToken ct)
    {
        var r = await h.HandleAsync(new AddWorkItemCommentCommand(id, request), ct);
        return r.IsSuccess ? Results.Created($"/api/work-items/{id}/comments/{r.Value.Id}", r.Value) : r.ToProblem();
    }

    private static async Task<IResult> EditCommentAsync(Guid id, Guid commentId, [FromBody] CommentRequest request,
        ICommandHandler<EditWorkItemCommentCommand, CommentItem> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new EditWorkItemCommentCommand(id, commentId, request), ct));

    private static async Task<IResult> DeleteCommentAsync(Guid id, Guid commentId, ICommandHandler<DeleteWorkItemCommentCommand> h, CancellationToken ct)
    {
        var r = await h.HandleAsync(new DeleteWorkItemCommentCommand(id, commentId), ct);
        return r.IsSuccess ? Results.NoContent() : r.ToProblem();
    }

    private static async Task<IResult> MentionableAsync(Guid id, IQueryHandler<GetMentionableQuery, IReadOnlyList<PersonOption>> h,
        CancellationToken ct, string? q = null) => Ok(await h.HandleAsync(new GetMentionableQuery(id, q), ct));
}

/// <summary>/api/people (A12): the people picker for any signed-in user. Active users only, no admin data.</summary>
internal sealed class PeopleEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app) =>
        app.MapGroup("/api/people").WithTags("People").RequireAuthorization()
            .MapGet("/", async (IQueryHandler<SearchPeopleQuery, IReadOnlyList<PersonOption>> h, CancellationToken ct,
                string? q = null, string? permission = null, int take = 20) =>
            {
                var r = await h.HandleAsync(new SearchPeopleQuery(q, permission, take), ct);
                return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();
            })
            .WithMetadata(new AnyAuthenticatedUserAttribute())
            .WithSummary("Find active people by name; ?permission= keeps only holders (e.g. work_items.read).")
            .Produces<IReadOnlyList<PersonOption>>().ProducesProblem(400);
}

/// <summary>/api/admin/work-item-settings (03-design §12).</summary>
internal sealed class WorkItemSettingsEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/admin/work-item-settings").WithTags("Work items").RequireAuthorization()
            .WithMetadata(new HasPermissionAttribute(Permissions.Configuration.Manage));
        g.MapGet("/", async (IQueryHandler<GetWorkItemSettingsQuery, WorkItemSettingsDto> h, CancellationToken ct) =>
        {
            var r = await h.HandleAsync(new GetWorkItemSettingsQuery(), ct);
            return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();
        }).WithSummary("Work item settings.").Produces<WorkItemSettingsDto>();
        g.MapPut("/", async ([FromBody] UpdateWorkItemSettingsRequest request,
            ICommandHandler<UpdateWorkItemSettingsCommand, WorkItemSettingsDto> h, CancellationToken ct) =>
        {
            var r = await h.HandleAsync(new UpdateWorkItemSettingsCommand(request), ct);
            return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();
        }).WithSummary("Change work item settings.").Produces<WorkItemSettingsDto>().ProducesProblem(400);
    }
}

/// <summary>/api/admin/deleted-records (11 §5): tombstones for holders of work_items.delete or audit.read.</summary>
internal sealed class DeletedRecordEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/admin/deleted-records").WithTags("Deleted records").RequireAuthorization()
            .WithMetadata(new HasAnyPermissionAttribute(Permissions.WorkItems.Delete, Permissions.Audit.Read));
        g.MapGet("/", async (IQueryHandler<ListDeletedRecordsQuery, PagedResult<DeletedRecordItem>> h, CancellationToken ct, string? kind = null,
                DateOnly? from = null, DateOnly? to = null, string? q = null, int? page = null, int? pageSize = null) =>
            {
                var r = await h.HandleAsync(new ListDeletedRecordsQuery(new DeletedRecordQuery(kind, from, to, q, page ?? 1, pageSize ?? 25)), ct);
                return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();
            })
            .WithSummary("Deleted records, newest first.").Produces<PagedResult<DeletedRecordItem>>();
        g.MapGet("/{id:guid}", async (Guid id, IQueryHandler<GetDeletedRecordQuery, DeletedRecordDetail> h, CancellationToken ct) =>
            {
                var r = await h.HandleAsync(new GetDeletedRecordQuery(id), ct);
                return r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();
            })
            .WithSummary("One deleted record: dates, people, reasons and counts (no content).").Produces<DeletedRecordDetail>().ProducesProblem(404);
    }
}
