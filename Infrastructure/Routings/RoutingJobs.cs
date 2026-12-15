using Application.Interfaces;
using Microsoft.Extensions.Hosting;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Routings;

/// <summary>
/// Overdue step (03-design §11): tells each recipient once per deadline that an open routing passed it. Rows are taken
/// with <c>FOR UPDATE SKIP LOCKED</c> so two app instances never send twice (04-schema §4.5).
/// </summary>
internal sealed class RoutingJobRunner(
    ApplicationDbContext db, RoutingSubjects subjects, RoutingEffects effects, AppCalendar calendar, IConfiguration configuration) : IRoutingJobRunner
{
    public async Task<int> OverdueAsync(CancellationToken ct = default)
    {
        var today = await calendar.TodayAsync(ct);
        var batch = Math.Clamp(configuration.GetValue("Routing:JobBatchSize", 200), 1, 1000);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var rows = await db.Routings.FromSql($"""
            SELECT *, xmin FROM lawms.routings
            WHERE status IN ('received','in_action') AND due_date < {today}
              AND overdue_notified_for IS DISTINCT FROM due_date
            ORDER BY due_date
            LIMIT {batch}
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        if (rows.Count == 0) return 0;
        var loaded = await subjects.LoadManyAsync(rows.Select(r => (r.SubjectKind, r.SubjectId)), ct);
        var sent = 0;
        foreach (var r in rows)
        {
            if (!r.MarkOverdueNotified()) continue;
            if (loaded.TryGetValue((r.SubjectKind, r.SubjectId), out var s))
            {
                effects.Notify(r, s, NotificationTypes.InboxOverdue, r.ToUserId, null);
                sent++;
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return sent;
    }
}

/// <summary>Runs the overdue step every <c>Routing:OverdueJobIntervalMinutes</c> (default 15). Off when <c>Routing:JobEnabled</c> is false.</summary>
internal sealed class RoutingOverdueJob(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider time, ILogger<RoutingOverdueJob> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Routing:JobEnabled", true))
            return;
        var interval = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("Routing:OverdueJobIntervalMinutes", 15), 1, 1440));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IRoutingJobRunner>().OverdueAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The routing overdue job failed; it will run again later");
            }
            try { await Task.Delay(interval, time, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
