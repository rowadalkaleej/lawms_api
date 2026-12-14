using System.Text.Json;
using AwesomeAssertions;
using Infrastructure.Persistence;
using Infrastructure.Persistence.Seeding;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace LAWMS.IntegrationTests.Persistence;

[Collection(ApiCollection.Name)]
public sealed class DevelopmentSeedTests(LawmsApiFactory factory) : IAsyncLifetime
{
    private static readonly string[] DefaultRoles = ["admin", "manager", "leader", "employee", "reviewer", "approver", "viewer"];

    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>The seed shipped in API/appsettings.Development.json.</summary>
    private static DevelopmentSeedOptions ShippedSeed()
    {
        var path = Path.Combine(FindRepoRoot(), "API", "appsettings.Development.json");
        return new ConfigurationBuilder().AddJsonFile(path).Build()
            .GetSection(DevelopmentSeedOptions.SectionName).Get<DevelopmentSeedOptions>()!;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LAWMS.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private async Task<T> WithDb<T>(Func<ApplicationDbContext, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    [Fact]
    public void Shipped_seed_is_valid_and_has_the_seven_default_roles()
    {
        var seed = ShippedSeed();
        seed.Enabled.Should().BeTrue();
        seed.Roles.Select(r => r.Name).Should().Equal(DefaultRoles);
        FluentActions.Invoking(() => DevelopmentRoleSeeder.Validate(seed)).Should().NotThrow();
        // The administrator has no legal-work permissions (01-business-context §3).
        seed.Roles.Single(r => r.Name == "admin").Permissions.Should().NotContain(["work_items.create", "approvals.perform", "reviews.perform"]);
    }

    [Fact]
    public async Task Seed_creates_default_roles_with_their_permissions_and_no_users()
    {
        var seed = ShippedSeed();
        var created = await WithDb(db => DevelopmentRoleSeeder.SeedAsync(db, seed));
        created.Should().Equal(DefaultRoles);

        var roles = await WithDb(db => db.Roles.AsNoTracking().ToListAsync());
        roles.Should().HaveCount(7).And.OnlyContain(r => r.IsSystem && r.IsActive);
        var managerId = roles.Single(r => r.Name == "manager").Id;
        var managerPermissions = await WithDb(db => db.RoleClaims.Where(c => c.RoleId == managerId).Select(c => c.ClaimValue!).ToListAsync());
        managerPermissions.Should().BeEquivalentTo(seed.Roles.Single(r => r.Name == "manager").Permissions);
        (await WithDb(db => db.Users.CountAsync())).Should().Be(0, "the seed never creates users");
    }

    [Fact]
    public async Task Seed_runs_twice_without_duplicates_and_leaves_existing_roles_alone()
    {
        var seed = ShippedSeed();
        await WithDb(db => DevelopmentRoleSeeder.SeedAsync(db, seed));

        // An admin removes a permission from the matrix; a restart must not put it back.
        var viewerId = await WithDb(db => db.Roles.Where(r => r.Name == "viewer").Select(r => r.Id).SingleAsync());
        await WithDb(db => db.RoleClaims.Where(c => c.RoleId == viewerId && c.ClaimValue == "dashboard.view").ExecuteDeleteAsync());

        var second = await WithDb(db => DevelopmentRoleSeeder.SeedAsync(db, seed));
        second.Should().BeEmpty();
        (await WithDb(db => db.Roles.CountAsync())).Should().Be(7);
        (await WithDb(db => db.RoleClaims.AnyAsync(c => c.RoleId == viewerId && c.ClaimValue == "dashboard.view"))).Should().BeFalse();
    }

    [Fact]
    public async Task Unknown_permission_or_bad_key_stops_the_seed_before_writing()
    {
        var bad = new DevelopmentSeedOptions
        {
            Enabled = true,
            Roles =
            [
                new SeedRole { Name = "good_role", NameEn = "Good", NameAr = "جيد", Permissions = ["users.read"] },
                new SeedRole { Name = "Bad-Key", NameEn = "Bad", NameAr = "سيئ", Permissions = ["users.fly"] },
            ],
        };

        var act = () => WithDb(db => DevelopmentRoleSeeder.SeedAsync(db, bad));
        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message
            .Should().Contain("users.fly").And.Contain("Bad-Key");
        (await WithDb(db => db.Roles.CountAsync())).Should().Be(0);
    }

    [Theory]
    [InlineData("Development", true, true)]
    [InlineData("Development", false, false)]
    [InlineData("Production", true, false)]
    [InlineData("Staging", true, false)]
    [InlineData("Testing", true, false)]
    public void Seed_runs_only_in_Development(string environment, bool enabled, bool expected) =>
        DevelopmentRoleSeeder.ShouldRun(new FakeEnvironment(environment), new DevelopmentSeedOptions { Enabled = enabled })
            .Should().Be(expected);

    [Fact]
    public void Production_settings_have_no_seed_section()
    {
        var path = Path.Combine(FindRepoRoot(), "API", "appsettings.json");
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        json.RootElement.TryGetProperty(DevelopmentSeedOptions.SectionName, out _).Should().BeFalse();
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "LAWMS";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
