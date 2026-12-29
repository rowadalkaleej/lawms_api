using System.Linq.Expressions;
using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Tasks;

/// <summary>Task reads (05-api §1–§3). Every query starts from <see cref="ITaskAccess.Visible"/>; scopes narrow inside it.</summary>
internal sealed class TaskQueryService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess itemAccess,
    ITaskAccess access,
    PermissionHolders holders,
    TaskSettingsStore settingsStore,
    WorkItemSettingsStore itemSettings,
    AppCalendar calendar,
    WorkingTimeStore workingTime,
    IAvailabilityReader availability,
    IPeopleQueryService people,
    IEnumerable<IWorkItemLifecycleHook> hooks,
    IReportAccess reports,
    ICorrespondenceAccess correspondence,
    IAuditService audit,
    Documents.DocumentRecordHooks documents) : ITaskQueryService
{
    private static readonly IReadOnlyList<LabeledOption> PriorityLabels =
    [
        new(Priorities.Low, "Low", "منخفضة"),
        new(Priorities.Medium, "Medium", "متوسطة"),
        new(Priorities.High, "High", "عالية"),
        new(Priorities.Urgent, "Urgent", "عاجلة"),
    ];

    private Guid Me => currentUser.UserId;
    private WorkItemViewer Viewer => itemAccess.CurrentViewer;

    private static IReadOnlyList<LabeledOption> L(IEnumerable<LabeledValue> v) => [.. v.Select(x => new LabeledOption(x.Key, x.NameEn, x.NameAr))];

    public async Task<TaskMeta> MetaAsync(CancellationToken ct = default)
    {
        var settings = await settingsStore.GetAsync(ct);
        var items = await itemSettings.GetAsync(ct);
        var types = await db.LookupItems.AsNoTracking().Where(l => l.ListKey == LookupLists.TaskTypes && l.IsActive)
            .OrderBy(l => l.SortOrder).ThenBy(l => l.NameEn)
            .Select(l => new CategoryRef(l.Id, l.Code, l.NameEn, l.NameAr, l.Color, l.IsActive)).ToListAsync(ct);
        var v = Viewer;
        return new TaskMeta(L(TaskStatuses.All), PriorityLabels, L(TaskComplexities.All), L(WorkItemUpdateKinds.All),
            L(RecurrenceFrequencies.All), L(CalendarEventTypes.All), types, settings.DefaultRequiresReview, settings.BoardDoneDays,
            await calendar.TodayAsync(ct), v.Has(Permissions.Tasks.ReadAll), v.Has(Permissions.Tasks.Assign), v.Has(Permissions.Tasks.Create),
            v.Has(Permissions.Tasks.Archive), v.Has(Permissions.Tasks.Delete), items.AttachmentsEnabled, TaskLimits.MaxParticipants,
            TaskLimits.MaxChecklist);
    }

    // ── scopes and filters ──

    private IQueryable<Guid> MyItems()
    {
        var me = Me;
        return db.WorkItemPeople.Where(p => p.UserId == me && (p.Role == WorkItemRoles.Owner || p.Role == WorkItemRoles.Member))
            .Select(p => p.WorkItemId);
    }

    private IQueryable<Guid> OwnedItems()
    {
        var me = Me;
        return db.WorkItemPeople.Where(p => p.UserId == me && p.Role == WorkItemRoles.Owner).Select(p => p.WorkItemId);
    }

    /// <summary>Scope rows (03-design §4 table). <c>null</c> = not allowed for the caller.</summary>
    private IQueryable<WorkTask>? Scope(IQueryable<WorkTask> q, string? scope, DateOnly today)
    {
        var me = Me;
        var myItems = MyItems();
        switch (scope ?? TaskScopes.Mine)
        {
            case TaskScopes.Mine: return q.Where(t => t.AssigneeId == me);
            case TaskScopes.Created: return q.Where(t => t.CreatedById == me);
            case TaskScopes.Review:
                var reviewing = db.TaskReviewers.Where(r => r.UserId == me).Select(r => r.TaskId);
                return q.Where(t => t.Status == TaskStatuses.InReview && reviewing.Contains(t.Id));
            case TaskScopes.MyItems: return q.Where(t => t.WorkItemId != null && myItems.Contains(t.WorkItemId.Value));
            case TaskScopes.Participating:
                var participating = db.TaskParticipants.Where(p => p.UserId == me).Select(p => p.TaskId);
                return q.Where(t => participating.Contains(t.Id));
            case TaskScopes.Overdue:
                return q.Where(t => TaskStatuses.Active.Contains(t.Status) && t.DueDate != null && t.DueDate < today
                                    && (t.AssigneeId == me || t.CreatedById == me || (t.WorkItemId != null && myItems.Contains(t.WorkItemId.Value))));
            case TaskScopes.Unassigned:
                if (Viewer.Has(Permissions.Tasks.Assign))
                    return q.Where(t => t.AssigneeId == null && TaskStatuses.Open.Contains(t.Status));
                var owned = OwnedItems();
                return q.Where(t => t.AssigneeId == null && TaskStatuses.Open.Contains(t.Status)
                                    && (t.CreatedById == me || (t.WorkItemId != null && owned.Contains(t.WorkItemId.Value))));
            case TaskScopes.Scheduled:
                return q.Where(t => t.Status == TaskStatuses.Scheduled);
            case TaskScopes.All:
                return Viewer.Has(Permissions.Tasks.ReadAll) ? q : null;
            default:
                return null;
        }
    }

    private static string Like(string text) =>
        "%" + text.ToLowerInvariant().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    /// <summary>Filters shared by list, counts and board. Returns null when the assignee filter is not allowed (03-design §4).</summary>
    private IQueryable<WorkTask>? Filter(IQueryable<WorkTask> q, string? q0, IReadOnlyList<string>? priority, IReadOnlyList<Guid>? typeId,
        IReadOnlyList<string>? complexity, string? assigneeId, string? workItemId, string? scope)
    {
        if (!string.IsNullOrWhiteSpace(q0))
        {
            var text = q0.Trim();
            if (text.Length > 100) text = text[..100];
            var upper = text.ToUpperInvariant();
            var pattern = Like(text);
            q = q.Where(t => t.Reference.StartsWith(upper) || EF.Functions.Like(t.Title.ToLower(), pattern));
        }
        if (priority is { Count: > 0 }) q = q.Where(t => priority.Contains(t.Priority));
        if (typeId is { Count: > 0 }) q = q.Where(t => typeId.Contains(t.TypeId));
        if (complexity is { Count: > 0 }) q = q.Where(t => complexity.Contains(t.Complexity));
        if (!string.IsNullOrWhiteSpace(assigneeId))
        {
            if (assigneeId == "none")
                q = q.Where(t => t.AssigneeId == null);
            else if (Guid.TryParse(assigneeId, out var who))
            {
                if (who != Me && !Viewer.Has(Permissions.Tasks.ReadAll) && scope != TaskScopes.MyItems && scope != TaskScopes.Unassigned)
                    return null;
                q = q.Where(t => t.AssigneeId == who);
            }
            else return null;
        }
        if (!string.IsNullOrWhiteSpace(workItemId))
        {
            if (workItemId == "standalone") q = q.Where(t => t.WorkItemId == null);
            else if (Guid.TryParse(workItemId, out var item)) q = q.Where(t => t.WorkItemId == item);
            else return null;
        }
        return q;
    }

    private async Task<IQueryable<WorkTask>?> ListBaseAsync(TaskListQuery query, DateOnly today, CancellationToken ct)
    {
        var q = access.Visible(db.Tasks.AsNoTracking(), Viewer);
        var filtered = Filter(q, query.Q, query.Priority, query.TypeId, query.Complexity, query.AssigneeId, query.WorkItemId, query.Scope);
        if (filtered is null) return null;
        q = filtered;
        if (query.DueFrom is { } from) q = q.Where(t => t.DueDate >= from);
        if (query.DueTo is { } to) q = q.Where(t => t.DueDate <= to);
        if (query.NoDueDate is true) q = q.Where(t => t.DueDate == null);
        if (query.CategoryId is { Count: > 0 } categories)
        {
            var inCategory = db.WorkItems.Where(w => categories.Contains(w.CategoryId)).Select(w => w.Id);
            q = q.Where(t => t.WorkItemId != null && inCategory.Contains(t.WorkItemId.Value));
        }
        if (query.Overdue is true) q = q.Where(t => TaskStatuses.Active.Contains(t.Status) && t.DueDate < today);
        if (query.Unassigned is true) q = q.Where(t => t.AssigneeId == null);
        if (query.DueWithin is { } days)
        {
            var last = today.AddDays(days);
            q = q.Where(t => TaskStatuses.Active.Contains(t.Status) && t.DueDate >= today && t.DueDate <= last);
        }
        var completedPeriod = query.CompletedFrom is not null || query.CompletedTo is not null;
        if (completedPeriod)
        {
            var cal = await workingTime.CalendarAsync(ct);   // whole local days, cut like the dashboard's period
            if (query.CompletedFrom is { } first)
            {
                var start = cal.StartOfDayUtc(first);
                q = q.Where(t => t.CompletedAtUtc >= start);
            }
            if (query.CompletedTo is { } last)
            {
                var end = cal.StartOfDayUtc(last == DateOnly.MaxValue ? last : last.AddDays(1));
                q = q.Where(t => t.CompletedAtUtc < end);
            }
        }
        if (query.Archived)
            return q.Where(t => t.ArchivedAtUtc != null);
        q = q.Where(t => t.ArchivedAtUtc == null);
        if (query.Status is { Count: > 0 } statuses)
            q = q.Where(t => statuses.Contains(t.Status));
        else
            q = q.Where(t => t.Status != TaskStatuses.Cancelled);
        if (!query.IncludeOldDone && !completedPeriod)
        {
            var since = DateTime.SpecifyKind(today.AddDays(-TaskLimits.OldDoneDays).ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
            q = q.Where(t => t.Status != TaskStatuses.Done || t.CompletedAtUtc >= since);
        }
        return q;
    }

    public async Task<Result<PagedResult<TaskListItem>>> ListAsync(TaskListQuery query, CancellationToken ct = default)
    {
        ReadTimeout();
        var today = await calendar.TodayAsync(ct);
        var baseQ = await ListBaseAsync(query, today, ct);
        var q = baseQ is null ? null : Scope(baseQ, query.Scope, today);
        if (q is null) return TaskErrors.NotAllowed;
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.PageSize, 1, 100);
        var total = await q.CountAsync(ct);

        IOrderedQueryable<WorkTask> grouped = query.GroupBy switch
        {
            "status" => q.OrderBy(t => t.Status == TaskStatuses.Scheduled ? 0 : t.Status == TaskStatuses.Todo ? 1 : t.Status == TaskStatuses.InProgress ? 2
                : t.Status == TaskStatuses.InReview ? 3 : t.Status == TaskStatuses.OnHold ? 4 : t.Status == TaskStatuses.Done ? 5 : 6),
            "assignee" => q.OrderBy(t => t.AssigneeId == null).ThenBy(t => t.AssigneeId),
            "work_item" => q.OrderBy(t => t.WorkItemId == null).ThenBy(t => t.WorkItemId),
            _ => q.OrderBy(t => 0),
        };
        var sorted = query.Sort switch
        {
            "priority" => grouped.ThenBy(t => t.Priority == Priorities.Urgent ? 0 : t.Priority == Priorities.High ? 1 : t.Priority == Priorities.Medium ? 2 : 3)
                .ThenBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenBy(t => t.Id),
            "reference" => grouped.ThenBy(t => t.ReferenceYear).ThenBy(t => t.ReferenceNumber),
            "updated" => grouped.ThenByDescending(t => t.UpdatedAtUtc ?? t.CreatedAtUtc).ThenByDescending(t => t.Id),
            _ => grouped.ThenBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenBy(t => t.Id),
        };
        var rows = await sorted.Skip((page - 1) * size).Take(size).Select(RowProjection(db)).ToListAsync(ct);
        return new PagedResult<TaskListItem>(await ToListItemsAsync(rows, today, ct), page, size, total);
    }

    public async Task<TaskCounts> CountsAsync(TaskListQuery query, CancellationToken ct = default)
    {
        ReadTimeout();
        var today = await calendar.TodayAsync(ct);
        var q = await ListBaseAsync(query with { Scope = null }, today, ct);
        if (q is null) return new TaskCounts(0, 0, 0, 0, 0, 0, null, null, null);
        var me = Me;
        var myItems = MyItems();
        var owned = OwnedItems();
        var canAssign = Viewer.Has(Permissions.Tasks.Assign);
        // IN (my rows) instead of a correlated EXISTS per task: hashed once, no per-row probe (perf review 2026-12-15).
        var reviewing = db.TaskReviewers.Where(r => r.UserId == me).Select(r => r.TaskId);
        var participating = db.TaskParticipants.Where(p => p.UserId == me).Select(p => p.TaskId);
        var c = await q.GroupBy(_ => 1).Select(g => new
        {
            Mine = g.Count(t => t.AssigneeId == me),
            Created = g.Count(t => t.CreatedById == me),
            Review = g.Count(t => t.Status == TaskStatuses.InReview && reviewing.Contains(t.Id)),
            MyItems = g.Count(t => t.WorkItemId != null && myItems.Contains(t.WorkItemId.Value)),
            Participating = g.Count(t => participating.Contains(t.Id)),
            Overdue = g.Count(t => TaskStatuses.Active.Contains(t.Status) && t.DueDate != null && t.DueDate < today
                                   && (t.AssigneeId == me || t.CreatedById == me || (t.WorkItemId != null && myItems.Contains(t.WorkItemId.Value)))),
            Unassigned = g.Count(t => t.AssigneeId == null && TaskStatuses.Open.Contains(t.Status)
                                      && (canAssign || t.CreatedById == me || (t.WorkItemId != null && owned.Contains(t.WorkItemId.Value)))),
            Scheduled = g.Count(t => t.Status == TaskStatuses.Scheduled),
            All = g.Count(),
        }).FirstOrDefaultAsync(ct);
        var showUnassigned = canAssign || await owned.AnyAsync(ct);
        var showScheduled = canAssign || Viewer.Has(Permissions.Tasks.Create);
        var showAll = Viewer.Has(Permissions.Tasks.ReadAll);
        if (c is null)
            return new TaskCounts(0, 0, 0, 0, 0, 0, showUnassigned ? 0 : null, showScheduled ? 0 : null, showAll ? 0 : null);
        return new TaskCounts(c.Mine, c.Created, c.Review, c.MyItems, c.Participating, c.Overdue,
            showUnassigned ? c.Unassigned : null, showScheduled ? c.Scheduled : null, showAll ? c.All : null);
    }

    // ── board ──

    public async Task<Result<TaskBoard>> BoardAsync(TaskBoardQuery query, CancellationToken ct = default)
    {
        ReadTimeout();
        var today = await calendar.TodayAsync(ct);
        var settings = await settingsStore.GetAsync(ct);
        var baseQ = Filter(access.Visible(db.Tasks.AsNoTracking(), Viewer).Where(t => t.ArchivedAtUtc == null), query.Q, query.Priority,
            query.TypeId, null, query.AssigneeId, query.WorkItemId, query.Scope);
        var q = baseQ is null ? null : Scope(baseQ, query.Scope, today);
        if (q is null) return TaskErrors.NotAllowed;

        var per = Math.Clamp(query.PerColumn, 10, 100);
        var doneSince = today.AddDays(-settings.BoardDoneDays);
        var doneSinceUtc = DateTime.SpecifyKind(doneSince.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        var statuses = TaskStatuses.Board.Where(s => s != TaskStatuses.OnHold || query.ShowOnHold).ToList();
        if (query.Column is { } only)
        {
            if (!statuses.Contains(only)) return TaskErrors.NotAllowed;
            statuses = [only];
        }

        // All column totals in one scan (perf review 2026-12-15), then one page of cards per column.
        var totals = await q.Where(t => statuses.Contains(t.Status) && (t.Status != TaskStatuses.Done || t.CompletedAtUtc >= doneSinceUtc))
            .GroupBy(t => t.Status).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var columns = new List<(string Status, int Total, List<Row> Rows)>();
        foreach (var status in statuses)
        {
            var col = q.Where(t => t.Status == status);
            if (status == TaskStatuses.Done) col = col.Where(t => t.CompletedAtUtc >= doneSinceUtc);
            var total = totals.GetValueOrDefault(status);
            var ordered = status == TaskStatuses.Done
                ? col.OrderByDescending(t => t.CompletedAtUtc).ThenBy(t => t.Id)
                : col.OrderBy(t => t.Priority == Priorities.Urgent ? 0 : t.Priority == Priorities.High ? 1 : t.Priority == Priorities.Medium ? 2 : 3)
                    .ThenBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenBy(t => t.Id);
            var after = query.Column == status ? Math.Max(0, query.After) : 0;
            var rows = await ordered.Skip(after).Take(per).Select(RowProjection(db)).ToListAsync(ct);
            columns.Add((status, total, rows));
        }

        var all = columns.SelectMany(c => c.Rows).ToList();
        var items = await ItemsAsync(all.Select(r => r.WorkItemId), ct);
        var refs = await People.RefsAsync(db, all.Where(r => r.AssigneeId != null).Select(r => r.AssigneeId!.Value), ct);
        var facts = await FactsAsync(all, items, ct);
        var counts = await CardCountsAsync([.. all.Select(r => r.Id)], ct);
        return new TaskBoard([.. columns.Select(c => new BoardColumn(c.Status, c.Total, [.. c.Rows.Select(r =>
        {
            var allowed = TaskPolicy.AllowedActions(facts[r.Id], Viewer);
            var (comments, files) = counts.GetValueOrDefault(r.Id);
            return new TaskCard(r.Id, r.Reference, r.Title, r.Version, r.Status, r.Priority, r.Complexity, Ref(items, r.WorkItemId),
                r.AssigneeId is { } a ? refs.GetValueOrDefault(a) : null, r.RequiresReview, r.DueDate, Overdue(r.Status, r.DueDate, today),
                new ChecklistProgress(r.ChecklistDone, r.ChecklistTotal), r.OpenSubtasks, comments, files, r.SeriesId is not null,
                r.ParentId is not null, TaskPolicy.AllowedMoves(r.Status, allowed));
        })], (query.Column == c.Status ? Math.Max(0, query.After) : 0) + c.Rows.Count < c.Total,
            c.Status == TaskStatuses.Done ? doneSince : null))]);
    }

    private async Task<Dictionary<Guid, (int Comments, int Files)>> CardCountsAsync(List<Guid> ids, CancellationToken ct)
    {
        var comments = await db.TaskComments.AsNoTracking().Where(c => ids.Contains(c.TaskId) && c.DeletedAtUtc == null)
            .GroupBy(c => c.TaskId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        var files = await db.TaskAttachments.AsNoTracking().Where(a => ids.Contains(a.TaskId) && a.RemovedAtUtc == null)
            .GroupBy(a => a.TaskId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        var c = comments.ToDictionary(x => x.Key, x => x.N);
        var f = files.ToDictionary(x => x.Key, x => x.N);
        return ids.Distinct().ToDictionary(i => i, i => (c.GetValueOrDefault(i), f.GetValueOrDefault(i)));
    }

    /// <summary>Policy facts for many tasks in a few queries (board cards).</summary>
    private async Task<Dictionary<Guid, TaskFacts>> FactsAsync(IReadOnlyList<Row> rows, IReadOnlyDictionary<Guid, ItemInfo> items, CancellationToken ct)
    {
        var me = Me;
        var ids = rows.Select(r => r.Id).ToList();
        var itemIds = items.Keys.ToList();
        var onItems = await db.WorkItemPeople.AsNoTracking().Where(p => p.UserId == me && itemIds.Contains(p.WorkItemId))
            .Select(p => p.WorkItemId).ToListAsync(ct);
        var participating = await db.TaskParticipants.AsNoTracking().Where(p => p.UserId == me && ids.Contains(p.TaskId))
            .Select(p => p.TaskId).ToListAsync(ct);
        var reviewing = await db.TaskReviewers.AsNoTracking().Where(p => p.UserId == me && ids.Contains(p.TaskId))
            .Select(p => p.TaskId).ToListAsync(ct);
        var seriesIds = rows.Where(r => r.SeriesId is not null).Select(r => r.SeriesId!.Value).Distinct().ToList();
        var activeSeries = await db.TaskSeries.AsNoTracking().Where(s => seriesIds.Contains(s.Id) && s.Active).Select(s => s.Id).ToListAsync(ct);
        var delegated = (await Routings.TaskDelegation.DelegatedToAsync(db, ids, me, ct)).ToHashSet();
        var settings = await itemSettings.GetAsync(ct);
        return rows.ToDictionary(r => r.Id, r =>
        {
            var item = r.WorkItemId is { } wi ? items.GetValueOrDefault(wi) : null;
            return new TaskFacts(r.Status, r.ArchivedAtUtc is not null || item?.Archived == true, r.WorkItemId is null, r.ParentId is not null,
                r.SeriesId is { } s && activeSeries.Contains(s), r.CreatedById, r.AssigneeId, item?.OwnerId,
                r.WorkItemId is { } w && onItems.Contains(w), participating.Contains(r.Id),
                r.Status == TaskStatuses.InReview && reviewing.Contains(r.Id), r.RequiresReview, settings.AttachmentsEnabled,
                item is not null && WorkItemStatuses.IsFinished(item.Status), delegated.Contains(r.Id));
        });
    }

    // ── one task ──

    public async Task<Result<TaskDetail>> GetAsync(string reference, CancellationToken ct = default)
    {
        ReadTimeout();
        var key = (reference ?? string.Empty).Trim().ToUpperInvariant();
        var task = await access.Visible(db.Tasks.AsNoTracking(), Viewer)
            .Include(t => t.Checklist).Include(t => t.Participants).Include(t => t.Reviewers).AsSplitQuery()
            .FirstOrDefaultAsync(t => t.Reference == key, ct);
        if (task is null) return TaskErrors.NotFound;

        var today = await calendar.TodayAsync(ct);
        var row = await db.Tasks.AsNoTracking().Where(t => t.Id == task.Id).Select(RowProjection(db)).FirstAsync(ct);
        var items = await ItemsAsync([task.WorkItemId], ct);
        var facts = (await FactsAsync([row], items, ct))[task.Id];
        var itemSettingsRow = await itemSettings.GetAsync(ct);

        var ids = new List<Guid?> { task.AssigneeId, task.AssignedById, task.ReviewerId, task.ReviewedById, task.CreatedById, task.ArchivedById };
        ids.AddRange(task.Participants.Select(p => (Guid?)p.UserId));
        ids.AddRange(task.Reviewers.Select(r => (Guid?)r.UserId));
        ids.AddRange(task.Checklist.Select(c => c.DoneById));
        var refs = await People.RefsAsync(db, ids.Where(i => i is not null).Select(i => i!.Value), ct);
        UserReference? P(Guid? id) => id is { } x ? refs.GetValueOrDefault(x) : null;

        TaskRef? parent = null;
        if (task.ParentId is { } pid)
            parent = await db.Tasks.AsNoTracking().Where(t => t.Id == pid).Select(t => new TaskRef(t.Id, t.Reference, t.Title, t.Status)).FirstOrDefaultAsync(ct);
        SeriesInfo? series = null;
        if (task.SeriesId is { } sid)
            series = await db.TaskSeries.AsNoTracking().Where(s => s.Id == sid)
                .Select(s => new SeriesInfo(s.Id, s.Frequency, s.DayValue, s.NextDueDate, s.EndsOn, s.Active, s.StoppedReason)).FirstOrDefaultAsync(ct);
        var subtaskRows = await access.Visible(db.Tasks.AsNoTracking(), Viewer).Where(t => t.ParentId == task.Id).OrderBy(t => t.ReferenceNumber).Select(RowProjection(db)).ToListAsync(ct);
        var subtasks = await ToListItemsAsync(subtaskRows, today, ct);
        var counts = (await CardCountsAsync([task.Id], ct))[task.Id];

        var warnings = new List<string>();
        if (task.AssigneeId is { } a && (await availability.GetUnavailableAsync([a], ct)).ContainsKey(a)) warnings.Add("assignee_not_available");
        var item = task.WorkItemId is { } wid ? items.GetValueOrDefault(wid) : null;
        if (item is not null && task.DueDate is { } due && due > item.DueDate) warnings.Add("due_after_work_item_due");
        if (task.Status == TaskStatuses.InReview && task.Reviewers.Count == 0) warnings.Add("no_reviewer");

        var allowed = Viewer.Has(Permissions.Tasks.Read) ? TaskPolicy.AllowedActions(facts, Viewer).ToList() : [];
        if (task.IsScheduled && !TaskPolicy.CanSeeScheduled(facts, Viewer)) return TaskErrors.NotFound;

        TaskSourceReport? source = null;
        if (task.SourceReportId is { } srid && Viewer.Has(Permissions.Reports.Read))
        {
            var recId = task.SourceRecommendationId;
            source = await reports.Visible(db.Reports.AsNoTracking(), Viewer).Where(r => r.Id == srid)
                .Select(r => new TaskSourceReport(r.Id, r.Reference, r.Title,
                    db.ReportRecommendations.Where(x => x.Id == recId).Select(x => (int?)x.Position).FirstOrDefault()))
                .FirstOrDefaultAsync(ct);
        }

        var letter = task.SourceCorrespondenceId is { } letterId
            ? await correspondence.Visible(db.Letters.AsNoTracking(), Viewer).Where(l => l.Id == letterId)
                .Select(l => new TaskSourceCorrespondence(l.Id, l.Reference, l.Subject)).FirstOrDefaultAsync(ct)
            : null;

        if (item is not null && item.Confidentiality != Confidentiality.Internal)
        {
            var fullAccess = !facts.ViewerOnItem;   // FA4
            await audit.LogAsync(AuditAction.TaskConfidentialViewed, AuditOutcome.Success, TaskTexts.EntityName, task.Id.ToString(),
                $"Opened {item.Confidentiality} task {task.Reference}{(fullAccess ? " with full access" : "")}.",
                newValues: new { task.Reference, FullAccess = fullAccess }, ct: ct);
        }
        var settings = itemSettingsRow;
        return new TaskDetail(task.Id, task.Reference, task.Title, task.Description, task.Status, task.Priority, task.Complexity,
            (await TypesAsync([task.TypeId], ct))[task.TypeId], Ref(items, task.WorkItemId), item?.Confidentiality ?? Confidentiality.Internal,
            parent, P(task.AssigneeId), P(task.AssignedById), P(task.ReviewerId),
            [.. task.Reviewers.Select(r => P(r.UserId)).Where(r => r is not null).Select(r => r!)], P(task.ReviewedById), task.RequiresReview,
            task.ReworkCount, [.. task.Participants.Select(p => P(p.UserId)).Where(r => r is not null).Select(r => r!)],
            task.StartDate, task.DueDate, task.OriginalDueDate, task.IsOverdue(today), task.EstimatedHours, task.ActualHours, task.StatusReason,
            task.CompletedAtUtc, refs[task.CreatedById], task.CreatedAtUtc, task.UpdatedAtUtc,
            [.. task.Checklist.OrderBy(c => c.Position).Select(c => new ChecklistItemDto(c.Id, c.Position, c.Text, c.IsDone, P(c.DoneById), c.DoneAtUtc))],
            subtasks, series, task.ReleaseAtUtc, task.ReleasedAtUtc, counts.Files, counts.Comments,
            task.ArchivedAtUtc is { } at
                ? new TaskArchiveInfo(at, P(task.ArchivedById), task.ArchiveReason, task.DeleteAvailableFrom(settings.DeleteAfterArchiveDays)!.Value,
                    await documents.CountAsync(DocumentLinkKinds.Task, task.Id, ct))
                : null,
            allowed, warnings, task.Version) { SourceReport = source, SourceCorrespondence = letter };
    }

    private async Task<bool> CanSeeAsync(Guid id, CancellationToken ct) =>
        await access.Visible(db.Tasks.AsNoTracking(), Viewer).AnyAsync(t => t.Id == id, ct);

    public async Task<Result<IReadOnlyList<TaskListItem>>> SubtasksAsync(Guid id, CancellationToken ct = default)
    {
        if (!await CanSeeAsync(id, ct)) return TaskErrors.NotFound;
        var today = await calendar.TodayAsync(ct);
        var rows = await access.Visible(db.Tasks.AsNoTracking(), Viewer).Where(t => t.ParentId == id).OrderBy(t => t.ReferenceNumber)
            .Select(RowProjection(db)).ToListAsync(ct);
        return Result.Success(await ToListItemsAsync(rows, today, ct));
    }

    public async Task<Result<PagedResult<ActivityItem>>> ActivityAsync(Guid id, int page, int pageSize, CancellationToken ct = default)
    {
        if (!await CanSeeAsync(id, ct)) return TaskErrors.NotFound;
        (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, 100));
        var q = db.TaskActivities.AsNoTracking().Where(a => a.TaskId == id);
        var hidden = await documents.HiddenRowsAsync(q.Where(a => a.Kind == TaskActivityKinds.DocumentAdded).Select(a => new Documents.DocumentAddedRow(a.Id, a.Data)), ct);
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

    public async Task<Result<PagedResult<UpdateItem>>> UpdatesAsync(Guid id, int page, int pageSize, CancellationToken ct = default)
    {
        if (!await CanSeeAsync(id, ct)) return TaskErrors.NotFound;
        (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, 100));
        var q = db.TaskUpdates.AsNoTracking().Where(u => u.TaskId == id);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(u => u.CreatedAtUtc).ThenByDescending(u => u.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var refs = await People.RefsAsync(db, rows.Select(r => r.AuthorId), ct);
        return new PagedResult<UpdateItem>([.. rows.Select(r => new UpdateItem(r.Id, r.Kind, r.Body, refs.GetValueOrDefault(r.AuthorId), r.CreatedAtUtc))],
            page, pageSize, total);
    }

    public async Task<Result<PagedResult<CommentItem>>> CommentsAsync(Guid id, int page, int pageSize, CancellationToken ct = default)
    {
        var task = await access.Visible(db.Tasks.AsNoTracking(), Viewer).Where(t => t.Id == id)
            .Select(t => new { t.Status, t.ArchivedAtUtc, t.WorkItemId }).FirstOrDefaultAsync(ct);
        if (task is null) return TaskErrors.NotFound;
        var itemArchived = task.WorkItemId is { } wi && await db.WorkItems.AnyAsync(w => w.Id == wi && w.ArchivedAtUtc != null, ct);
        (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, 200));
        var q = db.TaskComments.AsNoTracking().Where(c => c.TaskId == id);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderBy(c => c.CreatedAtUtc).ThenBy(c => c.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var refs = await People.RefsAsync(db, rows.SelectMany(r => r.MentionedUserIds.Append(r.AuthorId)), ct);
        var writable = task.ArchivedAtUtc is null && !itemArchived && task.Status != TaskStatuses.Cancelled;
        return new PagedResult<CommentItem>([.. rows.Select(c =>
        {
            var mine = c.AuthorId == Me && !c.IsDeleted && writable;
            return new CommentItem(c.Id, refs.GetValueOrDefault(c.AuthorId), c.Body,
                [.. c.MentionedUserIds.Where(refs.ContainsKey).Select(m => refs[m])], c.CreatedAtUtc, c.EditedAtUtc, c.IsDeleted, mine, mine);
        })], page, pageSize, total);
    }

    public async Task<Result<IReadOnlyList<PersonOption>>> MentionableAsync(Guid id, string? q, CancellationToken ct = default)
    {
        if (!await CanSeeAsync(id, ct)) return TaskErrors.NotFound;
        var restricted = await db.Tasks.Where(t => t.Id == id && db.WorkItems.Any(w => w.Id == t.WorkItemId && w.Confidentiality != Confidentiality.Internal))
            .Select(t => new { t.WorkItemId, ReportId = (Guid?)null }).FirstOrDefaultAsync(ct);
        // Restricted: its people, who may not hold the permission. Internal: whoever may read the module.
        var candidates = restricted is { } r
            ? await people.SearchAsync(q, null, await holders.RestrictedAudienceAsync(r.WorkItemId, r.ReportId, ct), 100, ct)
            : await people.SearchAsync(q, Permissions.Tasks.Read, null, 100, ct);
        var seers = await access.WhoCanSeeAsync(id, candidates.Select(c => c.User.Id), ct);
        return Result.Success<IReadOnlyList<PersonOption>>([.. candidates.Where(c => seers.Contains(c.User.Id) && c.User.Id != Me).Take(20)]);
    }

    public async Task<Result<TaskReviewersDto>> ReviewersAsync(Guid id, CancellationToken ct = default)
    {
        var task = await access.Visible(db.Tasks.AsNoTracking(), Viewer).FirstOrDefaultAsync(t => t.Id == id, ct);
        if (task is null) return TaskErrors.NotFound;
        var items = await ItemsAsync([task.WorkItemId], ct);
        var row = await db.Tasks.AsNoTracking().Where(t => t.Id == id).Select(RowProjection(db)).FirstAsync(ct);
        var facts = (await FactsAsync([row], items, ct))[id];
        if (!(TaskPolicy.IsAssignee(facts, Viewer) || TaskPolicy.IsManager(facts, Viewer))) return TaskErrors.NotAllowed;

        IReadOnlyList<PersonOption> automatic = [];
        if (task.WorkItemId is { } wi)
        {
            var onItem = await db.WorkItemPeople.AsNoTracking().Where(p => p.WorkItemId == wi).Select(p => p.UserId).ToListAsync(ct);
            var supervisors = await holders.ActiveAmongAsync(Permissions.Reviews.Perform, onItem, ct);
            supervisors.Remove(task.AssigneeId ?? Guid.Empty);
            automatic = supervisors.Count == 0 ? [] : await people.SearchAsync(null, null, [.. supervisors], 200, ct);
        }
        var candidates = await people.SearchAsync(null, Permissions.Reviews.Perform, null, 200, ct);
        var seers = await access.WhoCanSeeAsync(id, candidates.Select(c => c.User.Id), ct);
        var item = task.WorkItemId is { } w2 ? items.GetValueOrDefault(w2) : null;
        // On restricted items people not on the item may still be picked; T4 adds them on confirm.
        var allowed = candidates.Where(c => c.User.Id != task.AssigneeId
                                            && (seers.Contains(c.User.Id) || (item is not null && item.Confidentiality != Confidentiality.Internal))).ToList();
        return new TaskReviewersDto(automatic, allowed);
    }

    public async Task<Result<IReadOnlyList<TaskListItem>>> ForWorkItemAsync(Guid workItemId, IReadOnlyList<string>? status, CancellationToken ct = default)
    {
        if (!await itemAccess.Visible(db.WorkItems.AsNoTracking(), Viewer).AnyAsync(w => w.Id == workItemId, ct))
            return WorkItemErrors.NotFound;
        var today = await calendar.TodayAsync(ct);
        var q = access.Visible(db.Tasks.AsNoTracking(), Viewer).Where(t => t.WorkItemId == workItemId && t.ParentId == null);
        if (status is { Count: > 0 }) q = q.Where(t => status.Contains(t.Status));
        var rows = await q.OrderBy(t => t.Status == TaskStatuses.Cancelled).ThenBy(t => t.Status == TaskStatuses.Done)
            .ThenBy(t => t.DueDate == null).ThenBy(t => t.DueDate).ThenBy(t => t.ReferenceNumber).Take(500).Select(RowProjection(db)).ToListAsync(ct);
        return Result.Success(await ToListItemsAsync(rows, today, ct));
    }

    public async Task<WorkItemTaskCounts> WorkItemCountsAsync(Guid workItemId, CancellationToken ct = default)
    {
        var today = await calendar.TodayAsync(ct);
        var c = await access.Visible(db.Tasks.AsNoTracking(), Viewer).Where(t => t.WorkItemId == workItemId).GroupBy(_ => 1).Select(g => new
        {
            Open = g.Count(t => TaskStatuses.Open.Contains(t.Status)),
            Overdue = g.Count(t => TaskStatuses.Active.Contains(t.Status) && t.DueDate != null && t.DueDate < today),
            Done = g.Count(t => t.Status == TaskStatuses.Done),
            Total = g.Count(),
        }).FirstOrDefaultAsync(ct);
        return c is null ? new WorkItemTaskCounts(0, 0, 0, 0) : new WorkItemTaskCounts(c.Open, c.Overdue, c.Done, c.Total);
    }

    public async Task<Result<IReadOnlyList<UserReference>>> RaisePreviewAsync(Guid workItemId, string level, CancellationToken ct = default)
    {
        var item = await itemAccess.Visible(db.WorkItems.AsNoTracking().Include(w => w.People), Viewer).FirstOrDefaultAsync(w => w.Id == workItemId, ct);
        if (item is null) return WorkItemErrors.NotFound;
        // Only people who may change the level see who would be added (the list can name people on scheduled tasks, 09 SC3).
        if (item.OwnerId != Me && !Viewer.Manages) return WorkItemErrors.NotOwner;
        if (Confidentiality.Level(level) <= Confidentiality.Level(item.Confidentiality)) return Result.Success<IReadOnlyList<UserReference>>([]);
        var ids = new List<Guid>();
        foreach (var hook in hooks)
            ids.AddRange(await hook.PeopleToAddOnRaiseAsync(item, level, ct));
        return Result.Success(await TaskItemMembership.RefsAsync(db, [.. ids.Distinct()], ct));
    }

    // ── shared projection ──

    internal sealed record Row(
        Guid Id, string Reference, string Title, string Status, string Priority, string Complexity, Guid TypeId, Guid? WorkItemId,
        Guid? AssigneeId, Guid? ReviewerId, bool RequiresReview, DateOnly StartDate, DateOnly? DueDate, DateTime? CompletedAtUtc,
        Guid? ParentId, int OpenSubtasks, int ChecklistDone, int ChecklistTotal, Guid? SeriesId, DateTime? ReleaseAtUtc,
        DateTime? ArchivedAtUtc, Guid CreatedById, uint Version);

    internal static Expression<Func<WorkTask, Row>> RowProjection(ApplicationDbContext db) => t => new Row(
        t.Id, t.Reference, t.Title, t.Status, t.Priority, t.Complexity, t.TypeId, t.WorkItemId, t.AssigneeId, t.ReviewerId,
        t.RequiresReview, t.StartDate, t.DueDate, t.CompletedAtUtc, t.ParentId,
        db.Tasks.Count(s => s.ParentId == t.Id && TaskStatuses.Open.Contains(s.Status)),
        t.Checklist.Count(c => c.IsDone), t.Checklist.Count(), t.SeriesId, t.ReleaseAtUtc, t.ArchivedAtUtc, t.CreatedById, t.Version);

    internal sealed record ItemInfo(Guid Id, string Reference, string Title, string Confidentiality, string Status, Guid OwnerId, bool Archived, DateOnly DueDate);

    private async Task<Dictionary<Guid, ItemInfo>> ItemsAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        if (list.Count == 0) return [];
        return await db.WorkItems.AsNoTracking().Where(w => list.Contains(w.Id))
            .Select(w => new ItemInfo(w.Id, w.Reference, w.Title, w.Confidentiality, w.Status, w.OwnerId, w.ArchivedAtUtc != null, w.DueDate))
            .ToDictionaryAsync(w => w.Id, ct);
    }

    private static WorkItemRef? Ref(IReadOnlyDictionary<Guid, ItemInfo> items, Guid? id) =>
        id is { } x && items.TryGetValue(x, out var i) ? new WorkItemRef(i.Id, i.Reference, i.Title, i.Confidentiality, i.Status) : null;

    private static bool Overdue(string status, DateOnly? due, DateOnly today) => TaskStatuses.IsActive(status) && due is { } d && d < today;

    private async Task<IReadOnlyList<TaskListItem>> ToListItemsAsync(IReadOnlyList<Row> rows, DateOnly today, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var items = await ItemsAsync(rows.Select(r => r.WorkItemId), ct);
        var types = await TypesAsync(rows.Select(r => r.TypeId), ct);
        var refs = await People.RefsAsync(db, rows.SelectMany(r => new[] { r.AssigneeId, r.ReviewerId }).Where(i => i is not null).Select(i => i!.Value), ct);
        UserReference? P(Guid? id) => id is { } x ? refs.GetValueOrDefault(x) : null;
        return [.. rows.Select(r => new TaskListItem(r.Id, r.Reference, r.Title, r.Status, r.Priority, r.Complexity, types[r.TypeId],
            Ref(items, r.WorkItemId), r.WorkItemId is { } w && items.TryGetValue(w, out var i) ? i.Confidentiality : Confidentiality.Internal,
            P(r.AssigneeId), P(r.ReviewerId), r.RequiresReview, r.StartDate, r.DueDate, Overdue(r.Status, r.DueDate, today), r.CompletedAtUtc,
            r.ParentId is not null, r.OpenSubtasks, new ChecklistProgress(r.ChecklistDone, r.ChecklistTotal), r.SeriesId is not null,
            r.Status == TaskStatuses.Scheduled ? r.ReleaseAtUtc : null, r.ArchivedAtUtc is not null, r.Version))];
    }

    private async Task<Dictionary<Guid, CategoryRef>> TypesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        var map = await db.LookupItems.AsNoTracking().Where(l => list.Contains(l.Id))
            .Select(l => new CategoryRef(l.Id, l.Code, l.NameEn, l.NameAr, l.Color, l.IsActive)).ToDictionaryAsync(l => l.Id, ct);
        foreach (var id in list.Where(i => !map.ContainsKey(i)))
            map[id] = new CategoryRef(id, "unknown", "Unknown", "غير معروف", null, false);
        return map;
    }

    private void ReadTimeout() => db.Database.SetCommandTimeout(5);
}

/// <summary>Task settings (03-design §16): <c>configuration.manage</c>.</summary>
internal sealed class TaskSettingsService(
    ApplicationDbContext db, ICurrentUser currentUser, TaskSettingsStore store, IAuditService audit, TimeProvider time) : ITaskSettingsService
{
    public async Task<TaskSettingsDto> GetAsync(CancellationToken ct = default)
    {
        var s = await db.TaskSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == TaskSettings.SingletonId, ct) ?? TaskSettings.Default();
        UserReference? by = null;
        if (s.UpdatedById is { } id)
            by = (await People.RefsAsync(db, [id], ct)).GetValueOrDefault(id);
        return new TaskSettingsDto(s.DueSoonWorkingDays, s.BoardDoneDays, s.RecurrenceLeadDays, s.DefaultRequiresReview, s.UpdatedAtUtc, by);
    }

    public async Task<Result<TaskSettingsDto>> UpdateAsync(UpdateTaskSettingsRequest r, CancellationToken ct = default)
    {
        if (!TaskSettings.InRange(r.DueSoonWorkingDays, r.BoardDoneDays, r.RecurrenceLeadDays))
            return TaskErrors.SettingsInvalid;
        var row = await db.TaskSettings.FirstOrDefaultAsync(x => x.Id == TaskSettings.SingletonId, ct);
        if (row is null)
        {
            row = TaskSettings.Default();
            db.TaskSettings.Add(row);
        }
        var before = await GetAsync(ct);
        row.Update(r.DueSoonWorkingDays, r.BoardDoneDays, r.RecurrenceLeadDays, r.DefaultRequiresReview, currentUser.UserId, time.GetUtcNow().UtcDateTime);
        await audit.LogAsync(AuditAction.TaskSettingsChanged, AuditOutcome.Success, "TaskSettings", "1", "Changed task settings.",
            oldValues: before with { UpdatedBy = null, UpdatedAt = null }, newValues: r, ct: ct);
        store.Invalidate();
        return await GetAsync(ct);
    }
}
