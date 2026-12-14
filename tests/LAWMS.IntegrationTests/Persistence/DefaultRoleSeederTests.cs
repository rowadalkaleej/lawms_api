using AwesomeAssertions;
using Domain.Constants;
using Infrastructure.Persistence;
using Infrastructure.Persistence.Seeding;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LAWMS.IntegrationTests.Persistence;

[Collection(ApiCollection.Name)]
public sealed class DefaultRoleSeederTests(LawmsApiFactory factory) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<T> WithDb<T>(Func<ApplicationDbContext, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    [Fact]
    public async Task Seed_creates_the_default_roles_with_their_permissions_and_no_users()
    {
        var created = await WithDb(db => DefaultRoleSeeder.SeedAsync(db, DefaultRoles.All));
        created.Should().Equal(DefaultRoles.All.Select(r => r.Name));

        var roles = await WithDb(db => db.Roles.AsNoTracking().ToListAsync());
        roles.Should().HaveCount(7).And.OnlyContain(r => r.IsSystem && r.IsActive);
        foreach (var definition in DefaultRoles.All)
        {
            var id = roles.Single(r => r.Name == definition.Name).Id;
            var permissions = await WithDb(db => db.RoleClaims.Where(c => c.RoleId == id).Select(c => c.ClaimValue!).ToListAsync());
            permissions.Should().BeEquivalentTo(definition.Permissions, $"role {definition.Name}");
        }
        (await WithDb(db => db.Users.CountAsync())).Should().Be(0, "users are never seeded");
    }

    [Fact]
    public async Task Restart_keeps_permissions_that_administrators_added_or_removed()
    {
        await WithDb(db => DefaultRoleSeeder.SeedAsync(db, DefaultRoles.All));
        var viewerId = await WithDb(db => db.Roles.Where(r => r.Name == DefaultRoles.Viewer).Select(r => r.Id).SingleAsync());

        // Matrix edits: remove one default permission, add one that is not a default.
        await WithDb(db => db.RoleClaims.Where(c => c.RoleId == viewerId && c.ClaimValue == Permissions.Dashboard.View).ExecuteDeleteAsync());
        await WithDb(async db =>
        {
            db.RoleClaims.Add(Domain.Entities.ApplicationRoleClaim.ForPermission(viewerId, Permissions.Workload.View));
            return await db.SaveChangesAsync();
        });

        var second = await WithDb(db => DefaultRoleSeeder.SeedAsync(db, DefaultRoles.All));
        second.Should().BeEmpty();
        (await WithDb(db => db.Roles.CountAsync())).Should().Be(7);
        var viewer = await WithDb(db => db.RoleClaims.Where(c => c.RoleId == viewerId).Select(c => c.ClaimValue!).ToListAsync());
        viewer.Should().NotContain(Permissions.Dashboard.View).And.Contain(Permissions.Workload.View);
    }

    [Fact]
    public async Task A_deleted_default_role_comes_back_but_existing_ones_are_untouched()
    {
        await WithDb(db => DefaultRoleSeeder.SeedAsync(db, DefaultRoles.All));
        await WithDb(db => db.Roles.Where(r => r.Name == DefaultRoles.Approver).ExecuteDeleteAsync());

        var created = await WithDb(db => DefaultRoleSeeder.SeedAsync(db, DefaultRoles.All));
        created.Should().Equal(DefaultRoles.Approver);
    }
}
