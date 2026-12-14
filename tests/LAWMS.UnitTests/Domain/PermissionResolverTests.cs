using AwesomeAssertions;
using Domain.Constants;
using Domain.Services;

namespace LAWMS.UnitTests.Domain;

public class PermissionResolverTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Union_of_role_permissions()
    {
        var result = PermissionResolver.Resolve([Permissions.Users.Read, Permissions.Users.Read, Permissions.Roles.Read], [], Now);
        result.Should().BeEquivalentTo([Permissions.Users.Read, Permissions.Roles.Read]);
    }

    [Fact]
    public void Grant_adds_and_deny_removes()
    {
        var result = PermissionResolver.Resolve(
            [Permissions.Users.Read, Permissions.Users.Create],
            [
                new(Permissions.Audit.Read, IsGranted: true, IsActive: true, ExpiresAtUtc: null),
                new(Permissions.Users.Create, IsGranted: false, IsActive: true, ExpiresAtUtc: null),
            ],
            Now);
        result.Should().BeEquivalentTo([Permissions.Users.Read, Permissions.Audit.Read]);
    }

    [Fact]
    public void Deny_wins_over_grant_of_the_same_key()
    {
        var result = PermissionResolver.Resolve([],
            [
                new(Permissions.Audit.Read, true, true, null),
                new(Permissions.Audit.Read, false, true, null),
            ],
            Now);
        result.Should().BeEmpty();
    }

    [Fact]
    public void Expired_and_inactive_overrides_are_ignored()
    {
        var result = PermissionResolver.Resolve([Permissions.Users.Read],
            [
                new(Permissions.Audit.Read, true, true, Now.AddMinutes(-1)),
                new(Permissions.Users.Read, false, false, null),
                new(Permissions.Roles.Read, true, true, Now.AddMinutes(5)),
            ],
            Now);
        result.Should().BeEquivalentTo([Permissions.Users.Read, Permissions.Roles.Read]);
    }

    [Fact]
    public void Retired_keys_are_dropped()
    {
        var result = PermissionResolver.Resolve(["legacy.removed", Permissions.Users.Read], [], Now);
        result.Should().BeEquivalentTo([Permissions.Users.Read]);
    }
}
