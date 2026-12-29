using API.Security;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Constants;
using Infrastructure.Authorization;

namespace API.Endpoints;

/// <summary>/api/handovers: restricted records whose assigned person has left (feature 10, 09 §5) and documents with nobody left (feature 11, C12). Rows show no title or content.</summary>
internal sealed class HandoverEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/handovers").WithTags("Handovers").RequireAuthorization().WithMetadata(
            new HasAnyPermissionAttribute(Permissions.WorkItems.Transfer, Permissions.Correspondence.Manage, Permissions.Reports.Manage, Permissions.Documents.Manage));
        g.MapGet("/", async (IHandoverService s, CancellationToken ct) => TypedResults.Ok(await s.ListAsync(ct)))
            .WithSummary("Restricted records with no active owner: kind, reference and who left.").Produces<IReadOnlyList<HandoverRow>>();
        g.MapPost("/", async ([FromBody] HandoverRequest body, IHandoverService s, CancellationToken ct) => NoContent(await s.HandOverAsync(body, ct)))
            .RequireRateLimiting(RateLimitPolicies.WorkItemWrite)
            .WithSummary("Give such a record to someone else by reference, with a reason. Never to yourself.")
            .Produces(204).ProducesProblem(400).ProducesProblem(404);
    }

    private static IResult NoContent(Result r) => r.IsSuccess ? Results.NoContent() : r.ToProblem();
}
