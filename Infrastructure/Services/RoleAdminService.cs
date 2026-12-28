using Application.DTOs.Admin;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

internal sealed class RoleAdminService(
    ApplicationDbContext db,
    IUserSecurityService security,
    IAuditService audit,
    AdminSupport support) : IRoleAdminService
{
    private const string RoleEntity = "Role";

    public async Task<IReadOnlyList<RoleListItem>> GetRolesAsync(CancellationToken ct = default) =>
        await db.Roles.AsNoTracking()
            .OrderBy(r => r.SortOrder).ThenBy(r => r.Name)
            .Select(r => new RoleListItem(r.Id, r.Name!, r.NameEn, r.NameAr, r.DescriptionEn, r.DescriptionAr, r.IsSystem, r.IsActive,
                db.UserRoles.Count(ur => ur.RoleId == r.Id),
                db.RoleClaims.Count(rc => rc.RoleId == r.Id && rc.ClaimType == Permissions.ClaimType)))
            .ToListAsync(ct);

    public async Task<Result<RoleDetail>> GetRoleAsync(Guid roleId, CancellationToken ct = default)
    {
        var r = await db.Roles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == roleId, ct);
        if (r is null)
            return RoleErrors.NotFound;
        var permissions = await PermissionsOfAsync(roleId, ct);
        var members = await db.UserRoles.CountAsync(ur => ur.RoleId == roleId, ct);
        return new RoleDetail(r.Id, r.Name!, r.NameEn, r.NameAr, r.DescriptionEn, r.DescriptionAr, r.IsSystem, r.IsActive,
            members, permissions.Count, [.. permissions.Order(StringComparer.Ordinal)]);
    }

    public async Task<Result<CreatedResponse>> CreateRoleAsync(CreateRoleRequest request, CancellationToken ct = default)
    {
        if (request.Permissions.Any(Permissions.IsProtected))
            return PermissionErrors.Protected;
        var normalized = request.Name.Trim().ToUpperInvariant();
        if (await db.Roles.AnyAsync(r => r.NormalizedName == normalized, ct))
            return RoleErrors.NameTaken;

        var role = ApplicationRole.Create(request.Name.Trim(), request.NameEn, request.NameAr, request.DescriptionEn, request.DescriptionAr);
        db.Roles.Add(role);
        foreach (var permission in request.Permissions.Distinct())
            db.RoleClaims.Add(ApplicationRoleClaim.ForPermission(role.Id, permission));
        await db.SaveChangesAsync(ct);

        await audit.LogAsync(AuditAction.RoleCreated, AuditOutcome.Success, RoleEntity, role.Id.ToString(),
            $"Role {role.Name} created.", newValues: new { role.Name, role.NameEn, role.NameAr, Permissions = request.Permissions.Distinct().Order() }, ct: ct);
        return new CreatedResponse(role.Id);
    }

    public async Task<Result> UpdateRoleAsync(Guid roleId, UpdateRoleRequest request, CancellationToken ct = default)
    {
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Id == roleId, ct);
        if (role is null)
            return RoleErrors.NotFound;
        if (role.IsSystem && role.IsActive != request.IsActive)
            return RoleErrors.SystemRoleProtected;     // system roles: labels only

        var old = new { role.NameEn, role.NameAr, role.DescriptionEn, role.DescriptionAr, role.IsActive };
        var activeChanged = role.IsActive != request.IsActive;
        var result = await support.WithLastAdministratorGuardAsync(() =>
        {
            role.UpdateLabels(request.NameEn, request.NameAr, request.DescriptionEn, request.DescriptionAr, request.IsActive);
            return Task.FromResult(Result.Success());
        }, ct);
        if (result.IsFailure)
            return result;

        if (activeChanged)
            await security.InvalidateTokensForRoleMembersAsync(roleId, ct);
        await audit.LogAsync(AuditAction.RoleUpdated, AuditOutcome.Success, RoleEntity, roleId.ToString(),
            $"Role {role.Name} updated.", old, new { role.NameEn, role.NameAr, role.DescriptionEn, role.DescriptionAr, role.IsActive }, ct: ct);
        return Result.Success();
    }

    public async Task<Result> DeleteRoleAsync(Guid roleId, CancellationToken ct = default)
    {
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Id == roleId, ct);
        if (role is null)
            return RoleErrors.NotFound;
        if (role.IsSystem)
            return RoleErrors.SystemRoleProtected;
        if (await db.JobTitleRoles.AnyAsync(x => x.RoleId == roleId, ct))
            return RoleErrors.UsedByJobTitle;   // feature 03
        if (await db.UserRoles.AnyAsync(ur => ur.RoleId == roleId, ct))
            return RoleErrors.HasMembers;

        var permissions = await PermissionsOfAsync(roleId, ct);
        db.RoleClaims.RemoveRange(await db.RoleClaims.Where(rc => rc.RoleId == roleId).ToListAsync(ct));
        db.Roles.Remove(role);
        await db.SaveChangesAsync(ct);

        await audit.LogAsync(AuditAction.RoleDeleted, AuditOutcome.Success, RoleEntity, roleId.ToString(),
            $"Role {role.Name} deleted.", new { role.Name, Permissions = permissions.Order() }, ct: ct);
        return Result.Success();
    }

    public async Task<Result> SetRolePermissionsAsync(Guid roleId, IReadOnlyList<string> permissions, CancellationToken ct = default)
    {
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Id == roleId, ct);
        if (role is null)
            return RoleErrors.NotFound;

        var wanted = permissions.Distinct().ToHashSet(StringComparer.Ordinal);
        var claims = await db.RoleClaims.Where(rc => rc.RoleId == roleId && rc.ClaimType == Permissions.ClaimType).ToListAsync(ct);
        var toRemove = claims.Where(c => !wanted.Contains(c.ClaimValue!)).ToList();
        var toAdd = wanted.Where(p => claims.All(c => c.ClaimValue != p)).ToList();
        if (toRemove.Count == 0 && toAdd.Count == 0)
            return Result.Success();
        if (toAdd.Any(Permissions.IsProtected) || toRemove.Any(c => Permissions.IsProtected(c.ClaimValue!)))
            return PermissionErrors.Protected;

        var result = await support.WithLastAdministratorGuardAsync(() =>
        {
            db.RoleClaims.RemoveRange(toRemove);
            foreach (var p in toAdd)
                db.RoleClaims.Add(ApplicationRoleClaim.ForPermission(roleId, p));
            return Task.FromResult(Result.Success());
        }, ct);
        if (result.IsFailure)
            return result;

        await security.InvalidateTokensForRoleMembersAsync(roleId, ct);
        foreach (var p in toAdd)
            await audit.LogAsync(AuditAction.PermissionGrantedToRole, AuditOutcome.Success, RoleEntity, roleId.ToString(),
                $"{p} granted to role {role.Name}.", newValues: new { Permission = p }, ct: ct);
        foreach (var c in toRemove)
            await audit.LogAsync(AuditAction.PermissionRemovedFromRole, AuditOutcome.Success, RoleEntity, roleId.ToString(),
                $"{c.ClaimValue} removed from role {role.Name}.", oldValues: new { Permission = c.ClaimValue }, ct: ct);
        return Result.Success();
    }

    private Task<List<string>> PermissionsOfAsync(Guid roleId, CancellationToken ct) =>
        db.RoleClaims.AsNoTracking()
            .Where(rc => rc.RoleId == roleId && rc.ClaimType == Permissions.ClaimType && rc.ClaimValue != null)
            .Select(rc => rc.ClaimValue!).ToListAsync(ct);
}
