using System.ComponentModel.DataAnnotations;

namespace Infrastructure.Persistence;

/// <summary>Password policy and lockout (Q7, rules R20). Bound from the "Identity" section.</summary>
public sealed class IdentitySettings
{
    public const string SectionName = "Identity";

    [Range(10, 128)] public int PasswordMinLength { get; init; } = 10;
    [Range(3, 10)] public int LockoutMaxAttempts { get; init; } = 5;
    [Range(1, 1440)] public int LockoutMinutes { get; init; } = 15;
    [Range(10, 1440)] public int ResetTokenMinutes { get; init; } = 120;
}
