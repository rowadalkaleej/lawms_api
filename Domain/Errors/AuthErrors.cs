namespace Domain.Errors;

public static class AuthErrors
{
    public static readonly Error InvalidCredentials =
        Error.Unauthorized("Auth.InvalidCredentials", "The email or password is incorrect.");

    public static readonly Error UserInactive =
        Error.Forbidden("Auth.UserInactive", "This account is deactivated.");

    /// <summary>Same code as <see cref="UserInactive"/>, as 401 on refresh: the session is over (03-design §3.4).</summary>
    public static readonly Error UserInactiveSession =
        Error.Unauthorized("Auth.UserInactive", "This account is deactivated or locked. Please sign in again.");

    public static Error LockedOut(DateTimeOffset? lockoutEnd) =>
        Error.Locked("Auth.LockedOut", "Too many failed attempts. The account is temporarily locked.") with
        {
            Metadata = new Dictionary<string, object?> { ["lockoutEnd"] = lockoutEnd },
        };

    public static readonly Error InvalidRefreshToken =
        Error.Unauthorized("Auth.InvalidRefreshToken", "The session is invalid. Please sign in again.");

    public static readonly Error RefreshTokenReused =
        Error.Unauthorized("Auth.RefreshTokenReused", "The session ended for security reasons. Please sign in again.");

    public static readonly Error SessionExpired =
        Error.Unauthorized("Auth.SessionExpired", "The session has expired. Please sign in again.");

    public static readonly Error SessionNotFound =
        Error.NotFound("Auth.SessionNotFound", "The session was not found.");

    public static readonly Error CsrfRejected =
        Error.Forbidden("Auth.CsrfRejected", "The request was rejected.");

    public static readonly Error InvalidResetToken =
        Error.BadRequest("Auth.InvalidResetToken", "The password reset link is invalid or has expired.");

    public static readonly Error PasswordChangeRequired =
        Error.Forbidden("Auth.PasswordChangeRequired", "You must change your password before continuing.");

    public static readonly Error WrongCurrentPassword =
        Error.BadRequest("Auth.WrongCurrentPassword", "The current password is incorrect.");

    public static readonly Error TooManyAttempts =
        Error.TooManyRequests("Auth.TooManyAttempts", "Too many attempts. Please try again later.");

    public static Error PasswordRejected(IEnumerable<string> reasons) =>
        new ValidationError([.. reasons.Select(r => Error.BadRequest("Password", r))]);
}
