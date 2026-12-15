using Application.Interfaces;
using Infrastructure.Authentication;
using Infrastructure.Notifications;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

internal sealed class UserSecurityService(
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager,
    IPermissionStampCache stampCache,
    HubConnectionRegistry hubConnections,
    TimeProvider time) : IUserSecurityService
{
    public async Task InvalidateTokensAsync(Guid userId, CancellationToken ct = default)
    {
        // Through UserManager so a user entity already tracked in this scope stays consistent.
        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is not null)
            await userManager.UpdateSecurityStampAsync(user);
        stampCache.Evict(userId);
        hubConnections.Abort(userId);   // live connections were opened with the old token (feature 04, N13)
    }

    public async Task InvalidateTokensForRoleMembersAsync(Guid roleId, CancellationToken ct = default)
    {
        var memberIds = await db.UserRoles.Where(ur => ur.RoleId == roleId).Select(ur => ur.UserId).ToListAsync(ct);
        if (memberIds.Count == 0)
            return;

        // One set-based UPDATE (03-design §4.3 step 2).
        await db.Database.ExecuteSqlAsync($"""
            UPDATE lawms.users
               SET security_stamp = replace(gen_random_uuid()::text, '-', ''),
                   concurrency_stamp = replace(gen_random_uuid()::text, '-', '')
             WHERE id = ANY({memberIds.ToArray()})
            """, ct);

        foreach (var entry in db.ChangeTracker.Entries<ApplicationUser>().Where(e => memberIds.Contains(e.Entity.Id)))
            await entry.ReloadAsync(ct);
        foreach (var id in memberIds)
        {
            stampCache.Evict(id);
            hubConnections.Abort(id);
        }
    }

    public async Task RevokeAllSessionsAsync(
        Guid userId, SessionRevokeReason reason, Guid? exceptSessionId = null, CancellationToken ct = default)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var sessions = db.UserSessions.Where(s => s.UserId == userId && s.RevokedAtUtc == null
            && (exceptSessionId == null || s.Id != exceptSessionId));

        await db.RefreshTokens
            .Where(t => t.RevokedAtUtc == null && sessions.Select(s => s.Id).Contains(t.SessionId))
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedAtUtc, now)
                .SetProperty(t => t.RevokeReason, reason), ct);

        await sessions.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.RevokedAtUtc, now)
            .SetProperty(x => x.RevokeReason, reason), ct);
        if (exceptSessionId is null)
            hubConnections.Abort(userId);
    }

    public Task<bool> AnyAdministratorLeftAsync(CancellationToken ct = default)
    {
        const string admin = Permissions.PermissionsAdmin.AssignToRole;
        var now = time.GetUtcNow().UtcDateTime;

        var live = db.UserPermissionOverrides.Where(o =>
            o.IsActive && o.Permission == admin && (o.ExpiresAtUtc == null || o.ExpiresAtUtc > now));

        return db.Users.AnyAsync(u =>
            u.IsActive
            && (db.UserRoles.Any(ur => ur.UserId == u.Id
                    && db.Roles.Any(r => r.Id == ur.RoleId && r.IsActive)
                    && db.RoleClaims.Any(rc => rc.RoleId == ur.RoleId
                        && rc.ClaimType == Permissions.ClaimType && rc.ClaimValue == admin))
                || live.Any(o => o.UserId == u.Id && o.IsGranted))
            && !live.Any(o => o.UserId == u.Id && !o.IsGranted), ct);
    }
}
