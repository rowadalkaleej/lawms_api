using Microsoft.AspNetCore.Builder;

namespace Infrastructure.Persistence;

public static class MigrationExtensions
{
    /// <summary>Applies pending migrations (schema only; the Development-only role seed is separate, see docs 03-design §5).</summary>
    public static async Task ApplyMigrationsAsync(this WebApplication app)
    {
        if (!app.Configuration.GetValue("Database:ApplyMigrationsOnStartup", true))
            return;

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.MigrateAsync();
    }
}
