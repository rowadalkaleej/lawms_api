using Application.DTOs.Correspondence;
using Application.DTOs.Tasks;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Tasks;

namespace Infrastructure.Correspondence;

/// <summary>Letters with work items and tasks (03-design §10): link once, and follow-up tasks.</summary>
internal sealed partial class CorrespondenceService
{
    /// <summary>
    /// CR17: the whole reply thread moves together, with its routings and KPI facts (C13), so the caller must see all of it. Its documents move too
    /// (feature 11, C5), also ones the caller can't see. On a restricted item the people who handle the thread join it after a confirmation.
    /// </summary>
    public async Task<Result<LetterVersionResponse>> LinkAsync(Guid id, LinkLetterRequest r, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var threadIds = await LockThreadAsync(id, ct);
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!CorrespondencePolicy.CanLink(l.Facts, Viewer)) return l.Facts is { HasWorkItem: true, IsArchived: false } ? CorrespondenceErrors.AlreadyLinked : Denied(l);
        if (r.Version != l.Letter.Version) return CorrespondenceErrors.Concurrency;
        if (await access.Visible(db.Letters.AsNoTracking(), Viewer).CountAsync(x => threadIds.Contains(x.Id), ct) != threadIds.Count)
            return CorrespondenceErrors.ThreadNotVisible;
        var item = await itemAccess.Visible(db.WorkItems.Include(w => w.People), Viewer).FirstOrDefaultAsync(w => w.Id == r.WorkItemId, ct);
        if (item is null) return CorrespondenceErrors.LinkInvalid;
        if (item.IsArchived || WorkItemStatuses.IsFinished(item.Status)) return CorrespondenceErrors.WorkItemNotOpen;
        if (r.TaskId is { } taskId && !(Viewer.Has(Permissions.Tasks.Read)
                && await taskAccess.Visible(db.Tasks.AsNoTracking(), Viewer).AnyAsync(t => t.Id == taskId && t.WorkItemId == item.Id, ct)))
            return CorrespondenceErrors.LinkInvalid;

        var letter = l.Letter;
        var thread = await db.Letters.Where(x => threadIds.Contains(x.Id)).OrderBy(x => x.Id).ToListAsync(ct);
        var handling = thread.Where(x => x.Status != CorrespondenceStatuses.Cancelled && !x.IsArchived).Select(x => x.ResponsibleId)
            .Concat(thread.Where(x => x.Status == CorrespondenceStatuses.InApproval).Select(x => x.ApproverId!.Value)).Distinct().ToList();
        // People who left the company can't be added any more; their letters show up under "change responsible".
        var active = await db.Users.AsNoTracking().Where(u => handling.Contains(u.Id) && u.IsActive).Select(u => u.Id).ToListAsync(ct);
        var alreadySee = await access.WhoCanBeAssignedAsync(item.Id, active, ct);
        var joining = await membership.EnsureAsync(item, active.Where(u => !alreadySee.Contains(u)), r.ConfirmAddToWorkItem, Viewer, letter.Reference, ct);
        if (joining.IsFailure)
            return joining.Error.Code == "Task.PersonNotOnItem"
                ? CorrespondenceErrors.PeopleNeedItem(joining.Error.Metadata?["people"] as IReadOnlyList<Guid> ?? [], joining.Error.Metadata?["canAdd"] is true)
                : joining.Error;

        foreach (var x in thread)
        {
            var linked = x.Link(item.Id, x.Id == id ? r.TaskId : null, Now);
            if (linked.IsFailure) return linked.Error;
            Activity(x, CorrespondenceActivityKinds.Linked, new { workItem = item.Reference, with = x.Id == id ? null : letter.Reference });
        }
        await routings.OnLinkedAsync(threadIds, item, ct);
        var saved = await CommitAsync(() => audit.LogAsync(AuditAction.CorrespondenceLinked, AuditOutcome.Success, CorrespondenceTexts.EntityName,
            id.ToString(), $"Linked letter {letter.Reference} to work item {item.Reference}.", newValues: new
            {
                letter.Reference, WorkItem = item.Reference, letter.TaskId, Letters = thread.Select(x => x.Reference), AddedToWorkItem = joining.Value,
            }, ct: ct));
        if (saved.IsFailure) return saved.Error;
        // Only now: who still sees a document depends on the letters' new work item and its new people.
        await documentSends.OnLettersLinkedAsync(threadIds, item.Id, ct);
        await tx.CommitAsync(ct);
        return new LetterVersionResponse(letter.Version, await TaskItemMembership.RefsAsync(db, joining.Value, ct));
    }

    /// <summary>
    /// Every letter connected by replies, locked. Registering a reply locks its original first, so a reply added while we waited
    /// is found by the second look.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> LockThreadAsync(Guid id, CancellationToken ct)
    {
        var known = await ThreadAsync(id, ct);
        while (true)
        {
            await LetterLocks.LockAsync(db, known, ct);
            var again = await ThreadAsync(id, ct);
            if (again.Count == known.Count) return again;
            known = again;
        }
    }

    private async Task<IReadOnlyList<Guid>> ThreadAsync(Guid id, CancellationToken ct) => await db.Database.SqlQuery<Guid>($"""
        WITH RECURSIVE thread(id, reply_to_id) AS (
            SELECT id, reply_to_id FROM lawms.correspondence WHERE id = {id}
            UNION
            SELECT c.id, c.reply_to_id FROM lawms.correspondence c JOIN thread t ON c.id = t.reply_to_id OR c.reply_to_id = t.id
        )
        SELECT id AS "Value" FROM thread
        """).ToListAsync(ct);

    public async Task<Result<LetterFollowUpResponse>> CreateFollowUpAsync(Guid id, LetterFollowUpRequest r, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (!CorrespondencePolicy.CanCreateFollowUp(l.Facts, Viewer))
            return CorrespondencePolicy.ActsAsResponsible(l.Facts, Viewer) && !Viewer.Has(Permissions.Tasks.Create) ? CorrespondenceErrors.NotAllowed : Denied(l);
        var letter = l.Letter;
        // CR15: tasks outside a restricted work item are open to everyone, so a follow-up always needs such an item.
        if ((r.WorkItemId ?? letter.WorkItemId) is not { } target) return CorrespondenceErrors.FollowUpNeedsItem;
        var item = await itemAccess.Visible(db.WorkItems.AsNoTracking(), Viewer).AnyAsync(w => w.Id == target, ct) ? await ItemAsync(target, ct) : null;
        if (item is null) return CorrespondenceErrors.LinkInvalid;
        if (Confidentiality.Level(item.Level) < Confidentiality.Level(l.Level)) return CorrespondenceErrors.FollowUpNeedsItem;
        if (!item.Open) return CorrespondenceErrors.WorkItemNotOpen;

        // Another item has other people: they get the letter's reference, not its subject.
        var title = Clean(r.Title) ?? $"Follow up: {(target == letter.WorkItemId ? letter.Subject : letter.Reference)}";
        if (title.Length > CorrespondenceLimits.FollowUpTitleMax) title = title[..CorrespondenceLimits.FollowUpTitleMax];
        var created = await tasks.CreateAsync(new CreateTaskRequest(title, Clean(r.Description),
            r.TypeId ?? await DefaultFollowUpTypeAsync(ct), target, null, r.AssigneeId, r.RequiresReview, null, null, r.Priority ?? Priorities.Medium,
            r.Complexity ?? TaskComplexities.Moderate, null, r.DueDate, null, null, null, false, r.ConfirmAddToWorkItem), ct);
        if (created.IsFailure) return created.Error;

        db.ChangeTracker.Clear();
        var task = await db.Tasks.FirstAsync(t => t.Id == created.Value.Id, ct);
        task.LinkCorrespondence(id);
        Activity(letter, CorrespondenceActivityKinds.FollowUpCreated, new { task = task.Reference, taskId = task.Id });
        await audit.LogAsync(AuditAction.CorrespondenceFollowUpCreated, AuditOutcome.Success, CorrespondenceTexts.EntityName, id.ToString(),
            $"Created follow-up task {task.Reference} from letter {letter.Reference}.", newValues: new { letter.Reference, Task = task.Reference }, ct: ct);
        return new LetterFollowUpResponse(task.Id, task.Reference);
    }

    /// <summary>The "follow-up" task type when it is active, otherwise the first active one.</summary>
    private Task<Guid> DefaultFollowUpTypeAsync(CancellationToken ct) =>
        db.LookupItems.AsNoTracking().Where(x => x.ListKey == LookupLists.TaskTypes && x.IsActive)
            .OrderBy(x => x.Code == "followup" ? 0 : 1).ThenBy(x => x.SortOrder).Select(x => x.Id).FirstOrDefaultAsync(ct);
}
