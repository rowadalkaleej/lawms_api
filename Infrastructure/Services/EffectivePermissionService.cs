using Application.Interfaces;
using Domain.Services;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

/// <summary>effective = ⋃ active roles' permissions ∪ grants − denies, catalog keys only (03-design §4.4).</summary>
internal sealed class EffectivePermissionService(ApplicationDbContext db, TimeProvider time) : IEffectivePermissionService
{
    public async Task<IReadOnlySet<string>> ResolveAsync(Guid userId, CancellationToken ct = default)
    {
        var (fromRoles, overrides) = await LoadAsync(userId, ct);
        return PermissionResolver.Resolve(fromRoles.Select(r => r.Permission), overrides, time.GetUtcNow().UtcDateTime);
    }

    public async Task<IReadOnlyList<PermissionSource>> ExplainAsync(Guid userId, CancellationToken ct = default)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var (fromRoles, overrides) = await LoadAsync(userId, ct);
        var live = overrides.Where(o => o.IsActive && (o.ExpiresAtUtc is null || o.ExpiresAtUtc > now)).ToList();

        var via = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        void Add(string permission, string source)
        {
            if (!Permissions.Exists(permission))
                return;
            if (!via.TryGetValue(permission, out var list))
                via[permission] = list = [];
            if (!list.Contains(source))
                list.Add(source);
        }

        foreach (var (permission, role) in fromRoles)
            Add(permission, $"role:{role}");
        foreach (var o in live)
            Add(o.Permission, o.IsGranted ? "grant" : "deny");

        return [.. via.Select(kv => new PermissionSource(kv.Key, kv.Value))];
    }

    private async Task<(List<(string Permission, string Role)> FromRoles, List<PermissionOverrideInput> Overrides)> LoadAsync(
        Guid userId, CancellationToken ct)
    {
        var fromRoles = await (
                from ur in db.UserRoles
                join r in db.Roles on ur.RoleId equals r.Id
                join rc in db.RoleClaims on r.Id equals rc.RoleId
                where ur.UserId == userId && r.IsActive && rc.ClaimType == Permissions.ClaimType && rc.ClaimValue != null
                select new { Permission = rc.ClaimValue!, Role = r.Name! })
            .AsNoTracking()
            .ToListAsync(ct);

        var overrides = await db.UserPermissionOverrides.AsNoTracking()
            .Where(o => o.UserId == userId && o.IsActive)
            .Select(o => new PermissionOverrideInput(o.Permission, o.IsGranted, o.IsActive, o.ExpiresAtUtc))
            .ToListAsync(ct);

        return ([.. fromRoles.Select(x => (x.Permission, x.Role))], overrides);
    }
}
