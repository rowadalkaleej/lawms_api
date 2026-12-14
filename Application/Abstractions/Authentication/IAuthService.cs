using Application.DTOs.Auths;

namespace Application.Abstractions.Authentication;

/// <summary>
/// Result of a successful sign-in / refresh. <see cref="RefreshToken"/> is the raw value: the API
/// writes it only into the httpOnly cookie and never into a response body (R5, R8).
/// </summary>
public sealed record AuthResult(
    string AccessToken,
    DateTime AccessTokenExpiresAt,
    string? RefreshToken,
    DateTime? RefreshTokenExpiresAt,
    DateTime SessionExpiresAt,
    MeResponse User)
{
    public AuthResponse ToResponse() =>
        new(AccessToken, AccessTokenExpiresAt, SessionExpiresAt, User.MustChangePassword, User);
}

public interface IAuthService
{
    Task<Result<AuthResult>> LoginAsync(string email, string password, CancellationToken ct = default);
    Task<Result<AuthResult>> RefreshAsync(string rawRefreshToken, CancellationToken ct = default);
    Task<Result> LogoutAsync(Guid userId, Guid? sessionId, CancellationToken ct = default);
    Task<Result> LogoutEverywhereAsync(Guid userId, CancellationToken ct = default);
    Task<Result<AuthResult>> ChangePasswordAsync(Guid userId, Guid? sessionId, string currentPassword, string newPassword, CancellationToken ct = default);
    Task<Result> ForgotPasswordAsync(string email, CancellationToken ct = default);
    Task<Result> ResetPasswordAsync(string email, string token, string newPassword, CancellationToken ct = default);
    Task<Result<IReadOnlyList<SessionItem>>> GetSessionsAsync(Guid userId, Guid? currentSessionId, CancellationToken ct = default);
    Task<Result> RevokeSessionAsync(Guid userId, Guid sessionId, CancellationToken ct = default);
}
