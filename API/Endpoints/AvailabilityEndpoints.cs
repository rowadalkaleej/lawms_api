using Application.Abstractions.Authentication;
using Application.DTOs.Employees;
using Application.Features.Availability;
using Domain.Constants;
using Infrastructure.Authorization;

namespace API.Endpoints;

/// <summary>Availability (feature 03, 05-api §3).</summary>
internal sealed class AvailabilityEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/availability/unavailable", ListAsync).WithTags("Availability").RequireAuthorization()
            .WithMetadata(new AnyAuthenticatedUserAttribute())
            .WithSummary("People not available today.").Produces<IReadOnlyList<UnavailableUserItem>>();

        app.MapPut("/api/users/{id:guid}/availability", SetForUserAsync).WithTags("Availability").RequireAuthorization()
            .WithMetadata(new HasPermissionAttribute(Permissions.Availability.Manage))
            .WithSummary("Mark a person available / not available.")
            .Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);

        var me = app.MapGroup("/api/me/availability").WithTags("Availability").RequireAuthorization();
        me.MapGet("/", GetMineAsync).WithMetadata(new SelfScopedAttribute())
            .WithSummary("My availability.").Produces<AvailabilityDto>();
        me.MapPut("/", SetMineAsync).WithMetadata(new SelfScopedAttribute())
            .WithSummary("Mark myself available / not available.").Produces(204).ProducesProblem(400);
    }

    private static async Task<IResult> ListAsync(IQueryHandler<GetUnavailableUsersQuery, IReadOnlyList<UnavailableUserItem>> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetUnavailableUsersQuery(), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> SetForUserAsync(
        Guid id, [FromBody] SetAvailabilityRequest request, ICommandHandler<SetAvailabilityCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SetAvailabilityCommand(id, request), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> GetMineAsync(ICurrentUser user, IQueryHandler<GetAvailabilityQuery, AvailabilityDto> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetAvailabilityQuery(user.UserId), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> SetMineAsync(
        ICurrentUser user, [FromBody] SetAvailabilityRequest request, ICommandHandler<SetAvailabilityCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SetAvailabilityCommand(user.UserId, request), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }
}
