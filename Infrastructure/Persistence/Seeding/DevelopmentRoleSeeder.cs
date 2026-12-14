using System.Text.RegularExpressions;
using Domain.Entities;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PermissionKeys = Domain.Constants.Permissions;

namespace Infrastructure.Persistence.Seeding;

/// <summary>
/// Creates the default roles and their permissions in Development (03-design §5, Q9 revised).
/// Only creates roles that are missing: it never changes, re-grants or deletes anything that
/// already exists, so matrix edits survive restarts. Never creates users.
/// </summary>
internal static partial class DevelopmentRoleSeeder
{
    [GeneratedRegex("^[a-z][a-z0-9_]{2,63}$")]
    private static partial Regex RoleKey();

    /// <summary>The only gate: Development environment and the section switched on.</summary>
    internal static bool ShouldRun(IHostEnvironment environment, DevelopmentSeedOptions options) =>
        environment.IsDevelopment() && options.Enabled;

    /// <summary>Throws with every problem listed, so a bad seed file stops startup instead of half-applying.</summary>
    internal static void Validate(DevelopmentSeedOptions options)
    {
        var problems = new List<string>();
        foreach (var role in options.Roles)
        {
            if (!RoleKey().IsMatch(role.Name))
                problems.Add($"role key '{role.Name}' must be lower snake case, 3-64 characters");
            if (string.IsNullOrWhiteSpace(role.NameEn) || string.IsNullOrWhiteSpace(role.NameAr))
                problems.Add($"role '{role.Name}' needs nameEn and nameAr");
            problems.AddRange(role.Permissions.Where(p => !PermissionKeys.Exists(p))
                .Select(p => $"role '{role.Name}': unknown permission '{p}'"));
        }

        problems.AddRange(options.Roles.GroupBy(r => r.Name.ToUpperInvariant()).Where(g => g.Count() > 1)
            .Select(g => $"role key '{g.First().Name}' is listed more than once"));

        if (problems.Count > 0)
            throw new InvalidOperationException($"{DevelopmentSeedOptions.SectionName} is invalid: {string.Join("; ", problems)}.");
    }

    /// <returns>The keys of the roles created.</returns>
    internal static async Task<IReadOnlyList<string>> SeedAsync(ApplicationDbContext db, DevelopmentSeedOptions options, CancellationToken ct = default)
    {
        Validate(options);

        var existing = (await db.Roles.Select(r => r.NormalizedName!).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var created = new List<string>();
        foreach (var seed in options.Roles.Where(r => !existing.Contains(r.Name.ToUpperInvariant())))
        {
            var role = ApplicationRole.Create(seed.Name, seed.NameEn, seed.NameAr, seed.DescriptionEn, seed.DescriptionAr, seed.SortOrder, seed.IsSystem);
            db.Roles.Add(role);
            foreach (var permission in seed.Permissions.Distinct(StringComparer.Ordinal))
                db.RoleClaims.Add(ApplicationRoleClaim.ForPermission(role.Id, permission));
            created.Add(seed.Name);
        }

        if (created.Count > 0)
            await db.SaveChangesAsync(ct);
        return created;
    }
}

public static class DevelopmentSeedExtensions
{
    /// <summary>Runs after migrations. Does nothing outside Development.</summary>
    public static async Task SeedDevelopmentDataAsync(this WebApplication app)
    {
        var options = app.Configuration.GetSection(DevelopmentSeedOptions.SectionName).Get<DevelopmentSeedOptions>() ?? new();
        if (!DevelopmentRoleSeeder.ShouldRun(app.Environment, options))
            return;

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var created = await DevelopmentRoleSeeder.SeedAsync(db, options);
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DevelopmentRoleSeeder));
        if (created.Count > 0)
            logger.LogInformation("Development seed created roles: {Roles}", string.Join(", ", created));
        else
            logger.LogInformation("Development seed: all default roles already exist; nothing changed");
    }
}
