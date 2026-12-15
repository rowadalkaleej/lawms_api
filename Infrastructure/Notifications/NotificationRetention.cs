using Infrastructure.Persistence;

namespace Infrastructure.Notifications;

/// <summary>Daily retention of feature 04 data (03-design §11, Q7); runs with the daily maintenance job.</summary>
internal sealed class NotificationRetention(ApplicationDbContext db, IOptions<NotificationOptions> options, TimeProvider time)
{
    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        var r = options.Value.Retention;
        var now = time.GetUtcNow().UtcDateTime;
        var readCutoff = now.AddDays(-r.ReadDays);
        var allCutoff = now.AddDays(-r.AllDays);
        var eventCutoff = now.AddDays(-r.EventDays);
        var bodyCutoff = now.AddDays(-r.EmailBodyDays);
        var emailCutoff = now.AddDays(-r.EmailDays);
        var actionCutoff = now.AddDays(-r.ResolvedActionDays);

        var removed = 0;
        removed += await db.Notifications.Where(n => (n.ReadAtUtc != null && n.ReadAtUtc < readCutoff) || n.CreatedAtUtc < allCutoff).ExecuteDeleteAsync(ct);
        removed += await db.EmailDeliveries.Where(d => d.CreatedAtUtc < emailCutoff).ExecuteDeleteAsync(ct);
        await db.EmailDeliveries
            .Where(d => d.HtmlBody != null && (d.Status == EmailDelivery.Sent || d.Status == EmailDelivery.Failed) && d.CreatedAtUtc < bodyCutoff)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.HtmlBody, (string?)null), ct);
        removed += await db.NotificationEvents.Where(e => e.ProcessedAtUtc != null && e.ProcessedAtUtc < eventCutoff).ExecuteDeleteAsync(ct);
        removed += await db.PendingActions.Where(a => a.ResolvedAtUtc != null && a.ResolvedAtUtc < actionCutoff).ExecuteDeleteAsync(ct);
        return removed;
    }
}
