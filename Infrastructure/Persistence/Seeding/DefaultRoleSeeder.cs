using Microsoft.AspNetCore.Builder;

namespace Infrastructure.Persistence.Seeding;

/// <summary>
/// Creates the default roles from code (<see cref="DefaultRoles"/>) at startup (03-design §5).
/// Create-only: a role that already exists is never changed, so permissions that administrators add
/// or remove in the matrix are kept across restarts. Never creates users.
/// </summary>
internal static class DefaultRoleSeeder
{
    /// <returns>The keys of the roles created.</returns>
    internal static async Task<IReadOnlyList<string>> SeedAsync(
        ApplicationDbContext db, IReadOnlyList<DefaultRoles.Definition> roles, CancellationToken ct = default)
    {
        var existing = (await db.Roles.Select(r => r.NormalizedName!).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var created = new List<string>();
        foreach (var definition in roles.Where(r => !existing.Contains(r.Name.ToUpperInvariant())))
        {
            var role = ApplicationRole.Create(definition.Name, definition.NameEn, definition.NameAr,
                definition.DescriptionEn, definition.DescriptionAr, definition.SortOrder, isSystem: true);
            db.Roles.Add(role);
            foreach (var permission in definition.Permissions.Distinct(StringComparer.Ordinal))
                db.RoleClaims.Add(ApplicationRoleClaim.ForPermission(role.Id, permission));
            created.Add(definition.Name);
        }

        if (created.Count > 0)
            await db.SaveChangesAsync(ct);
        return created;
    }
}

public static class DefaultRoleSeedExtensions
{
    /// <summary>
    /// Runs after migrations: default roles, then default job titles and configuration list values (feature 03).
    /// `Database:SeedDefaultRoles` (default true) turns all of them off, e.g. for tests.
    /// </summary>
    public static async Task SeedDefaultRolesAsync(this WebApplication app)
    {
        if (!app.Configuration.GetValue("Database:SeedDefaultRoles", true))
            return;

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var created = await DefaultRoleSeeder.SeedAsync(db, DefaultRoles.All);
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DefaultRoleSeeder));
        if (created.Count > 0)
            logger.LogInformation("Default roles created: {Roles}", string.Join(", ", created));

        // Feature 03 defaults, same switch and the same create-only rule.
        var titles = await DefaultJobTitleSeeder.SeedAsync(db, DefaultJobTitles.All);
        if (titles.Count > 0)
            logger.LogInformation("Default job titles created: {Titles}", string.Join(", ", titles));
        var values = await LookupDefaultsSeeder.SeedAsync(db);
        if (values > 0)
            logger.LogInformation("Default configuration list values created: {Count}", values);
    }
}
