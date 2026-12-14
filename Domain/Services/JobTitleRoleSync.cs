namespace Domain.Services;

/// <summary>One row of <c>user_roles</c>: the role and where it comes from (<see cref="RoleSources"/>).</summary>
public sealed record UserRoleRow(Guid RoleId, string Source);

/// <summary>What the sync wants to change for one user.</summary>
public sealed record JobTitleRolePlan(
    IReadOnlyList<Guid> Add,                  // insert with source = job_title
    IReadOnlyList<Guid> Remove,               // delete (only job_title rows)
    IReadOnlyList<Guid> Before,
    IReadOnlyList<Guid> After)
{
    public bool IsEmpty => Add.Count == 0 && Remove.Count == 0;
}

/// <summary>
/// The single rule for roles that come from a job title (feature 03, 03-design §3.3, B3–B5):
/// rows from the title follow the title's role set; rows given by hand are never touched.
/// </summary>
public static class JobTitleRoleSync
{
    public static JobTitleRolePlan Plan(IReadOnlyCollection<UserRoleRow> current, IReadOnlyCollection<Guid> titleRoles)
    {
        var target = titleRoles.ToHashSet();
        var remove = current.Where(r => r.Source == RoleSources.JobTitle && !target.Contains(r.RoleId))
            .Select(r => r.RoleId).Distinct().ToList();
        var add = target.Where(id => current.All(r => r.RoleId != id)).ToList();

        var before = current.Select(r => r.RoleId).Distinct().ToList();
        var after = before.Except(remove).Concat(add).Distinct().ToList();
        return new JobTitleRolePlan(add, remove, before, after);
    }
}
