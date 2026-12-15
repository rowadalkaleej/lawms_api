using System.ComponentModel.DataAnnotations;
using System.Text;

namespace Infrastructure.Authentication;

/// <summary>Refresh token, cookie and session settings (rules R8–R11).</summary>
public sealed class RefreshTokenOptions : IValidatableObject
{
    public const string SectionName = "RefreshTokens";
    public const string CookieName = "__Secure-lawms_rt";
    public const string CookiePath = "/api/auth";

    /// <summary>HMAC pepper (≥ 256 bit), a separate secret from the JWT key (R9).</summary>
    public string HashKey { get; init; } = string.Empty;

    [Range(1, 8)] public int IdleHours { get; init; } = 8;
    [Range(1, 7)] public int AbsoluteDays { get; init; } = 7;
    [Range(1, 5)] public int MaxSessionsPerUser { get; init; } = 5;

    /// <summary>Revoked / expired sessions older than this are deleted by the cleanup job.</summary>
    [Range(1, 3650)] public int RetentionDays { get; init; } = 90;

    /// <summary>R10a: a rotated token works once more this long after rotation if its answer was lost. 0 = off.</summary>
    [Range(0, 30)] public int GraceSeconds { get; init; } = 10;

    public TimeSpan GraceWindow => TimeSpan.FromSeconds(GraceSeconds);
    public TimeSpan IdleLifetime => TimeSpan.FromHours(IdleHours);
    public TimeSpan AbsoluteLifetime => TimeSpan.FromDays(AbsoluteDays);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrEmpty(HashKey) || Encoding.UTF8.GetByteCount(HashKey) < JwtOptions.MinKeyBytes)
            yield return new ValidationResult(
                $"{SectionName}:HashKey must be set from secrets and be at least {JwtOptions.MinKeyBytes * 8} bits.",
                [nameof(HashKey)]);
    }
}
