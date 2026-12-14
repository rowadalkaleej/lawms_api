namespace Domain.Entities;

/// <summary>
/// One refresh token of a session. Only the HMAC of the value is stored (R9); one active token per
/// session (R10). The raw value never leaves the API except in the httpOnly cookie.
/// </summary>
public sealed class RefreshToken
{
    public Guid Id { get; private set; }
    public Guid SessionId { get; private set; }
    public string TokenHash { get; private set; } = string.Empty;
    public DateTime IssuedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? UsedAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public SessionRevokeReason? RevokeReason { get; private set; }
    public Guid? ReplacedById { get; private set; }
    public string? IssuedIp { get; private set; }

    public bool IsRevoked => RevokedAtUtc is not null;

    private RefreshToken() { }

    public static RefreshToken Issue(UserSession session, string tokenHash, TimeSpan idleLifetime, string? ip, DateTime nowUtc)
    {
        var idleExpiry = nowUtc.Add(idleLifetime);
        return new RefreshToken
        {
            Id = Guid.CreateVersion7(),
            SessionId = session.Id,
            TokenHash = tokenHash,
            IssuedAtUtc = nowUtc,
            ExpiresAtUtc = idleExpiry < session.AbsoluteExpiresAtUtc ? idleExpiry : session.AbsoluteExpiresAtUtc,
            IssuedIp = ip,
        };
    }

    public bool IsExpired(DateTime nowUtc) => nowUtc >= ExpiresAtUtc;

    /// <summary>
    /// Marks the token as used and revoked (<see cref="SessionRevokeReason.Rotated"/>). The successor is
    /// linked with <see cref="LinkReplacement"/> once it is stored, so the "one active token per session"
    /// index is never violated inside the refresh transaction.
    /// </summary>
    public void Rotate(DateTime nowUtc)
    {
        UsedAtUtc = nowUtc;
        RevokedAtUtc = nowUtc;
        RevokeReason = SessionRevokeReason.Rotated;
    }

    public void LinkReplacement(Guid replacedById) => ReplacedById = replacedById;

    public void Revoke(SessionRevokeReason reason, DateTime nowUtc)
    {
        if (IsRevoked)
            return;
        RevokedAtUtc = nowUtc;
        RevokeReason = reason;
    }
}
