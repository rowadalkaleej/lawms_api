using Application.Interfaces;
using Infrastructure.Persistence;

namespace Infrastructure.Correspondence;

/// <summary>
/// How letters react to their work item (03-design §10). Runs in the work item service's unit of work and never saves. Letters
/// stay open when the item is closed or cancelled (CR16, V2), so finishing the item changes nothing here.
/// </summary>
internal sealed class CorrespondenceWorkItemHooks(ApplicationDbContext db) : IWorkItemCloseGuard, IWorkItemArchiveGuard, IWorkItemLifecycleHook, IDeleteGuard
{
    public string RecordKind => WorkItems.WorkItemTexts.SubjectKind;

    /// <summary>Q20: letters are never deleted, so neither is a work item that has some.</summary>
    public async Task<IReadOnlyList<string>> BlockersAsync(Guid recordId, CancellationToken ct = default) =>
        await db.Letters.AnyAsync(l => l.WorkItemId == recordId, ct) ? ["has_letters"] : [];

    private IQueryable<Letter> Open(Guid workItemId) => db.Letters.AsNoTracking()
        .Where(l => l.WorkItemId == workItemId && l.ArchivedAtUtc == null && CorrespondenceStatuses.Open.Contains(l.Status));

    /// <summary>Open letters are open work: closing needs an exception reason.</summary>
    public async Task<IReadOnlyList<string>> BlockingWorkAsync(Guid workItemId, CancellationToken ct = default) =>
        await Open(workItemId).OrderBy(l => l.Id).Select(l => l.Reference).Take(50).ToListAsync(ct);

    public Task<IReadOnlyList<string>> BlockingArchiveAsync(Guid workItemId, CancellationToken ct = default) => BlockingWorkAsync(workItemId, ct);

    public Task OnFinishedAsync(WorkItem item, string reason, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>On a restricted item, the responsible person and the waiting approver of an open letter can't leave.</summary>
    public async Task<IReadOnlyList<string>> BlockingPeopleRemovalAsync(WorkItem item, IReadOnlyCollection<Guid> leaving, CancellationToken ct = default)
    {
        if (item.Confidentiality == Confidentiality.Internal || leaving.Count == 0) return [];
        var ids = leaving.ToList();
        return await Open(item.Id)
            .Where(l => ids.Contains(l.ResponsibleId)
                        || (l.Status == CorrespondenceStatuses.InApproval && l.ApproverId != null && ids.Contains(l.ApproverId.Value)))
            .OrderBy(l => l.Id).Select(l => l.Reference).Take(50).ToListAsync(ct);
    }

    /// <summary>Raising the level: the same people join the item, as for tasks.</summary>
    public async Task<IReadOnlyList<Guid>> PeopleToAddOnRaiseAsync(WorkItem item, string level, CancellationToken ct = default)
    {
        if (level == Confidentiality.Internal) return [];
        var people = await Open(item.Id)
            .Select(l => new { l.ResponsibleId, Approver = l.Status == CorrespondenceStatuses.InApproval ? l.ApproverId : null }).ToListAsync(ct);
        return [.. people.Select(p => p.ResponsibleId).Concat(people.Where(p => p.Approver is not null).Select(p => p.Approver!.Value)).Distinct()
            .Where(u => !item.IsOnItem(u))];
    }

    /// <summary>Reminders of letters never hold the subject, so a new level changes nothing in them.</summary>
    public Task OnChangedAsync(WorkItem item, CancellationToken ct = default) => Task.CompletedTask;

    // A work item with letters can't be deleted (BlockersAsync), so a delete never touches any.
    public Task<IReadOnlyDictionary<string, object>> DeleteSummaryAsync(Guid workItemId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<string, object>>(new Dictionary<string, object>());

    public Task OnDeletingAsync(Guid workItemId, string reason, CancellationToken ct = default) => Task.CompletedTask;

    public Task<IReadOnlyList<string>> StorageKeysAsync(Guid workItemId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>People who handle open letters block removal instead, so nothing to do after it.</summary>
    public Task OnPeopleRemovedAsync(WorkItem item, IReadOnlyCollection<Guid> removed, CancellationToken ct = default) => Task.CompletedTask;
}
