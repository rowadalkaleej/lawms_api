using Application.DTOs.Admin;
using Application.Features.Roles;
using Domain.Constants;
using Infrastructure.Authorization;

namespace API.Endpoints;

/// <summary>/api/roles (05-api §3).</summary>
internal sealed class RoleEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/roles").WithTags("Roles").RequireAuthorization();

        group.MapGet("/", GetRolesAsync).WithMetadata(new HasPermissionAttribute(Permissions.Roles.Read))
            .WithSummary("All roles with member and permission counts.").Produces<IReadOnlyList<RoleListItem>>();
        group.MapGet("/{id:guid}", GetRoleAsync).WithMetadata(new HasPermissionAttribute(Permissions.Roles.Read))
            .WithSummary("One role with its permissions.").Produces<RoleDetail>().ProducesProblem(404);
        group.MapPost("/", CreateRoleAsync).WithMetadata(new HasPermissionAttribute(Permissions.Roles.Create))
            .WithSummary("Create a custom role.").Produces<CreatedResponse>(201).ProducesProblem(400).ProducesProblem(409);
        group.MapPut("/{id:guid}", UpdateRoleAsync).WithMetadata(new HasPermissionAttribute(Permissions.Roles.Update))
            .WithSummary("Update labels and status (system roles: labels only).")
            .Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        group.MapDelete("/{id:guid}", DeleteRoleAsync).WithMetadata(new HasPermissionAttribute(Permissions.Roles.Delete))
            .WithSummary("Delete a custom role without members.").Produces(204).ProducesProblem(404).ProducesProblem(409);
        group.MapPut("/{id:guid}/permissions", SetPermissionsAsync)
            .WithMetadata(new HasPermissionAttribute(Permissions.PermissionsAdmin.AssignToRole),
                new HasPermissionAttribute(Permissions.PermissionsAdmin.RemoveFromRole))
            .WithSummary("Replace the permissions of a role.").Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
    }

    private static async Task<IResult> GetRolesAsync(IQueryHandler<GetRolesQuery, IReadOnlyList<RoleListItem>> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetRolesQuery(), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> GetRoleAsync(Guid id, IQueryHandler<GetRoleByIdQuery, RoleDetail> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetRoleByIdQuery(id), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> CreateRoleAsync(
        [FromBody] CreateRoleRequest request, ICommandHandler<CreateRoleCommand, CreatedResponse> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new CreateRoleCommand(request), ct);
        return result.IsSuccess ? Results.Created($"/api/roles/{result.Value.Id}", result.Value) : result.ToProblem();
    }

    private static async Task<IResult> UpdateRoleAsync(
        Guid id, [FromBody] UpdateRoleRequest request, ICommandHandler<UpdateRoleCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new UpdateRoleCommand(id, request), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> DeleteRoleAsync(Guid id, ICommandHandler<DeleteRoleCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new DeleteRoleCommand(id), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> SetPermissionsAsync(
        Guid id, [FromBody] SetRolePermissionsRequest request, ICommandHandler<SetRolePermissionsCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SetRolePermissionsCommand(id, request.Permissions), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }
}
