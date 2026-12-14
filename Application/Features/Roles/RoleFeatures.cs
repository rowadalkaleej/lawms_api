using Application.DTOs.Admin;
using Application.Interfaces;
using PermissionKeys = Domain.Constants.Permissions;

namespace Application.Features.Roles;

public sealed record GetRolesQuery : IQuery<IReadOnlyList<RoleListItem>>;

internal sealed class GetRolesQueryHandler(IRoleAdminService roles) : IQueryHandler<GetRolesQuery, IReadOnlyList<RoleListItem>>
{
    public async Task<Result<IReadOnlyList<RoleListItem>>> HandleAsync(GetRolesQuery query, CancellationToken ct = default) =>
        Result.Success(await roles.GetRolesAsync(ct));
}

public sealed record GetRoleByIdQuery(Guid RoleId) : IQuery<RoleDetail>;

internal sealed class GetRoleByIdQueryHandler(IRoleAdminService roles) : IQueryHandler<GetRoleByIdQuery, RoleDetail>
{
    public Task<Result<RoleDetail>> HandleAsync(GetRoleByIdQuery query, CancellationToken ct = default) =>
        roles.GetRoleAsync(query.RoleId, ct);
}

public sealed record CreateRoleCommand(CreateRoleRequest Request) : ICommand<CreatedResponse>;

internal sealed class CreateRoleCommandValidator : AbstractValidator<CreateRoleCommand>
{
    public CreateRoleCommandValidator()
    {
        RuleFor(x => x.Request.Name).NotEmpty().MaximumLength(100).Matches("^[a-z][a-z0-9_]*$")
            .WithMessage("Role key must be lower snake case (letters, digits, underscores).");
        RuleFor(x => x.Request.NameEn).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Request.NameAr).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Request.DescriptionEn).MaximumLength(500);
        RuleFor(x => x.Request.DescriptionAr).MaximumLength(500);
        RuleFor(x => x.Request.Permissions).NotNull();
        RuleForEach(x => x.Request.Permissions).Must(PermissionKeys.Exists).WithErrorCode("Permission.Unknown")
            .WithMessage("'{PropertyValue}' is not a known permission.");
    }
}

internal sealed class CreateRoleCommandHandler(IRoleAdminService roles) : ICommandHandler<CreateRoleCommand, CreatedResponse>
{
    public Task<Result<CreatedResponse>> HandleAsync(CreateRoleCommand command, CancellationToken ct = default) =>
        roles.CreateRoleAsync(command.Request, ct);
}

public sealed record UpdateRoleCommand(Guid RoleId, UpdateRoleRequest Request) : ICommand;

internal sealed class UpdateRoleCommandValidator : AbstractValidator<UpdateRoleCommand>
{
    public UpdateRoleCommandValidator()
    {
        RuleFor(x => x.Request.NameEn).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Request.NameAr).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Request.DescriptionEn).MaximumLength(500);
        RuleFor(x => x.Request.DescriptionAr).MaximumLength(500);
    }
}

internal sealed class UpdateRoleCommandHandler(IRoleAdminService roles) : ICommandHandler<UpdateRoleCommand>
{
    public Task<Result> HandleAsync(UpdateRoleCommand command, CancellationToken ct = default) =>
        roles.UpdateRoleAsync(command.RoleId, command.Request, ct);
}

public sealed record DeleteRoleCommand(Guid RoleId) : ICommand;

internal sealed class DeleteRoleCommandHandler(IRoleAdminService roles) : ICommandHandler<DeleteRoleCommand>
{
    public Task<Result> HandleAsync(DeleteRoleCommand command, CancellationToken ct = default) =>
        roles.DeleteRoleAsync(command.RoleId, ct);
}

public sealed record SetRolePermissionsCommand(Guid RoleId, IReadOnlyList<string> Permissions) : ICommand;

internal sealed class SetRolePermissionsCommandValidator : AbstractValidator<SetRolePermissionsCommand>
{
    public SetRolePermissionsCommandValidator()
    {
        RuleFor(x => x.Permissions).NotNull();
        RuleForEach(x => x.Permissions).Must(PermissionKeys.Exists).WithErrorCode("Permission.Unknown")
            .WithMessage("'{PropertyValue}' is not a known permission.");
    }
}

internal sealed class SetRolePermissionsCommandHandler(IRoleAdminService roles) : ICommandHandler<SetRolePermissionsCommand>
{
    public Task<Result> HandleAsync(SetRolePermissionsCommand command, CancellationToken ct = default) =>
        roles.SetRolePermissionsAsync(command.RoleId, command.Permissions, ct);
}
