using Application.Abstractions.Email;
using Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.Notifications;

/// <summary>
/// Sends queued emails (03-design §7.2): claims due rows with SKIP LOCKED, re-checks the recipient (R6), sends through
/// <see cref="IEmailSender"/>, backs off 1 m · 5 m · 15 m · 1 h, then marks failed. Logs never contain the body.
/// </summary>
internal sealed class EmailDeliveryProcessor(
    ApplicationDbContext db,
    IEmailSender sender,
    IOptions<NotificationOptions> options,
    TimeProvider time,
    ILogger<EmailDeliveryProcessor> logger)
{
    private const int BatchSize = 20;
    private static readonly TimeSpan StaleClaim = TimeSpan.FromMinutes(10);

    private static readonly Queue<DateTime> SentTimes = new();

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var o = options.Value.Email;
        if (!o.Enabled)
            return 0;

        var now = time.GetUtcNow().UtcDateTime;
        var staleBefore = now - StaleClaim;
        await db.Database.ExecuteSqlAsync(
            $"UPDATE lawms.email_deliveries SET status = 'retrying', claimed_at_utc = NULL WHERE status = 'sending' AND claimed_at_utc < {staleBefore}", ct);

        var budget = Budget(o.MaxPerMinute, now);
        if (budget <= 0)
            return 0;

        var claimed = await db.Database.SqlQuery<Guid>($"""
            UPDATE lawms.email_deliveries SET status = 'sending', claimed_at_utc = {now}
             WHERE id IN (SELECT id FROM lawms.email_deliveries
                           WHERE status IN ('queued','retrying') AND next_attempt_at_utc <= {now}
                           ORDER BY next_attempt_at_utc
                           LIMIT {Math.Min(budget, BatchSize)}
                           FOR UPDATE SKIP LOCKED)
            RETURNING id AS "Value"
            """).ToListAsync(ct);

        foreach (var id in claimed)
            await SendOneAsync(id, o.MaxAttempts, ct);
        return claimed.Count;
    }

    private async Task SendOneAsync(Guid id, int maxAttempts, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var delivery = await db.EmailDeliveries.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (delivery is null)
            return;

        var now = time.GetUtcNow().UtcDateTime;
        if (delivery.RecipientUserId is { } userId)
        {
            var user = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.IsActive, u.Email }).FirstOrDefaultAsync(ct);
            if (user is null || !user.IsActive || string.IsNullOrWhiteSpace(user.Email))
            {
                delivery.Cancel("Recipient deactivated or without email before sending.");
                await db.SaveChangesAsync(ct);
                return;
            }
            if (!string.Equals(user.Email, delivery.ToAddress, StringComparison.OrdinalIgnoreCase))
                delivery.Readdress(user.Email!);
        }

        try
        {
            await sender.SendAsync(new EmailMessage(delivery.ToAddress, delivery.Subject, delivery.HtmlBody ?? string.Empty), ct);
            delivery.MarkSent(now);
            Record(now);
            logger.LogInformation("Email {DeliveryId} ({Type}) sent", delivery.Id, delivery.Type);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            delivery.MarkFailedAttempt(ex.Message, maxAttempts, now);
            if (delivery.Status == EmailDelivery.Failed)
                logger.LogWarning(ex, "Email {DeliveryId} ({Type}) failed after {Attempts} attempts", delivery.Id, delivery.Type, delivery.Attempts);
            else
                logger.LogInformation("Email {DeliveryId} ({Type}) attempt {Attempts} failed; next at {Next}", delivery.Id, delivery.Type, delivery.Attempts, delivery.NextAttemptAtUtc);
        }
        await db.SaveChangesAsync(ct);
    }

    private int Budget(int maxPerMinute, DateTime now)
    {
        lock (SentTimes)
        {
            while (SentTimes.Count > 0 && now - SentTimes.Peek() > TimeSpan.FromMinutes(1))
                SentTimes.Dequeue();
            return Math.Max(0, maxPerMinute - SentTimes.Count);
        }
    }

    private static void Record(DateTime now)
    {
        lock (SentTimes)
            SentTimes.Enqueue(now);
    }
}

internal sealed class EmailDeliveryWorker(
    IServiceScopeFactory scopes,
    OutboxSignal signal,
    ILogger<EmailDeliveryWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                int sent;
                do
                {
                    await using var scope = scopes.CreateAsyncScope();
                    sent = await scope.ServiceProvider.GetRequiredService<EmailDeliveryProcessor>().RunOnceAsync(stoppingToken);
                }
                while (sent > 0 && !stoppingToken.IsCancellationRequested);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Email worker round failed; retrying shortly");
            }

            try
            {
                await signal.WaitEmailAsync(Poll, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
