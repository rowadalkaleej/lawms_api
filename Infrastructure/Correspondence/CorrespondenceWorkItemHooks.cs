using Application.Interfaces;
using Infrastructure.Persistence;

namespace Infrastructure.Correspondence;

/// <summary>
/// How letters react to their work item (03-design §10). Runs in the work item service's unit of work and never saves. Letters
/// stay open when the item is closed or cancelled (CR16, V2), so finishing the item changes nothing here.
/// </summary>
internal sealed class CorrespondenceWorkItemHooks(ApplicationDbContext db) : IWorkItemCloseGuard, IWorkItemArchiveGuard, IWorkItemLifecycleHook
{
    private IQueryable<Letter> Open(Guid workItemId) => db.Letters.AsNoTracking()
        .Where(l => l.WorkItemId == workItemId && l.ArchivedAtUtc == null && CorrespondenceStatuses.Open.Contains(l.Status));

    /// <summary>Open letters are open work: closing needs an exception reason.</summary>
    public async Task<IReadOnlyList<string>> BlockingWorkAsync(Guid workItemId, CancellationToken ct = default) =>
        await Open(workItemId).OrderBy(l => l.Id).Select(l => l.Reference).Take(50).ToListAsync(ct);

    public Task<IReadOnlyList<string>> BlockingArchiveAsync(Guid workItemId, CancellationToken ct = default) => BlockingWorkAsync(workItemId, ct);

    public Task OnFinishedAsync(WorkItem item, string reason, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>On a confidential / restricted item, the responsible person and the waiting approver of an open letter can't leave.</summary>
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

    /// <summary>The letters follow the item's level: reminder titles lose or regain the subject.</summary>
    public async Task OnChangedAsync(WorkItem item, CancellationToken ct = default) =>
        await CorrespondenceTexts.RetitlePendingAsync(db, await Open(item.Id).ToListAsync(ct), item.Confidentiality, ct);

    public async Task<IReadOnlyDictionary<string, object>> DeleteSummaryAsync(Guid workItemId, CancellationToken ct = default)
    {
        var letters = db.Letters.Where(l => l.WorkItemId == workItemId).Select(l => l.Id);
        return new Dictionary<string, object>
        {
            ["letters"] = await letters.CountAsync(ct),
            ["letterAttachments"] = await db.LetterAttachments.CountAsync(a => letters.Contains(a.LetterId) && a.PurgedAtUtc == null, ct),
        };
    }

    /// <summary>
    /// Inside the delete transaction: the letters go with the item (FK cascade); remove their pending actions and notifications.
    /// Their routings carry the item's id, so the routing hook already removes those.
    /// </summary>
    public async Task OnDeletingAsync(Guid workItemId, CancellationToken ct = default)
    {
        var subjects = (await db.Letters.Where(l => l.WorkItemId == workItemId).Select(l => l.Id).ToListAsync(ct)).Select(i => i.ToString()).ToList();
        if (subjects.Count == 0) return;
        await db.PendingActions.Where(p => subjects.Contains(p.SubjectId) && p.Kind.StartsWith("correspondence.")).ExecuteDeleteAsync(ct);
        await db.Notifications.Where(n => n.SubjectKind == CorrespondenceTexts.SubjectKind && subjects.Contains(n.SubjectId!)).ExecuteDeleteAsync(ct);
    }

    public async Task<IReadOnlyList<string>> StorageKeysAsync(Guid workItemId, CancellationToken ct = default) =>
        await db.LetterAttachments.AsNoTracking()
            .Where(a => a.PurgedAtUtc == null && db.Letters.Any(l => l.Id == a.LetterId && l.WorkItemId == workItemId))
            .Select(a => a.StorageKey).ToListAsync(ct);

    /// <summary>People who handle open letters block removal instead, so nothing to do after it.</summary>
    public Task OnPeopleRemovedAsync(WorkItem item, IReadOnlyCollection<Guid> removed, CancellationToken ct = default) => Task.CompletedTask;
}
