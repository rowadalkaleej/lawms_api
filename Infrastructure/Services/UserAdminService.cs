using Application.Abstractions.Authentication;
using Application.Abstractions.Email;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Auths;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Authentication;
using Infrastructure.Email;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

internal sealed class UserAdminService(
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager,
    IUserSecurityService security,
    IPermissionStampCache stampCache,
    IAuditService audit,
    ICurrentUser currentUser,
    IEmailSender emailSender,
    IOptions<FrontendOptions> frontend,
    AdminSupport support,
    TimeProvider time,
    ILogger<UserAdminService> logger) : IUserAdminService
{
    private const string UserEntity = "User";

    public async Task<PagedResult<UserListItem>> GetUsersAsync(UserListQueryParameters query, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var users = db.Users.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = $"%{query.Search.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            users = users.Where(u => EF.Functions.ILike(u.Email!, pattern)
                || EF.Functions.ILike(u.FirstNameEn + " " + u.LastNameEn, pattern)
                || EF.Functions.ILike(u.FirstNameAr + " " + u.LastNameAr, pattern));
        }
        if (query.RoleId is { } roleId)
            users = users.Where(u => db.UserRoles.Any(ur => ur.UserId == u.Id && ur.RoleId == roleId));
        if (query.IsActive is { } isActive)
            users = users.Where(u => u.IsActive == isActive);

        users = query.Sort switch
        {
            "-name" => users.OrderByDescending(u => u.FirstNameEn).ThenByDescending(u => u.LastNameEn),
            "email" => users.OrderBy(u => u.Email),
            "-email" => users.OrderByDescending(u => u.Email),
            "lastLogin" => users.OrderBy(u => u.LastLoginAtUtc),
            "-lastLogin" => users.OrderByDescending(u => u.LastLoginAtUtc),
            "created" => users.OrderBy(u => u.CreatedAtUtc),
            "-created" => users.OrderByDescending(u => u.CreatedAtUtc),
            _ => users.OrderBy(u => u.FirstNameEn).ThenBy(u => u.LastNameEn),
        };

        var total = await users.CountAsync(ct);
        var page = await users.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(ct);
        var ids = page.Select(u => u.Id).ToList();
        var roles = await RolesOfAsync(ids, ct);
        var photos = await PhotoVersionsOfAsync(ids, ct);

        var items = page.Select(u => new UserListItem(
            u.Id, u.Email!, u.FullNameEn, u.FullNameAr, u.JobTitleEn, u.JobTitleAr,
            roles.GetValueOrDefault(u.Id, []), u.IsActive, u.LockoutEnd > now, u.LastLoginAtUtc,
            Genders.ToApi(u.Gender), photos.GetValueOrDefault(u.Id))).ToList();
        return new PagedResult<UserListItem>(items, query.Page, query.PageSize, total);
    }

    public async Task<Result<UserDetail>> GetUserAsync(Guid userId, CancellationToken ct = default)
    {
        var u = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == userId, ct);
        if (u is null)
            return UserErrors.NotFound;
        var roles = (await RolesOfAsync([userId], ct)).GetValueOrDefault(userId, []);
        var photo = (await PhotoVersionsOfAsync([userId], ct)).GetValueOrDefault(userId);
        var now = time.GetUtcNow();
        return new UserDetail(
            u.Id, u.Email!, u.FullNameEn, u.FullNameAr, u.JobTitleEn, u.JobTitleAr, roles, u.IsActive, u.LockoutEnd > now,
            u.LastLoginAtUtc, u.FirstNameEn, u.LastNameEn, u.FirstNameAr, u.LastNameAr, u.PhoneNumber, u.PreferredLanguage,
            u.MustChangePassword, u.CreatedAtUtc, u.LockoutEnd > now ? u.LockoutEnd : null,
            Genders.ToApi(u.Gender), photo);
    }

    public async Task<Result<CreateUserResponse>> CreateUserAsync(CreateUserRequest request, CancellationToken ct = default)
    {
        if (await userManager.FindByEmailAsync(request.Email.Trim()) is not null)
            return UserErrors.EmailTaken;

        var roleIds = request.RoleIds.Distinct().ToList();
        var roles = await db.Roles.Where(r => roleIds.Contains(r.Id)).ToListAsync(ct);
        if (roles.Count != roleIds.Count)
            return RoleErrors.NotFound;

        var generated = string.IsNullOrEmpty(request.Password) ? AdminSupport.GeneratePassword() : null;
        var user = ApplicationUser.Create(request.Email, request.FirstNameEn, request.LastNameEn, request.FirstNameAr,
            request.LastNameAr, request.JobTitleEn, request.JobTitleAr, request.PreferredLanguage, request.PhoneNumber,
            currentUser.IsAuthenticated ? currentUser.UserId : null, Genders.Parse(request.Gender));

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var created = await userManager.CreateAsync(user, generated ?? request.Password!);
        if (!created.Succeeded)
        {
            return created.Errors.Any(e => e.Code is nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.DuplicateUserName))
                ? UserErrors.EmailTaken
                : AuthErrors.PasswordRejected(created.Errors.Select(e => e.Description));
        }
        foreach (var role in roles)
            db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = user.Id, RoleId = role.Id });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await audit.LogAsync(AuditAction.UserCreated, AuditOutcome.Success, UserEntity, user.Id.ToString(),
            $"User {user.Email} created.", newValues: new { user.Email, user.FullNameEn, Roles = roles.Select(r => r.Name) }, ct: ct);

        if (request.SendWelcomeEmail)
            await SendWelcomeAsync(user, ct);

        return new CreateUserResponse(user.Id, generated);
    }

    public async Task<Result> UpdateUserAsync(Guid userId, UpdateUserRequest request, CancellationToken ct = default)
    {
        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is null)
            return UserErrors.NotFound;

        var old = Snapshot(user);
        user.UpdateProfile(request.FirstNameEn, request.LastNameEn, request.FirstNameAr, request.LastNameAr,
            request.JobTitleEn, request.JobTitleAr, request.PreferredLanguage, request.PhoneNumber, Genders.Parse(request.Gender));
        await userManager.UpdateAsync(user);

        await audit.LogAsync(AuditAction.UserUpdated, AuditOutcome.Success, UserEntity, userId.ToString(),
            $"User {user.Email} updated.", old, Snapshot(user), ct: ct);
        return Result.Success();
    }

    public async Task<Result> SetActiveAsync(Guid userId, bool isActive, CancellationToken ct = default)
    {
        if (IsSelf(userId))
            return UserErrors.CannotModifySelf;
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
            return UserErrors.NotFound;
        if (user.IsActive == isActive)
            return Result.Success();

        var result = await support.WithLastAdministratorGuardAsync(() =>
        {
            if (isActive) user.Activate(); else user.Deactivate();
            return Task.FromResult(Result.Success());
        }, ct);
        if (result.IsFailure)
            return result;

        if (!isActive)
            await security.RevokeAllSessionsAsync(userId, SessionRevokeReason.Deactivated, ct: ct);
        await security.InvalidateTokensAsync(userId, ct);

        await audit.LogAsync(isActive ? AuditAction.UserActivated : AuditAction.UserDeactivated, AuditOutcome.Success,
            UserEntity, userId.ToString(), $"User {user.Email} {(isActive ? "activated" : "deactivated")}.",
            new { IsActive = !isActive }, new { IsActive = isActive }, ct: ct);
        return Result.Success();
    }

    public async Task<Result> UnlockAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is null)
            return UserErrors.NotFound;

        await userManager.SetLockoutEndDateAsync(user, null);
        await userManager.ResetAccessFailedCountAsync(user);
        await audit.LogAsync(AuditAction.UserUnlocked, AuditOutcome.Success, UserEntity, userId.ToString(),
            $"User {user.Email} unlocked.", ct: ct);
        return Result.Success();
    }

    public async Task<Result<AdminResetPasswordResponse>> ResetPasswordAsync(Guid userId, string? newPassword, CancellationToken ct = default)
    {
        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is null)
            return UserErrors.NotFound;

        var generated = string.IsNullOrEmpty(newPassword) ? AdminSupport.GeneratePassword() : null;
        var token = await userManager.GeneratePasswordResetTokenAsync(user);
        var reset = await userManager.ResetPasswordAsync(user, token, generated ?? newPassword!);
        if (!reset.Succeeded)
            return AuthErrors.PasswordRejected(reset.Errors.Select(e => e.Description));

        user.RequirePasswordChange();
        await userManager.UpdateAsync(user);
        stampCache.Evict(userId);
        await security.RevokeAllSessionsAsync(userId, SessionRevokeReason.AdminReset, ct: ct);

        await audit.LogAsync(AuditAction.PasswordResetByAdmin, AuditOutcome.Success, UserEntity, userId.ToString(),
            $"Password of {user.Email} reset by an administrator; all sessions revoked.", ct: ct);
        return new AdminResetPasswordResponse(generated);
    }

    public async Task<Result<IReadOnlyList<RoleSummary>>> GetUserRolesAsync(Guid userId, CancellationToken ct = default)
    {
        if (!await db.Users.AnyAsync(u => u.Id == userId, ct))
            return UserErrors.NotFound;
        return Result.Success((await RolesOfAsync([userId], ct)).GetValueOrDefault(userId, []));
    }

    public async Task<Result> SetUserRolesAsync(Guid userId, IReadOnlyList<Guid> roleIds, CancellationToken ct = default)
    {
        if (IsSelf(userId))
            return UserErrors.CannotModifySelf;
        if (!await db.Users.AnyAsync(u => u.Id == userId, ct))
            return UserErrors.NotFound;

        var wanted = roleIds.Distinct().ToList();
        var roles = await db.Roles.Where(r => wanted.Contains(r.Id)).Select(r => new { r.Id, r.Name }).ToListAsync(ct);
        if (roles.Count != wanted.Count)
            return RoleErrors.NotFound;

        var current = await db.UserRoles.Where(ur => ur.UserId == userId).ToListAsync(ct);
        var oldNames = await db.Roles.Where(r => current.Select(c => c.RoleId).Contains(r.Id)).Select(r => r.Name).ToListAsync(ct);
        var toRemove = current.Where(c => !wanted.Contains(c.RoleId)).ToList();
        var toAdd = wanted.Where(id => current.All(c => c.RoleId != id)).ToList();
        if (toRemove.Count == 0 && toAdd.Count == 0)
            return Result.Success();

        var result = await support.WithLastAdministratorGuardAsync(() =>
        {
            db.UserRoles.RemoveRange(toRemove);
            foreach (var id in toAdd)
                db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = userId, RoleId = id });
            return Task.FromResult(Result.Success());
        }, ct);
        if (result.IsFailure)
            return result;

        await security.InvalidateTokensAsync(userId, ct);
        await audit.LogAsync(AuditAction.RolesChanged, AuditOutcome.Success, UserEntity, userId.ToString(),
            "User roles changed.", new { Roles = oldNames.Order() }, new { Roles = roles.Select(r => r.Name).Order() }, ct: ct);
        return Result.Success();
    }

    private async Task<Dictionary<Guid, IReadOnlyList<RoleSummary>>> RolesOfAsync(List<Guid> userIds, CancellationToken ct)
    {
        var rows = await (
                from ur in db.UserRoles
                join r in db.Roles on ur.RoleId equals r.Id
                where userIds.Contains(ur.UserId)
                orderby r.SortOrder, r.Name
                select new { ur.UserId, Role = new RoleSummary(r.Id, r.Name!, r.NameEn, r.NameAr) })
            .AsNoTracking().ToListAsync(ct);
        return rows.GroupBy(x => x.UserId).ToDictionary(g => g.Key, g => (IReadOnlyList<RoleSummary>)[.. g.Select(x => x.Role)]);
    }

    private bool IsSelf(Guid userId) => currentUser.IsAuthenticated && currentUser.UserId == userId;

    private static object Snapshot(ApplicationUser u) => new
    {
        u.FirstNameEn, u.LastNameEn, u.FirstNameAr, u.LastNameAr, u.JobTitleEn, u.JobTitleAr, u.PreferredLanguage, u.PhoneNumber, u.Gender,
    };

    /// <summary>Welcome mail with a link to choose a password (no password is ever emailed).</summary>
    private async Task SendWelcomeAsync(ApplicationUser user, CancellationToken ct)
    {
        try
        {
            var token = await userManager.GeneratePasswordResetTokenAsync(user);
            var link = System.Text.Encodings.Web.HtmlEncoder.Default.Encode(
                $"{frontend.Value.ResetPasswordUrl}?email={Uri.EscapeDataString(user.Email!)}&token={Uri.EscapeDataString(token)}");
            var body = user.PreferredLanguage == Languages.Arabic
                ? $"<p dir=\"rtl\">تم إنشاء حسابك في LAWMS. لاختيار كلمة المرور افتح الرابط التالي خلال ساعتين:</p><p><a href=\"{link}\">اختيار كلمة المرور</a></p>"
                : $"<p>Your LAWMS account was created. To choose your password, open this link within two hours:</p><p><a href=\"{link}\">Choose password</a></p>";
            await emailSender.SendAsync(new EmailMessage(user.Email!, "Welcome to LAWMS", body), ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Sending the welcome email failed for user {UserId}", user.Id);
        }
    }

    private async Task<Dictionary<Guid, string>> PhotoVersionsOfAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct) =>
        await db.UserPhotos.AsNoTracking().Where(p => userIds.Contains(p.UserId))
            .ToDictionaryAsync(p => p.UserId, p => p.Version, ct);
}
