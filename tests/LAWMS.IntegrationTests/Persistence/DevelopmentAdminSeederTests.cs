using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Infrastructure.Persistence;
using Infrastructure.Persistence.Seeding;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace LAWMS.IntegrationTests.Persistence;

[Collection(ApiCollection.Name)]
public sealed class DevelopmentAdminSeederTests(LawmsApiFactory factory) : IAsyncLifetime
{
    private const string Email = "admin@lawms.test";
    private const string Password = "Dev-Admin-Pass1!";

    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<DevelopmentAdminSeeder.Result> Seed(string email = Email, string password = Password, bool withRoles = true)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        if (withRoles)
            await DefaultRoleSeeder.SeedAsync(sp.GetRequiredService<ApplicationDbContext>(), DefaultRoles.All);
        return await DevelopmentAdminSeeder.SeedAsync(
            sp.GetRequiredService<UserManager<ApplicationUser>>(), sp.GetRequiredService<RoleManager<ApplicationRole>>(), email, password);
    }

    [Fact]
    public async Task Creates_an_active_admin_with_a_hashed_password_and_the_admin_role()
    {
        (await Seed()).Outcome.Should().Be(DevelopmentAdminSeeder.Outcome.Created);

        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByEmailAsync(Email);
        user.Should().NotBeNull();
        user!.IsActive.Should().BeTrue();
        user.MustChangePassword.Should().BeFalse();
        user.PasswordHash.Should().NotBeNullOrEmpty().And.NotContain(Password);
        (await users.CheckPasswordAsync(user, Password)).Should().BeTrue();
        (await users.GetRolesAsync(user)).Should().Equal(DefaultRoles.Admin);
    }

    [Fact]
    public async Task A_second_run_changes_nothing()
    {
        await Seed();
        var second = await Seed(password: "Another-Pass2@");
        second.Outcome.Should().Be(DevelopmentAdminSeeder.Outcome.AlreadyExists);

        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        (await users.Users.CountAsync()).Should().Be(1);
        (await users.CheckPasswordAsync((await users.FindByEmailAsync(Email))!, Password)).Should().BeTrue("the existing user is never changed");
    }

    [Fact]
    public async Task A_weak_password_is_rejected_and_no_user_is_created()
    {
        var result = await Seed(password: "short");
        result.Outcome.Should().Be(DevelopmentAdminSeeder.Outcome.Invalid);
        result.Errors.Should().NotBeEmpty();
        await using var scope = factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Nothing_is_created_when_the_admin_role_does_not_exist()
    {
        (await Seed(withRoles: false)).Outcome.Should().Be(DevelopmentAdminSeeder.Outcome.AdminRoleMissing);
        await using var scope = factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData("Development", Email, Password, true)]
    [InlineData("Production", Email, Password, false)]
    [InlineData("Staging", Email, Password, false)]
    [InlineData("Testing", Email, Password, false)]
    [InlineData("Development", "", Password, false)]
    [InlineData("Development", Email, "", false)]
    [InlineData("Development", Email, null, false)]
    public void Runs_only_in_Development_with_both_values_set(string environment, string? email, string? password, bool expected) =>
        DevelopmentAdminSeeder.ShouldRun(new Env(environment), email, password).Should().Be(expected);

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "LAWMS";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
