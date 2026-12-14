using System.ComponentModel.DataAnnotations;
using System.Text;

namespace Infrastructure.Authentication;

/// <summary>
/// Access-token settings (rules R1–R4). <see cref="Key"/> and <see cref="PreviousKey"/> come from
/// secrets only (user secrets / environment), never from appsettings or the repository.
/// </summary>
public sealed class JwtOptions : IValidatableObject
{
    public const string SectionName = "JwtSettings";
    public const int MinKeyBytes = 32;              // 256 bit
    public const int MaxAccessTokenMinutes = 15;    // R4

    [Required] public string Issuer { get; init; } = string.Empty;
    [Required] public string Audience { get; init; } = string.Empty;

    /// <summary>Current signing key (≥ 256 bit). Tokens are signed with it.</summary>
    public string Key { get; init; } = string.Empty;
    [Required] public string KeyId { get; init; } = "k1";

    /// <summary>Previous key, still accepted for validation during a rotation (R3).</summary>
    public string? PreviousKey { get; init; }
    public string? PreviousKeyId { get; init; }

    [Range(1, MaxAccessTokenMinutes)] public int AccessTokenMinutes { get; init; } = 10;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrEmpty(Key) || Encoding.UTF8.GetByteCount(Key) < MinKeyBytes)
            yield return new ValidationResult(
                $"{SectionName}:Key must be set from secrets and be at least {MinKeyBytes * 8} bits.", [nameof(Key)]);

        if (!string.IsNullOrEmpty(PreviousKey))
        {
            if (Encoding.UTF8.GetByteCount(PreviousKey) < MinKeyBytes)
                yield return new ValidationResult(
                    $"{SectionName}:PreviousKey must be at least {MinKeyBytes * 8} bits.", [nameof(PreviousKey)]);
            if (string.IsNullOrWhiteSpace(PreviousKeyId) || PreviousKeyId == KeyId)
                yield return new ValidationResult(
                    $"{SectionName}:PreviousKeyId must be set and differ from KeyId.", [nameof(PreviousKeyId)]);
        }
    }
}
