using Application.Abstractions.Authentication;
using Application.Abstractions.Notifications;
using Application.Interfaces;
using Infrastructure.Persistence;

namespace Infrastructure.Tasks;

/// <summary>
/// How tasks and calendar events react to their work item (03-design §11, 09 SC8, Q5, Q6, Q26). Runs in the work item
/// service's unit of work and never saves; the work item command saves and audits once.
/// </summary>
internal sealed class TaskWorkItemHooks(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    TaskLifecycle lifecycle,
    IPendingActionTracker tracker,
    TimeProvider time) : IWorkItemCloseGuard, IWorkItemLifecycleHook
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private Guid? Me => currentUser.IsAuthenticated ? currentUser.UserId : null;

    /// <summary>Open tasks (scheduled included) block closing without an exception reason (Q26, SC8).</summary>
    public async Task<IReadOnlyList<string>> BlockingWorkAsync(Guid workItemId, CancellationToken ct = default) =>
        await db.Tasks.AsNoTracking().Where(t => t.WorkItemId == workItemId && TaskStatuses.Open.Contains(t.Status))
            .OrderBy(t => t.ReferenceNumber).Select(t => t.Reference).Take(50).ToListAsync(ct);

    /// <summary>The item was closed or cancelled: its open tasks are cancelled, its series stop (03-design §11).</summary>
    public async Task OnFinishedAsync(WorkItem item, string reason, CancellationToken ct = default)
    {
        var text = $"Work item {(item.Status == WorkItemStatuses.Cancelled ? "cancelled" : "closed")}: {reason}".Trim();
        if (text.Length > TaskLimits.ReasonMax) text = text[..TaskLimits.ReasonMax];
        var open = await db.Tasks.Include(t => t.Reviewers).Where(t => t.WorkItemId == item.Id && TaskStatuses.Open.Contains(t.Status))
            .ToListAsync(ct);
        foreach (var task in open)
        {
            var wasScheduled = task.IsScheduled;
            var from = task.Status;
            if (task.Cancel(text, Now).IsFailure) continue;
            db.TaskActivities.Add(TaskActivity.Create(task.Id, TaskActivityKinds.CancelledByItem, Me,
                TaskTexts.Data(new { from, to = task.Status, reason = text, workItem = item.Reference }), Now));
            foreach (var kind in TaskPendingKinds.TaskKinds)
                await tracker.ResolveAllAsync(kind, task.Id.ToString(), PendingActionOutcome.Cancelled, ct);
            if (!wasScheduled && task.AssigneeId is { } a && a != Me)
                lifecycle.Notify(task, item.Confidentiality, NotificationTypes.TaskStatusChanged, [a], Me, ("status", task.Status));
        }
        if (open.Count > 0)
            db.WorkItemActivities.Add(WorkItemActivity.Create(item.Id, WorkItemActivityKinds.TasksCancelled, Me ?? item.OwnerId,
                TaskTexts.Data(new { references = open.Select(t => t.Reference) }), Now));
        await StopSeriesAsync(item, item.Status == WorkItemStatuses.Cancelled ? TaskSeriesStopReasons.ItemCancelled : TaskSeriesStopReasons.ItemClosed, ct);
    }

    /// <summary>Q6: on a confidential / restricted item, people with open tasks there can't leave it.</summary>
    public async Task<IReadOnlyList<string>> BlockingPeopleRemovalAsync(WorkItem item, IReadOnlyCollection<Guid> leaving, CancellationToken ct = default)
    {
        if (item.Confidentiality == Confidentiality.Internal || leaving.Count == 0)
            return [];
        var ids = leaving.ToList();
        return await db.Tasks.AsNoTracking()
            .Where(t => t.WorkItemId == item.Id && TaskStatuses.Open.Contains(t.Status)
                        && ((t.AssigneeId != null && ids.Contains(t.AssigneeId.Value)) || (t.ReviewerId != null && ids.Contains(t.ReviewerId.Value))
                            || t.Participants.Any(p => ids.Contains(p.UserId)) || t.Reviewers.Any(r => ids.Contains(r.UserId))))
            .OrderBy(t => t.ReferenceNumber).Select(t => t.Reference).Take(50).ToListAsync(ct);
    }

    /// <summary>Q5: raising to confidential / restricted adds the people of open tasks and events as members.</summary>
    public async Task<IReadOnlyList<Guid>> PeopleToAddOnRaiseAsync(WorkItem item, string level, CancellationToken ct = default)
    {
        if (level == Confidentiality.Internal)
            return [];
        var tasks = await db.Tasks.AsNoTracking().Include(t => t.Participants).Include(t => t.Reviewers)
            .Where(t => t.WorkItemId == item.Id && TaskStatuses.Open.Contains(t.Status)).ToListAsync(ct);
        var people = tasks.SelectMany(t => t.People().Concat(t.Reviewers.Select(r => r.UserId))).ToList();
        var events = await db.CalendarEvents.AsNoTracking().Include(e => e.People)
            .Where(e => e.WorkItemId == item.Id && e.Status != CalendarEventStatuses.Cancelled).ToListAsync(ct);
        people.AddRange(events.SelectMany(e => e.People.Select(p => p.UserId)));
        people.AddRange(events.Where(e => e.VerifierId is not null).Select(e => e.VerifierId!.Value));
        return [.. people.Distinct().Where(u => !item.IsOnItem(u))];
    }

    /// <summary>Archive stops the item's series; a confidentiality change re-titles task reminders (C3).</summary>
    public async Task OnChangedAsync(WorkItem item, CancellationToken ct = default)
    {
        if (item.IsArchived)
            await StopSeriesAsync(item, TaskSeriesStopReasons.ItemArchived, ct);

        var tasks = await db.Tasks.AsNoTracking().Where(t => t.WorkItemId == item.Id && TaskStatuses.Open.Contains(t.Status)).ToListAsync(ct);
        if (tasks.Count == 0) return;
        var byId = tasks.ToDictionary(t => t.Id.ToString());
        var subjects = byId.Keys.ToList();
        var pending = await db.PendingActions.Where(p => subjects.Contains(p.SubjectId) && p.ResolvedAtUtc == null && p.Kind.StartsWith("task."))
            .ToListAsync(ct);
        foreach (var p in pending)
        {
            var (en, ar) = TaskTexts.PendingTitle(byId[p.SubjectId], item.Confidentiality);
            p.Retitle(en, ar);
        }
    }

    public async Task<IReadOnlyDictionary<string, object>> DeleteSummaryAsync(Guid workItemId, CancellationToken ct = default)
    {
        var tasks = await db.Tasks.CountAsync(t => t.WorkItemId == workItemId, ct);
        var open = await db.Tasks.CountAsync(t => t.WorkItemId == workItemId && TaskStatuses.Open.Contains(t.Status), ct);
        var events = await db.CalendarEvents.CountAsync(e => e.WorkItemId == workItemId, ct);
        var files = await db.TaskAttachments.CountAsync(a => db.Tasks.Any(t => t.Id == a.TaskId && t.WorkItemId == workItemId) && a.PurgedAtUtc == null, ct);
        return new Dictionary<string, object> { ["tasks"] = tasks, ["openTasks"] = open, ["events"] = events, ["taskAttachments"] = files };
    }

    public async Task OnDeletingAsync(Guid workItemId, CancellationToken ct = default)
    {
        var taskIds = await db.Tasks.Where(t => t.WorkItemId == workItemId).Select(t => t.Id.ToString()).ToListAsync(ct);
        var eventIds = await db.CalendarEvents.Where(e => e.WorkItemId == workItemId).Select(e => e.Id.ToString()).ToListAsync(ct);
        var subjects = taskIds.Concat(eventIds).ToList();
        if (subjects.Count == 0) return;
        await db.PendingActions.Where(p => subjects.Contains(p.SubjectId) && (p.Kind.StartsWith("task.") || p.Kind.StartsWith("calendar.")))
            .ExecuteDeleteAsync(ct);
        await db.Notifications.Where(n => (n.SubjectKind == TaskTexts.SubjectKind || n.SubjectKind == CalendarTexts.SubjectKind)
                                          && subjects.Contains(n.SubjectId!)).ExecuteDeleteAsync(ct);
    }

    public async Task<IReadOnlyList<string>> StorageKeysAsync(Guid workItemId, CancellationToken ct = default) =>
        await db.TaskAttachments.AsNoTracking()
            .Where(a => a.PurgedAtUtc == null && db.Tasks.Any(t => t.Id == a.TaskId && t.WorkItemId == workItemId))
            .Select(a => a.StorageKey).ToListAsync(ct);

    /// <summary>Tasks block removal instead (Q6), so nothing to do after it.</summary>
    public Task OnPeopleRemovedAsync(WorkItem item, IReadOnlyCollection<Guid> removed, CancellationToken ct = default) => Task.CompletedTask;

    private async Task StopSeriesAsync(WorkItem item, string reason, CancellationToken ct)
    {
        var series = await db.TaskSeries.Where(s => s.WorkItemId == item.Id && s.Active).ToListAsync(ct);
        foreach (var s in series)
            s.Stop(reason, Now);
    }
}
