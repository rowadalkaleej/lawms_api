using Application.Abstractions.Authentication;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Routings;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.Tasks;
using Infrastructure.WorkItems;

namespace Infrastructure.Routings;

/// <summary>
/// Routing reads (05-api §1–§3). Every inbox query starts from <see cref="Mine"/>: the caller is a party and the record is
/// not hidden from them (C8: <c>work_item_id IS NULL OR work_item_id NOT IN hidden</c>).
/// </summary>
internal sealed class RoutingQueryService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess itemAccess,
    RoutingSubjects subjects,
    ICorrespondenceAccess correspondence,
    IReportAccess reports,
    IDocumentAccess documents,
    RoutingSettingsStore settingsStore,
    RoutingCountsCache countsCache,
    AppCalendar calendar,
    WorkingTimeStore workingTime,
    IAuditService audit,
    TimeProvider time) : IRoutingQueryService
{
    /// <summary>Pending kinds shown read-only in the inbox "Reviews and approvals" tab (C6, C7).</summary>
    public static readonly IReadOnlyList<string> ReviewKinds =
        [TaskPendingKinds.Review, WorkItemPendingKinds.ClosureApproval, ReportPendingKinds.Approval, ReportPendingKinds.Revise,
         CorrespondencePendingKinds.Approval, CorrespondencePendingKinds.Revise];

    private Guid Me => currentUser.UserId;
    private WorkItemViewer Viewer => itemAccess.CurrentViewer;

    /// <summary>
    /// Routings of records the viewer can still see. Letters and reports have their own people, not only the item's. Documents are
    /// decided by the document alone: a named person need not see the work item, and its people need not see the document (OD3).
    /// </summary>
    private IQueryable<Routing> Visible(WorkItemViewer viewer)
    {
        var hidden = itemAccess.HiddenIds(viewer);
        var letters = correspondence.Visible(db.Letters, viewer).Select(l => l.Id);
        var hiddenReports = reports.HiddenIds(viewer);
        var mine = documents.Visible(db.Documents, viewer).Select(d => d.Id);
        return db.Routings.AsNoTracking().Where(r => r.SubjectKind == RoutingSubjectKinds.Document ? mine.Contains(r.SubjectId)
            : (r.WorkItemId == null || !hidden.Contains(r.WorkItemId.Value))
              && (r.SubjectKind != RoutingSubjectKinds.Correspondence || letters.Contains(r.SubjectId))
              && (r.SubjectKind != RoutingSubjectKinds.Report || !hiddenReports.Contains(r.SubjectId)));
    }

    private IQueryable<Routing> Mine()
    {
        var me = Me;
        return Visible(Viewer).Where(r => r.ToUserId == me || r.FromUserId == me);
    }

    // ── meta and settings ──

    public async Task<InboxMeta> MetaAsync(CancellationToken ct = default)
    {
        var s = await settingsStore.GetAsync(ct);
        DateOnly? prefill = s.DefaultResponseWorkingDays > 0
            ? TaskClock.AddWorkingDays(await workingTime.CalendarAsync(ct), await calendar.TodayAsync(ct), s.DefaultResponseWorkingDays)
            : null;
        return new InboxMeta(
            [.. RoutingPurposes.All.Select(p => new PurposeMeta(p.Key, p.NameEn, p.NameAr, p.SingleRecipient, p.AllowsDue, p.AckDefault, p.AckFixed,
                p.OpensPending, p.NeedsInstructions))],
            [.. RoutingStatuses.All.Select(x => new LabeledDto(x.Key, x.NameEn, x.NameAr))], Priorities.All,
            s.DefaultResponseWorkingDays, s.MaxRecipients, s.AllowForward, s.CompletedTabDays, prefill, ReviewKinds);
    }

    // ── inbox tabs ──

    public async Task<Result<PagedResult<InboxRow>>> InboxAsync(InboxQuery query, CancellationToken ct = default)
    {
        var tab = string.IsNullOrWhiteSpace(query.Tab) ? InboxTabs.Pending : query.Tab;
        if (!InboxTabs.IsValid(tab)) return Error.BadRequest("Routing.TabInvalid", "Unknown inbox tab.");
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.PageSize, 10, 100);
        var me = Me;
        var settings = await settingsStore.GetAsync(ct);
        var today = await calendar.TodayAsync(ct);
        var q = Mine();
        q = tab switch
        {
            InboxTabs.Pending => q.Where(r => r.ToUserId == me && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction)
                                              && r.Purpose != RoutingPurposes.Information),
            InboxTabs.Information => q.Where(r => r.ToUserId == me && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction)
                                                  && r.Purpose == RoutingPurposes.Information),
            InboxTabs.Awaiting => q.Where(r => r.FromUserId == me && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction)),
            InboxTabs.Returned => q.Where(r => r.Status == RoutingStatuses.Returned),
            InboxTabs.Completed => q.Where(r => r.Status == RoutingStatuses.Completed || r.Status == RoutingStatuses.Cancelled),
            _ => q.Where(r => r.ToUserId == me),
        };
        if (tab == InboxTabs.Completed && string.IsNullOrWhiteSpace(query.Q))
        {
            var since = time.GetUtcNow().UtcDateTime.AddDays(-settings.CompletedTabDays);
            q = q.Where(r => r.FinishedAtUtc >= since);
        }
        if (query.Purpose is { Count: > 0 } purposes) q = q.Where(r => purposes.Contains(r.Purpose));
        if (!string.IsNullOrWhiteSpace(query.Kind)) q = q.Where(r => r.SubjectKind == query.Kind);
        if (query.Priority is { Count: > 0 } priorities) q = q.Where(r => priorities.Contains(r.Priority));
        if (query.Overdue == true)
            q = q.Where(r => (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction) && r.DueDate != null && r.DueDate < today);
        if (query.Other is { } other) q = q.Where(r => r.FromUserId == other || r.ToUserId == other);
        if (!string.IsNullOrWhiteSpace(query.Q)) q = Search(q, query.Q.Trim());

        var sort = query.Sort ?? (tab == InboxTabs.Pending ? "due" : "newest");
        q = sort switch
        {
            "due" => q.OrderBy(r => r.DueDate == null).ThenBy(r => r.DueDate).ThenByDescending(r => r.CreatedAtUtc),
            "priority" => q.OrderBy(r => r.Priority == Priorities.Urgent ? 0 : r.Priority == Priorities.High ? 1 : r.Priority == Priorities.Medium ? 2 : 3)
                .ThenByDescending(r => r.CreatedAtUtc),
            _ => q.OrderByDescending(r => r.CreatedAtUtc),
        };
        // One pass for the total and the page: what the caller may see is the expensive part (records of five kinds, documents included),
        // and counting first worked it out twice. These are only the caller's own routings.
        var ids = await q.Select(r => r.Id).ToListAsync(ct);
        var onPage = ids.Skip((int)Math.Min((page - 1L) * size, int.MaxValue)).Take(size).ToList();
        var found = await db.Routings.AsNoTracking().Where(r => onPage.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct);
        List<Routing> rows = [.. onPage.Where(found.ContainsKey).Select(id => found[id])];
        return new PagedResult<InboxRow>(await ToRowsAsync(rows, settings, today, ct), page, size, ids.Count);
    }

    private IQueryable<Routing> Search(IQueryable<Routing> q, string text)
    {
        var pattern = $"%{text.Replace("%", "").Replace("_", "")}%";
        // Correlated EXISTS by primary key: only the caller's routings are matched, never a scan of every item / task.
        return q.Where(r => EF.Functions.ILike(r.Reference, pattern) || (r.Instructions != null && EF.Functions.ILike(r.Instructions, pattern))
                            || (r.SubjectKind == RoutingSubjectKinds.WorkItem && db.WorkItems.Any(w => w.Id == r.SubjectId
                                && (EF.Functions.ILike(w.Reference, pattern) || EF.Functions.ILike(w.Title, pattern))))
                            || (r.SubjectKind == RoutingSubjectKinds.Task && db.Tasks.Any(t => t.Id == r.SubjectId
                                && (EF.Functions.ILike(t.Reference, pattern) || EF.Functions.ILike(t.Title, pattern))))
                            || (r.SubjectKind == RoutingSubjectKinds.Report && db.Reports.Any(x => x.Id == r.SubjectId
                                && (EF.Functions.ILike(x.Reference, pattern) || EF.Functions.ILike(x.Title, pattern))))
                            || (r.SubjectKind == RoutingSubjectKinds.Correspondence && db.Letters.Any(l => l.Id == r.SubjectId
                                && (EF.Functions.ILike(l.Reference, pattern) || EF.Functions.ILike(l.Subject, pattern))))
                            || (r.SubjectKind == RoutingSubjectKinds.Document && db.Documents.Any(d => d.Id == r.SubjectId
                                && (EF.Functions.ILike(d.Reference, pattern) || EF.Functions.ILike(d.Title, pattern)))));
    }

    private async Task<List<InboxRow>> ToRowsAsync(List<Routing> rows, RoutingSettings settings, DateOnly today, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var loaded = await subjects.LoadManyAsync(rows.Select(r => (r.SubjectKind, r.SubjectId)), ct);
        var ids = rows.Select(r => r.Id).ToList();
        var children = await db.Routings.AsNoTracking().Where(r => r.ParentId != null && ids.Contains(r.ParentId.Value))
            .GroupBy(r => r.ParentId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var people = await People.RefsAsync(db, rows.Select(r => r.FromUserId == Me ? r.ToUserId : r.FromUserId), ct);
        var result = new List<InboxRow>();
        foreach (var r in rows)
        {
            if (!loaded.TryGetValue((r.SubjectKind, r.SubjectId), out var s)) continue;
            var outgoing = r.FromUserId == Me && r.ToUserId != Me;
            result.Add(new InboxRow(r.Id, r.Reference, r.Purpose, r.Status, r.Priority, s.ToDto(), outgoing ? "out" : "in",
                people.GetValueOrDefault(outgoing ? r.ToUserId : r.FromUserId), RoutingTexts.Preview(r.Instructions), r.DueDate, r.IsOverdue(today),
                r.RequiresAck, r.AcknowledgedAtUtc, r.CreatedAtUtc, r.FinishedAtUtc, r.ParentId is not null, children.GetValueOrDefault(r.Id),
                Allowed(r, s, settings), r.Version));
        }
        return result;
    }

    private IReadOnlyList<string> Allowed(Routing r, RoutingSubject s, RoutingSettings settings) =>
        RoutingPolicy.AllowedActions(new RoutingFacts(r.Purpose, r.Status, r.CancelCause, r.RequiresAck, r.IsAcknowledged,
            r.FromUserId == Me, r.ToUserId == Me, settings.AllowForward, s.State, s.Kind == RoutingSubjectKinds.Correspondence));

    // ── sent ──

    public async Task<PagedResult<SentRow>> SentAsync(SentQuery query, CancellationToken ct = default)
    {
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.PageSize, 10, 100);
        var me = Me;
        var visible = Visible(Viewer).Where(r => r.FromUserId == me).Select(r => r.SendId);
        var sends = db.RoutingSends.AsNoTracking().Where(s => s.FromUserId == me && visible.Contains(s.Id));
        if (!string.IsNullOrWhiteSpace(query.Purpose)) sends = sends.Where(s => s.Purpose == query.Purpose);
        if (!string.IsNullOrWhiteSpace(query.Kind)) sends = sends.Where(s => s.SubjectKind == query.Kind);
        if (!string.IsNullOrWhiteSpace(query.Q))
        {
            var matching = Search(db.Routings.AsNoTracking(), query.Q.Trim()).Select(r => r.SendId);
            sends = sends.Where(s => matching.Contains(s.Id));
        }
        var total = await sends.CountAsync(ct);
        var page0 = await sends.OrderByDescending(s => s.CreatedAtUtc).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        var sendIds = page0.Select(s => s.Id).ToList();
        var routings = await db.Routings.AsNoTracking().Where(r => sendIds.Contains(r.SendId)).OrderBy(r => r.ReferenceNumber).ToListAsync(ct);
        var loaded = await subjects.LoadManyAsync(page0.Select(s => (s.SubjectKind, s.SubjectId)), ct);
        var people = await People.RefsAsync(db, routings.Select(r => r.ToUserId), ct);
        var items = new List<SentRow>();
        foreach (var s in page0)
        {
            if (!loaded.TryGetValue((s.SubjectKind, s.SubjectId), out var subject)) continue;
            var mine = routings.Where(r => r.SendId == s.Id).ToList();
            items.Add(new SentRow(s.Id, s.Purpose, subject.ToDto(), s.CreatedAtUtc,
                [.. mine.Select(r => new SentRecipient(r.Id, r.Reference, people.GetValueOrDefault(r.ToUserId), r.Status))],
                mine.Count(r => r.IsOpen), mine.Count(r => r.Status == RoutingStatuses.Completed), mine.Count(r => r.Status == RoutingStatuses.Returned)));
        }
        return new PagedResult<SentRow>(items, page, size, total);
    }

    // ── counts (one grouped query, cached 30 s) ──

    public async Task<InboxCounts> CountsAsync(CancellationToken ct = default)
    {
        if (countsCache.TryGet(Me, out var cached) && cached is not null) return cached;
        var me = Me;
        var today = await calendar.TodayAsync(ct);
        var since = time.GetUtcNow().UtcDateTime.AddDays(-(await settingsStore.GetAsync(ct)).CompletedTabDays);
        // Open and recently returned routings in one query, so what the caller may see is worked out once.
        var c = await Mine().Where(r => r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction
                || (r.FromUserId == me && r.Status == RoutingStatuses.Returned && r.FinishedAtUtc >= since))
            .GroupBy(_ => 1).Select(g => new
            {
                Pending = g.Count(r => r.Status != RoutingStatuses.Returned && r.ToUserId == me && r.Purpose != RoutingPurposes.Information),
                Info = g.Count(r => r.Status != RoutingStatuses.Returned && r.ToUserId == me && r.Purpose == RoutingPurposes.Information),
                Awaiting = g.Count(r => r.Status != RoutingStatuses.Returned && r.FromUserId == me),
                Overdue = g.Count(r => r.Status != RoutingStatuses.Returned && r.ToUserId == me && r.DueDate != null && r.DueDate < today),
                Returned = g.Count(r => r.Status == RoutingStatuses.Returned),
            }).FirstOrDefaultAsync(ct);
        var kinds = ReviewKinds.ToList();
        var reviews = await db.PendingActions.AsNoTracking()
            .CountAsync(p => p.AssigneeUserId == me && p.ResolvedAtUtc == null && kinds.Contains(p.Kind), ct);
        var pending = c?.Pending ?? 0;
        var info = c?.Info ?? 0;
        var result = new InboxCounts(pending, info, reviews, c?.Awaiting ?? 0, c?.Returned ?? 0, c?.Overdue ?? 0, pending + info + reviews);
        countsCache.Set(me, result);
        return result;
    }

    // ── detail, chain ──

    public async Task<Result<RoutingDetail>> GetAsync(string reference, CancellationToken ct = default)
    {
        var key = (reference ?? "").Trim().ToUpperInvariant();
        var r = await db.Routings.FirstOrDefaultAsync(x => x.Reference == key, ct);
        if (r is null || (r.FromUserId != Me && r.ToUserId != Me)) return RoutingErrors.NotFound;
        var s = await subjects.LoadAsync(r.SubjectKind, r.SubjectId, Viewer, ct);
        if (s is null) return RoutingErrors.NotFound;
        var settings = await settingsStore.GetAsync(ct);

        // Q18: information without acknowledgment is done when its recipient opens it.
        if (r.ToUserId == Me && r.Purpose == RoutingPurposes.Information && !r.RequiresAck && r.Status == RoutingStatuses.Received
            && s.State.Open && r.MarkRead(time.GetUtcNow().UtcDateTime).IsSuccess)
        {
            try
            {
                await audit.LogAsync(AuditAction.RoutingCompleted, AuditOutcome.Success, RoutingTexts.EntityName, r.Id.ToString(),
                    $"Routing {r.Reference} read.", newValues: new { r.Reference, r.Purpose, Subject = s.Reference, r.Status, Read = true }, ct: ct);
                countsCache.Invalidate([r.ToUserId, r.FromUserId]);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                r = await db.Routings.AsNoTracking().FirstAsync(x => x.Id == r.Id, ct);
            }
        }

        var today = await calendar.TodayAsync(ct);
        var chain = await ChainOfAsync(r, ct);
        var resent = r.ResentFromId is { } rid ? await LinkAsync(rid, ct) : null;
        var people = await People.RefsAsync(db, new[] { r.FromUserId, r.ToUserId }.Concat(r.FinishedById is { } f ? [f] : []), ct);
        var outgoing = r.FromUserId == Me && r.ToUserId != Me;
        return new RoutingDetail(r.Id, r.Reference, r.Purpose, r.Status, r.Priority, s.ToDto(), outgoing ? "out" : "in",
            people.GetValueOrDefault(r.FromUserId), people.GetValueOrDefault(r.ToUserId), r.Instructions, r.Response, r.ReturnReason,
            r.CancelReason, r.CancelCause, r.DueDate, r.IsOverdue(today), r.RequiresAck, r.CreatedAtUtc, r.AcknowledgedAtUtc, r.StartedAtUtc,
            r.FinishedAtUtc, r.FinishedById is { } fb ? people.GetValueOrDefault(fb) : null, chain.Parent, chain.Children, resent,
            Allowed(r, s, settings), r.Version);
    }

    public async Task<Result<RoutingChain>> ChainAsync(Guid id, CancellationToken ct = default)
    {
        var r = await db.Routings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null || (r.FromUserId != Me && r.ToUserId != Me)) return RoutingErrors.NotFound;
        if (await subjects.LoadAsync(r.SubjectKind, r.SubjectId, Viewer, ct) is null) return RoutingErrors.NotFound;
        return await ChainOfAsync(r, ct);
    }

    private async Task<RoutingChain> ChainOfAsync(Routing r, CancellationToken ct)
    {
        var rows = await db.Routings.AsNoTracking().Where(x => x.ParentId == r.Id || (r.ParentId != null && x.Id == r.ParentId))
            .OrderBy(x => x.CreatedAtUtc).ToListAsync(ct);
        var people = await People.RefsAsync(db, rows.SelectMany(x => new[] { x.FromUserId, x.ToUserId }), ct);
        RoutingLink Link(Routing x) => new(x.Id, x.Reference, x.Purpose, people.GetValueOrDefault(x.FromUserId), people.GetValueOrDefault(x.ToUserId), x.Status);
        var parent = rows.FirstOrDefault(x => x.Id == r.ParentId);
        return new RoutingChain(parent is null ? null : Link(parent), [.. rows.Where(x => x.ParentId == r.Id).Select(Link)]);
    }

    private async Task<RoutingLink?> LinkAsync(Guid id, CancellationToken ct)
    {
        var x = await db.Routings.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (x is null) return null;
        var people = await People.RefsAsync(db, [x.FromUserId, x.ToUserId], ct);
        return new RoutingLink(x.Id, x.Reference, x.Purpose, people.GetValueOrDefault(x.FromUserId), people.GetValueOrDefault(x.ToUserId), x.Status);
    }

    // ── history on the record (03-design §13, Q28) ──

    public async Task<Result<PagedResult<RoutingHistoryRow>>> HistoryAsync(string subjectKind, Guid subjectId, bool includeTasks, int page, int pageSize,
        CancellationToken ct = default)
    {
        var s = await subjects.LoadAsync(subjectKind, subjectId, Viewer, ct);
        if (s is null) return RoutingErrors.SubjectNotFound;
        includeTasks = includeTasks && Viewer.Has(Permissions.Tasks.Read);   // task routings need the tasks module read permission
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 10, 100);
        var q = db.Routings.AsNoTracking();
        if (subjectKind == RoutingSubjectKinds.WorkItem && includeTasks)
        {
            // The item's tasks that the viewer may see (scheduled tasks are never routed, so the item rule is enough).
            // Report routings stay on the report: its level can be higher than the item's (feature 09). Letters have their own
            // section and history, and need their module's read permission (feature 10). So do documents (feature 11, C8).
            q = q.Where(r => r.WorkItemId == subjectId && (r.SubjectKind == RoutingSubjectKinds.WorkItem || r.SubjectKind == RoutingSubjectKinds.Task));
        }
        else
            q = q.Where(r => r.SubjectKind == subjectKind && r.SubjectId == subjectId);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(r => r.CreatedAtUtc).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var today = await calendar.TodayAsync(ct);
        var people = await People.RefsAsync(db, rows.SelectMany(r => new[] { r.FromUserId, r.ToUserId }), ct);
        var parentIds = rows.Where(r => r.ParentId != null).Select(r => r.ParentId!.Value).Distinct().ToList();
        var parents = await db.Routings.AsNoTracking().Where(r => parentIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Reference, ct);
        var loaded = includeTasks ? await subjects.LoadManyAsync(rows.Select(r => (r.SubjectKind, r.SubjectId)), ct) : [];
        // What someone wrote with a document is between the two of them: managing work items says nothing about documents.
        var accountable = s.Kind != RoutingSubjectKinds.Document && (s.ItemOwnerId == Me || Viewer.Manages)
                          || (s.Kind == RoutingSubjectKinds.Task && (s.TaskAssigneeId == Me || s.TaskCreatedById == Me || Viewer.Has(Permissions.Tasks.Assign)));
        var items = rows.Select(r =>
        {
            var party = r.FromUserId == Me || r.ToUserId == Me;
            var show = party || accountable;
            var sub = loaded.GetValueOrDefault((r.SubjectKind, r.SubjectId));
            return new RoutingHistoryRow(r.Id, r.Reference, r.Purpose, people.GetValueOrDefault(r.FromUserId), people.GetValueOrDefault(r.ToUserId),
                r.Status, r.CreatedAtUtc, r.AcknowledgedAtUtc, r.FinishedAtUtc, r.DueDate, r.IsOverdue(today),
                includeTasks ? r.SubjectKind : null, includeTasks ? sub?.Reference : null,
                show ? r.Instructions : null, show ? r.Response : null, show ? r.ReturnReason ?? r.CancelReason : null,
                !show && (r.Instructions ?? r.Response ?? r.ReturnReason ?? r.CancelReason) is not null,
                r.ParentId is { } pid ? parents.GetValueOrDefault(pid) : null);
        }).ToList();
        return new PagedResult<RoutingHistoryRow>(items, page, pageSize, total);
    }

    // ── what the caller may send on a record ──

    public async Task<Result<RoutingOptions>> OptionsAsync(string subjectKind, Guid subjectId, CancellationToken ct = default)
    {
        var s = await subjects.LoadAsync(subjectKind, subjectId, Viewer, ct);
        if (s is null) return RoutingErrors.SubjectNotFound;
        var purposes = s.Routable
            ? RoutingPolicy.SendablePurposes(await subjects.SenderFactsAsync(s, Viewer, false, ct), Viewer)
            : [];
        var d = await db.Routings.AsNoTracking()
            .Where(r => r.SubjectKind == s.Kind && r.SubjectId == s.Id && r.Purpose == RoutingPurposes.Delegation
                        && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction))
            .FirstOrDefaultAsync(ct);
        ActiveDelegationDto? active = null;
        if (d is not null)
        {
            var people = await People.RefsAsync(db, [d.ToUserId, d.FromUserId], ct);
            active = new ActiveDelegationDto(d.Id, d.Reference, people.GetValueOrDefault(d.ToUserId), people.GetValueOrDefault(d.FromUserId), d.DueDate);
            if (purposes.Contains(RoutingPurposes.Delegation)) purposes = [.. purposes.Where(p => p != RoutingPurposes.Delegation)];
        }
        return new RoutingOptions(purposes, active, purposes.Count > 0);
    }
}

/// <summary>Inbox settings (03-design §16), configuration.manage.</summary>
internal sealed class RoutingSettingsService(
    ApplicationDbContext db, ICurrentUser currentUser, RoutingSettingsStore store, IAuditService audit, TimeProvider time) : IRoutingSettingsService
{
    public async Task<InboxSettingsDto> GetAsync(CancellationToken ct = default)
    {
        var s = await store.GetAsync(ct);
        UserReference? by = s.UpdatedById is { } id ? (await People.RefsAsync(db, [id], ct)).GetValueOrDefault(id) : null;
        return new InboxSettingsDto(s.DefaultResponseWorkingDays, s.MaxRecipients, s.AllowForward, s.CompletedTabDays, s.UpdatedAtUtc, by);
    }

    public async Task<Result<InboxSettingsDto>> UpdateAsync(UpdateInboxSettingsRequest r, CancellationToken ct = default)
    {
        if (!RoutingSettings.InRange(r.DefaultResponseWorkingDays, r.MaxRecipients, r.CompletedTabDays)) return RoutingErrors.SettingsInvalid;
        var row = await db.RoutingSettings.FirstOrDefaultAsync(s => s.Id == RoutingSettings.SingletonId, ct);
        if (row is null)
        {
            row = RoutingSettings.Default();
            db.RoutingSettings.Add(row);
        }
        var before = new { row.DefaultResponseWorkingDays, row.MaxRecipients, row.AllowForward, row.CompletedTabDays };
        row.Update(r.DefaultResponseWorkingDays, r.MaxRecipients, r.AllowForward, r.CompletedTabDays, currentUser.UserId, time.GetUtcNow().UtcDateTime);
        await audit.LogAsync(AuditAction.InboxSettingsChanged, AuditOutcome.Success, "InboxSettings", "1", "Changed the inbox settings.",
            oldValues: before, newValues: r, ct: ct);
        store.Invalidate();
        return await GetAsync(ct);
    }
}
