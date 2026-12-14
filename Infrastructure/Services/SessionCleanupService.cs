using Infrastructure.Authentication;
using Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.Services;

/// <summary>Daily: deletes sessions (and their tokens, by cascade) revoked or expired more than RetentionDays ago.</summary>
internal sealed class SessionCleanupService(
    IServiceScopeFactory scopes,
    IOptions<RefreshTokenOptions> options,
    TimeProvider time,
    ILogger<SessionCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1), time);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var cutoff = time.GetUtcNow().UtcDateTime.AddDays(-options.Value.RetentionDays);
                var deleted = await db.UserSessions
                    .Where(s => s.RevokedAtUtc < cutoff || s.AbsoluteExpiresAtUtc < cutoff)
                    .ExecuteDeleteAsync(stoppingToken);
                if (deleted > 0)
                    logger.LogInformation("Session cleanup removed {Count} old sessions", deleted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Session cleanup failed; it will run again tomorrow");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
