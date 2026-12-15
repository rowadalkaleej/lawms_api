using Domain.Entities;
using Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LAWMS.IntegrationTests.Infrastructure;

/// <summary>
/// Test-only fixtures (the application seeds nothing, Q9). Every test builds the roles, permissions
/// and users it needs, with unique names so tests do not collide.
/// </summary>
public sealed class TestDataBuilder(IServiceProvider services)
{
    public const string Password = "Str0ng!Passw0rd";

    public static string UniqueEmail(string prefix = "user") => $"{prefix}.{Guid.NewGuid():N}@lawms.test";

    public async Task<ApplicationRole> CreateRoleAsync(string? name = null, bool isSystem = false, params string[] permissions)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var role = ApplicationRole.Create(name ?? $"role_{Guid.NewGuid():N}"[..20], "Role EN", "دور", null, null);
        db.Roles.Add(role);
        foreach (var permission in permissions)
            db.RoleClaims.Add(ApplicationRoleClaim.ForPermission(role.Id, permission));
        await db.SaveChangesAsync();
        if (isSystem)
            await db.Database.ExecuteSqlAsync($"UPDATE lawms.roles SET is_system = true WHERE id = {role.Id}");
        return role;
    }

    public async Task<ApplicationUser> CreateUserAsync(
        string? email = null,
        bool mustChangePassword = false,
        bool isActive = true,
        string password = Password,
        Guid? jobTitleId = null,
        params ApplicationRole[] roles)
    {
        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = ApplicationUser.Create(email ?? UniqueEmail(), "Test", "User", "مستخدم", "اختبار",
            Languages.English, null, null, jobTitleId: jobTitleId);
        if (!mustChangePassword)
            user.PasswordChanged();
        if (!isActive)
            user.Deactivate();

        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded)
            throw new InvalidOperationException(string.Join("; ", created.Errors.Select(e => e.Description)));
        foreach (var role in roles)
            await users.AddToRoleAsync(user, role.Name!);
        return user;
    }

    /// <summary>A job title with a unique code / names, linked to the given roles (feature 03).</summary>
    public async Task<JobTitle> CreateJobTitleAsync(bool isActive = true, params ApplicationRole[] roles)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var title = JobTitle.Create($"t_{suffix}", $"Title {suffix}", $"مسمى {suffix}", null, null, 100, isSystem: false);
        if (!isActive)
            title.Deactivate();
        db.JobTitles.Add(title);
        foreach (var role in roles)
            db.JobTitleRoles.Add(JobTitleRole.Create(title.Id, role.Id));
        await db.SaveChangesAsync();
        return title;
    }

    /// <summary>A user holding exactly the given permissions through one fresh role.</summary>
    public async Task<ApplicationUser> CreateUserWithPermissionsAsync(params string[] permissions)
    {
        var role = await CreateRoleAsync(permissions: permissions);
        return await CreateUserAsync(roles: role);
    }

    public async Task<T> QueryAsync<T>(Func<ApplicationDbContext, Task<T>> query)
    {
        await using var scope = services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    public async Task ExecuteAsync(Func<ApplicationDbContext, Task> action)
    {
        await using var scope = services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
}
