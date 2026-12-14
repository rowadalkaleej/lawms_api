using Application.Abstractions.Authentication;
using Application.DTOs.Admin;
using Application.Interfaces;
using Domain.Errors;
using PermissionKeys = Domain.Constants.Permissions;

namespace Application.Features.Permissions;

public sealed record GetPermissionCatalogQuery : IQuery<IReadOnlyList<PermissionGroup>>;

internal sealed class GetPermissionCatalogQueryHandler(IPermissionAdminService permissions)
    : IQueryHandler<GetPermissionCatalogQuery, IReadOnlyList<PermissionGroup>>
{
    public Task<Result<IReadOnlyList<PermissionGroup>>> HandleAsync(GetPermissionCatalogQuery query, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(permissions.GetCatalog()));
}

public sealed record GetPermissionMatrixQuery : IQuery<PermissionMatrix>;

internal sealed class GetPermissionMatrixQueryHandler(IPermissionAdminService permissions)
    : IQueryHandler<GetPermissionMatrixQuery, PermissionMatrix>
{
    public async Task<Result<PermissionMatrix>> HandleAsync(GetPermissionMatrixQuery query, CancellationToken ct = default) =>
        await permissions.GetMatrixAsync(ct);
}

public sealed record SetMatrixCellCommand(MatrixCellRequest Request) : ICommand;

internal sealed class SetMatrixCellCommandValidator : AbstractValidator<SetMatrixCellCommand>
{
    public SetMatrixCellCommandValidator()
    {
        RuleFor(x => x.Request.RoleId).NotEmpty();
        RuleFor(x => x.Request.Permission).Must(PermissionKeys.Exists).WithErrorCode("Permission.Unknown")
            .WithMessage("'{PropertyValue}' is not a known permission.");
    }
}

/// <summary>Granting needs <c>permissions.assign_to_role</c>; removing needs <c>permissions.remove_from_role</c>.</summary>
internal sealed class SetMatrixCellCommandHandler(IPermissionAdminService permissions, ICurrentUser user)
    : ICommandHandler<SetMatrixCellCommand>
{
    public Task<Result> HandleAsync(SetMatrixCellCommand command, CancellationToken ct = default)
    {
        var needed = command.Request.Granted
            ? PermissionKeys.PermissionsAdmin.AssignToRole
            : PermissionKeys.PermissionsAdmin.RemoveFromRole;
        return user.HasPermission(needed)
            ? permissions.SetMatrixCellAsync(command.Request, ct)
            : Task.FromResult(Result.Failure(PermissionErrors.MissingPermission));
    }
}

public sealed record GetUserEffectivePermissionsQuery(Guid UserId) : IQuery<EffectivePermissions>;

internal sealed class GetUserEffectivePermissionsQueryHandler(IPermissionAdminService permissions)
    : IQueryHandler<GetUserEffectivePermissionsQuery, EffectivePermissions>
{
    public Task<Result<EffectivePermissions>> HandleAsync(GetUserEffectivePermissionsQuery query, CancellationToken ct = default) =>
        permissions.GetEffectiveAsync(query.UserId, ct);
}

public sealed record GetUserOverridesQuery(Guid UserId) : IQuery<IReadOnlyList<PermissionOverrideItem>>;

internal sealed class GetUserOverridesQueryHandler(IPermissionAdminService permissions)
    : IQueryHandler<GetUserOverridesQuery, IReadOnlyList<PermissionOverrideItem>>
{
    public Task<Result<IReadOnlyList<PermissionOverrideItem>>> HandleAsync(GetUserOverridesQuery query, CancellationToken ct = default) =>
        permissions.GetOverridesAsync(query.UserId, ct);
}

public sealed record CreateOverrideCommand(Guid UserId, OverrideRequest Request) : ICommand<CreatedResponse>;

internal sealed class CreateOverrideCommandValidator : AbstractValidator<CreateOverrideCommand>
{
    public CreateOverrideCommandValidator()
    {
        RuleFor(x => x.Request.Permission).Must(PermissionKeys.Exists).WithErrorCode("Permission.Unknown")
            .WithMessage("'{PropertyValue}' is not a known permission.");
        RuleFor(x => x.Request.Reason).NotEmpty().MaximumLength(500);
        RuleFor(x => x.Request.ExpiresAt).Must(e => e is null || e > DateTime.UtcNow)
            .WithMessage("Expiry must be in the future.");
    }
}

/// <summary>A grant needs <c>permissions.grant</c>; a deny needs <c>permissions.deny</c> (05-api §2).</summary>
internal sealed class CreateOverrideCommandHandler(IPermissionAdminService permissions, ICurrentUser user)
    : ICommandHandler<CreateOverrideCommand, CreatedResponse>
{
    public async Task<Result<CreatedResponse>> HandleAsync(CreateOverrideCommand command, CancellationToken ct = default)
    {
        var needed = command.Request.IsGranted ? PermissionKeys.PermissionsAdmin.Grant : PermissionKeys.PermissionsAdmin.Deny;
        if (!user.HasPermission(needed))
            return PermissionErrors.MissingPermission;
        return await permissions.CreateOverrideAsync(command.UserId, command.Request, ct);
    }
}

public sealed record RevokeOverrideCommand(Guid UserId, Guid OverrideId) : ICommand;

internal sealed class RevokeOverrideCommandHandler(IPermissionAdminService permissions) : ICommandHandler<RevokeOverrideCommand>
{
    public Task<Result> HandleAsync(RevokeOverrideCommand command, CancellationToken ct = default) =>
        permissions.RevokeOverrideAsync(command.UserId, command.OverrideId, ct);
}
