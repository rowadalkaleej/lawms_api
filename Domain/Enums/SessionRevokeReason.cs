namespace Domain.Enums;

/// <summary>Why a session or refresh token was revoked (stored as string, max 30 chars).</summary>
public enum SessionRevokeReason
{
    Rotated,
    Logout,
    LogoutEverywhere,
    Reused,
    PasswordChanged,
    PasswordReset,
    AdminReset,
    Deactivated,
    LockedOut,
    SessionLimit,
    Expired,
    UserRevoked,
}
