using API.Security;
using Application.Abstractions.Pagination;
using Application.DTOs.Routings;
using Application.Features.Routings;
using Domain.Constants;
using Infrastructure.Authorization;

namespace API.Endpoints;

/// <summary>
/// /api/inbox and /api/routings (feature 07, 05-api §1). Every route needs <c>inbox.read</c>; routings answer 404 when the
/// caller is not a party or can't open the record. Writes take <c>version</c> (409 when stale) and are rate limited per user.
/// </summary>
internal sealed class InboxEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var read = new HasPermissionAttribute(Permissions.Inbox.Read);

        var inbox = app.MapGroup("/api/inbox").WithTags("Inbox").RequireAuthorization().WithMetadata(read);
        inbox.MapGet("/meta", async (IQueryHandler<GetInboxMetaQuery, InboxMeta> h, CancellationToken ct) => Ok(await h.HandleAsync(new GetInboxMetaQuery(), ct)))
            .WithSummary("Purposes and their rules, statuses, priorities and the settings the forms need.").Produces<InboxMeta>();
        inbox.MapGet("/", async (string? tab, string[]? purpose, string? kind, string[]? priority, bool? overdue, Guid? other, string? q, string? sort,
                int? page, int? pageSize, IQueryHandler<ListInboxQuery, PagedResult<InboxRow>> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new ListInboxQuery(new InboxQuery(tab, purpose, kind, priority, overdue, other, q, sort, page ?? 1, pageSize ?? 25)), ct)))
            .WithSummary("My routings in a tab (pending, information, awaiting, returned, completed, received).")
            .Produces<PagedResult<InboxRow>>().ProducesProblem(400);
        inbox.MapGet("/sent", async (string? purpose, string? kind, string? q, int? page, int? pageSize,
                IQueryHandler<ListSentQuery, PagedResult<SentRow>> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new ListSentQuery(new SentQuery(purpose, kind, q, page ?? 1, pageSize ?? 25)), ct)))
            .WithSummary("What I sent, one row per send with each recipient's status.").Produces<PagedResult<SentRow>>().ProducesProblem(400);
        inbox.MapGet("/counts", async (IQueryHandler<GetInboxCountsQuery, InboxCounts> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new GetInboxCountsQuery(), ct)))
            .WithSummary("Tab counts and the badge (cached 30 seconds).").Produces<InboxCounts>();

        var r = app.MapGroup("/api/routings").WithTags("Inbox").RequireAuthorization().WithMetadata(read);
        r.MapGet("/options", async (string subjectKind, Guid subjectId, IQueryHandler<GetRoutingOptionsQuery, RoutingOptions> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new GetRoutingOptionsQuery(subjectKind, subjectId), ct)))
            .WithSummary("Purposes the caller may send on a record, and its active delegation.").Produces<RoutingOptions>().ProducesProblem(404);
        r.MapPost("/preview", async ([FromBody] PreviewRoutingRequest body, ICommandHandler<PreviewRoutingCommand, RoutingPreview> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new PreviewRoutingCommand(body), ct)))
            .WithSummary("Where each picked person stands: ok, will be added as member, or refused.").Produces<RoutingPreview>().ProducesProblem(404);
        r.MapPost("/", async ([FromBody] SendRoutingRequest body, ICommandHandler<SendRoutingCommand, SendRoutingResponse> h, CancellationToken ct) =>
            {
                var res = await h.HandleAsync(new SendRoutingCommand(body), ct);
                return res.IsSuccess ? Results.Created($"/api/routings/{res.Value.Routings[0].Reference}", res.Value) : res.ToProblem();
            }).RequireRateLimiting(RateLimitPolicies.RoutingWrite)
            .WithSummary("Send a work item or task to one or more people for a purpose (one routing per recipient).")
            .Produces<SendRoutingResponse>(201).ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        r.MapGet("/{reference}", async (string reference, IQueryHandler<GetRoutingQuery, RoutingDetail> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new GetRoutingQuery(reference), ct)))
            .WithSummary("One routing by reference (RT-2026-00041), with its chain and allowed actions.").Produces<RoutingDetail>().ProducesProblem(404);

        var one = r.MapGroup("/{id:guid}");
        one.MapGet("/chain", async (Guid id, IQueryHandler<GetRoutingChainQuery, RoutingChain> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new GetRoutingChainQuery(id), ct)))
            .WithSummary("Who sent it to me and to whom I forwarded it.").Produces<RoutingChain>().ProducesProblem(404);
        foreach (var (route, action) in new[]
                 {
                     ("acknowledge", RoutingActions.Acknowledge), ("start", RoutingActions.Start), ("mark-read", RoutingActions.MarkRead),
                     ("complete", RoutingActions.Complete), ("return", RoutingActions.Return), ("cancel", RoutingActions.Cancel),
                 })
            one.MapPost("/" + route, async (Guid id, [FromBody] RoutingActionBody body, ICommandHandler<RoutingActionCommand, RoutingVersionResponse> h,
                    CancellationToken ct) => Ok(await h.HandleAsync(new RoutingActionCommand(id, action, body.Response ?? body.Reason, body.Version), ct)))
                .RequireRateLimiting(RateLimitPolicies.RoutingWrite)
                .WithSummary($"Routing: {route}.").Produces<RoutingVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        one.MapPost("/forward", async (Guid id, [FromBody] ForwardRoutingRequest body, ICommandHandler<ForwardRoutingCommand, SendRoutingResponse> h,
                CancellationToken ct) =>
            {
                var res = await h.HandleAsync(new ForwardRoutingCommand(id, body), ct);
                return res.IsSuccess ? Results.Created($"/api/routings/{res.Value.Routings[0].Reference}", res.Value) : res.ToProblem();
            }).RequireRateLimiting(RateLimitPolicies.RoutingWrite)
            .WithSummary("Forward a routing I received (creates child routings).")
            .Produces<SendRoutingResponse>(201).ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);

        // History sections on the records (03-design §13).
        app.MapGet("/api/work-items/{id:guid}/routings", async (Guid id, bool? includeTasks, int? page, int? pageSize,
                IQueryHandler<GetRoutingHistoryQuery, PagedResult<RoutingHistoryRow>> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new GetRoutingHistoryQuery(RoutingSubjectKinds.WorkItem, id, includeTasks ?? false, page ?? 1, pageSize ?? 50), ct)))
            .WithTags("Inbox").RequireAuthorization().WithMetadata(new HasPermissionAttribute(Permissions.WorkItems.Read))
            .WithSummary("Routings of a work item (and optionally its tasks), newest first.").Produces<PagedResult<RoutingHistoryRow>>().ProducesProblem(404);
        app.MapGet("/api/tasks/{id:guid}/routings", async (Guid id, int? page, int? pageSize,
                IQueryHandler<GetRoutingHistoryQuery, PagedResult<RoutingHistoryRow>> h, CancellationToken ct) =>
                Ok(await h.HandleAsync(new GetRoutingHistoryQuery(RoutingSubjectKinds.Task, id, false, page ?? 1, pageSize ?? 50), ct)))
            .WithTags("Inbox").RequireAuthorization().WithMetadata(new HasPermissionAttribute(Permissions.Tasks.Read))
            .WithSummary("Routings of a task, newest first.").Produces<PagedResult<RoutingHistoryRow>>().ProducesProblem(404);

        var settings = app.MapGroup("/api/admin/inbox-settings").WithTags("Inbox").RequireAuthorization()
            .WithMetadata(new HasPermissionAttribute(Permissions.Configuration.Manage));
        settings.MapGet("/", async (IQueryHandler<GetInboxSettingsQuery, InboxSettingsDto> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new GetInboxSettingsQuery(), ct))).WithSummary("Inbox settings.").Produces<InboxSettingsDto>();
        settings.MapPut("/", async ([FromBody] UpdateInboxSettingsRequest body, ICommandHandler<UpdateInboxSettingsCommand, InboxSettingsDto> h,
            CancellationToken ct) => Ok(await h.HandleAsync(new UpdateInboxSettingsCommand(body), ct)))
            .WithSummary("Change inbox settings.").Produces<InboxSettingsDto>().ProducesProblem(400);
    }

    /// <summary>Body of the routing actions: version, plus a response (complete) or a reason (return, cancel).</summary>
    public sealed record RoutingActionBody(uint Version, string? Response = null, string? Reason = null);

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();
}
