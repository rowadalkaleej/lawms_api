using Application.DTOs.Admin;
using Application.DTOs.Auths;
using Application.DTOs.Employees;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

/// <summary>
/// Reads and changes <c>user_roles</c> rows together with their <c>source</c> shadow property, and
/// applies <see cref="JobTitleRoleSync"/> plans (feature 03, 03-design §3.3).
/// </summary>
internal sealed class UserRoleStore(ApplicationDbContext db)
{
    public async Task<Dictionary<Guid, List<UserRoleRow>>> RowsOfAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var rows = await db.UserRoles.AsNoTracking().Where(ur => userIds.Contains(ur.UserId))
            .Select(ur => new { ur.UserId, ur.RoleId, Source = EF.Property<string>(ur, RoleSources.PropertyName) })
            .ToListAsync(ct);
        return userIds.Distinct().ToDictionary(id => id,
            id => rows.Where(r => r.UserId == id).Select(r => new UserRoleRow(r.RoleId, r.Source)).ToList());
    }

    public async Task<List<UserRoleRow>> RowsAsync(Guid userId, CancellationToken ct) =>
        (await RowsOfAsync([userId], ct))[userId];

    public async Task<List<Guid>> TitleRolesAsync(Guid? jobTitleId, CancellationToken ct) =>
        jobTitleId is null
            ? []
            : await db.JobTitleRoles.AsNoTracking().Where(x => x.JobTitleId == jobTitleId).Select(x => x.RoleId).ToListAsync(ct);

    /// <summary>Stages the plan's inserts (source = job_title) and deletes in the change tracker.</summary>
    public async Task StageAsync(Guid userId, JobTitleRolePlan plan, CancellationToken ct)
    {
        if (plan.Remove.Count > 0)
        {
            var remove = await db.UserRoles.Where(ur => ur.UserId == userId && plan.Remove.Contains(ur.RoleId)).ToListAsync(ct);
            db.UserRoles.RemoveRange(remove);
        }
        foreach (var roleId in plan.Add)
            Add(userId, roleId, RoleSources.JobTitle);
    }

    public void Add(Guid userId, Guid roleId, string source)
    {
        var row = new IdentityUserRole<Guid> { UserId = userId, RoleId = roleId };
        db.UserRoles.Add(row);
        db.Entry(row).Property(RoleSources.PropertyName).CurrentValue = source;
    }

    public async Task SetSourceAsync(Guid userId, Guid roleId, string source, CancellationToken ct)
    {
        var row = await db.UserRoles.FirstAsync(ur => ur.UserId == userId && ur.RoleId == roleId, ct);
        db.Entry(row).Property(RoleSources.PropertyName).CurrentValue = source;
    }

    public async Task<Dictionary<Guid, RoleSummary>> RoleSummariesAsync(CancellationToken ct) =>
        await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => new RoleSummary(r.Id, r.Name!, r.NameEn, r.NameAr), ct);

    public static UserRoleChange Describe(UserReference user, JobTitleRolePlan plan, IReadOnlyDictionary<Guid, RoleSummary> roles) =>
        new(user,
            [.. plan.Add.Where(roles.ContainsKey).Select(id => roles[id]).OrderBy(r => r.Name, StringComparer.Ordinal)],
            [.. plan.Remove.Where(roles.ContainsKey).Select(id => roles[id]).OrderBy(r => r.Name, StringComparer.Ordinal)]);
}

/// <summary>The department's calendar day (Asia/Riyadh): availability dates are business days, not UTC days.</summary>
internal static class BusinessClock
{
    public const string TimeZoneId = "Asia/Riyadh";
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);

    public static DateOnly Today(TimeProvider time) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Zone).DateTime);

    public static DateTimeOffset ToLocal(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, Zone);
}
