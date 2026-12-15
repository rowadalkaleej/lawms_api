using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Auths;
using Application.DTOs.Employees;
using Application.Features.Permissions;
using Application.Features.Photos;
using Application.Features.Users;
using Microsoft.Net.Http.Headers;
using Domain.Constants;
using Infrastructure.Authorization;

namespace API.Endpoints;

/// <summary>/api/users (05-api §2).</summary>
internal sealed class UserEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/users").WithTags("Users").RequireAuthorization();

        group.MapGet("/", GetUsersAsync).WithMetadata(new HasPermissionAttribute(Permissions.Users.Read))
            .WithSummary("Paged user list.").Produces<PagedResult<UserListItem>>().ProducesProblem(400);
        group.MapGet("/{id:guid}", GetUserAsync).WithMetadata(new HasPermissionAttribute(Permissions.Users.Read))
            .WithSummary("One user.").Produces<UserDetail>().ProducesProblem(404);
        group.MapGet("/{id:guid}/photo", GetPhotoAsync).WithMetadata(new AnyAuthenticatedUserAttribute())
            .WithSummary("A user's profile picture (WebP); ?size=96, 320 (default) or 1080 picks the smallest stored size at least that big. Any signed-in user; 404 when none or inactive.")
            .Produces(200, contentType: "image/webp").Produces(304).ProducesProblem(404);
        group.MapPost("/", CreateUserAsync)
            .WithMetadata(new HasPermissionAttribute(Permissions.Users.Create), new HasPermissionAttribute(Permissions.Roles.AssignToUser))
            .WithSummary("Create a user with a job title (its roles are added); a generated temporary password is returned once.")
            .Produces<CreateUserResponse>(201).ProducesProblem(400).ProducesProblem(409);
        group.MapPut("/{id:guid}", UpdateUserAsync).WithMetadata(new HasPermissionAttribute(Permissions.Users.Update))
            .WithSummary("Update profile fields; changing the job title also needs roles.assign_to_user + roles.remove_from_user.")
            .Produces(204).ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        group.MapGet("/{id:guid}/job-title-preview", JobTitlePreviewAsync).WithMetadata(new HasPermissionAttribute(Permissions.Users.Update))
            .WithSummary("Roles the person would gain / lose with this job title (nothing saved).")
            .Produces<UserRoleChange>().ProducesProblem(404);
        group.MapPost("/{id:guid}/activate", (Guid id, ICommandHandler<SetUserActiveCommand> h, CancellationToken ct) => SetActiveAsync(id, true, h, ct))
            .WithMetadata(new HasPermissionAttribute(Permissions.Users.SetActive))
            .WithSummary("Activate a user.").Produces(204).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        group.MapPost("/{id:guid}/deactivate", (Guid id, ICommandHandler<SetUserActiveCommand> h, CancellationToken ct) => SetActiveAsync(id, false, h, ct))
            .WithMetadata(new HasPermissionAttribute(Permissions.Users.SetActive))
            .WithSummary("Deactivate a user and end their sessions.").Produces(204).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        group.MapPost("/{id:guid}/unlock", UnlockAsync).WithMetadata(new HasPermissionAttribute(Permissions.Users.Unlock))
            .WithSummary("Clear a lockout.").Produces(204).ProducesProblem(404);
        group.MapPost("/{id:guid}/reset-password", ResetPasswordAsync).WithMetadata(new HasPermissionAttribute(Permissions.Users.ResetPassword))
            .WithSummary("Set a temporary password; the user must change it at next sign-in.")
            .Produces<AdminResetPasswordResponse>().ProducesProblem(400).ProducesProblem(404);
        group.MapGet("/{id:guid}/roles", GetRolesAsync).WithMetadata(new HasPermissionAttribute(Permissions.Roles.Read))
            .WithSummary("Roles of a user.").Produces<IReadOnlyList<UserRoleItem>>().ProducesProblem(404);
        group.MapPut("/{id:guid}/roles", SetRolesAsync)
            .WithMetadata(new HasPermissionAttribute(Permissions.Roles.AssignToUser), new HasPermissionAttribute(Permissions.Roles.RemoveFromUser))
            .WithSummary("Replace the direct roles of a user; roles from the job title stay.").Produces(204).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        group.MapGet("/{id:guid}/permissions/effective", GetEffectiveAsync)
            .WithMetadata(new HasPermissionAttribute(Permissions.PermissionsAdmin.Read))
            .WithSummary("Effective permissions with where each comes from.").Produces<EffectivePermissions>().ProducesProblem(404);
        group.MapGet("/{id:guid}/permissions/overrides", GetOverridesAsync)
            .WithMetadata(new HasPermissionAttribute(Permissions.PermissionsAdmin.Read))
            .WithSummary("Active per-user overrides.").Produces<IReadOnlyList<PermissionOverrideItem>>().ProducesProblem(404);
        group.MapPost("/{id:guid}/permissions/overrides", CreateOverrideAsync)
            .WithMetadata(new HasAnyPermissionAttribute(Permissions.PermissionsAdmin.Grant, Permissions.PermissionsAdmin.Deny))
            .WithSummary("Grant or deny one permission to a user (grant / deny permission checked per request).")
            .Produces<CreatedResponse>(201).ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
        group.MapDelete("/{id:guid}/permissions/overrides/{overrideId:guid}", RevokeOverrideAsync)
            .WithMetadata(new HasPermissionAttribute(Permissions.PermissionsAdmin.Revoke))
            .WithSummary("Revoke an override.").Produces(204).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);
    }

    private static async Task<IResult> GetUsersAsync(
        [AsParameters] UserListQueryParameters query, IQueryHandler<GetUsersQuery, PagedResult<UserListItem>> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetUsersQuery(query), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> GetUserAsync(Guid id, IQueryHandler<GetUserByIdQuery, UserDetail> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetUserByIdQuery(id), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> CreateUserAsync(
        [FromBody] CreateUserRequest request, ICommandHandler<CreateUserCommand, CreateUserResponse> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new CreateUserCommand(request), ct);
        return result.IsSuccess ? Results.Created($"/api/users/{result.Value.Id}", result.Value) : result.ToProblem();
    }

    private static async Task<IResult> UpdateUserAsync(
        Guid id, [FromBody] UpdateUserRequest request, ICommandHandler<UpdateUserCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new UpdateUserCommand(id, request), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> SetActiveAsync(Guid id, bool isActive, ICommandHandler<SetUserActiveCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SetUserActiveCommand(id, isActive), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> UnlockAsync(Guid id, ICommandHandler<UnlockUserCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new UnlockUserCommand(id), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> ResetPasswordAsync(
        Guid id, [FromBody] AdminResetPasswordRequest? request,
        ICommandHandler<AdminResetPasswordCommand, AdminResetPasswordResponse> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new AdminResetPasswordCommand(id, request?.NewPassword), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> GetRolesAsync(Guid id, IQueryHandler<GetUserRolesQuery, IReadOnlyList<UserRoleItem>> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetUserRolesQuery(id), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> SetRolesAsync(
        Guid id, [FromBody] SetUserRolesRequest request, ICommandHandler<SetUserRolesCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SetUserRolesCommand(id, request.RoleIds), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> JobTitlePreviewAsync(
        Guid id, Guid? jobTitleId, IQueryHandler<GetJobTitlePreviewQuery, UserRoleChange> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetJobTitlePreviewQuery(id, jobTitleId), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> GetEffectiveAsync(
        Guid id, IQueryHandler<GetUserEffectivePermissionsQuery, EffectivePermissions> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetUserEffectivePermissionsQuery(id), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> GetOverridesAsync(
        Guid id, IQueryHandler<GetUserOverridesQuery, IReadOnlyList<PermissionOverrideItem>> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetUserOverridesQuery(id), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> CreateOverrideAsync(
        Guid id, [FromBody] OverrideRequest request, ICommandHandler<CreateOverrideCommand, CreatedResponse> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new CreateOverrideCommand(id, request), ct);
        return result.IsSuccess ? Results.Created($"/api/users/{id}/permissions/overrides/{result.Value.Id}", result.Value) : result.ToProblem();
    }

    private static async Task<IResult> RevokeOverrideAsync(Guid id, Guid overrideId, ICommandHandler<RevokeOverrideCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new RevokeOverrideCommand(id, overrideId), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> GetPhotoAsync(
        Guid id, int? size, HttpContext http, [FromServices] IQueryHandler<GetUserPhotoQuery, UserPhotoContent> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetUserPhotoQuery(id, size), ct);
        if (result.IsFailure)
            return result.ToProblem();

        var photo = result.Value;
        // Clients ask with ?v=<version>, so a new picture is a new URL and this answer never goes stale.
        http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
        http.Response.Headers.ContentDisposition = "inline";
        return Results.File(photo.Content, photo.ContentType, entityTag: new EntityTagHeaderValue($"\"{photo.ETag}\""));
    }
}
