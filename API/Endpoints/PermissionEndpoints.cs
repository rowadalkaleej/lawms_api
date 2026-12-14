using Application.DTOs.Admin;
using Application.Features.Permissions;
using Domain.Constants;
using Infrastructure.Authorization;

namespace API.Endpoints;

/// <summary>/api/permissions (05-api §4).</summary>
internal sealed class PermissionEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/permissions").WithTags("Permissions").RequireAuthorization();

        group.MapGet("/", GetCatalogAsync).WithMetadata(new HasPermissionAttribute(Permissions.PermissionsAdmin.Read))
            .WithSummary("The permission catalog with en / ar labels.").Produces<IReadOnlyList<PermissionGroup>>();
        group.MapGet("/matrix", GetMatrixAsync).WithMetadata(new HasPermissionAttribute(Permissions.PermissionsAdmin.Read))
            .WithSummary("Role × permission matrix.").Produces<PermissionMatrix>();
        group.MapPatch("/matrix", SetCellAsync)
            .WithMetadata(new HasAnyPermissionAttribute(Permissions.PermissionsAdmin.AssignToRole, Permissions.PermissionsAdmin.RemoveFromRole))
            .WithSummary("Toggle one matrix cell (grant needs assign_to_role, remove needs remove_from_role).")
            .Produces(204).ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
    }

    private static async Task<IResult> GetCatalogAsync(
        IQueryHandler<GetPermissionCatalogQuery, IReadOnlyList<PermissionGroup>> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetPermissionCatalogQuery(), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> GetMatrixAsync(IQueryHandler<GetPermissionMatrixQuery, PermissionMatrix> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetPermissionMatrixQuery(), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> SetCellAsync(
        [FromBody] MatrixCellRequest request, ICommandHandler<SetMatrixCellCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SetMatrixCellCommand(request), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }
}
