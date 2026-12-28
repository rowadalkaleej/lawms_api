using Application.Abstractions.Authentication;
using Application.DTOs.Admin;
using Application.DTOs.Auths;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

internal sealed class PermissionAdminService(
    ApplicationDbContext db,
    IEffectivePermissionService effective,
    IUserSecurityService security,
    IAuditService audit,
    AccessNotifications access,
    ICurrentUser currentUser,
    AdminSupport support) : IPermissionAdminService
{
    private static readonly IReadOnlyList<PermissionGroup> Catalog = [.. PermissionCatalog.Groups.Select(g => new PermissionGroup(
        g.Key, g.NameEn, g.NameAr, [.. g.Permissions.Select(p => new PermissionItem(p.Key, p.NameEn, p.NameAr, null, null,
            Permissions.IsProtected(p.Key)))]))];

    public IReadOnlyList<PermissionGroup> GetCatalog() => Catalog;

    public async Task<PermissionMatrix> GetMatrixAsync(CancellationToken ct = default)
    {
        var roles = await db.Roles.AsNoTracking().OrderBy(r => r.SortOrder).ThenBy(r => r.Name)
            .Select(r => new RoleSummary(r.Id, r.Name!, r.NameEn, r.NameAr)).ToListAsync(ct);
        var claims = await db.RoleClaims.AsNoTracking()
            .Where(rc => rc.ClaimType == Permissions.ClaimType && rc.ClaimValue != null)
            .Select(rc => new { rc.RoleId, Permission = rc.ClaimValue! }).ToListAsync(ct);

        var grants = roles.ToDictionary(r => r.Id, r => (IReadOnlyList<string>)[.. claims
            .Where(c => c.RoleId == r.Id && Permissions.Exists(c.Permission)).Select(c => c.Permission).Order(StringComparer.Ordinal)]);
        return new PermissionMatrix(roles, Catalog, grants);
    }

    public async Task<Result> SetMatrixCellAsync(MatrixCellRequest request, CancellationToken ct = default)
    {
        if (Permissions.IsProtected(request.Permission))
            return PermissionErrors.Protected;
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Id == request.RoleId, ct);
        if (role is null)
            return RoleErrors.NotFound;

        var existing = await db.RoleClaims.FirstOrDefaultAsync(rc => rc.RoleId == request.RoleId
            && rc.ClaimType == Permissions.ClaimType && rc.ClaimValue == request.Permission, ct);
        if (request.Granted == (existing is not null))
            return Result.Success();    // already in the wanted state

        var result = await support.WithLastAdministratorGuardAsync(() =>
        {
            if (request.Granted)
                db.RoleClaims.Add(ApplicationRoleClaim.ForPermission(request.RoleId, request.Permission));
            else
                db.RoleClaims.Remove(existing!);
            return Task.FromResult(Result.Success());
        }, ct);
        if (result.IsFailure)
            return result;

        await security.InvalidateTokensForRoleMembersAsync(request.RoleId, ct);
        await audit.LogAsync(request.Granted ? AuditAction.PermissionGrantedToRole : AuditAction.PermissionRemovedFromRole,
            AuditOutcome.Success, "Role", request.RoleId.ToString(),
            $"{request.Permission} {(request.Granted ? "granted to" : "removed from")} role {role.Name}.",
            request.Granted ? null : new { request.Permission }, request.Granted ? new { request.Permission } : null, ct: ct);
        return Result.Success();
    }

    public async Task<Result<EffectivePermissions>> GetEffectiveAsync(Guid userId, CancellationToken ct = default)
    {
        if (!await db.Users.AnyAsync(u => u.Id == userId, ct))
            return UserErrors.NotFound;
        var permissions = await effective.ResolveAsync(userId, ct);
        var sources = await effective.ExplainAsync(userId, ct);
        return new EffectivePermissions(
            [.. permissions.Order(StringComparer.Ordinal)],
            [.. sources.Select(s => new PermissionSourceItem(s.Permission, s.Via))]);
    }

    public async Task<Result<IReadOnlyList<PermissionOverrideItem>>> GetOverridesAsync(Guid userId, CancellationToken ct = default)
    {
        if (!await db.Users.AnyAsync(u => u.Id == userId, ct))
            return UserErrors.NotFound;

        var items = await (
                from o in db.UserPermissionOverrides
                join g in db.Users on o.GrantedById equals g.Id
                where o.UserId == userId && o.IsActive
                orderby o.CreatedAtUtc descending
                select new PermissionOverrideItem(o.Id, o.Permission, o.IsGranted, o.Reason,
                    new UserReference(g.Id, g.FirstNameEn + " " + g.LastNameEn, g.FirstNameAr + " " + g.LastNameAr),
                    o.ExpiresAtUtc, o.CreatedAtUtc))
            .AsNoTracking().ToListAsync(ct);
        return items;
    }

    public async Task<Result<CreatedResponse>> CreateOverrideAsync(Guid userId, OverrideRequest request, CancellationToken ct = default)
    {
        if (currentUser.UserId == userId)
            return UserErrors.CannotModifySelf;
        if (Permissions.IsProtected(request.Permission))
            return PermissionErrors.Protected;
        if (!await db.Users.AnyAsync(u => u.Id == userId, ct))
            return UserErrors.NotFound;

        var created = UserPermissionOverride.Create(userId, request.Permission, request.IsGranted, request.Reason,
            currentUser.UserId, request.ExpiresAt is { } e ? DateTime.SpecifyKind(e, DateTimeKind.Utc) : null);

        var result = await support.WithLastAdministratorGuardAsync(async () =>
        {
            // One active override per user and permission: a new one replaces the old.
            var previous = await db.UserPermissionOverrides
                .Where(o => o.UserId == userId && o.Permission == request.Permission && o.IsActive).ToListAsync(ct);
            foreach (var p in previous)
                p.Revoke();
            await db.SaveChangesAsync(ct);
            db.UserPermissionOverrides.Add(created);
            return Result.Success();
        }, ct);
        if (result.IsFailure)
            return result.Error;

        await security.InvalidateTokensAsync(userId, ct);
        access.PermissionExceptionChanged(userId, request.Permission, request.IsGranted ? "granted" : "denied");
        await audit.LogAsync(request.IsGranted ? AuditAction.OverrideGranted : AuditAction.OverrideDenied, AuditOutcome.Success,
            "User", userId.ToString(), $"{request.Permission} {(request.IsGranted ? "granted" : "denied")} for the user: {request.Reason}",
            newValues: new { request.Permission, request.IsGranted, request.Reason, request.ExpiresAt }, ct: ct);
        return new CreatedResponse(created.Id);
    }

    public async Task<Result> RevokeOverrideAsync(Guid userId, Guid overrideId, CancellationToken ct = default)
    {
        if (currentUser.UserId == userId)
            return UserErrors.CannotModifySelf;
        var item = await db.UserPermissionOverrides.FirstOrDefaultAsync(o => o.Id == overrideId && o.UserId == userId && o.IsActive, ct);
        if (item is null)
            return PermissionErrors.OverrideNotFound;

        var result = await support.WithLastAdministratorGuardAsync(() =>
        {
            item.Revoke();
            return Task.FromResult(Result.Success());
        }, ct);
        if (result.IsFailure)
            return result;

        await security.InvalidateTokensAsync(userId, ct);
        access.PermissionExceptionChanged(userId, item.Permission, "removed");
        await audit.LogAsync(AuditAction.OverrideRevoked, AuditOutcome.Success, "User", userId.ToString(),
            $"Override {item.Permission} ({(item.IsGranted ? "grant" : "deny")}) revoked.",
            oldValues: new { item.Permission, item.IsGranted, item.Reason }, ct: ct);
        return Result.Success();
    }
}
