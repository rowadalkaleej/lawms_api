using Application.Abstractions.Authentication;
using Application.Interfaces;
using Application.DTOs.Auths;

namespace Application.Features.Auths.Commands;

// Thin commands over IAuthService (reference style: validator + handler per command). Commands that
// carry secrets are never logged: the logging decorator writes only the command name and error code.

public sealed record LoginCommand(string Email, string Password) : ICommand<AuthResult>;

internal sealed class LoginCommandValidator : AbstractValidator<LoginCommand>
{
    public LoginCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(128);
    }
}

internal sealed class LoginCommandHandler(IAuthService auth) : ICommandHandler<LoginCommand, AuthResult>
{
    public Task<Result<AuthResult>> HandleAsync(LoginCommand command, CancellationToken ct = default) =>
        auth.LoginAsync(command.Email, command.Password, ct);
}

public sealed record RefreshTokenCommand(string RefreshToken) : ICommand<AuthResult>;

internal sealed class RefreshTokenCommandValidator : AbstractValidator<RefreshTokenCommand>
{
    public RefreshTokenCommandValidator() => RuleFor(x => x.RefreshToken).NotEmpty().MaximumLength(128);
}

internal sealed class RefreshTokenCommandHandler(IAuthService auth) : ICommandHandler<RefreshTokenCommand, AuthResult>
{
    public Task<Result<AuthResult>> HandleAsync(RefreshTokenCommand command, CancellationToken ct = default) =>
        auth.RefreshAsync(command.RefreshToken, ct);
}

public sealed record LogoutCommand : ICommand;

internal sealed class LogoutCommandHandler(IAuthService auth, ICurrentUser user) : ICommandHandler<LogoutCommand>
{
    public Task<Result> HandleAsync(LogoutCommand command, CancellationToken ct = default) =>
        auth.LogoutAsync(user.UserId, user.SessionId, ct);
}

public sealed record LogoutEverywhereCommand : ICommand;

internal sealed class LogoutEverywhereCommandHandler(IAuthService auth, ICurrentUser user)
    : ICommandHandler<LogoutEverywhereCommand>
{
    public Task<Result> HandleAsync(LogoutEverywhereCommand command, CancellationToken ct = default) =>
        auth.LogoutEverywhereAsync(user.UserId, ct);
}

public sealed record RevokeSessionCommand(Guid FamilyId) : ICommand;

internal sealed class RevokeSessionCommandHandler(IAuthService auth, ICurrentUser user) : ICommandHandler<RevokeSessionCommand>
{
    public Task<Result> HandleAsync(RevokeSessionCommand command, CancellationToken ct = default) =>
        auth.RevokeSessionAsync(user.UserId, command.FamilyId, ct);
}

public sealed record ChangePasswordCommand(string CurrentPassword, string NewPassword) : ICommand<AuthResult>;

internal sealed class ChangePasswordCommandValidator : AbstractValidator<ChangePasswordCommand>
{
    public ChangePasswordCommandValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty().MaximumLength(128);
        RuleFor(x => x.NewPassword).NotEmpty().MaximumLength(128)
            .NotEqual(x => x.CurrentPassword).WithMessage("The new password must differ from the current one.");
    }
}

internal sealed class ChangePasswordCommandHandler(IAuthService auth, ICurrentUser user)
    : ICommandHandler<ChangePasswordCommand, AuthResult>
{
    public Task<Result<AuthResult>> HandleAsync(ChangePasswordCommand command, CancellationToken ct = default) =>
        auth.ChangePasswordAsync(user.UserId, user.SessionId, command.CurrentPassword, command.NewPassword, ct);
}

public sealed record ForgotPasswordCommand(string Email) : ICommand;

internal sealed class ForgotPasswordCommandValidator : AbstractValidator<ForgotPasswordCommand>
{
    public ForgotPasswordCommandValidator() => RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
}

internal sealed class ForgotPasswordCommandHandler(IAuthService auth) : ICommandHandler<ForgotPasswordCommand>
{
    public Task<Result> HandleAsync(ForgotPasswordCommand command, CancellationToken ct = default) =>
        auth.ForgotPasswordAsync(command.Email, ct);
}

public sealed record ResetPasswordCommand(string Email, string Token, string NewPassword) : ICommand;

internal sealed class ResetPasswordCommandValidator : AbstractValidator<ResetPasswordCommand>
{
    public ResetPasswordCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.Token).NotEmpty().MaximumLength(2048);
        RuleFor(x => x.NewPassword).NotEmpty().MaximumLength(128);
    }
}

internal sealed class ResetPasswordCommandHandler(IAuthService auth) : ICommandHandler<ResetPasswordCommand>
{
    public Task<Result> HandleAsync(ResetPasswordCommand command, CancellationToken ct = default) =>
        auth.ResetPasswordAsync(command.Email, command.Token, command.NewPassword, ct);
}

public sealed record UpdateMyProfileCommand(UpdateMyProfileRequest Request) : ICommand;

internal sealed class UpdateMyProfileCommandValidator : AbstractValidator<UpdateMyProfileCommand>
{
    public UpdateMyProfileCommandValidator()
    {
        RuleFor(x => x.Request.FirstNameEn).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Request.LastNameEn).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Request.FirstNameAr).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Request.LastNameAr).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Request.PreferredLanguage).Must(Domain.Entities.Languages.IsSupported)
            .WithMessage("Preferred language must be 'ar' or 'en'.");
        RuleFor(x => x.Request.PhoneNumber).MaximumLength(30);
    }
}

internal sealed class UpdateMyProfileCommandHandler(IUserProfileService profiles, ICurrentUser user)
    : ICommandHandler<UpdateMyProfileCommand>
{
    public Task<Result> HandleAsync(UpdateMyProfileCommand command, CancellationToken ct = default) =>
        profiles.UpdateMeAsync(user.UserId, command.Request, ct);
}
