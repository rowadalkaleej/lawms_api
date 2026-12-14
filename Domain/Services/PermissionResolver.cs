namespace Domain.Services;

public sealed record PermissionOverrideInput(string Permission, bool IsGranted, bool IsActive, DateTime? ExpiresAtUtc);

/// <summary>
/// effective = ⋃ permissions of the user's active roles ∪ grants − denies, ignoring inactive or
/// expired overrides and any key that is no longer in the catalog (docs 03-design §4.4).
/// </summary>
public static class PermissionResolver
{
    public static IReadOnlySet<string> Resolve(
        IEnumerable<string> rolePermissions,
        IEnumerable<PermissionOverrideInput> overrides,
        DateTime nowUtc)
    {
        var effective = new HashSet<string>(rolePermissions, StringComparer.Ordinal);
        var live = overrides.Where(o => o.IsActive && (o.ExpiresAtUtc is null || o.ExpiresAtUtc > nowUtc)).ToList();

        foreach (var grant in live.Where(o => o.IsGranted))
            effective.Add(grant.Permission);
        foreach (var deny in live.Where(o => !o.IsGranted))
            effective.Remove(deny.Permission);

        effective.RemoveWhere(p => !Permissions.Exists(p));
        return effective;
    }
}
