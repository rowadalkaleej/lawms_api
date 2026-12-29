using Application.Interfaces;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Routings;

/// <summary>
/// How routings react to their records (03-design §13, V5). Runs inside the record's unit of work and never saves; the
/// work item / task command saves and audits once. Registered after the task hooks, so on item close the tasks are
/// cancelled first and this hook then ends the routings of the item and of its tasks by <c>work_item_id</c> (R9).
/// </summary>
internal sealed class RoutingRecordHooks(
    ApplicationDbContext db,
    RoutingSubjects subjects,
    RoutingEffects effects) : IWorkItemLifecycleHook, ITaskLifecycleHook
{
    // ── work items ──

    public async Task OnFinishedAsync(WorkItem item, string reason, CancellationToken ct = default)
    {
        var cancelled = item.Status == WorkItemStatuses.Cancelled;
        var cause = cancelled ? RoutingCancelCauses.RecordCancelled : RoutingCancelCauses.RecordClosed;
        var open = db.Routings.Where(r => r.WorkItemId == item.Id && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction));
        // Letters stay workable on a finished item (feature 10, V2): their routings end with the letter, not with the item. So do
        // documents (feature 11, Q17).
        open = open.Where(r => r.SubjectKind != RoutingSubjectKinds.Correspondence && r.SubjectKind != RoutingSubjectKinds.Document);
        if (!cancelled)
            open = open.Where(r => RoutingPurposes.EndWithRecord.Contains(r.Purpose));
        await CancelAsync(await open.ToListAsync(ct), cause, reason, ct);
    }

    /// <summary>Routings never block removal (C17); they are cancelled after it (<see cref="OnPeopleRemovedAsync"/>).</summary>
    public Task<IReadOnlyList<string>> BlockingPeopleRemovalAsync(WorkItem item, IReadOnlyCollection<Guid> leaving, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>
    /// Q5: parties of open routings on the item and its tasks join the item when it becomes restricted. Never the ones who only sent or
    /// got a document: nobody joins a work item because of a document (feature 11, 03-design §10).
    /// </summary>
    public async Task<IReadOnlyList<Guid>> PeopleToAddOnRaiseAsync(WorkItem item, string level, CancellationToken ct = default)
    {
        if (level == Confidentiality.Internal) return [];
        var parties = await db.Routings.AsNoTracking()
            .Where(r => r.WorkItemId == item.Id && r.SubjectKind != RoutingSubjectKinds.Document
                        && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction))
            .Select(r => new { r.FromUserId, r.ToUserId }).ToListAsync(ct);
        return [.. parties.SelectMany(p => new[] { p.FromUserId, p.ToUserId }).Distinct().Where(u => !item.IsOnItem(u))];
    }

    /// <summary>
    /// Archive (review RS1): the open routings of the item and its tasks end with cause <c>record_archived</c>, so nobody
    /// keeps getting reminders they can't act on. A confidentiality change re-titles the open routing.act reminders.
    /// </summary>
    public async Task OnChangedAsync(WorkItem item, CancellationToken ct = default)
    {
        if (item.IsArchived)
        {
            await CancelAsync(await OpenOf(db.Routings.Where(r => r.WorkItemId == item.Id)).ToListAsync(ct), RoutingCancelCauses.RecordArchived,
                item.ArchiveReason, ct);
            return;
        }
        var open = await db.Routings.AsNoTracking()
            .Where(r => r.WorkItemId == item.Id && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction)).ToListAsync(ct);
        if (open.Count == 0) return;
        var keys = open.Select(r => (r.SubjectKind, r.SubjectId)).Distinct();
        var loaded = await subjects.LoadManyAsync(keys, ct);
        var byId = open.ToDictionary(r => r.Id.ToString());
        var ids = byId.Keys.ToList();
        var pending = await db.PendingActions.Where(p => p.Kind == RoutingPendingKinds.Act && ids.Contains(p.SubjectId) && p.ResolvedAtUtc == null)
            .ToListAsync(ct);
        foreach (var p in pending)
        {
            var r = byId[p.SubjectId];
            if (!loaded.TryGetValue((r.SubjectKind, r.SubjectId), out var s)) continue;
            // The item row is changed but not saved yet: use its new level.
            var level = s.Kind == RoutingSubjectKinds.Correspondence ? Confidentiality.OfLetters : item.Confidentiality;
            var (en, ar) = RoutingTexts.PendingTitle(r, s with { Confidentiality = level });
            p.Retitle(en, ar);
        }
    }

    public async Task<IReadOnlyDictionary<string, object>> DeleteSummaryAsync(Guid workItemId, CancellationToken ct = default) =>
        new Dictionary<string, object> { ["routingCount"] = await db.Routings.CountAsync(r => r.WorkItemId == workItemId, ct) };

    /// <summary>Routings go with the item (FK cascade); their reminders and notifications are removed here.</summary>
    public async Task OnDeletingAsync(Guid workItemId, string reason, CancellationToken ct = default) =>
        await RemoveTracesAsync(db.Routings.Where(r => r.WorkItemId == workItemId).Select(r => r.Id), ct);

    public Task<IReadOnlyList<string>> StorageKeysAsync(Guid workItemId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>
    /// Q29: people who left a restricted item lose their open routings there (as recipients). Documents have their own people, so
    /// <see cref="Documents.DocumentSends"/> decides about those once the change is saved.
    /// </summary>
    public async Task OnPeopleRemovedAsync(WorkItem item, IReadOnlyCollection<Guid> removed, CancellationToken ct = default)
    {
        if (item.Confidentiality == Confidentiality.Internal || removed.Count == 0) return;
        var ids = removed.ToList();
        var open = await db.Routings.Where(r => r.WorkItemId == item.Id && r.SubjectKind != RoutingSubjectKinds.Document && ids.Contains(r.ToUserId)
                                                && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction)).ToListAsync(ct);
        await CancelAsync(open, RoutingCancelCauses.AccessRemoved, null, ct);
    }

    // ── tasks ──

    public async Task OnFinishedAsync(WorkTask task, CancellationToken ct = default)
    {
        var cancelled = task.Status == TaskStatuses.Cancelled;
        var open = db.Routings.Where(r => r.SubjectKind == RoutingSubjectKinds.Task && r.SubjectId == task.Id
                                          && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction));
        if (!cancelled)
            open = open.Where(r => RoutingPurposes.EndWithRecord.Contains(r.Purpose));
        await CancelAsync(await open.ToListAsync(ct), cancelled ? RoutingCancelCauses.RecordCancelled : RoutingCancelCauses.RecordClosed,
            task.StatusReason, ct);
    }

    /// <summary>Archive (review RS1): the task's open routings end with cause <c>record_archived</c>.</summary>
    public async Task OnArchivedAsync(WorkTask task, CancellationToken ct = default) =>
        await CancelAsync(await OpenOf(db.Routings.Where(r => r.SubjectKind == RoutingSubjectKinds.Task && r.SubjectId == task.Id)).ToListAsync(ct),
            RoutingCancelCauses.RecordArchived, task.ArchiveReason, ct);

    /// <summary>The new assignee did not ask for the delegation: an active one ends (03-design §6).</summary>
    public async Task OnReassignedAsync(WorkTask task, Guid? previousAssignee, bool viaRouting, CancellationToken ct = default)
    {
        var open = await db.Routings.Where(r => r.SubjectKind == RoutingSubjectKinds.Task && r.SubjectId == task.Id
                                                && r.Purpose == RoutingPurposes.Delegation
                                                && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction)).ToListAsync(ct);
        await CancelAsync(open, RoutingCancelCauses.RecordReassigned, null, ct);
    }

    /// <summary>Standalone tasks have no item FK to cascade: remove their sends (routings cascade) and traces.</summary>
    public async Task OnDeletingAsync(IReadOnlyCollection<Guid> taskIds, string reason, CancellationToken ct = default)
    {
        var ids = taskIds.ToList();
        await RemoveTracesAsync(db.Routings.Where(r => r.SubjectKind == RoutingSubjectKinds.Task && ids.Contains(r.SubjectId)).Select(r => r.Id), ct);
        await db.RoutingSends.Where(s => s.SubjectKind == RoutingSubjectKinds.Task && ids.Contains(s.SubjectId)).ExecuteDeleteAsync(ct);
    }

    // ── helpers ──

    private static IQueryable<Routing> OpenOf(IQueryable<Routing> q) =>
        q.Where(r => r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction);

    private async Task CancelAsync(List<Routing> open, string cause, string? reason, CancellationToken ct)
    {
        if (open.Count == 0) return;
        var loaded = await subjects.LoadManyAsync(open.Select(r => (r.SubjectKind, r.SubjectId)), ct);
        var text = reason is { Length: > RoutingLimits.ReasonMax } ? reason[..RoutingLimits.ReasonMax] : reason;
        foreach (var r in open)
            if (loaded.TryGetValue((r.SubjectKind, r.SubjectId), out var s))
                await effects.CancelByRecordAsync(r, s, cause, text, ct);
    }

    private async Task RemoveTracesAsync(IQueryable<Guid> routingIds, CancellationToken ct)
    {
        var ids = (await routingIds.ToListAsync(ct)).Select(i => i.ToString()).ToList();
        if (ids.Count == 0) return;
        await db.PendingActions.Where(p => p.Kind == RoutingPendingKinds.Act && ids.Contains(p.SubjectId)).ExecuteDeleteAsync(ct);
        await db.Notifications.Where(n => n.SubjectKind == RoutingTexts.SubjectKind && ids.Contains(n.SubjectId!)).ExecuteDeleteAsync(ct);
    }
}
