using Application.Interfaces;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Kpis;

/// <summary>
/// One-time backfill of KPI facts from the records already in the database (02-architecture A3, 04-schema §5). Idempotent:
/// a fact that already exists (live or from an earlier run) is skipped, so running it twice gives the same rows. Credits
/// the current assignee; earlier reassignments are not rebuilt (R5). Marks <c>kpi_settings.backfilled_at_utc</c> when done.
/// </summary>
internal interface IKpiBackfill
{
    /// <summary>Runs when the settings row says it hasn't yet (or always with <paramref name="force"/>). Returns the facts added.</summary>
    Task<int> RunAsync(bool force = false, CancellationToken ct = default);
}

internal sealed class KpiBackfill(ApplicationDbContext db, WorkingTimeStore workingTime, IConfiguration configuration, TimeProvider time,
    ILogger<KpiBackfill> logger) : IKpiBackfill
{
    private const string Source = KpiFactSources.Backfill;
    private int BatchSize => Math.Clamp(configuration.GetValue("Kpi:BackfillBatchSize", 5000), 100, 50_000);

    public async Task<int> RunAsync(bool force = false, CancellationToken ct = default)
    {
        var settings = await db.KpiSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings is null || (settings.BackfilledAtUtc is not null && !force)) return 0;
        var cal = await workingTime.CalendarAsync(ct);
        var added = await TasksAsync(cal, ct) + await RoutingsAsync(cal, ct) + await WorkItemsAsync(cal, ct);

        var row = await db.KpiSettings.FirstAsync(ct);
        row.MarkBackfilled(time.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        logger.LogInformation("KPI backfill added {Count} facts", added);
        return added;
    }

    private async Task<Dictionary<Guid, KpiItemInfo>> ItemsAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.OfType<Guid>().Distinct().ToList();
        if (list.Count == 0) return [];
        return await db.WorkItems.AsNoTracking().Where(w => list.Contains(w.Id))
            .Select(w => new { w.Id, w.Confidentiality, w.CategoryId })
            .ToDictionaryAsync(w => w.Id, w => new KpiItemInfo(w.Confidentiality, w.CategoryId), ct);
    }

    private static KpiItemInfo Item(Dictionary<Guid, KpiItemInfo> items, Guid? id) =>
        id is { } x && items.TryGetValue(x, out var info) ? info : KpiItemInfo.Standalone;

    private async Task<int> TasksAsync(WorkingTimeCalendar cal, CancellationToken ct)
    {
        var added = 0;
        var page = 0;   // offset paging: the job never changes the rows it pages through
        string[] kinds = [TaskActivityKinds.Assigned, TaskActivityKinds.ReviewSubmitted, TaskActivityKinds.ReviewApproved, TaskActivityKinds.ChangesRequested];
        while (true)
        {
            var query = db.Tasks.AsNoTracking().Where(t => t.Status != TaskStatuses.Scheduled);
            var tasks = await query.OrderBy(t => t.Id).Skip(page++ * BatchSize).Take(BatchSize).ToListAsync(ct);
            if (tasks.Count == 0) return added;
            var ids = tasks.Select(t => t.Id).ToList();
            var items = await ItemsAsync(tasks.Select(t => t.WorkItemId), ct);
            var activities = (await db.TaskActivities.AsNoTracking().Where(x => ids.Contains(x.TaskId) && kinds.Contains(x.Kind))
                    .Select(x => new { x.TaskId, x.Kind, x.ActorId, x.OccurredAtUtc }).ToListAsync(ct))
                .ToLookup(x => x.TaskId);
            var existing = (await db.KpiFacts.AsNoTracking().Where(f => ids.Contains(f.SubjectId))
                    .Select(f => new { f.Kind, f.SubjectId, f.UserId, f.OccurredAtUtc }).ToListAsync(ct))
                .ToLookup(f => f.SubjectId);
            var excused = (await db.TaskDelayExcuses.AsNoTracking()
                .Where(x => ids.Contains(x.TaskId) && x.Decision == DelayExcuseDecisions.Approved).Select(x => x.TaskId).ToListAsync(ct)).ToHashSet();

            foreach (var task in tasks)
            {
                var have = existing[task.Id].ToList();
                var acts = activities[task.Id].OrderBy(x => x.OccurredAtUtc).ToList();
                var item = Item(items, task.WorkItemId);
                if (task.AssigneeId is { } user)
                {
                    var assignedAt = acts.LastOrDefault(x => x.Kind == TaskActivityKinds.Assigned)?.OccurredAtUtc ?? task.ReleasedAtUtc ?? task.CreatedAtUtc;
                    if (!have.Any(f => f.Kind == KpiFactKinds.TaskAssigned && f.UserId == user))
                    {
                        db.KpiFacts.Add(KpiFact.Create(KpiDrafts.Assigned(task, user, assignedAt, cal, item, Source)));
                        added++;
                    }
                    if (task.Status is TaskStatuses.Done or TaskStatuses.Cancelled && !have.Any(f => f.Kind == KpiFactKinds.TaskFinished))
                    {
                        var at = task.Status == TaskStatuses.Done ? task.CompletedAtUtc ?? task.UpdatedAtUtc ?? task.CreatedAtUtc
                            : task.UpdatedAtUtc ?? task.CreatedAtUtc;
                        db.KpiFacts.Add(KpiFact.Create(KpiDrafts.Finished(task, user, at, assignedAt, excused.Contains(task.Id), cal, item, Source)));
                        added++;
                    }
                }
                // Review pairs: each decision against the latest submission before it (actor = reviewer).
                DateTime? submitted = null;
                foreach (var x in acts)
                {
                    if (x.Kind == TaskActivityKinds.ReviewSubmitted) { submitted = x.OccurredAtUtc; continue; }
                    if (x.Kind is not (TaskActivityKinds.ReviewApproved or TaskActivityKinds.ChangesRequested) || x.ActorId is not { } reviewer
                        || submitted is not { } from) continue;
                    submitted = null;
                    if (have.Any(f => f.Kind == KpiFactKinds.ReviewDecided && f.UserId == reviewer && f.OccurredAtUtc == x.OccurredAtUtc)) continue;
                    db.KpiFacts.Add(KpiFact.Create(KpiDrafts.Review(task, reviewer, x.Kind == TaskActivityKinds.ReviewApproved, from, x.OccurredAtUtc,
                        cal, item, Source)));
                    added++;
                }
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    private async Task<int> RoutingsAsync(WorkingTimeCalendar cal, CancellationToken ct)
    {
        var added = 0;
        var page = 0;   // offset paging: the job never changes the rows it pages through
        string[] finished = [RoutingStatuses.Completed, RoutingStatuses.Returned];
        while (true)
        {
            var query = db.Routings.AsNoTracking().Where(r => finished.Contains(r.Status) && KpiDrafts.AnsweredPurposes.Contains(r.Purpose));
            var rows = await query.OrderBy(r => r.Id).Skip(page++ * BatchSize).Take(BatchSize).ToListAsync(ct);
            if (rows.Count == 0) return added;
            var ids = rows.Select(r => r.Id).ToList();
            var have = (await db.KpiFacts.AsNoTracking().Where(f => f.Kind == KpiFactKinds.RoutingFinished && ids.Contains(f.SubjectId))
                .Select(f => f.SubjectId).ToListAsync(ct)).ToHashSet();
            var items = await ItemsAsync(rows.Select(r => r.WorkItemId), ct);
            foreach (var r in rows.Where(r => !have.Contains(r.Id)))
            {
                db.KpiFacts.Add(KpiFact.Create(KpiDrafts.Routing(r, r.FinishedAtUtc ?? r.CreatedAtUtc, cal, Item(items, r.WorkItemId), Source)));
                added++;
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    private async Task<int> WorkItemsAsync(WorkingTimeCalendar cal, CancellationToken ct)
    {
        var added = 0;
        var page = 0;   // offset paging: the job never changes the rows it pages through
        string[] finished = [WorkItemStatuses.Closed, WorkItemStatuses.Cancelled];
        while (true)
        {
            var query = db.WorkItems.AsNoTracking().Where(w => finished.Contains(w.Status));
            var rows = await query.OrderBy(w => w.Id).Skip(page++ * BatchSize).Take(BatchSize).ToListAsync(ct);
            if (rows.Count == 0) return added;
            var ids = rows.Select(w => w.Id).ToList();
            var have = (await db.KpiFacts.AsNoTracking().Where(f => f.Kind == KpiFactKinds.WorkItemFinished && ids.Contains(f.SubjectId))
                .Select(f => f.SubjectId).ToListAsync(ct)).ToHashSet();
            foreach (var w in rows.Where(w => !have.Contains(w.Id)))
            {
                db.KpiFacts.Add(KpiFact.Create(KpiDrafts.WorkItem(w, w.ClosedAtUtc ?? w.UpdatedAtUtc ?? w.CreatedAtUtc, cal, Source)));
                added++;
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }
}

/// <summary>Runs the backfill once, shortly after startup. Off when <c>Kpi:BackfillEnabled</c> is false (tests call it directly).</summary>
internal sealed class KpiBackfillJob(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<KpiBackfillJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Kpi:BackfillEnabled", true)) return;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IKpiBackfill>().RunAsync(ct: stoppingToken);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The KPI backfill failed; it will run again at the next start");
        }
    }
}
