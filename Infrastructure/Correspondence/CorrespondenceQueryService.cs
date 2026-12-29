using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Correspondence;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.Tasks;
using Infrastructure.WorkItems;

namespace Infrastructure.Correspondence;

/// <summary>Letter reads (05-api, 03-design §11). Every query starts from <see cref="ICorrespondenceAccess.Visible"/>.</summary>
internal sealed class CorrespondenceQueryService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess itemAccess,
    ICorrespondenceAccess access,
    ITaskAccess taskAccess,
    AppCalendar calendar,
    WorkingTimeStore workingTime,
    IAuditService audit,
    Documents.DocumentRecordHooks documents) : ICorrespondenceQueryService
{
    private Guid Me => currentUser.UserId;
    private WorkItemViewer Viewer => itemAccess.CurrentViewer;

    private sealed record Row(
        Guid Id, string Reference, string Type, string Direction, string Status, string Subject, string Party, DateOnly LetterDate, Guid ResponsibleId,
        Guid? WorkItemId, bool ReplyRequired, DateOnly? ReplyDueDate, DateTime? AnsweredAtUtc, Guid? ReplyToId, DateTime? ArchivedAtUtc);

    public async Task<CorrespondenceMeta> MetaAsync(CancellationToken ct = default)
    {
        var today = await calendar.TodayAsync(ct);
        var v = Viewer;
        return new CorrespondenceMeta(Labels(CorrespondenceTypes.All), Labels(CorrespondenceDirections.All), Labels(CorrespondenceStatuses.All), today,
            TaskClock.AddWorkingDays(await workingTime.CalendarAsync(ct), today, CorrespondenceLimits.ReplyDays),
            v.Has(Permissions.Correspondence.Create), v.Has(Permissions.Correspondence.Manage), CorrespondenceLimits.MaxAttachments);
    }

    private static IReadOnlyList<LabeledOption> Labels(IEnumerable<LabeledValue> v) => [.. v.Select(x => new LabeledOption(x.Key, x.NameEn, x.NameAr))];

    // ── list (§11) ──

    private IQueryable<Letter> Base() => access.Visible(db.Letters.AsNoTracking(), Viewer);

    /// <summary>
    /// Responsible or creator, open or answered: what I still have to finish. Asking for a status or for the archive looks at all
    /// my letters, because finished ones are never open.
    /// </summary>
    private IQueryable<Letter> Mine(IQueryable<Letter> q, bool finishedToo = false)
    {
        var me = Me;
        if (finishedToo) return q.Where(l => l.ResponsibleId == me || l.CreatedById == me);
        string[] statuses = [.. CorrespondenceStatuses.Open, CorrespondenceStatuses.Responded];
        return q.Where(l => (l.ResponsibleId == me || l.CreatedById == me) && statuses.Contains(l.Status));
    }

    /// <summary>Same condition as the filter of <c>ix_correspondence_reply_due</c>.</summary>
    private static IQueryable<Letter> NeedsReply(IQueryable<Letter> q) => q.Where(l => l.ReplyRequired && l.AnsweredAtUtc == null
        && (l.Status == CorrespondenceStatuses.Registered || l.Status == CorrespondenceStatuses.InProgress));

    public async Task<Result<PagedResult<LetterListItem>>> ListAsync(LetterListQuery query, CancellationToken ct = default)
    {
        db.Database.SetCommandTimeout(5);
        var today = await calendar.TodayAsync(ct);
        var q = query.Archived ? Base().Where(l => l.ArchivedAtUtc != null) : Base().Where(l => l.ArchivedAtUtc == null);
        q = query.Tab switch
        {
            CorrespondenceTabs.Mine => Mine(q, query.Archived || query.Status is { Count: > 0 }),
            CorrespondenceTabs.Reply => NeedsReply(q),
            _ => q,
        };
        if (query.Type is { } type) q = q.Where(l => l.Type == type);
        if (query.Status is { Count: > 0 } statuses) q = q.Where(l => statuses.Contains(l.Status));
        if (query.ResponsibleId is { } responsible) q = q.Where(l => l.ResponsibleId == responsible);
        if (query.WorkItemId is { } wi) q = q.Where(l => l.WorkItemId == wi);
        if (query.From is { } from) q = q.Where(l => l.LetterDate >= from);
        if (query.To is { } to) q = q.Where(l => l.LetterDate <= to);
        if (query.Overdue) q = NeedsReply(q).Where(l => l.ReplyDueDate < today);
        if (!string.IsNullOrWhiteSpace(query.Q))
        {
            var term = query.Q.Trim();
            if (term.Length > 100) term = term[..100];
            var like = "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            q = q.Where(l => EF.Functions.ILike(l.Reference, like) || EF.Functions.ILike(l.Subject, like) || EF.Functions.ILike(l.Party, like)
                             || (l.PartyReference != null && EF.Functions.ILike(l.PartyReference, like)));
        }
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.PageSize, 1, 100);
        var total = await q.CountAsync(ct);
        IOrderedQueryable<Letter> sorted = (query.Sort ?? (query.Tab == CorrespondenceTabs.Reply ? "due" : "date")) switch
        {
            "due" => q.OrderBy(l => l.ReplyDueDate == null).ThenBy(l => l.ReplyDueDate).ThenByDescending(l => l.Id),
            "reference" => q.OrderByDescending(l => l.ReferenceYear).ThenByDescending(l => l.ReferenceNumber),
            "updated" => q.OrderByDescending(l => l.UpdatedAtUtc ?? l.CreatedAtUtc).ThenByDescending(l => l.Id),
            _ => q.OrderByDescending(l => l.LetterDate).ThenByDescending(l => l.Id),
        };
        var rows = await Project(sorted.Skip((page - 1) * size).Take(size)).ToListAsync(ct);
        return new PagedResult<LetterListItem>(await ToItemsAsync(rows, today, ct), page, size, total);
    }

    public async Task<LetterCounts> CountsAsync(CancellationToken ct = default)
    {
        var q = Base().Where(l => l.ArchivedAtUtc == null);
        return new LetterCounts(await Mine(q).CountAsync(ct), await NeedsReply(q).CountAsync(ct), await q.CountAsync(ct));
    }

    public async Task<Result<IReadOnlyList<LetterListItem>>> ForWorkItemAsync(Guid workItemId, CancellationToken ct = default)
    {
        if (!await itemAccess.Visible(db.WorkItems.AsNoTracking(), Viewer).AnyAsync(w => w.Id == workItemId, ct)) return WorkItemErrors.NotFound;
        return await SectionAsync(Base().Where(l => l.WorkItemId == workItemId), ct);
    }

    public async Task<Result<IReadOnlyList<LetterListItem>>> ForTaskAsync(Guid taskId, CancellationToken ct = default)
    {
        if (!await taskAccess.Visible(db.Tasks.AsNoTracking(), Viewer).AnyAsync(t => t.Id == taskId, ct)) return TaskErrors.NotFound;
        return await SectionAsync(Base().Where(l => l.TaskId == taskId), ct);
    }

    private async Task<Result<IReadOnlyList<LetterListItem>>> SectionAsync(IQueryable<Letter> q, CancellationToken ct)
    {
        var rows = await Project(q.OrderByDescending(l => l.LetterDate).ThenByDescending(l => l.Id).Take(100)).ToListAsync(ct);
        return Result.Success(await ToItemsAsync(rows, await calendar.TodayAsync(ct), ct));
    }

    private static IQueryable<Row> Project(IQueryable<Letter> q) => q.Select(l => new Row(l.Id, l.Reference, l.Type, l.Direction, l.Status, l.Subject,
        l.Party, l.LetterDate, l.ResponsibleId, l.WorkItemId, l.ReplyRequired, l.ReplyDueDate, l.AnsweredAtUtc, l.ReplyToId, l.ArchivedAtUtc));

    private async Task<IReadOnlyList<LetterListItem>> ToItemsAsync(IReadOnlyList<Row> rows, DateOnly today, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var itemIds = rows.Where(r => r.WorkItemId is not null).Select(r => r.WorkItemId!.Value).Distinct().ToList();
        var items = itemIds.Count == 0 ? [] : await db.WorkItems.AsNoTracking().Where(w => itemIds.Contains(w.Id))
            .Select(w => new { w.Id, w.Reference, w.Confidentiality }).ToDictionaryAsync(w => w.Id, ct);
        var refs = await People.RefsAsync(db, rows.Select(r => r.ResponsibleId), ct);
        return [.. rows.Select(r =>
        {
            var item = r.WorkItemId is { } wi ? items.GetValueOrDefault(wi) : null;
            return new LetterListItem(r.Id, r.Reference, r.Type, r.Direction, r.Status, r.Subject, r.Party, r.LetterDate,
                refs.GetValueOrDefault(r.ResponsibleId), Confidentiality.OfLetters, r.ReplyRequired, r.ReplyDueDate,
                r.ReplyRequired && r.AnsweredAtUtc is null && CorrespondenceStatuses.IsAwaitingReply(r.Status) && r.ReplyDueDate < today,
                r.ReplyToId is not null, item?.Reference, r.ArchivedAtUtc is not null);
        })];
    }

    // ── detail ──

    public async Task<Result<LetterDetail>> GetAsync(string reference, CancellationToken ct = default)
    {
        var key = reference.Trim().ToUpperInvariant();
        var l = await Base().FirstOrDefaultAsync(x => x.Reference == key, ct);
        if (l is null) return CorrespondenceErrors.NotFound;
        var today = await calendar.TodayAsync(ct);
        var item = l.WorkItemId is { } wi
            ? await db.WorkItems.AsNoTracking().Where(w => w.Id == wi)
                .Select(w => new { Ref = new WorkItemRef(w.Id, w.Reference, w.Title, w.Confidentiality, w.Status), Archived = w.ArchivedAtUtc != null })
                .FirstOrDefaultAsync(ct)
            : null;
        var seesTasks = Viewer.Has(Permissions.Tasks.Read);
        TaskRef? task = null;
        if (l.TaskId is { } tid && seesTasks)
            task = await taskAccess.Visible(db.Tasks.AsNoTracking(), Viewer).Where(t => t.Id == tid)
                .Select(t => new TaskRef(t.Id, t.Reference, t.Title, t.Status)).FirstOrDefaultAsync(ct);
        // Each letter has its own assigned people, so a related letter only shows to those who see it too.
        var related = await Base().Where(x => x.ReplyToId == l.Id || x.Id == l.ReplyToId).OrderBy(x => x.Id)
            .Select(x => new { IsReply = x.ReplyToId == l.Id, Ref = new LetterRef(x.Id, x.Reference, x.Subject, x.Type, x.Direction, x.Status) }).ToListAsync(ct);
        var follow = !seesTasks ? [] : await taskAccess.Visible(db.Tasks.AsNoTracking(), Viewer).Where(t => t.SourceCorrespondenceId == l.Id)
            .OrderBy(t => t.Id).Select(t => new { t.Id, t.Reference, t.Title, t.Status, t.AssigneeId, t.DueDate }).Take(100).ToListAsync(ct);
        string? lastNote = null;
        if (l.Status == CorrespondenceStatuses.Draft)
        {
            // Only when the return is what brought the letter back to draft: a later recall makes the old note out of date.
            var last = await db.LetterActivities.AsNoTracking().Where(a => a.LetterId == l.Id
                    && (a.Kind == CorrespondenceActivityKinds.Returned || a.Kind == CorrespondenceActivityKinds.Recalled))
                .OrderByDescending(a => a.OccurredAtUtc).ThenByDescending(a => a.Id).Select(a => new { a.Kind, a.Data }).FirstOrDefaultAsync(ct);
            if (last?.Kind == CorrespondenceActivityKinds.Returned)
            {
                using var doc = JsonDocument.Parse(last.Data);
                lastNote = doc.RootElement.TryGetProperty("note", out var n) ? n.GetString() : null;
            }
        }
        var files = await db.LetterAttachments.CountAsync(a => a.LetterId == l.Id && a.RemovedAtUtc == null, ct);
        var ids = new[] { l.ApproverId, l.ArchivedById }.Concat(follow.Select(f => f.AssigneeId)).Where(x => x is not null).Select(x => x!.Value);
        var refs = await People.RefsAsync(db, [l.ResponsibleId, l.CreatedById, .. ids], ct);
        UserReference? P(Guid? id) => id is { } x ? refs.GetValueOrDefault(x) : null;

        var facts = await CorrespondenceTexts.FactsAsync(db, l, Me, item?.Archived == true, ct);
        // FA4: the manager opened a letter they are not assigned to.
        var fullAccess = Viewer.FullAccess && !await access.Visible(db.Letters.AsNoTracking(), Viewer.AsAssigned()).AnyAsync(x => x.Id == l.Id, ct);
        await audit.LogAsync(AuditAction.CorrespondenceViewed, AuditOutcome.Success, CorrespondenceTexts.EntityName, l.Id.ToString(),
            fullAccess ? $"Opened letter {l.Reference} with full access." : $"Opened letter {l.Reference}.",
            newValues: new { l.Reference, FullAccess = fullAccess }, ct: ct);
        return new LetterDetail(l.Id, l.Reference, l.Type, l.Direction, l.Status, l.Subject, l.Party, l.PartyReference, l.LetterDate, l.Summary,
            Confidentiality.OfLetters, P(l.ResponsibleId), P(l.CreatedById), l.CreatedAtUtc, l.UpdatedAtUtc, item?.Ref, task,
            related.Where(x => !x.IsReply).Select(x => x.Ref).FirstOrDefault(), [.. related.Where(x => x.IsReply).Select(x => x.Ref)],
            new LetterReplyInfo(l.ReplyRequired, l.ReplyDueDate, l.AwaitsReply && l.ReplyDueDate < today, l.AnsweredAtUtc),
            new LetterApprovalInfo(!l.IsReceived, P(l.ApproverId),
                l.Status == CorrespondenceStatuses.InApproval ? l.SubmittedAtUtc : null, l.ApprovedAtUtc, lastNote,
                l.ApprovedAtUtc is not null && l.ApproverId == l.SubmittedById),
            l.SentOn, l.StatusReason, [.. follow.Select(f => new LetterFollowUp(f.Id, f.Reference, f.Title, f.Status, P(f.AssigneeId), f.DueDate))],
            files, l.ArchivedAtUtc is { } at ? new LetterArchiveInfo(at, P(l.ArchivedById), l.ArchiveReason) : null,
            Viewer.Has(Permissions.Correspondence.Read) ? CorrespondencePolicy.AllowedActions(facts, Viewer) : [], l.Version);
    }

    public async Task<Result<PagedResult<ActivityItem>>> ActivityAsync(Guid id, int page, int pageSize, CancellationToken ct = default)
    {
        if (!await Base().AnyAsync(l => l.Id == id, ct)) return CorrespondenceErrors.NotFound;
        (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, 100));
        var q = db.LetterActivities.AsNoTracking().Where(a => a.LetterId == id);
        var hidden = await documents.HiddenRowsAsync(q.Where(a => a.Kind == CorrespondenceActivityKinds.DocumentAdded).Select(a => new Documents.DocumentAddedRow(a.Id, a.Data)), ct);
        if (hidden.Count > 0) q = q.Where(a => !hidden.Contains(a.Id));
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(a => a.OccurredAtUtc).ThenByDescending(a => a.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var refs = await People.RefsAsync(db, rows.Where(r => r.ActorId is not null).Select(r => r.ActorId!.Value), ct);
        return new PagedResult<ActivityItem>([.. rows.Select(r =>
        {
            using var doc = JsonDocument.Parse(r.Data);
            return new ActivityItem(r.Id, r.Kind, r.ActorId is { } a ? refs.GetValueOrDefault(a) : null, r.OccurredAtUtc, doc.RootElement.Clone());
        })], page, pageSize, total);
    }
}
