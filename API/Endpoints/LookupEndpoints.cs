using Application.DTOs.Admin;
using Application.DTOs.Employees;
using Application.Features.Lookups;
using Domain.Constants;
using Infrastructure.Authorization;
using Microsoft.Net.Http.Headers;

namespace API.Endpoints;

/// <summary>/api/lookups: configuration lists (feature 03, 05-api §4).</summary>
internal sealed class LookupEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/lookups").WithTags("Configuration lists").RequireAuthorization();
        var manage = new HasPermissionAttribute(Permissions.Configuration.Manage);

        group.MapGet("/", GetBundleAsync).WithMetadata(new AnyAuthenticatedUserAttribute())
            .WithSummary("Active list values and system values, with an ETag.").Produces<LookupBundle>().Produces(304);
        group.MapGet("/{listKey}", ListAsync).WithMetadata(manage)
            .WithSummary("All values of a list, inactive included.").Produces<IReadOnlyList<LookupItemDto>>().ProducesProblem(404);
        group.MapPost("/{listKey}", CreateAsync).WithMetadata(manage)
            .WithSummary("Add a value.").Produces<CreatedResponse>(201).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        group.MapPut("/{listKey}/order", ReorderAsync).WithMetadata(manage)
            .WithSummary("Set the order of all values of a list.").Produces(204).ProducesProblem(400).ProducesProblem(404);
        group.MapPut("/{listKey}/{id:guid}", UpdateAsync).WithMetadata(manage)
            .WithSummary("Rename / recolour a value.").Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        group.MapPost("/{listKey}/{id:guid}/activate", (string listKey, Guid id, ICommandHandler<SetLookupItemActiveCommand> h, CancellationToken ct) =>
                SetActiveAsync(listKey, id, true, h, ct))
            .WithMetadata(manage).WithSummary("Activate a value.").Produces(204).ProducesProblem(404);
        group.MapPost("/{listKey}/{id:guid}/deactivate", (string listKey, Guid id, ICommandHandler<SetLookupItemActiveCommand> h, CancellationToken ct) =>
                SetActiveAsync(listKey, id, false, h, ct))
            .WithMetadata(manage).WithSummary("Deactivate a value (kept for existing records).").Produces(204).ProducesProblem(404);
    }

    private static async Task<IResult> GetBundleAsync(HttpContext http, IQueryHandler<GetLookupBundleQuery, LookupBundle> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetLookupBundleQuery(), ct);
        if (result.IsFailure)
            return result.ToProblem();

        var etag = new EntityTagHeaderValue($"\"{result.Value.Version}\"");
        http.Response.Headers.CacheControl = "private, no-cache";
        http.Response.Headers.ETag = etag.ToString();
        var ifNoneMatch = http.Request.Headers.IfNoneMatch.ToString();
        if (!string.IsNullOrEmpty(ifNoneMatch)
            && EntityTagHeaderValue.TryParseList([.. ifNoneMatch.Split(',')], out var tags)
            && tags.Any(t => t.Compare(etag, useStrongComparison: false)))
            return Results.StatusCode(StatusCodes.Status304NotModified);
        return Results.Ok(result.Value);
    }

    private static async Task<IResult> ListAsync(string listKey, IQueryHandler<GetLookupListQuery, IReadOnlyList<LookupItemDto>> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetLookupListQuery(listKey), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> CreateAsync(
        string listKey, [FromBody] CreateLookupItemRequest request, ICommandHandler<CreateLookupItemCommand, CreatedResponse> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new CreateLookupItemCommand(listKey, request), ct);
        return result.IsSuccess ? Results.Created($"/api/lookups/{listKey}/{result.Value.Id}", result.Value) : result.ToProblem();
    }

    private static async Task<IResult> UpdateAsync(
        string listKey, Guid id, [FromBody] UpdateLookupItemRequest request, ICommandHandler<UpdateLookupItemCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new UpdateLookupItemCommand(listKey, id, request), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> SetActiveAsync(string listKey, Guid id, bool isActive, ICommandHandler<SetLookupItemActiveCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SetLookupItemActiveCommand(listKey, id, isActive), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> ReorderAsync(
        string listKey, [FromBody] OrderRequest request, ICommandHandler<ReorderLookupItemsCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new ReorderLookupItemsCommand(listKey, request.Ids), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }
}
