using Application.Abstractions.Authentication;
using Application.Abstractions.Email;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Auths;
using Application.DTOs.Employees;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Authentication;
using Infrastructure.Email;
using Application.Abstractions.Notifications;
using Infrastructure.Notifications;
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
    UserRoleStore roleStore,
    AccessNotifications access,
    INotificationPublisher notifications,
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
        if (query.JobTitleId is { } jobTitleId)
            users = users.Where(u => u.JobTitleId == jobTitleId);
        if (query.IsAvailable is { } isAvailable)
        {
            var today = BusinessClock.Today(time);
            var awayIds = db.UserAvailability.Where(a => a.AvailableFrom == null || a.AvailableFrom > today).Select(a => a.UserId);
            users = isAvailable ? users.Where(u => !awayIds.Contains(u.Id)) : users.Where(u => awayIds.Contains(u.Id));
        }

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
        var titles = await JobTitleNamesAsync(page.Select(u => u.JobTitleId), ct);
        var away = await UnavailableOfAsync(ids, ct);

        var items = page.Select(u =>
        {
            var title = u.JobTitleId is { } t ? titles.GetValueOrDefault(t) : default;
            var isAway = away.TryGetValue(u.Id, out var from);
            return new UserListItem(
                u.Id, u.Email!, u.FullNameEn, u.FullNameAr, title.En, title.Ar,
                roles.GetValueOrDefault(u.Id, []), u.IsActive, u.LockoutEnd > now, u.LastLoginAtUtc,
                Genders.ToApi(u.Gender), photos.GetValueOrDefault(u.Id), u.JobTitleId, !isAway, isAway ? from : null);
        }).ToList();
        return new PagedResult<UserListItem>(items, query.Page, query.PageSize, total);
    }

    public async Task<Result<UserDetail>> GetUserAsync(Guid userId, CancellationToken ct = default)
    {
        var u = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == userId, ct);
        if (u is null)
            return UserErrors.NotFound;
        var roles = (await RolesOfAsync([userId], ct)).GetValueOrDefault(userId, []);
        var photo = (await PhotoVersionsOfAsync([userId], ct)).GetValueOrDefault(userId);
        var title = u.JobTitleId is { } t ? (await JobTitleNamesAsync([t], ct)).GetValueOrDefault(t) : default;
        var isAway = (await UnavailableOfAsync([userId], ct)).TryGetValue(userId, out var from);
        var now = time.GetUtcNow();
        return new UserDetail(
            u.Id, u.Email!, u.FullNameEn, u.FullNameAr, title.En, title.Ar, roles, u.IsActive, u.LockoutEnd > now,
            u.LastLoginAtUtc, u.FirstNameEn, u.LastNameEn, u.FirstNameAr, u.LastNameAr, u.PhoneNumber, u.PreferredLanguage,
            u.MustChangePassword, u.CreatedAtUtc, u.LockoutEnd > now ? u.LockoutEnd : null,
            Genders.ToApi(u.Gender), photo, u.JobTitleId, !isAway, isAway ? from : null);
    }

    public async Task<Result<CreateUserResponse>> CreateUserAsync(CreateUserRequest request, CancellationToken ct = default)
    {
        if (await userManager.FindByEmailAsync(request.Email.Trim()) is not null)
            return UserErrors.EmailTaken;

        var title = await db.JobTitles.AsNoTracking().FirstOrDefaultAsync(t => t.Id == request.JobTitleId, ct);
        if (title is null)
            return JobTitleErrors.NotFound;
        if (!title.IsActive)
            return JobTitleErrors.Inactive;
        var titleRoles = await roleStore.TitleRolesAsync(title.Id, ct);

        var roleIds = request.RoleIds.Distinct().ToList();
        var roles = await db.Roles.Where(r => roleIds.Contains(r.Id)).ToListAsync(ct);
        if (roles.Count != roleIds.Count)
            return RoleErrors.NotFound;

        var generated = string.IsNullOrEmpty(request.Password) ? AdminSupport.GeneratePassword() : null;
        var user = ApplicationUser.Create(request.Email, request.FirstNameEn, request.LastNameEn, request.FirstNameAr,
            request.LastNameAr, request.PreferredLanguage, request.PhoneNumber,
            currentUser.IsAuthenticated ? currentUser.UserId : null, Genders.Parse(request.Gender), title.Id);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var created = await userManager.CreateAsync(user, generated ?? request.Password!);
        if (!created.Succeeded)
        {
            return created.Errors.Any(e => e.Code is nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.DuplicateUserName))
                ? UserErrors.EmailTaken
                : AuthErrors.PasswordRejected(created.Errors.Select(e => e.Description));
        }
        // Hand-picked roles are direct; the title's other roles come with source = job_title (B3).
        foreach (var role in roles)
            roleStore.Add(user.Id, role.Id, RoleSources.Direct);
        foreach (var roleId in titleRoles.Where(id => !roleIds.Contains(id)))
            roleStore.Add(user.Id, roleId, RoleSources.JobTitle);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var allNames = await db.Roles.Where(r => roleIds.Contains(r.Id) || titleRoles.Contains(r.Id)).Select(r => r.Name!).ToListAsync(ct);
        await audit.LogAsync(AuditAction.UserCreated, AuditOutcome.Success, UserEntity, user.Id.ToString(),
            $"User {user.Email} created.",
            newValues: new { user.Email, user.FullNameEn, JobTitle = title.Code, Roles = allNames.Order(StringComparer.Ordinal) }, ct: ct);

        await support.LogFullAccessAsync(user.Id, [.. roleIds, .. titleRoles], ct);

        if (request.SendWelcomeEmail)
            await SendWelcomeAsync(user, ct);

        return new CreateUserResponse(user.Id, generated);
    }

    public async Task<Result> UpdateUserAsync(Guid userId, UpdateUserRequest request, CancellationToken ct = default)
    {
        var user = await userManager.FindByIdAsync(userId.ToString());
        if (user is null)
            return UserErrors.NotFound;

        var titleChanged = request.JobTitleId != user.JobTitleId;
        JobTitle? newTitle = null;
        if (titleChanged)
        {
            // Optional for people created before feature 03 until edited; once set it can be changed, not cleared (Q7).
            if (request.JobTitleId is null)
                return UserErrors.JobTitleRequired;
            if (!currentUser.HasPermission(Permissions.Roles.AssignToUser) || !currentUser.HasPermission(Permissions.Roles.RemoveFromUser))
                return PermissionErrors.MissingPermission;
            if (IsSelf(userId))
                return UserErrors.CannotModifySelf;
            newTitle = await db.JobTitles.AsNoTracking().FirstOrDefaultAsync(t => t.Id == request.JobTitleId, ct);
            if (newTitle is null)
                return JobTitleErrors.NotFound;
            if (!newTitle.IsActive)
                return JobTitleErrors.Inactive;
        }

        var old = Snapshot(user);
        user.UpdateProfile(request.FirstNameEn, request.LastNameEn, request.FirstNameAr, request.LastNameAr,
            request.PreferredLanguage, request.PhoneNumber, Genders.Parse(request.Gender));

        if (!titleChanged)
        {
            await userManager.UpdateAsync(user);
            await audit.LogAsync(AuditAction.UserUpdated, AuditOutcome.Success, UserEntity, userId.ToString(),
                $"User {user.Email} updated.", old, Snapshot(user), ct: ct);
            return Result.Success();
        }

        var oldTitleId = user.JobTitleId;
        var plan = JobTitleRoleSync.Plan(await roleStore.RowsAsync(userId, ct), await roleStore.TitleRolesAsync(newTitle!.Id, ct));
        var result = await support.WithLastAdministratorGuardAsync(async () =>
        {
            user.SetJobTitle(newTitle.Id);
            await roleStore.StageAsync(userId, plan, ct);
            return Result.Success();
        }, ct);
        if (result.IsFailure)
            return result;

        if (!plan.IsEmpty)
            await security.InvalidateTokensAsync(userId, ct);

        await access.JobTitleChangedAsync(userId, newTitle.Id, ct);
        if (!plan.IsEmpty)
            await access.RolesChangedAsync(userId, plan.Add, plan.Remove, ct);
        var oldCode = oldTitleId is null ? null : await db.JobTitles.Where(t => t.Id == oldTitleId).Select(t => t.Code).FirstOrDefaultAsync(ct);
        await audit.LogAsync(AuditAction.UserUpdated, AuditOutcome.Success, UserEntity, userId.ToString(),
            $"User {user.Email} updated.", old, Snapshot(user), ct: ct);
        await audit.LogAsync(AuditAction.UserJobTitleChanged, AuditOutcome.Success, UserEntity, userId.ToString(),
            $"Job title of {user.Email} changed.", new { JobTitle = oldCode }, new { JobTitle = newTitle.Code }, ct: ct);
        if (!plan.IsEmpty)
        {
            var names = await RoleNamesAsync(plan.Before.Concat(plan.After), ct);
            await audit.LogAsync(AuditAction.RolesChanged, AuditOutcome.Success, UserEntity, userId.ToString(),
                $"User roles changed via job title {newTitle.Code}.",
                new { Roles = plan.Before.Select(id => names[id]).Order(StringComparer.Ordinal) },
                new { Roles = plan.After.Select(id => names[id]).Order(StringComparer.Ordinal), Via = $"job_title:{newTitle.Code}" }, ct: ct);
            await support.LogFullAccessAsync(userId, [.. plan.Add], ct);
        }
        return Result.Success();
    }

    public async Task<Result<UserRoleChange>> PreviewJobTitleAsync(Guid userId, Guid? jobTitleId, CancellationToken ct = default)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
            return UserErrors.NotFound;
        if (jobTitleId is { } id && !await db.JobTitles.AnyAsync(t => t.Id == id, ct))
            return JobTitleErrors.NotFound;

        var plan = JobTitleRoleSync.Plan(await roleStore.RowsAsync(userId, ct), await roleStore.TitleRolesAsync(jobTitleId, ct));
        return UserRoleStore.Describe(new UserReference(user.Id, user.FullNameEn, user.FullNameAr, Genders.ToApi(user.Gender),
            await db.UserPhotos.Where(p => p.UserId == user.Id).Select(p => p.Version).FirstOrDefaultAsync(ct)), plan, await roleStore.RoleSummariesAsync(ct));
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
        {
            await security.RevokeAllSessionsAsync(userId, SessionRevokeReason.Deactivated, ct: ct);
            await db.UserAvailability.Where(a => a.UserId == userId).ExecuteDeleteAsync(ct);   // 03-design §5
        }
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
        notifications.Publish(new NotificationRequest(NotificationTypes.PasswordResetByAdmin, RecipientSpec.User(userId),
            currentUser.IsAuthenticated ? currentUser.UserId : null, new NotificationSubject("user", userId.ToString())));

        await audit.LogAsync(AuditAction.PasswordResetByAdmin, AuditOutcome.Success, UserEntity, userId.ToString(),
            $"Password of {user.Email} reset by an administrator; all sessions revoked.", ct: ct);
        return new AdminResetPasswordResponse(generated);
    }

    public async Task<Result<IReadOnlyList<UserRoleItem>>> GetUserRolesAsync(Guid userId, CancellationToken ct = default)
    {
        if (!await db.Users.AnyAsync(u => u.Id == userId, ct))
            return UserErrors.NotFound;
        var items = await (
                from ur in db.UserRoles
                join r in db.Roles on ur.RoleId equals r.Id
                where ur.UserId == userId
                orderby r.SortOrder, r.Name
                select new UserRoleItem(r.Id, r.Name!, r.NameEn, r.NameAr, EF.Property<string>(ur, RoleSources.PropertyName)))
            .AsNoTracking().ToListAsync(ct);
        return items;
    }

    /// <summary>
    /// <paramref name="roleIds"/> are the person's direct roles (05-api §2). Roles from the job title stay; a
    /// listed title role turns direct (survives a title change); a removed direct role that the title also gives
    /// falls back to the title instead of being removed.
    /// </summary>
    public async Task<Result> SetUserRolesAsync(Guid userId, IReadOnlyList<Guid> roleIds, CancellationToken ct = default)
    {
        if (IsSelf(userId))
            return UserErrors.CannotModifySelf;
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
            return UserErrors.NotFound;

        var wanted = roleIds.Distinct().ToList();
        if (await db.Roles.CountAsync(r => wanted.Contains(r.Id), ct) != wanted.Count)
            return RoleErrors.NotFound;

        var current = await roleStore.RowsAsync(userId, ct);
        var titleRoles = (await roleStore.TitleRolesAsync(user.JobTitleId, ct)).ToHashSet();
        var toAdd = wanted.Where(id => current.All(c => c.RoleId != id)).ToList();
        var toDirect = current.Where(c => c.Source == RoleSources.JobTitle && wanted.Contains(c.RoleId)).Select(c => c.RoleId).ToList();
        var directDropped = current.Where(c => c.Source == RoleSources.Direct && !wanted.Contains(c.RoleId)).Select(c => c.RoleId).ToList();
        var toTitle = directDropped.Where(titleRoles.Contains).ToList();
        var toRemove = directDropped.Where(id => !titleRoles.Contains(id)).ToList();
        if (toAdd.Count == 0 && toRemove.Count == 0 && toDirect.Count == 0 && toTitle.Count == 0)
            return Result.Success();

        var result = await support.WithLastAdministratorGuardAsync(async () =>
        {
            db.UserRoles.RemoveRange(await db.UserRoles.Where(ur => ur.UserId == userId && toRemove.Contains(ur.RoleId)).ToListAsync(ct));
            foreach (var id in toAdd)
                roleStore.Add(userId, id, RoleSources.Direct);
            foreach (var id in toDirect)
                await roleStore.SetSourceAsync(userId, id, RoleSources.Direct, ct);
            foreach (var id in toTitle)
                await roleStore.SetSourceAsync(userId, id, RoleSources.JobTitle, ct);
            return Result.Success();
        }, ct);
        if (result.IsFailure)
            return result;

        if (toAdd.Count > 0 || toRemove.Count > 0)
            await security.InvalidateTokensAsync(userId, ct);

        var before = current.Select(c => c.RoleId).ToList();
        var after = before.Except(toRemove).Concat(toAdd).ToList();
        var names = await RoleNamesAsync(before.Concat(after), ct);
        await access.RolesChangedAsync(userId, toAdd, toRemove, ct);
        await audit.LogAsync(AuditAction.RolesChanged, AuditOutcome.Success, UserEntity, userId.ToString(),
            "User roles changed.",
            new { Roles = before.Select(id => names[id]).Order(StringComparer.Ordinal) },
            new { Roles = after.Select(id => names[id]).Order(StringComparer.Ordinal),
                  Direct = wanted.Select(id => names[id]).Order(StringComparer.Ordinal) }, ct: ct);
        await support.LogFullAccessAsync(userId, toAdd, ct);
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
        u.FirstNameEn, u.LastNameEn, u.FirstNameAr, u.LastNameAr, u.PreferredLanguage, u.PhoneNumber, u.Gender,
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

    private async Task<Dictionary<Guid, (string? En, string? Ar)>> JobTitleNamesAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var wanted = ids.Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        if (wanted.Count == 0)
            return [];
        return await db.JobTitles.AsNoTracking().Where(t => wanted.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => ((string?)t.NameEn, (string?)t.NameAr), ct);
    }

    /// <summary>People not available today (business day), with the day they are back (null = until switched back).</summary>
    private async Task<Dictionary<Guid, DateOnly?>> UnavailableOfAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var today = BusinessClock.Today(time);
        return await db.UserAvailability.AsNoTracking()
            .Where(a => userIds.Contains(a.UserId) && (a.AvailableFrom == null || a.AvailableFrom > today))
            .ToDictionaryAsync(a => a.UserId, a => a.AvailableFrom, ct);
    }

    private async Task<Dictionary<Guid, string>> RoleNamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        return await db.Roles.AsNoTracking().Where(r => wanted.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name!, ct);
    }
}
