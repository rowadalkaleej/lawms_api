using System.Text.RegularExpressions;
using Application.Abstractions.Authentication;
using Application.DTOs.Admin;
using Application.DTOs.Auths;
using Application.DTOs.Employees;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

/// <summary>
/// Job titles and the roles they carry (feature 03, 03-design §3). Changing a title's roles re-syncs every
/// holder in one transaction, under the last-administrator guard, and bumps the changed people's stamps.
/// </summary>
internal sealed partial class JobTitleService(
    ApplicationDbContext db,
    UserRoleStore roleStore,
    AdminSupport support,
    IUserSecurityService security,
    IAuditService audit,
    AccessNotifications access,
    ICurrentUser currentUser) : IJobTitleService
{
    private const string Entity = "JobTitle";

    public async Task<IReadOnlyList<JobTitleListItem>> ListAsync(bool includeInactive, CancellationToken ct = default)
    {
        // Pickers see active titles; the inactive ones are for people who manage the list.
        includeInactive &= currentUser.HasPermission(Permissions.JobTitles.Read);
        var titles = await db.JobTitles.AsNoTracking().Where(t => includeInactive || t.IsActive)
            .OrderBy(t => t.SortOrder).ThenBy(t => t.NameEn).ToListAsync(ct);
        var ids = titles.Select(t => t.Id).ToList();
        var roles = await TitleRolesAsync(ids, ct);
        var holders = await HolderCountsAsync(ids, ct);
        return [.. titles.Select(t => new JobTitleListItem(t.Id, t.Code, t.NameEn, t.NameAr, t.IsActive, t.IsSystem, t.SortOrder,
            roles.GetValueOrDefault(t.Id, []), holders.GetValueOrDefault(t.Id)))];
    }

    public async Task<Result<JobTitleDetail>> GetAsync(Guid id, CancellationToken ct = default)
    {
        var t = await db.JobTitles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null)
            return JobTitleErrors.NotFound;
        var roles = (await TitleRolesAsync([id], ct)).GetValueOrDefault(id, []);
        var holders = (await HolderCountsAsync([id], ct)).GetValueOrDefault(id);
        return new JobTitleDetail(t.Id, t.Code, t.NameEn, t.NameAr, t.IsActive, t.IsSystem, t.SortOrder, roles, holders,
            t.DescriptionEn, t.DescriptionAr);
    }

    public async Task<Result<CreatedResponse>> CreateAsync(CreateJobTitleRequest request, CancellationToken ct = default)
    {
        var roleIds = request.RoleIds?.Distinct().ToList() ?? [];
        if (roleIds.Count > 0
            && (!currentUser.HasPermission(Permissions.Roles.AssignToUser) || !currentUser.HasPermission(Permissions.Roles.RemoveFromUser)))
            return PermissionErrors.MissingPermission;
        if (await db.Roles.CountAsync(r => roleIds.Contains(r.Id) && r.IsActive, ct) != roleIds.Count)
            return JobTitleErrors.RoleInvalid;
        if (await NameTakenAsync(request.NameEn, request.NameAr, null, ct))
            return JobTitleErrors.NameTaken;

        string code;
        if (!string.IsNullOrEmpty(request.Code))
        {
            code = request.Code;
            if (await db.JobTitles.AnyAsync(t => t.Code == code, ct))
                return JobTitleErrors.CodeTaken;
        }
        else
        {
            code = await FreeCodeAsync(request.NameEn, ct);
        }

        var order = (await db.JobTitles.MaxAsync(t => (int?)t.SortOrder, ct) ?? 0) + 10;
        var title = JobTitle.Create(code, request.NameEn, request.NameAr, request.DescriptionEn, request.DescriptionAr, order);
        db.JobTitles.Add(title);
        foreach (var roleId in roleIds)
            db.JobTitleRoles.Add(JobTitleRole.Create(title.Id, roleId));
        await db.SaveChangesAsync(ct);

        var names = await db.Roles.Where(r => roleIds.Contains(r.Id)).Select(r => r.Name!).ToListAsync(ct);
        await audit.LogAsync(AuditAction.JobTitleCreated, AuditOutcome.Success, Entity, title.Id.ToString(),
            $"Job title {title.Code} created.",
            newValues: new { title.Code, title.NameEn, title.NameAr, Roles = names.Order(StringComparer.Ordinal) }, ct: ct);
        return new CreatedResponse(title.Id);
    }

    public async Task<Result> UpdateAsync(Guid id, UpdateJobTitleRequest request, CancellationToken ct = default)
    {
        var title = await db.JobTitles.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (title is null)
            return JobTitleErrors.NotFound;
        if (await NameTakenAsync(request.NameEn, request.NameAr, id, ct))
            return JobTitleErrors.NameTaken;

        var old = new { title.NameEn, title.NameAr, title.DescriptionEn, title.DescriptionAr };
        title.Update(request.NameEn, request.NameAr, request.DescriptionEn, request.DescriptionAr);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(AuditAction.JobTitleUpdated, AuditOutcome.Success, Entity, id.ToString(),
            $"Job title {title.Code} updated.", old, new { title.NameEn, title.NameAr, title.DescriptionEn, title.DescriptionAr }, ct: ct);
        return Result.Success();
    }

    public async Task<Result<JobTitleSyncResult>> PreviewRolesAsync(Guid id, IReadOnlyList<Guid> roleIds, CancellationToken ct = default)
    {
        var prepared = await PrepareAsync(id, roleIds, ct);
        if (prepared.IsFailure)
            return prepared.Error;
        var (_, plans) = prepared.Value;

        // Try the change in a transaction that is always rolled back, to tell whether the guard would fail.
        var hadAdministrator = await security.AnyAdministratorLeftAsync(ct);
        var wouldRemoveLastAdmin = false;
        if (hadAdministrator && plans.Any(p => p.Plan.Remove.Count > 0))
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            foreach (var p in plans)
                await roleStore.StageAsync(p.User.Id, p.Plan, ct);
            await db.SaveChangesAsync(ct);
            wouldRemoveLastAdmin = !await security.AnyAdministratorLeftAsync(ct);
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
        }
        return await DescribeAsync(plans, wouldRemoveLastAdmin, ct);
    }

    public async Task<Result<JobTitleSyncResult>> SetRolesAsync(Guid id, IReadOnlyList<Guid> roleIds, CancellationToken ct = default)
    {
        var prepared = await PrepareAsync(id, roleIds, ct);
        if (prepared.IsFailure)
            return prepared.Error;
        var (title, plans) = prepared.Value;
        // Same rule as Feature 01: nobody changes their own roles, not even through their job title.
        if (currentUser.IsAuthenticated && plans.Any(p => p.User.Id == currentUser.UserId))
            return UserErrors.CannotModifySelf;

        var wanted = roleIds.Distinct().ToList();
        var oldRoles = await db.JobTitleRoles.Where(x => x.JobTitleId == id).ToListAsync(ct);
        if (oldRoles.Select(x => x.RoleId).ToHashSet().SetEquals(wanted))
            return await DescribeAsync([], false, ct);

        var result = await support.WithLastAdministratorGuardAsync(async () =>
        {
            db.JobTitleRoles.RemoveRange(oldRoles.Where(x => !wanted.Contains(x.RoleId)));
            foreach (var roleId in wanted.Where(r => oldRoles.All(x => x.RoleId != r)))
                db.JobTitleRoles.Add(JobTitleRole.Create(id, roleId));
            foreach (var p in plans)
                await roleStore.StageAsync(p.User.Id, p.Plan, ct);
            return Result.Success();
        }, ct);
        if (result.IsFailure)
            return result.Error;

        var names = await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name!, ct);
        foreach (var p in plans)
            await security.InvalidateTokensAsync(p.User.Id, ct);
        foreach (var p in plans)
            await access.RolesChangedAsync(p.User.Id, p.Plan.Add, p.Plan.Remove, ct);

        await audit.LogAsync(AuditAction.JobTitleRolesChanged, AuditOutcome.Success, Entity, id.ToString(),
            $"Roles of job title {title.Code} changed; {plans.Count} people affected.",
            new { Roles = oldRoles.Select(x => names[x.RoleId]).Order(StringComparer.Ordinal) },
            new { Roles = wanted.Select(r => names[r]).Order(StringComparer.Ordinal), AffectedPeople = plans.Count }, ct: ct);
        foreach (var p in plans)
            await audit.LogAsync(AuditAction.RolesChanged, AuditOutcome.Success, "User", p.User.Id.ToString(),
                $"User roles changed via job title {title.Code}.",
                new { Roles = p.Plan.Before.Select(r => names[r]).Order(StringComparer.Ordinal) },
                new { Roles = p.Plan.After.Select(r => names[r]).Order(StringComparer.Ordinal), Via = $"job_title:{title.Code}" }, ct: ct);
        foreach (var p in plans)
            await support.LogFullAccessAsync(p.User.Id, [.. p.Plan.Add], ct);

        return await DescribeAsync(plans, false, ct);
    }

    public async Task<Result> SetActiveAsync(Guid id, bool isActive, CancellationToken ct = default)
    {
        var title = await db.JobTitles.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (title is null)
            return JobTitleErrors.NotFound;
        if (title.IsActive == isActive)
            return Result.Success();
        if (!isActive)
        {
            var holders = await db.Users.CountAsync(u => u.JobTitleId == id, ct);
            if (holders > 0)
                return JobTitleErrors.HasHolders(holders);   // Q6: move the holders first
        }

        if (isActive) title.Activate(); else title.Deactivate();
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(isActive ? AuditAction.JobTitleActivated : AuditAction.JobTitleDeactivated, AuditOutcome.Success,
            Entity, id.ToString(), $"Job title {title.Code} {(isActive ? "activated" : "deactivated")}.",
            new { IsActive = !isActive }, new { IsActive = isActive }, ct: ct);
        return Result.Success();
    }

    public async Task<Result> ReorderAsync(IReadOnlyList<Guid> ids, CancellationToken ct = default)
    {
        var titles = await db.JobTitles.ToListAsync(ct);
        if (titles.Count != ids.Count || !titles.Select(t => t.Id).ToHashSet().SetEquals(ids))
            return JobTitleErrors.OrderMismatch;
        for (var i = 0; i < ids.Count; i++)
            titles.First(t => t.Id == ids[i]).SetSortOrder((i + 1) * 10);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(AuditAction.JobTitlesReordered, AuditOutcome.Success, Entity, null, "Job titles reordered.",
            newValues: new { Order = ids.Select(id => titles.First(t => t.Id == id).Code) }, ct: ct);
        return Result.Success();
    }

    public async Task<Result<IReadOnlyList<UserReference>>> HoldersAsync(Guid id, CancellationToken ct = default)
    {
        if (!await db.JobTitles.AnyAsync(t => t.Id == id, ct))
            return JobTitleErrors.NotFound;
        var users = await db.Users.AsNoTracking().Where(u => u.JobTitleId == id)
            .OrderBy(u => u.FirstNameEn).ThenBy(u => u.LastNameEn)
            .Select(u => new UserReference(u.Id, u.FirstNameEn + " " + u.LastNameEn, u.FirstNameAr + " " + u.LastNameAr, Genders.ToApi(u.Gender), db.UserPhotos.Where(p => p.UserId == u.Id).Select(p => p.Version).FirstOrDefault()))
            .ToListAsync(ct);
        return users;
    }

    // ── helpers ──
    private sealed record HolderPlan(UserReference User, JobTitleRolePlan Plan);

    private async Task<Result<(JobTitle Title, List<HolderPlan> Plans)>> PrepareAsync(Guid id, IReadOnlyList<Guid> roleIds, CancellationToken ct)
    {
        var title = await db.JobTitles.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (title is null)
            return JobTitleErrors.NotFound;
        var wanted = roleIds.Distinct().ToList();
        if (await db.Roles.CountAsync(r => wanted.Contains(r.Id) && r.IsActive, ct) != wanted.Count)
            return JobTitleErrors.RoleInvalid;

        var holders = await db.Users.AsNoTracking().Where(u => u.JobTitleId == id)
            .Select(u => new UserReference(u.Id, u.FirstNameEn + " " + u.LastNameEn, u.FirstNameAr + " " + u.LastNameAr, Genders.ToApi(u.Gender), db.UserPhotos.Where(p => p.UserId == u.Id).Select(p => p.Version).FirstOrDefault()))
            .ToListAsync(ct);
        var rows = await roleStore.RowsOfAsync([.. holders.Select(h => h.Id)], ct);
        var plans = holders.Select(h => new HolderPlan(h, JobTitleRoleSync.Plan(rows[h.Id], wanted)))
            .Where(p => !p.Plan.IsEmpty).ToList();
        return (title, plans);
    }

    private async Task<JobTitleSyncResult> DescribeAsync(List<HolderPlan> plans, bool wouldRemoveLastAdmin, CancellationToken ct)
    {
        var roles = await roleStore.RoleSummariesAsync(ct);
        return new JobTitleSyncResult(
            [.. plans.OrderBy(p => p.User.FullNameEn).Select(p => UserRoleStore.Describe(p.User, p.Plan, roles))], wouldRemoveLastAdmin);
    }

    private async Task<Dictionary<Guid, IReadOnlyList<RoleSummary>>> TitleRolesAsync(List<Guid> titleIds, CancellationToken ct)
    {
        var rows = await (
                from x in db.JobTitleRoles
                join r in db.Roles on x.RoleId equals r.Id
                where titleIds.Contains(x.JobTitleId)
                orderby r.SortOrder, r.Name
                select new { x.JobTitleId, Role = new RoleSummary(r.Id, r.Name!, r.NameEn, r.NameAr) })
            .AsNoTracking().ToListAsync(ct);
        return rows.GroupBy(x => x.JobTitleId).ToDictionary(g => g.Key, g => (IReadOnlyList<RoleSummary>)[.. g.Select(x => x.Role)]);
    }

    private async Task<Dictionary<Guid, int>> HolderCountsAsync(List<Guid> titleIds, CancellationToken ct) =>
        await db.Users.AsNoTracking().Where(u => u.JobTitleId != null && titleIds.Contains(u.JobTitleId.Value))
            .GroupBy(u => u.JobTitleId!.Value).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

    private Task<bool> NameTakenAsync(string nameEn, string nameAr, Guid? exceptId, CancellationToken ct)
    {
        var en = nameEn.Trim().ToLower();
        var ar = nameAr.Trim();
        return db.JobTitles.AnyAsync(t => t.Id != exceptId && (t.NameEn.ToLower() == en || t.NameAr == ar), ct);
    }

    /// <summary>Code from the English name (03-design §3.1), suffixed when taken.</summary>
    private async Task<string> FreeCodeAsync(string nameEn, CancellationToken ct)
    {
        var slug = NonCodeChars().Replace(nameEn.Trim().ToLowerInvariant(), "_").Trim('_');
        slug = slug.Length == 0 ? "title" : char.IsAsciiLetterLower(slug[0]) ? slug : "title_" + slug;
        if (slug.Length < 2)
            slug += "_title";
        slug = slug[..Math.Min(slug.Length, 44)].TrimEnd('_');
        var taken = (await db.JobTitles.Where(t => t.Code.StartsWith(slug)).Select(t => t.Code).ToListAsync(ct)).ToHashSet();
        if (!taken.Contains(slug))
            return slug;
        for (var i = 2; ; i++)
            if (!taken.Contains($"{slug}_{i}"))
                return $"{slug}_{i}";
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonCodeChars();
}
