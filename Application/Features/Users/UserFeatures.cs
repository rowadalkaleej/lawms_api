using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Auths;
using Application.DTOs.Employees;
using Application.Interfaces;
using Domain.Entities;

namespace Application.Features.Users;

internal static class UserRules
{
    public static void Names<T>(AbstractValidator<T> v,
        System.Linq.Expressions.Expression<Func<T, string>> firstEn, System.Linq.Expressions.Expression<Func<T, string>> lastEn,
        System.Linq.Expressions.Expression<Func<T, string>> firstAr, System.Linq.Expressions.Expression<Func<T, string>> lastAr)
    {
        v.RuleFor(firstEn).NotEmpty().MaximumLength(100);
        v.RuleFor(lastEn).NotEmpty().MaximumLength(100);
        v.RuleFor(firstAr).NotEmpty().MaximumLength(100);
        v.RuleFor(lastAr).NotEmpty().MaximumLength(100);
    }
}

// ── queries ──
public sealed record GetUsersQuery(UserListQueryParameters Parameters) : IQuery<PagedResult<UserListItem>>;

internal sealed class GetUsersQueryValidator : AbstractValidator<GetUsersQuery>
{
    private static readonly string[] Sorts = ["name", "-name", "email", "-email", "lastLogin", "-lastLogin", "created", "-created"];

    public GetUsersQueryValidator()
    {
        RuleFor(x => x.Parameters.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Parameters.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.Parameters.Search).MaximumLength(100);
        RuleFor(x => x.Parameters.JobTitleId).Must(id => id != Guid.Empty).When(x => x.Parameters.JobTitleId is not null);
        RuleFor(x => x.Parameters.Sort).Must(s => s is null || Sorts.Contains(s))
            .WithMessage($"Sort must be one of: {string.Join(", ", Sorts)}.");
    }
}

internal sealed class GetUsersQueryHandler(IUserAdminService users) : IQueryHandler<GetUsersQuery, PagedResult<UserListItem>>
{
    public async Task<Result<PagedResult<UserListItem>>> HandleAsync(GetUsersQuery query, CancellationToken ct = default) =>
        await users.GetUsersAsync(query.Parameters, ct);
}

public sealed record GetUserByIdQuery(Guid UserId) : IQuery<UserDetail>;

internal sealed class GetUserByIdQueryHandler(IUserAdminService users) : IQueryHandler<GetUserByIdQuery, UserDetail>
{
    public Task<Result<UserDetail>> HandleAsync(GetUserByIdQuery query, CancellationToken ct = default) =>
        users.GetUserAsync(query.UserId, ct);
}

public sealed record GetUserRolesQuery(Guid UserId) : IQuery<IReadOnlyList<UserRoleItem>>;

internal sealed class GetUserRolesQueryHandler(IUserAdminService users) : IQueryHandler<GetUserRolesQuery, IReadOnlyList<UserRoleItem>>
{
    public Task<Result<IReadOnlyList<UserRoleItem>>> HandleAsync(GetUserRolesQuery query, CancellationToken ct = default) =>
        users.GetUserRolesAsync(query.UserId, ct);
}

// ── commands ──
public sealed record CreateUserCommand(CreateUserRequest Request) : ICommand<CreateUserResponse>;

internal sealed class CreateUserCommandValidator : AbstractValidator<CreateUserCommand>
{
    public CreateUserCommandValidator()
    {
        RuleFor(x => x.Request.Email).NotEmpty().EmailAddress().MaximumLength(256);
        UserRules.Names(this, x => x.Request.FirstNameEn, x => x.Request.LastNameEn, x => x.Request.FirstNameAr, x => x.Request.LastNameAr);
        RuleFor(x => x.Request.JobTitleId).NotEmpty().WithErrorCode("User.JobTitleRequired").WithMessage("A job title is required.");
        RuleFor(x => x.Request.PhoneNumber).MaximumLength(30);
        RuleFor(x => x.Request.PreferredLanguage).Must(Languages.IsSupported).WithMessage("Preferred language must be 'ar' or 'en'.");
        RuleFor(x => x.Request.RoleIds).NotNull();
        RuleFor(x => x.Request.Password).MaximumLength(128);
        RuleFor(x => x.Request.Gender).Cascade(CascadeMode.Stop).NotEmpty().WithErrorCode("User.GenderRequired").WithMessage("Gender is required.")
            .Must(Genders.IsSupported).WithMessage("Gender must be 'male' or 'female'.");
    }
}

internal sealed class CreateUserCommandHandler(IUserAdminService users) : ICommandHandler<CreateUserCommand, CreateUserResponse>
{
    public Task<Result<CreateUserResponse>> HandleAsync(CreateUserCommand command, CancellationToken ct = default) =>
        users.CreateUserAsync(command.Request, ct);
}

public sealed record UpdateUserCommand(Guid UserId, UpdateUserRequest Request) : ICommand;

internal sealed class UpdateUserCommandValidator : AbstractValidator<UpdateUserCommand>
{
    public UpdateUserCommandValidator()
    {
        UserRules.Names(this, x => x.Request.FirstNameEn, x => x.Request.LastNameEn, x => x.Request.FirstNameAr, x => x.Request.LastNameAr);
        RuleFor(x => x.Request.PhoneNumber).MaximumLength(30);
        RuleFor(x => x.Request.PreferredLanguage).Must(Languages.IsSupported).WithMessage("Preferred language must be 'ar' or 'en'.");
        RuleFor(x => x.Request.Gender).Cascade(CascadeMode.Stop).NotEmpty().WithErrorCode("User.GenderRequired").WithMessage("Gender is required.")
            .Must(Genders.IsSupported).WithMessage("Gender must be 'male' or 'female'.");
    }
}

internal sealed class UpdateUserCommandHandler(IUserAdminService users) : ICommandHandler<UpdateUserCommand>
{
    public Task<Result> HandleAsync(UpdateUserCommand command, CancellationToken ct = default) =>
        users.UpdateUserAsync(command.UserId, command.Request, ct);
}

public sealed record SetUserActiveCommand(Guid UserId, bool IsActive) : ICommand;

internal sealed class SetUserActiveCommandHandler(IUserAdminService users) : ICommandHandler<SetUserActiveCommand>
{
    public Task<Result> HandleAsync(SetUserActiveCommand command, CancellationToken ct = default) =>
        users.SetActiveAsync(command.UserId, command.IsActive, ct);
}

public sealed record UnlockUserCommand(Guid UserId) : ICommand;

internal sealed class UnlockUserCommandHandler(IUserAdminService users) : ICommandHandler<UnlockUserCommand>
{
    public Task<Result> HandleAsync(UnlockUserCommand command, CancellationToken ct = default) =>
        users.UnlockAsync(command.UserId, ct);
}

public sealed record AdminResetPasswordCommand(Guid UserId, string? NewPassword) : ICommand<AdminResetPasswordResponse>;

internal sealed class AdminResetPasswordCommandValidator : AbstractValidator<AdminResetPasswordCommand>
{
    public AdminResetPasswordCommandValidator() => RuleFor(x => x.NewPassword).MaximumLength(128);
}

internal sealed class AdminResetPasswordCommandHandler(IUserAdminService users)
    : ICommandHandler<AdminResetPasswordCommand, AdminResetPasswordResponse>
{
    public Task<Result<AdminResetPasswordResponse>> HandleAsync(AdminResetPasswordCommand command, CancellationToken ct = default) =>
        users.ResetPasswordAsync(command.UserId, command.NewPassword, ct);
}

public sealed record SetUserRolesCommand(Guid UserId, IReadOnlyList<Guid> RoleIds) : ICommand;

internal sealed class SetUserRolesCommandValidator : AbstractValidator<SetUserRolesCommand>
{
    public SetUserRolesCommandValidator() => RuleFor(x => x.RoleIds).NotNull()
        .Must(ids => ids.Distinct().Count() == ids.Count).WithMessage("Role ids must be unique.");
}

internal sealed class SetUserRolesCommandHandler(IUserAdminService users) : ICommandHandler<SetUserRolesCommand>
{
    public Task<Result> HandleAsync(SetUserRolesCommand command, CancellationToken ct = default) =>
        users.SetUserRolesAsync(command.UserId, command.RoleIds, ct);
}

public sealed record GetJobTitlePreviewQuery(Guid UserId, Guid? JobTitleId) : IQuery<UserRoleChange>;

internal sealed class GetJobTitlePreviewQueryHandler(IUserAdminService users) : IQueryHandler<GetJobTitlePreviewQuery, UserRoleChange>
{
    public Task<Result<UserRoleChange>> HandleAsync(GetJobTitlePreviewQuery query, CancellationToken ct = default) =>
        users.PreviewJobTitleAsync(query.UserId, query.JobTitleId, ct);
}
