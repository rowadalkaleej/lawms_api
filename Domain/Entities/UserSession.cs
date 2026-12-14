namespace Domain.Entities;

/// <summary>One sign-in on one browser (refresh-token family). Rules R9–R13.</summary>
public sealed class UserSession
{
    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime AbsoluteExpiresAtUtc { get; private set; }
    public DateTime LastUsedAtUtc { get; private set; }
    public string? CreatedIp { get; private set; }
    public string? LastIp { get; private set; }
    public string? UserAgent { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public SessionRevokeReason? RevokeReason { get; private set; }

    public bool IsRevoked => RevokedAtUtc is not null;

    private UserSession() { }

    public static UserSession Start(Guid userId, TimeSpan absoluteLifetime, string? ip, string? userAgent, DateTime nowUtc) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            CreatedAtUtc = nowUtc,
            AbsoluteExpiresAtUtc = nowUtc.Add(absoluteLifetime),
            LastUsedAtUtc = nowUtc,
            CreatedIp = ip,
            LastIp = ip,
            UserAgent = userAgent is { Length: > 500 } ? userAgent[..500] : userAgent,
        };

    public bool IsAbsoluteExpired(DateTime nowUtc) => nowUtc >= AbsoluteExpiresAtUtc;

    public void Touch(string? ip, DateTime nowUtc)
    {
        LastUsedAtUtc = nowUtc;
        LastIp = ip;
    }

    public void Revoke(SessionRevokeReason reason, DateTime nowUtc)
    {
        if (IsRevoked)
            return;
        RevokedAtUtc = nowUtc;
        RevokeReason = reason;
    }
}
