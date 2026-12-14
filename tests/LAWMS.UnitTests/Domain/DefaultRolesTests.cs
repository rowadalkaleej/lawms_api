using AwesomeAssertions;
using Domain.Constants;

namespace LAWMS.UnitTests.Domain;

public sealed class DefaultRolesTests
{
    [Fact]
    public void There_are_seven_default_roles_with_valid_keys_and_bilingual_names()
    {
        DefaultRoles.All.Select(r => r.Name).Should().Equal(
            DefaultRoles.Admin, DefaultRoles.Manager, DefaultRoles.Leader, DefaultRoles.Employee,
            DefaultRoles.Reviewer, DefaultRoles.Approver, DefaultRoles.Viewer);
        DefaultRoles.All.Should().OnlyContain(r =>
            System.Text.RegularExpressions.Regex.IsMatch(r.Name, "^[a-z][a-z0-9_]{2,63}$")
            && r.NameEn.Length > 0 && r.NameAr.Length > 0);
    }

    [Fact]
    public void Every_default_permission_is_in_the_catalog_and_listed_once()
    {
        foreach (var role in DefaultRoles.All)
        {
            role.Permissions.Should().OnlyContain(p => Permissions.Exists(p), $"role {role.Name} uses catalog keys");
            role.Permissions.Should().OnlyHaveUniqueItems($"role {role.Name} lists each permission once");
        }
    }

    [Fact]
    public void Every_role_can_open_the_business_modules()
    {
        string[] reads = [Permissions.WorkItems.Read, Permissions.Tasks.Read, Permissions.Inbox.Read,
            Permissions.Reports.Read, Permissions.Correspondence.Read, Permissions.Documents.Read, Permissions.Audit.ViewOwn];
        DefaultRoles.All.Should().OnlyContain(r => reads.All(r.Permissions.Contains));
    }

    [Fact]
    public void Only_the_admin_role_administers_access_and_it_has_no_legal_work_permissions()
    {
        var admin = DefaultRoles.All.Single(r => r.Name == DefaultRoles.Admin);
        admin.Permissions.Should().Contain([Permissions.PermissionsAdmin.AssignToRole, Permissions.Roles.AssignToUser, Permissions.Users.Create]);
        admin.Permissions.Should().NotContain([Permissions.WorkItems.Create, Permissions.Reviews.Perform, Permissions.Approvals.Perform]);
        DefaultRoles.All.Where(r => r.Name != DefaultRoles.Admin)
            .Should().OnlyContain(r => !r.Permissions.Contains(Permissions.PermissionsAdmin.AssignToRole));
    }
}
