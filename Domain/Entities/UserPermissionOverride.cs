namespace Domain.Entities;

/// <summary>Per-user exception to the role matrix: grant or deny one permission, with reason and optional expiry.</summary>
public sealed class UserPermissionOverride : Entity, IAuditable
{
    public Guid UserId { get; private set; }
    public string Permission { get; private set; } = string.Empty;
    public bool IsGranted { get; private set; }
    public string? Reason { get; private set; }
    public Guid GrantedById { get; private set; }
    public DateTime? ExpiresAtUtc { get; private set; }

    private UserPermissionOverride() { }

    public static UserPermissionOverride Create(
        Guid userId, string permission, bool isGranted, string? reason, Guid grantedById, DateTime? expiresAtUtc) =>
        new()
        {
            UserId = userId,
            Permission = permission,
            IsGranted = isGranted,
            Reason = reason?.Trim(),
            GrantedById = grantedById,
            ExpiresAtUtc = expiresAtUtc,
        };

    public bool IsEffective(DateTime nowUtc) => IsActive && (ExpiresAtUtc is null || ExpiresAtUtc > nowUtc);

    public void Revoke() => SetActive(false);
}
