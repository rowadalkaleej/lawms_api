using Application.Interfaces;
using Infrastructure.Persistence;

namespace Infrastructure.Kpis;

/// <summary>
/// KPI facts from the record lifecycles (02-architecture A2). Registered after the task and routing hooks, so on item close
/// the tasks are already cancelled in this unit of work and get their <c>task_finished</c> facts here. Never saves.
/// </summary>
internal sealed class KpiRecordHooks(ApplicationDbContext db, IKpiRecorder recorder) : IWorkItemLifecycleHook, ITaskLifecycleHook
{
    // ── work items ──

    public async Task OnFinishedAsync(WorkItem item, string reason, CancellationToken ct = default)
    {
        await recorder.WorkItemFinishedAsync(item, ct);
        // Tasks the task hook just cancelled with the item.
        var cancelled = db.ChangeTracker.Entries<WorkTask>()
            .Where(e => e.State == EntityState.Modified && e.Entity.WorkItemId == item.Id && e.Entity.Status == TaskStatuses.Cancelled
                        && e.OriginalValues.GetValue<string>(nameof(WorkTask.Status)) != TaskStatuses.Cancelled)
            .Select(e => e.Entity).ToList();
        foreach (var task in cancelled)
            await recorder.TaskFinishedAsync(task, ct);
    }

    public Task<IReadOnlyList<string>> BlockingPeopleRemovalAsync(WorkItem item, IReadOnlyCollection<Guid> leaving, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<IReadOnlyList<Guid>> PeopleToAddOnRaiseAsync(WorkItem item, string level, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Guid>>([]);

    /// <summary>While the item exists its facts are filtered by the item's live level (rule V), so nothing to do here.</summary>
    public Task OnChangedAsync(WorkItem item, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>Q8: the delete dialog shows how many KPI records the item carries and for how many people.</summary>
    public async Task<IReadOnlyDictionary<string, object>> DeleteSummaryAsync(Guid workItemId, CancellationToken ct = default)
    {
        var (facts, people) = await recorder.CountForWorkItemAsync(workItemId, ct);
        return new Dictionary<string, object> { ["kpiFacts"] = facts, ["kpiPeople"] = people };
    }

    /// <summary>
    /// The item row is about to go: kept facts take the item's last level as their snapshot (K12), so rule V still hides
    /// restricted history. Removal ("remove", Q8) is done by the delete command, which knows the choice.
    /// </summary>
    public async Task OnDeletingAsync(Guid workItemId, string reason, CancellationToken ct = default)
    {
        var level = await db.WorkItems.Where(w => w.Id == workItemId).Select(w => w.Confidentiality).FirstOrDefaultAsync(ct);
        if (level is null) return;
        await db.KpiFacts.Where(f => (f.WorkItemId == workItemId || f.RecordId == workItemId) && f.Level != level)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Level, level), ct);
    }

    public Task<IReadOnlyList<string>> StorageKeysAsync(Guid workItemId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task OnPeopleRemovedAsync(WorkItem item, IReadOnlyCollection<Guid> removed, CancellationToken ct = default) => Task.CompletedTask;

    // ── tasks ──

    public Task OnFinishedAsync(WorkTask task, CancellationToken ct = default) => recorder.TaskFinishedAsync(task, ct);

    public Task OnArchivedAsync(WorkTask task, CancellationToken ct = default) => Task.CompletedTask;

    public Task OnReassignedAsync(WorkTask task, Guid? previousAssignee, bool viaRouting, CancellationToken ct = default) =>
        recorder.TaskAssignedAsync(task, ct);

    /// <summary>Standalone task facts are internal; nothing to snapshot. Removal is done by the delete command (Q8).</summary>
    public Task OnDeletingAsync(IReadOnlyCollection<Guid> taskIds, string reason, CancellationToken ct = default) => Task.CompletedTask;
}
