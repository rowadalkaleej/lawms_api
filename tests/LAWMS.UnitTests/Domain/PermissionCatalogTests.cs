using System.Text.RegularExpressions;
using AwesomeAssertions;
using Domain.Constants;

namespace LAWMS.UnitTests.Domain;

public class PermissionCatalogTests
{
    [Fact]
    public void Permission_keys_are_unique() =>
        Permissions.All.Should().OnlyHaveUniqueItems();

    [Fact]
    public void Permission_keys_follow_module_dot_action_snake_case() =>
        Permissions.All.Should().AllSatisfy(p =>
            Regex.IsMatch(p, "^[a-z][a-z_]*\\.[a-z][a-z_]*$").Should().BeTrue($"'{p}' must be <module>.<action>"));

    [Fact]
    public void Every_permission_has_english_and_arabic_labels()
    {
        Permissions.All.Should().BeEquivalentTo(PermissionCatalog.ByKey.Keys);
        PermissionCatalog.ByKey.Values.Should().AllSatisfy(d =>
        {
            d.NameEn.Should().NotBeNullOrWhiteSpace();
            d.NameAr.Should().NotBeNullOrWhiteSpace();
        });
    }

    [Fact]
    public void Business_modules_have_a_read_permission() =>
        Permissions.All.Should().Contain(
        [
            "work_items.read", "tasks.read", "inbox.read", "reports.read", "correspondence.read", "documents.read",
        ]);
}
