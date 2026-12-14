using Application.DTOs.Auths;
using Application.Interfaces;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

internal sealed class UserProfileService(
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager,
    IEffectivePermissionService permissions,
    IAuditService audit) : IUserProfileService
{
    public async Task<Result> UpdateMeAsync(Guid userId, UpdateMyProfileRequest request, CancellationToken ct = default)
    {
        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is null)
            return Domain.Errors.UserErrors.NotFound;

        var old = new { user.FirstNameEn, user.LastNameEn, user.FirstNameAr, user.LastNameAr, user.PreferredLanguage, user.PhoneNumber };
        user.UpdateOwnProfile(request.FirstNameEn, request.LastNameEn, request.FirstNameAr, request.LastNameAr,
            request.PreferredLanguage, request.PhoneNumber);
        var updated = await userManager.UpdateAsync(user);
        if (!updated.Succeeded)
            return Error.Unexpected("The profile could not be saved.");

        await audit.LogAsync(AuditAction.UserUpdated, AuditOutcome.Success, "User", userId.ToString(),
            "Own profile updated.", old,
            new { user.FirstNameEn, user.LastNameEn, user.FirstNameAr, user.LastNameAr, user.PreferredLanguage, user.PhoneNumber },
            ct: ct);
        return Result.Success();
    }

    public async Task<MeResponse?> GetMeAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
            return null;

        var roles = await (
                from ur in db.UserRoles
                join r in db.Roles on ur.RoleId equals r.Id
                where ur.UserId == userId && r.IsActive
                orderby r.SortOrder, r.Name
                select new RoleSummary(r.Id, r.Name!, r.NameEn, r.NameAr))
            .AsNoTracking()
            .ToListAsync(ct);

        var effective = await permissions.ResolveAsync(userId, ct);
        var photoVersion = await db.UserPhotos.AsNoTracking().Where(p => p.UserId == userId)
            .Select(p => p.Version).FirstOrDefaultAsync(ct);

        return new MeResponse(
            user.Id, user.Email!, user.FirstNameEn, user.LastNameEn, user.FirstNameAr, user.LastNameAr,
            user.JobTitleEn, user.JobTitleAr, user.PhoneNumber, user.PreferredLanguage, roles,
            [.. effective.Order(StringComparer.Ordinal)], user.MustChangePassword, user.LastLoginAtUtc,
            Genders.ToApi(user.Gender), photoVersion);
    }
}
