using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;

namespace Infrastructure.WorkItems;

/// <summary>Work item reads (05-api). Everything starts from <see cref="IWorkItemAccess.Visible"/>.</summary>
internal sealed class WorkItemQueryService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess access,
    RecipientResolver recipients,
    PermissionHolders holders,
    WorkItemSettingsStore settingsStore,
    AppCalendar calendar,
    WorkingTimeStore workingTime,
    IAvailabilityReader availability,
    IPeopleQueryService people,
    IAuditService audit,
    ITaskQueryService tasks,
    Documents.DocumentRecordHooks documents) : IWorkItemQueryService
{
    private static readonly string[] ActiveStatuses =
        [WorkItemStatuses.Open, WorkItemStatuses.InProgress, WorkItemStatuses.InReview, WorkItemStatuses.OnHold];
    private static readonly string[] FinishedStatuses = [WorkItemStatuses.Closed, WorkItemStatuses.Cancelled];

    private static readonly IReadOnlyList<LabeledOption> PriorityLabels =
    [
        new(Priorities.Low, "Low", "منخفضة"),
        new(Priorities.Medium, "Medium", "متوسطة"),
        new(Priorities.High, "High", "عالية"),
        new(Priorities.Urgent, "Urgent", "عاجلة"),
    ];

    private Guid Me => currentUser.UserId;
    private WorkItemViewer Viewer => access.CurrentViewer;

    public async Task<WorkItemMeta> MetaAsync(CancellationToken ct = default)
    {
        var settings = await settingsStore.GetAsync(ct);
        static IReadOnlyList<LabeledOption> L(IEnumerable<LabeledValue> v) => [.. v.Select(x => new LabeledOption(x.Key, x.NameEn, x.NameAr))];
        return new WorkItemMeta(L(WorkItemStatuses.All), PriorityLabels, L(Confidentiality.All), L(WorkItemUpdateKinds.All),
            settings.ClosureApproval, settings.DefaultDueDays, await calendar.TodayAsync(ct), settings.AttachmentsEnabled, WorkItemLimits.MaxPeople);
    }

    // ── list and counts ──

    private async Task<IQueryable<WorkItem>> FilteredAsync(WorkItemListQuery query, DateOnly today, CancellationToken ct)
    {
        var q = access.Visible(db.WorkItems.AsNoTracking(), Viewer);
        if (!string.IsNullOrWhiteSpace(query.Q))
        {
            var text = query.Q.Trim();
            if (text.Length > 100) text = text[..100];
            var upper = text.ToUpperInvariant();
            var pattern = "%" + text.ToLowerInvariant().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            q = q.Where(w => w.Reference.StartsWith(upper) || EF.Functions.Like(w.Title.ToLower(), pattern));
        }
        if (query.CategoryId is { Count: > 0 } categories)
            q = q.Where(w => categories.Contains(w.CategoryId));
        if (query.Status is { Count: > 0 } statuses)
            q = q.Where(w => statuses.Contains(w.Status));
        if (query.Priority is { Count: > 0 } priorities)
            q = q.Where(w => priorities.Contains(w.Priority));
        if (query.Confidentiality is { Count: > 0 } levels)
            q = q.Where(w => levels.Contains(w.Confidentiality));
        if (query.OwnerId is { } owner)
            q = q.Where(w => w.OwnerId == owner);
        if (query.DueFrom is { } from)
            q = q.Where(w => w.DueDate >= from);
        if (query.DueTo is { } to)
            q = q.Where(w => w.DueDate <= to);
        if (query.ClosedFrom is not null || query.ClosedTo is not null)
        {
            var cal = await workingTime.CalendarAsync(ct);   // whole local days, cut like the dashboard's period
            if (query.ClosedFrom is { } first)
            {
                var start = cal.StartOfDayUtc(first);
                q = q.Where(w => w.ClosedAtUtc >= start);
            }
            if (query.ClosedTo is { } last)
            {
                var end = cal.StartOfDayUtc(last == DateOnly.MaxValue ? last : last.AddDays(1));
                q = q.Where(w => w.ClosedAtUtc < end);
            }
        }
        if (query.Overdue is true)
            q = q.Where(w => w.DueDate < today && !FinishedStatuses.Contains(w.Status));
        return q;
    }

    private IQueryable<WorkItem> Tab(IQueryable<WorkItem> q, string? tab)
    {
        var me = Me;
        return (tab ?? "active") switch
        {
            "archived" => q.Where(w => w.ArchivedAtUtc != null),
            "mine" => q.Where(w => w.ArchivedAtUtc == null
                                   && db.WorkItemPeople.Any(p => p.WorkItemId == w.Id && p.UserId == me
                                                                 && (p.Role == WorkItemRoles.Owner || p.Role == WorkItemRoles.Member))),
            "in_review" => q.Where(w => w.ArchivedAtUtc == null && w.Status == WorkItemStatuses.InReview),
            "on_hold" => q.Where(w => w.ArchivedAtUtc == null && w.Status == WorkItemStatuses.OnHold),
            "closed" => q.Where(w => w.ArchivedAtUtc == null && FinishedStatuses.Contains(w.Status)),
            "all" => q.Where(w => w.ArchivedAtUtc == null),
            _ => q.Where(w => w.ArchivedAtUtc == null && ActiveStatuses.Contains(w.Status)),
        };
    }

    public async Task<PagedResult<WorkItemListItem>> ListAsync(WorkItemListQuery query, CancellationToken ct = default)
    {
        ReadTimeout();
        var today = await calendar.TodayAsync(ct);
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.PageSize, 1, 100);
        var q = Tab(await FilteredAsync(query, today, ct), query.Tab);

        var total = await q.CountAsync(ct);
        var sorted = query.Sort switch
        {
            "-due" => q.OrderByDescending(w => w.DueDate).ThenByDescending(w => w.Id),
            "priority" => q.OrderBy(w => w.Priority == Priorities.Urgent ? 0 : w.Priority == Priorities.High ? 1 : w.Priority == Priorities.Medium ? 2 : 3)
                .ThenBy(w => w.DueDate).ThenBy(w => w.Id),
            "-updated" => q.OrderByDescending(w => w.UpdatedAtUtc ?? w.CreatedAtUtc).ThenByDescending(w => w.Id),
            "reference" => q.OrderBy(w => w.ReferenceYear).ThenBy(w => w.ReferenceNumber),
            _ => q.OrderBy(w => w.DueDate).ThenBy(w => w.Id),
        };
        var rows = await sorted.Skip((page - 1) * size).Take(size)
            .Select(w => new
            {
                w.Id, w.Reference, w.Title, w.CategoryId, w.OwnerId, w.Priority, w.Confidentiality, w.Status, w.StartDate, w.DueDate,
                Updated = w.UpdatedAtUtc ?? w.CreatedAtUtc, w.ArchivedAtUtc,
            })
            .ToListAsync(ct);

        var categories = await CategoriesAsync(rows.Select(r => r.CategoryId), ct);
        var owners = await People.RefsAsync(db, rows.Select(r => r.OwnerId), ct);
        var items = rows.Select(r => new WorkItemListItem(r.Id, r.Reference, r.Title, categories[r.CategoryId], owners[r.OwnerId],
            r.Priority, r.Confidentiality, r.Status, r.StartDate, r.DueDate, IsOverdue(r.DueDate, r.Status, today), null, r.Updated,
            r.ArchivedAtUtc != null)).ToList();
        return new PagedResult<WorkItemListItem>(items, page, size, total);
    }

    /// <summary>All tab counts in one statement: <c>count(*) FILTER (WHERE …)</c> per tab (P4).</summary>
    public async Task<WorkItemCounts> CountsAsync(WorkItemListQuery query, CancellationToken ct = default)
    {
        ReadTimeout();
        var today = await calendar.TodayAsync(ct);
        var me = Me;
        var q = await FilteredAsync(query, today, ct);
        // "Mine" as IN (set) so PostgreSQL builds the set once (hashed sub-plan), not one lookup per row.
        var mine = db.WorkItemPeople.Where(p => p.UserId == me && (p.Role == WorkItemRoles.Owner || p.Role == WorkItemRoles.Member))
            .Select(p => p.WorkItemId);
        var c = await q.GroupBy(_ => 1).Select(g => new
        {
            Active = g.Count(w => w.ArchivedAtUtc == null && ActiveStatuses.Contains(w.Status)),
            Mine = g.Count(w => w.ArchivedAtUtc == null && mine.Contains(w.Id)),
            InReview = g.Count(w => w.ArchivedAtUtc == null && w.Status == WorkItemStatuses.InReview),
            OnHold = g.Count(w => w.ArchivedAtUtc == null && w.Status == WorkItemStatuses.OnHold),
            Closed = g.Count(w => w.ArchivedAtUtc == null && FinishedStatuses.Contains(w.Status)),
            All = g.Count(w => w.ArchivedAtUtc == null),
            Archived = g.Count(w => w.ArchivedAtUtc != null),
        }).FirstOrDefaultAsync(ct);
        return c is null ? new WorkItemCounts(0, 0, 0, 0, 0, 0, 0)
            : new WorkItemCounts(c.Active, c.Mine, c.InReview, c.OnHold, c.Closed, c.All, c.Archived);
    }

    /// <summary>Reads may not hold a connection longer than 5 s (P9); writes keep the default.</summary>
    private void ReadTimeout() => db.Database.SetCommandTimeout(5);

    // ── one item ──

    public async Task<Result<WorkItemDetail>> GetAsync(string reference, CancellationToken ct = default)
    {
        ReadTimeout();
        var key = (reference ?? string.Empty).Trim().ToUpperInvariant();
        var item = await access.Visible(db.WorkItems.AsNoTracking().Include(w => w.People), Viewer).FirstOrDefaultAsync(w => w.Reference == key, ct);
        if (item is null)
            return WorkItemErrors.NotFound;

        var settings = await settingsStore.GetAsync(ct);
        var today = await calendar.TodayAsync(ct);
        var closure = await db.WorkItemClosureRequests.AsNoTracking()
            .Where(r => r.WorkItemId == item.Id && r.Status == ClosureRequestStatuses.Pending).FirstOrDefaultAsync(ct);
        var openRequests = await db.WorkItemUpdateRequests.AsNoTracking()
            .Where(r => r.WorkItemId == item.Id && r.ClosedAtUtc == null).OrderBy(r => r.RequestedAtUtc).ToListAsync(ct);

        var ids = new List<Guid> { item.OwnerId, item.CreatedById };
        ids.AddRange(item.People.Select(p => p.UserId));
        if (item.ClosedById is { } closedBy) ids.Add(closedBy);
        if (item.ArchivedById is { } archivedBy) ids.Add(archivedBy);
        if (closure is not null) ids.AddRange([closure.RequestedById, closure.ApproverId]);
        ids.AddRange(openRequests.Select(r => r.RequestedById));
        var refs = await People.RefsAsync(db, ids, ct);
        var away = await availability.GetUnavailableAsync(item.People.Select(p => p.UserId), ct);
        var categories = await CategoriesAsync([item.CategoryId], ct);

        var myRole = item.RoleOf(Me);
        var state = new WorkItemState(item.Status, item.Confidentiality, item.IsArchived, item.OwnerId, myRole, closure?.ApproverId,
            openRequests.Any(r => r.RequestedById == Me), settings.AttachmentsEnabled);
        var warnings = new List<string>();
        if (away.ContainsKey(item.OwnerId)) warnings.Add("owner_not_available");
        if (item.People.Any(p => p.Role == WorkItemRoles.Member && away.ContainsKey(p.UserId))) warnings.Add("member_not_available");

        var detail = new WorkItemDetail(
            item.Id, item.Reference, item.Version, item.Title, item.Description, categories[item.CategoryId],
            item.Priority, item.Confidentiality, item.Status, item.StartDate, item.DueDate, IsOverdue(item.DueDate, item.Status, today),
            refs[item.OwnerId], refs[item.CreatedById], item.CreatedAtUtc, item.UpdatedAtUtc,
            [.. item.People.OrderByDescending(p => WorkItemRoles.Strength(p.Role)).ThenBy(p => p.AddedAtUtc)
                .Select(p => new WorkItemPersonDto(refs[p.UserId], p.Role, !away.ContainsKey(p.UserId), p.AddedAtUtc))],
            item.StatusReason, item.Outcome, item.ExceptionReason, item.ClosedAtUtc,
            item.ClosedById is { } c ? refs.GetValueOrDefault(c) : null,
            closure is null ? null : new ClosureRequestDto(closure.Id, closure.Status, refs[closure.RequestedById], refs[closure.ApproverId],
                closure.Outcome, closure.ExceptionReason, closure.RequestedAtUtc, closure.DecisionNote),
            [.. openRequests.Select(r => new UpdateRequestDto(r.Id, refs[r.RequestedById], r.Message, r.RequestedAtUtc))],
            item.ArchivedAtUtc is { } at
                ? new WorkItemArchiveInfo(at, item.ArchivedById is { } a ? refs.GetValueOrDefault(a) : null, item.ArchiveReason,
                    item.DeleteAvailableFrom(settings.DeleteAfterArchiveDays)!.Value, await documents.CountAsync(DocumentLinkKinds.WorkItem, item.Id, ct))
                : null,
            myRole, Viewer.Has(Permissions.WorkItems.Read) ? WorkItemPolicy.AllowedActions(state, Viewer) : [], warnings, await tasks.WorkItemCountsAsync(item.Id, ct));

        if (item.Confidentiality != Confidentiality.Internal)
            await audit.LogAsync(AuditAction.WorkItemRestrictedViewed, AuditOutcome.Success, WorkItemTexts.EntityName, item.Id.ToString(),
                $"Opened {item.Confidentiality} work item {item.Reference}{(myRole is null ? " with full access" : "")}.",
                newValues: new { item.Reference, FullAccess = myRole is null }, ct: ct);
        return detail;
    }

    private async Task<bool> CanSeeAsync(Guid id, CancellationToken ct) =>
        await access.Visible(db.WorkItems.AsNoTracking(), Viewer).AnyAsync(w => w.Id == id, ct);

    public async Task<Result<PagedResult<ActivityItem>>> ActivityAsync(Guid id, int page, int pageSize, CancellationToken ct = default)
    {
        if (!await CanSeeAsync(id, ct)) return WorkItemErrors.NotFound;
        (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, 100));
        var q = db.WorkItemActivities.AsNoTracking().Where(a => a.WorkItemId == id);
        var hidden = await documents.HiddenRowsAsync(q.Where(a => a.Kind == WorkItemActivityKinds.DocumentAdded).Select(a => new Documents.DocumentAddedRow(a.Id, a.Data)), ct);
        if (hidden.Count > 0) q = q.Where(a => !hidden.Contains(a.Id));
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(a => a.OccurredAtUtc).ThenByDescending(a => a.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var refs = await People.RefsAsync(db, rows.Select(r => r.ActorId), ct);
        var items = rows.Select(r =>
        {
            using var doc = JsonDocument.Parse(r.Data);
            return new ActivityItem(r.Id, r.Kind, refs.GetValueOrDefault(r.ActorId), r.OccurredAtUtc, doc.RootElement.Clone());
        }).ToList();
        return new PagedResult<ActivityItem>(items, page, pageSize, total);
    }

    public async Task<Result<PagedResult<UpdateItem>>> UpdatesAsync(Guid id, int page, int pageSize, CancellationToken ct = default)
    {
        if (!await CanSeeAsync(id, ct)) return WorkItemErrors.NotFound;
        (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, 100));
        var q = db.WorkItemUpdates.AsNoTracking().Where(u => u.WorkItemId == id);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(u => u.CreatedAtUtc).ThenByDescending(u => u.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var refs = await People.RefsAsync(db, rows.Select(r => r.AuthorId), ct);
        return new PagedResult<UpdateItem>(
            [.. rows.Select(r => new UpdateItem(r.Id, r.Kind, r.Body, refs.GetValueOrDefault(r.AuthorId), r.CreatedAtUtc))], page, pageSize, total);
    }

    public async Task<Result<PagedResult<CommentItem>>> CommentsAsync(Guid id, int page, int pageSize, CancellationToken ct = default)
    {
        var item = await access.Visible(db.WorkItems.AsNoTracking(), Viewer).Where(w => w.Id == id)
            .Select(w => new { w.Status, Archived = w.ArchivedAtUtc != null }).FirstOrDefaultAsync(ct);
        if (item is null) return WorkItemErrors.NotFound;
        (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, 200));
        var q = db.WorkItemComments.AsNoTracking().Where(c => c.WorkItemId == id);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderBy(c => c.CreatedAtUtc).ThenBy(c => c.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var refs = await People.RefsAsync(db, rows.SelectMany(r => r.MentionedUserIds.Append(r.AuthorId)), ct);
        var writable = !item.Archived && item.Status != WorkItemStatuses.Cancelled;
        return new PagedResult<CommentItem>([.. rows.Select(c =>
        {
            var mine = c.AuthorId == Me && !c.IsDeleted && writable;
            return new CommentItem(c.Id, refs.GetValueOrDefault(c.AuthorId), c.Body,
                [.. c.MentionedUserIds.Where(refs.ContainsKey).Select(m => refs[m])], c.CreatedAtUtc, c.EditedAtUtc, c.IsDeleted, mine, mine);
        })], page, pageSize, total);
    }

    public async Task<Result<IReadOnlyList<PersonOption>>> MentionableAsync(Guid id, string? q, CancellationToken ct = default)
    {
        if (!await CanSeeAsync(id, ct)) return WorkItemErrors.NotFound;
        var restricted = await db.WorkItems.Where(w => w.Id == id && w.Confidentiality != Confidentiality.Internal)
            .Select(w => new { WorkItemId = (Guid?)w.Id, ReportId = (Guid?)null }).FirstOrDefaultAsync(ct);
        // Restricted: its people, who may not hold the permission. Internal: whoever may read the module.
        var candidates = restricted is { } r
            ? await people.SearchAsync(q, null, await holders.RestrictedAudienceAsync(r.WorkItemId, r.ReportId, ct), 100, ct)
            : await people.SearchAsync(q, Permissions.WorkItems.Read, null, 100, ct);
        var seers = await access.WhoCanSeeAsync(id, candidates.Select(c => c.User.Id), ct);
        return Result.Success<IReadOnlyList<PersonOption>>([.. candidates.Where(c => seers.Contains(c.User.Id) && c.User.Id != Me).Take(20)]);
    }

    public async Task<Result<IReadOnlyList<PersonOption>>> ClosureApproversAsync(Guid id, CancellationToken ct = default)
    {
        var item = await access.Visible(db.WorkItems.AsNoTracking(), Viewer).Where(w => w.Id == id)
            .Select(w => new { w.OwnerId }).FirstOrDefaultAsync(ct);
        if (item is null) return WorkItemErrors.NotFound;
        if (item.OwnerId != Me && !Viewer.Manages) return WorkItemErrors.NotOwner;

        var approvers = await recipients.PermissionHoldersAsync(Permissions.Approvals.Perform, ct);
        approvers.Remove(Me);
        var seers = await access.WhoCanSeeAsync(id, approvers, ct);
        var options = await people.SearchAsync(null, null, [.. seers], 200, ct);
        return Result.Success(options);
    }

    public async Task<IReadOnlyList<MyClosureRequestItem>> MyClosureRequestsAsync(CancellationToken ct = default)
    {
        var me = Me;
        var visible = access.Visible(db.WorkItems.AsNoTracking(), Viewer);
        var rows = await (
            from r in db.WorkItemClosureRequests.AsNoTracking()
            join w in visible on r.WorkItemId equals w.Id
            where r.ApproverId == me && r.Status == ClosureRequestStatuses.Pending
            orderby r.RequestedAtUtc
            select new { r.Id, r.WorkItemId, w.Reference, w.Title, w.Confidentiality, r.RequestedById, r.RequestedAtUtc, r.Outcome })
            .ToListAsync(ct);
        var refs = await People.RefsAsync(db, rows.Select(r => r.RequestedById), ct);
        return [.. rows.Select(r => new MyClosureRequestItem(r.Id, r.WorkItemId, r.Reference, r.Title, r.Confidentiality,
            refs[r.RequestedById], r.RequestedAtUtc, r.Outcome))];
    }

    // ── helpers ──

    private static bool IsOverdue(DateOnly due, string status, DateOnly today) =>
        due < today && !WorkItemStatuses.IsFinished(status);

    private async Task<Dictionary<Guid, CategoryRef>> CategoriesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        var rows = await db.LookupItems.AsNoTracking().Where(l => list.Contains(l.Id))
            .Select(l => new CategoryRef(l.Id, l.Code, l.NameEn, l.NameAr, l.Color, l.IsActive)).ToListAsync(ct);
        var map = rows.ToDictionary(r => r.Id);
        foreach (var id in list.Where(i => !map.ContainsKey(i)))
            map[id] = new CategoryRef(id, "unknown", "Unknown", "غير معروف", null, false);
        return map;
    }
}

/// <summary>People picker (A12): active users with name, job title, availability and avatar; nothing from admin screens.</summary>
internal sealed class PeopleQueryService(ApplicationDbContext db, PermissionHolders holders, IAvailabilityReader availability) : IPeopleQueryService
{
    public async Task<IReadOnlyList<PersonOption>> SearchAsync(string? q, string? permission, IReadOnlyList<Guid>? ids, int take,
        CancellationToken ct = default)
    {
        take = Math.Clamp(take, 1, 200);
        var users = db.Users.AsNoTracking().Where(u => u.IsActive);
        if (ids is not null)
        {
            var list = ids.Distinct().ToList();
            users = users.Where(u => list.Contains(u.Id));
        }
        if (!string.IsNullOrWhiteSpace(q))
        {
            var text = q.Trim();
            if (text.Length > 100) text = text[..100];
            var pattern = "%" + text.ToLowerInvariant().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            users = users.Where(u => EF.Functions.Like((u.FirstNameEn + " " + u.LastNameEn).ToLower(), pattern)
                                     || EF.Functions.Like(u.FirstNameAr + " " + u.LastNameAr, pattern));
        }
        var rows = await users.OrderBy(u => u.FirstNameEn).ThenBy(u => u.LastNameEn).ThenBy(u => u.Id)
            .Take(permission is null ? take : Math.Max(take * 4, 200))
            .Select(u => new
            {
                u.Id,
                En = u.FirstNameEn + " " + u.LastNameEn,
                Ar = u.FirstNameAr + " " + u.LastNameAr,
                u.Gender,
                Photo = db.UserPhotos.Where(p => p.UserId == u.Id).Select(p => p.Version).FirstOrDefault(),
                TitleEn = db.JobTitles.Where(j => j.Id == u.JobTitleId).Select(j => j.NameEn).FirstOrDefault(),
                TitleAr = db.JobTitles.Where(j => j.Id == u.JobTitleId).Select(j => j.NameAr).FirstOrDefault(),
            })
            .ToListAsync(ct);

        if (permission is not null)
        {
            if (!Permissions.Exists(permission))
                return [];
            var allowed = await holders.AmongAsync(permission, [.. rows.Select(r => r.Id)], ct);
            rows = [.. rows.Where(r => allowed.Contains(r.Id)).Take(take)];
        }
        var away = await availability.GetUnavailableAsync(rows.Select(r => r.Id), ct);
        return [.. rows.Select(r => new PersonOption(new UserReference(r.Id, r.En, r.Ar, Genders.ToApi(r.Gender), r.Photo),
            r.TitleEn, r.TitleAr, !away.ContainsKey(r.Id)))];
    }
}

/// <summary>Work item settings (03-design §12). Admins may lower attachment limits but never raise them past the code ceilings.</summary>
internal sealed class WorkItemSettingsService(
    ApplicationDbContext db, ICurrentUser currentUser, WorkItemSettingsStore store, IAuditService audit, TimeProvider time) : IWorkItemSettingsService
{
    public async Task<WorkItemSettingsDto> GetAsync(CancellationToken ct = default)
    {
        var s = await db.WorkItemSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == WorkItemSettings.SingletonId, ct) ?? WorkItemSettings.Default();
        UserReference? by = null;
        if (s.UpdatedById is { } id)
            by = (await People.RefsAsync(db, [id], ct)).GetValueOrDefault(id);
        return new WorkItemSettingsDto(s.ClosureApproval, s.DefaultDueDays, s.AttachmentsEnabled,
            s.AttachmentMaxFileMb, s.AttachmentMaxFilesPerUpload, s.AttachmentItemQuotaMb, s.AttachmentDisabledKinds,
            s.AttachmentKeepRemovedDays, s.DeleteAfterArchiveDays, s.UpdatedAtUtc, by);
    }

    public async Task<Result<WorkItemSettingsDto>> UpdateAsync(UpdateWorkItemSettingsRequest r, CancellationToken ct = default)
    {
        var row = await db.WorkItemSettings.FirstOrDefaultAsync(x => x.Id == WorkItemSettings.SingletonId, ct);
        if (row is null)
        {
            row = WorkItemSettings.Default();
            db.WorkItemSettings.Add(row);
        }
        var before = await GetAsync(ct);
        row.Update(r.ClosureApproval, r.DefaultDueDays, r.AttachmentsEnabled, r.AttachmentMaxFileMb,
            r.AttachmentMaxFilesPerUpload, r.AttachmentItemQuotaMb, r.AttachmentDisabledKinds ?? [], r.AttachmentKeepRemovedDays,
            r.DeleteAfterArchiveDays, currentUser.UserId, time.GetUtcNow().UtcDateTime);
        await audit.LogAsync(AuditAction.WorkItemSettingsChanged, AuditOutcome.Success, "WorkItemSettings", "1", "Changed work item settings.",
            oldValues: before with { UpdatedBy = null, UpdatedAt = null }, newValues: r, ct: ct);
        store.Invalidate();
        return await GetAsync(ct);
    }
}

/// <summary>Tombstones of deleted records (11 §5): newest first, filtered by kind, dates and reference / title.</summary>
internal sealed class DeletedRecordQueryService(ApplicationDbContext db) : IDeletedRecordQueryService
{
    public async Task<PagedResult<DeletedRecordItem>> ListAsync(DeletedRecordQuery query, CancellationToken ct = default)
    {
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.PageSize, 1, 100);
        var q = db.DeletedRecords.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.Kind)) q = q.Where(d => d.RecordKind == query.Kind);
        if (query.From is { } from) q = q.Where(d => d.DeletedAtUtc >= from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        if (query.To is { } to) q = q.Where(d => d.DeletedAtUtc < to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        if (!string.IsNullOrWhiteSpace(query.Q))
        {
            var text = query.Q.Trim().ToLowerInvariant();
            if (text.Length > 100) text = text[..100];
            q = q.Where(d => d.Reference.ToLower().Contains(text) || (d.Title != null && d.Title.ToLower().Contains(text)));
        }
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(d => d.DeletedAtUtc).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        var refs = await People.RefsAsync(db, [.. rows.Select(r => r.DeletedById).Distinct()], ct);
        return new PagedResult<DeletedRecordItem>([.. rows.Select(r => new DeletedRecordItem(r.Id, r.RecordKind, r.Reference, r.Title,
            r.Confidentiality, r.DeletedAtUtc, refs.GetValueOrDefault(r.DeletedById), r.DeleteReason, r.FilesPurgedAtUtc is not null))],
            page, size, total);
    }

    public async Task<Result<DeletedRecordDetail>> GetAsync(Guid id, CancellationToken ct = default)
    {
        var r = await db.DeletedRecords.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (r is null) return Error.NotFound("DeletedRecord.NotFound", "The deleted record was not found.");
        var ids = new List<Guid> { r.ArchivedById, r.DeletedById };
        if (r.CreatedById is { } c) ids.Add(c);
        var refs = await People.RefsAsync(db, [.. ids.Distinct()], ct);
        var summary = new DeletedRecordSummary(
            DeletedRecordFiles.Int(r.Summary, "people"), DeletedRecordFiles.Int(r.Summary, "comments"), DeletedRecordFiles.Int(r.Summary, "updates"),
            DeletedRecordFiles.Int(r.Summary, "attachments"), DeletedRecordFiles.Long(r.Summary, "bytes"),
            [.. DeletedRecordFiles.Files(r.Summary).Select(f => new DeletedFile(f.Sha256, f.Size))], DeletedRecordFiles.Text(r.Summary, "deletedWith"));
        return new DeletedRecordDetail(r.Id, r.RecordKind, r.RecordId, r.Reference, r.Title, r.Confidentiality, r.CategoryCode,
            r.CreatedAtUtc, r.CreatedById is { } by ? refs.GetValueOrDefault(by) : null, r.ArchivedAtUtc, refs.GetValueOrDefault(r.ArchivedById),
            r.ArchiveReason, r.DeletedAtUtc, refs.GetValueOrDefault(r.DeletedById), r.DeleteReason, r.FilesPurgedAtUtc, summary);
    }
}
