using System.Security.Cryptography;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

/// <summary>Shared helpers for the administration services.</summary>
internal sealed class AdminSupport(ApplicationDbContext db, IUserSecurityService security, IAuditService audit)
{
    /// <summary>A critical event, so administrators are alerted, when someone gains a role that opens every restricted record (feature 11, 09 FA5).</summary>
    public async Task LogFullAccessAsync(Guid userId, IReadOnlyCollection<Guid> addedRoleIds, CancellationToken ct)
    {
        if (addedRoleIds.Count == 0) return;
        var roles = await db.Roles.AsNoTracking().Where(r => addedRoleIds.Contains(r.Id) && db.RoleClaims.Any(c => c.RoleId == r.Id
            && c.ClaimType == Permissions.ClaimType && c.ClaimValue == Permissions.Records.FullAccess)).Select(r => r.Name!).ToListAsync(ct);
        if (roles.Count > 0)
            await audit.LogAsync(AuditAction.FullAccessGiven, AuditOutcome.Success, "User", userId.ToString(),
                "This person can now open every restricted record.", newValues: new { Roles = roles }, ct: ct);
    }

    /// <summary>
    /// Applies a change in a transaction and rolls it back when it would leave nobody able to manage
    /// permissions (03-design §4.2). Only applies when an administrator existed before the change, so an
    /// owner-seeded database without one is not blocked.
    /// </summary>
    public async Task<Result> WithLastAdministratorGuardAsync(Func<Task<Result>> change, CancellationToken ct)
    {
        var hadAdministrator = await security.AnyAdministratorLeftAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var result = await change();
        if (result.IsFailure)
            return result;
        await db.SaveChangesAsync(ct);

        if (hadAdministrator && !await security.AnyAdministratorLeftAsync(ct))
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return UserErrors.LastAdministrator;
        }

        await tx.CommitAsync(ct);
        return Result.Success();
    }

    /// <summary>16 characters with every character class the password policy asks for.</summary>
    public static string GeneratePassword()
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ", lower = "abcdefghijkmnopqrstuvwxyz", digits = "23456789", symbols = "!@#$%^&*-_=+?";
        const string all = upper + lower + digits + symbols;
        var chars = new List<char>
        {
            upper[RandomNumberGenerator.GetInt32(upper.Length)],
            lower[RandomNumberGenerator.GetInt32(lower.Length)],
            digits[RandomNumberGenerator.GetInt32(digits.Length)],
            symbols[RandomNumberGenerator.GetInt32(symbols.Length)],
        };
        while (chars.Count < 16)
            chars.Add(all[RandomNumberGenerator.GetInt32(all.Length)]);
        return new string([.. chars.OrderBy(_ => RandomNumberGenerator.GetInt32(int.MaxValue))]);
    }
}
