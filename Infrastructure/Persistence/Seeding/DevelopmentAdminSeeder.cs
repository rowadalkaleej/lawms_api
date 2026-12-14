using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.Persistence.Seeding;

/// <summary>
/// Development only (03-design §5): creates one administrator from `AdminSeed:Email` (appsettings.Development.json)
/// and `AdminSeed:Password` (user-secrets, never in a file in git). Create-only: an existing user with that
/// email is never changed. Never runs outside the Development environment; production admin creation will use a
/// separate, more secure process.
/// </summary>
internal static class DevelopmentAdminSeeder
{
    internal enum Outcome { Created, AlreadyExists, AdminRoleMissing, Invalid }

    internal sealed record Result(Outcome Outcome, IReadOnlyList<string> Errors);

    /// <summary>True only in Development with both values set.</summary>
    internal static bool ShouldRun(IHostEnvironment environment, string? email, string? password) =>
        environment.IsDevelopment() && !string.IsNullOrWhiteSpace(email) && !string.IsNullOrEmpty(password);

    internal static async Task<Result> SeedAsync(
        UserManager<ApplicationUser> users, RoleManager<ApplicationRole> roles, string email, string password)
    {
        if (await users.FindByEmailAsync(email.Trim()) is not null)
            return new(Outcome.AlreadyExists, []);
        if (!await roles.RoleExistsAsync(DefaultRoles.Admin))
            return new(Outcome.AdminRoleMissing, []);

        var user = ApplicationUser.Create(email, "System", "Administrator", "مدير", "النظام",
            "System Administrator", "مدير النظام", Languages.Arabic, phoneNumber: null, createdById: null);
        user.PasswordChanged();   // the developer chose this password, so no forced change at first sign-in

        var created = await users.CreateAsync(user, password);   // hashed by Identity; password policy applies
        if (!created.Succeeded)
            return new(Outcome.Invalid, created.Errors.Select(e => e.Description).ToList());

        var assigned = await users.AddToRoleAsync(user, DefaultRoles.Admin);
        if (!assigned.Succeeded)
        {
            await users.DeleteAsync(user);
            return new(Outcome.Invalid, assigned.Errors.Select(e => e.Description).ToList());
        }
        return new(Outcome.Created, []);
    }
}

public static class DevelopmentAdminSeedExtensions
{
    /// <summary>Runs after the default roles. Does nothing outside Development or when AdminSeed is not set.</summary>
    public static async Task SeedDevelopmentAdminAsync(this WebApplication app)
    {
        var email = app.Configuration["AdminSeed:Email"];
        var password = app.Configuration["AdminSeed:Password"];
        if (!DevelopmentAdminSeeder.ShouldRun(app.Environment, email, password))
            return;

        await using var scope = app.Services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DevelopmentAdminSeeder));
        var result = await DevelopmentAdminSeeder.SeedAsync(
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>(),
            email!, password!);

        // Never log the password.
        switch (result.Outcome)
        {
            case DevelopmentAdminSeeder.Outcome.Created:
                logger.LogInformation("Development admin created: {Email}", email);
                break;
            case DevelopmentAdminSeeder.Outcome.AdminRoleMissing:
                logger.LogWarning("Development admin not created: the {Role} role does not exist", DefaultRoles.Admin);
                break;
            case DevelopmentAdminSeeder.Outcome.Invalid:
                logger.LogWarning("Development admin not created: {Errors}", string.Join(" ", result.Errors));
                break;
        }
    }
}
