using System.Text.Json;
using Application.Abstractions.Notifications;
using Application.Interfaces;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.Tasks;

/// <summary>
/// The task job's steps (02-architecture §3.4, 03-design §8 / §10, 09 §6). Each task is its own commit (audit saves), so one
/// failure never blocks the rest; every step is idempotent (deadline notices are keyed by task, step and due date).
/// </summary>
internal sealed class TaskJobRunner(
    ApplicationDbContext db,
    TaskLifecycle lifecycle,
    TaskReferenceGenerator references,
    TaskSettingsStore settingsStore,
    AppCalendar calendar,
    WorkingTimeStore workingTime,
    PermissionHolders holders,
    IPendingActionTracker tracker,
    IAuditService audit,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<TaskJobRunner> logger) : ITaskJobRunner
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private int Batch => Math.Clamp(configuration.GetValue("Tasks:JobBatchSize", 200), 10, 5000);

    /// <summary>09 SC5: release scheduled tasks whose time came; re-times them first when working time changed.</summary>
    public async Task<int> ReleaseDueAsync(CancellationToken ct = default)
    {
        var cal = await workingTime.CalendarAsync(ct);
        var ids = await db.Tasks.AsNoTracking()
            .Where(t => t.Status == TaskStatuses.Scheduled && t.ArchivedAtUtc == null
                        && (t.ParentId == null || db.Tasks.Any(p => p.Id == t.ParentId && p.Status != TaskStatuses.Scheduled)))
            .OrderBy(t => t.ReleaseAtUtc).Select(t => t.Id).Take(Batch * 5).ToListAsync(ct);
        var released = 0;
        foreach (var id in ids)
        {
            db.ChangeTracker.Clear();
            try
            {
                var task = await db.Tasks.Include(t => t.Participants).Include(t => t.Reviewers).Include(t => t.Checklist)
                    .FirstOrDefaultAsync(t => t.Id == id, ct);
                if (task is null || !task.IsScheduled) continue;
                var due = TaskClock.ReleaseAt(cal, task.StartDate);
                if (task.ReleaseAtUtc != due)
                    task.Reschedule(due);
                if (due > Now)
                {
                    if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync(ct);
                    continue;
                }
                var conf = await ConfidentialityAsync(task.WorkItemId, ct);
                var result = await lifecycle.ReleaseAsync(task, conf, null, ct);
                if (result.IsFailure)
                {
                    await db.SaveChangesAsync(ct);   // the failure notice and activity, once
                    continue;
                }
                await audit.LogAsync(AuditAction.TaskReleased, AuditOutcome.Success, TaskTexts.EntityName, task.Id.ToString(),
                    $"Released scheduled task {task.Reference}.", newValues: new { task.Reference, By = "schedule" }, ct: ct);
                released++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "Could not release scheduled task {TaskId}", id);
            }
        }
        return released;
    }

    /// <summary>03-design §8: one "due soon" notice per due date, N working days ahead, to the assignee (or creator).</summary>
    public async Task<int> DueSoonAsync(CancellationToken ct = default)
    {
        var settings = await settingsStore.GetAsync(ct);
        var today = await calendar.TodayAsync(ct);
        var until = TaskClock.AddWorkingDays(await workingTime.CalendarAsync(ct), today, settings.DueSoonWorkingDays);
        var tasks = await db.Tasks
            .Where(t => TaskStatuses.Active.Contains(t.Status) && t.ArchivedAtUtc == null && t.DueDate != null && t.DueDate >= today && t.DueDate <= until
                        && !db.TaskDeadlineNotices.Any(n => n.TaskId == t.Id && n.Step == TaskDeadlineNotice.DueSoon && n.DueDate == t.DueDate))
            .OrderBy(t => t.DueDate).Take(Batch).ToListAsync(ct);
        var confs = await ConfidentialitiesAsync(tasks, ct);
        foreach (var t in tasks)
        {
            lifecycle.Notify(t, confs[t.Id], NotificationTypes.TaskDueSoon, [t.AssigneeId ?? t.CreatedById], null,
                ("due", t.DueDate!.Value.ToString("yyyy-MM-dd")));
            db.TaskDeadlineNotices.Add(TaskDeadlineNotice.Create(t.Id, TaskDeadlineNotice.DueSoon, t.DueDate!.Value, Now));
        }
        await db.SaveChangesAsync(ct);
        return tasks.Count;
    }

    /// <summary>
    /// 03-design §8: once per due date, an overdue task notifies its assignee and creator and opens <c>task.overdue</c> in the
    /// assignee's "Needs your action" (the creator's when nobody is assigned).
    /// </summary>
    public async Task<int> OverdueAsync(CancellationToken ct = default)
    {
        var today = await calendar.TodayAsync(ct);
        var tasks = await db.Tasks
            .Where(t => TaskStatuses.Active.Contains(t.Status) && t.ArchivedAtUtc == null && t.DueDate != null && t.DueDate < today
                        && !db.TaskDeadlineNotices.Any(n => n.TaskId == t.Id && n.Step == TaskDeadlineNotice.Overdue && n.DueDate == t.DueDate))
            .OrderBy(t => t.DueDate).Take(Batch).ToListAsync(ct);
        var confs = await ConfidentialitiesAsync(tasks, ct);
        foreach (var t in tasks)
        {
            lifecycle.Notify(t, confs[t.Id], NotificationTypes.TaskOverdue, [t.AssigneeId ?? t.CreatedById], null, ("due", t.DueDate!.Value.ToString("yyyy-MM-dd")));
            var (en, ar) = TaskTexts.PendingTitle(t, confs[t.Id]);
            await tracker.OpenAsync(new PendingActionRequest(TaskPendingKinds.Overdue, t.Id.ToString(), t.Reference, en, ar,
                TaskTexts.Link(t.Reference), t.AssigneeId ?? t.CreatedById, t.CreatedById, t.Priority, t.DueDate), ct);
            db.TaskDeadlineNotices.Add(TaskDeadlineNotice.Create(t.Id, TaskDeadlineNotice.Overdue, t.DueDate!.Value, Now));
        }
        await db.SaveChangesAsync(ct);
        return tasks.Count;
    }

    /// <summary>
    /// 03-design §10: series whose next due date is within the lead days get their next occurrence (a real task, start =
    /// max(today, due − duration)). An inactive assignee or a finished / archived item stops the series and tells its creator.
    /// </summary>
    public async Task<int> RecurrenceAsync(CancellationToken ct = default)
    {
        var settings = await settingsStore.GetAsync(ct);
        var today = await calendar.TodayAsync(ct);
        var lead = settings.RecurrenceLeadDays;
        var ids = await db.TaskSeries.AsNoTracking().Where(s => s.Active && s.NextDueDate.AddDays(-lead) <= today)
            .OrderBy(s => s.NextDueDate).Select(s => s.Id).Take(Batch).ToListAsync(ct);
        var created = 0;
        foreach (var id in ids)
        {
            db.ChangeTracker.Clear();
            try
            {
                // One series may be behind by several occurrences (job down): catch up, at most 10 per run.
                for (var i = 0; i < 10; i++)
                {
                    var series = await db.TaskSeries.FirstOrDefaultAsync(s => s.Id == id, ct);
                    if (series is null || !series.IsDue(today, lead)) break;
                    if (!await CreateOccurrenceAsync(series, today, ct)) break;
                    created++;
                    db.ChangeTracker.Clear();
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "Could not create the next occurrence of task series {SeriesId}", id);
            }
        }
        return created;
    }

    private async Task<bool> CreateOccurrenceAsync(TaskSeries series, DateOnly today, CancellationToken ct)
    {
        var template = JsonSerializer.Deserialize<TaskTemplate>(series.Template, TaskTexts.Json)!;
        var last = await db.Tasks.AsNoTracking().Where(t => t.SeriesId == series.Id).OrderByDescending(t => t.CreatedAtUtc)
            .Select(t => new { t.Id, t.Reference, t.Title, t.CreatedById }).FirstOrDefaultAsync(ct);

        WorkItem? item = null;
        if (series.WorkItemId is { } itemId)
        {
            item = await db.WorkItems.Include(w => w.People).FirstOrDefaultAsync(w => w.Id == itemId, ct);
            if (item is null || item.IsArchived || WorkItemStatuses.IsFinished(item.Status))
                return await StopAsync(series, item is null || item.IsArchived ? TaskSeriesStopReasons.ItemArchived
                    : item.Status == WorkItemStatuses.Cancelled ? TaskSeriesStopReasons.ItemCancelled : TaskSeriesStopReasons.ItemClosed, last?.Id, ct);
        }
        if (template.AssigneeId is { } assignee && !(await holders.ActiveAmongAsync(Permissions.Tasks.Read, [assignee], ct)).Contains(assignee))
            return await StopAsync(series, TaskSeriesStopReasons.AssigneeInactive, last?.Id, ct);

        var conf = item?.Confidentiality ?? Confidentiality.Internal;
        var reviewer = template.ReviewerId is { } r && (await holders.ActiveAmongAsync(Permissions.Reviews.Perform, [r], ct)).Contains(r) ? r : (Guid?)null;
        var participants = (await holders.ActiveAmongAsync(Permissions.Tasks.Read, [.. template.ParticipantIds], ct))
            .Where(p => p != template.AssigneeId).ToList();
        if (item is not null)
        {
            // T4 holds at creation: people who are no longer on a confidential item are left out of the occurrence.
            var missing = TaskItemMembership.Missing(item, participants.Append(reviewer ?? Guid.Empty).Where(g => g != Guid.Empty));
            participants = [.. participants.Where(p => !missing.Contains(p))];
            if (reviewer is { } rv && missing.Contains(rv)) reviewer = null;
            if (template.AssigneeId is { } a2 && TaskItemMembership.Missing(item, [a2]).Count > 0)
                return await StopAsync(series, TaskSeriesStopReasons.AssigneeInactive, last?.Id, ct);
        }

        var due = series.NextDueDate;
        var start = due.AddDays(-Math.Max(0, template.DurationDays));
        if (start < today) start = today;
        if (start > due) start = due;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var year = today.Year;
        var number = await references.NextAsync(year, ct);
        var createdBy = series.CreatedById;
        var task = WorkTask.Create(year, number, new TaskDraft(template.Title, template.Description, template.TypeId, series.WorkItemId, null,
            series.Id, template.AssigneeId, template.RequiresReview && (reviewer is not null || item is not null), reviewer, participants,
            template.Priority, template.Complexity, start, due, template.EstimatedHours, template.Checklist), createdBy, Now);
        task.LinkSeries(series.Id);
        db.Tasks.Add(task);
        db.TaskActivities.Add(TaskActivity.Create(task.Id, TaskActivityKinds.Created, null,
            TaskTexts.Data(new { series = series.Id, previous = last?.Reference }), Now));
        await lifecycle.AnnounceAsync(task, conf, createdBy, ct);
        series.Advance(Now);
        if (!series.Active)
            lifecycle.Notify(task, conf, NotificationTypes.TaskSeriesStopped, [series.CreatedById], null, ("reason", series.StoppedReason ?? ""));
        await audit.LogAsync(AuditAction.TaskCreated, AuditOutcome.Success, TaskTexts.EntityName, task.Id.ToString(),
            $"Created task {task.Reference} from a repeating series.",
            newValues: new { task.Reference, task.WorkItemId, task.AssigneeId, task.DueDate, Series = series.Id }, ct: ct);
        await tx.CommitAsync(ct);
        return series.Active;
    }

    private async Task<bool> StopAsync(TaskSeries series, string reason, Guid? lastTaskId, CancellationToken ct)
    {
        if (!series.Stop(reason, Now)) return false;
        if (lastTaskId is { } id && await db.Tasks.FirstOrDefaultAsync(t => t.Id == id, ct) is { } last)
        {
            db.TaskActivities.Add(TaskActivity.Create(last.Id, TaskActivityKinds.SeriesChanged, null, TaskTexts.Data(new { stopped = reason }), Now));
            lifecycle.Notify(last, await ConfidentialityAsync(last.WorkItemId, ct), NotificationTypes.TaskSeriesStopped, [series.CreatedById], null,
                ("reason", reason));
        }
        await audit.LogAsync(AuditAction.TaskSeriesChanged, AuditOutcome.Success, TaskTexts.EntityName, series.Id.ToString(),
            "Stopped a repeating task series.", newValues: new { Series = series.Id, Stopped = reason }, ct: ct);
        return false;
    }

    private async Task<string> ConfidentialityAsync(Guid? workItemId, CancellationToken ct) =>
        workItemId is { } id
            ? await db.WorkItems.AsNoTracking().Where(w => w.Id == id).Select(w => w.Confidentiality).FirstOrDefaultAsync(ct) ?? Confidentiality.Internal
            : Confidentiality.Internal;

    private async Task<Dictionary<Guid, string>> ConfidentialitiesAsync(IReadOnlyList<WorkTask> tasks, CancellationToken ct)
    {
        var itemIds = tasks.Where(t => t.WorkItemId is not null).Select(t => t.WorkItemId!.Value).Distinct().ToList();
        var levels = await db.WorkItems.AsNoTracking().Where(w => itemIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Confidentiality, ct);
        return tasks.ToDictionary(t => t.Id, t => t.WorkItemId is { } w ? levels.GetValueOrDefault(w, Confidentiality.Internal) : Confidentiality.Internal);
    }
}

/// <summary>Runs the task job every <c>Tasks:DailyJobIntervalMinutes</c> (default 15). Off when <c>Tasks:JobEnabled</c> is false.</summary>
internal sealed class TaskDailyJob(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider time, ILogger<TaskDailyJob> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Tasks:JobEnabled", true))
            return;
        var interval = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("Tasks:DailyJobIntervalMinutes", 15), 1, 1440));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var jobs = scope.ServiceProvider.GetRequiredService<ITaskJobRunner>();
                await jobs.ReleaseDueAsync(stoppingToken);
                await jobs.RecurrenceAsync(stoppingToken);
                await jobs.DueSoonAsync(stoppingToken);
                await jobs.OverdueAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The task job failed; it will run again later");
            }
            try { await Task.Delay(interval, time, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
