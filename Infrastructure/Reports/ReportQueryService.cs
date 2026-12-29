using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Reports;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Reports;

/// <summary>Read helpers shared by the report write and read services.</summary>
internal static class ReportReads
{
    /// <summary>Recommendations with their follow-up task; a task the viewer can't see shows its reference only.</summary>
    public static async Task<IReadOnlyList<RecommendationDto>> RecommendationsAsync(ApplicationDbContext db, ITaskAccess taskAccess,
        WorkItemViewer viewer, IReadOnlyList<ReportRecommendation> recs, CancellationToken ct)
    {
        if (recs.Count == 0) return [];
        var taskIds = recs.Where(r => r.FollowUpTaskId is not null).Select(r => r.FollowUpTaskId!.Value).Distinct().ToList();
        var tasks = taskIds.Count == 0 ? [] : await db.Tasks.AsNoTracking().Where(t => taskIds.Contains(t.Id))
            .Select(t => new { t.Id, t.Reference, t.Title, t.Status, t.AssigneeId }).ToDictionaryAsync(t => t.Id, ct);
        var visible = taskIds.Count == 0 ? [] : (await taskAccess.Visible(db.Tasks.AsNoTracking(), viewer).Where(t => taskIds.Contains(t.Id))
            .Select(t => t.Id).ToListAsync(ct)).ToHashSet();
        var refs = await People.RefsAsync(db, tasks.Values.Where(t => t.AssigneeId is not null && visible.Contains(t.Id)).Select(t => t.AssigneeId!.Value), ct);
        return [.. recs.Select(r =>
        {
            ReportFollowUp? follow = null;
            if (r.FollowUpTaskId is { } tid && tasks.TryGetValue(tid, out var t))
            {
                var seen = visible.Contains(tid);
                follow = new ReportFollowUp(t.Id, t.Reference, seen ? t.Title : null, t.Status,
                    seen && t.AssigneeId is { } a ? refs.GetValueOrDefault(a) : null, seen);
            }
            return new RecommendationDto(r.Id, r.Position, r.Text, r.FirstVersion, r.LastVersion, follow);
        })];
    }

    /// <summary>Follow-up progress per report: done tasks / linked tasks that are not cancelled.</summary>
    public static async Task<Dictionary<Guid, FollowUpProgress>> ProgressAsync(ApplicationDbContext db, IReadOnlyCollection<Guid> reportIds, CancellationToken ct)
    {
        if (reportIds.Count == 0) return [];
        var rows = await (from r in db.ReportRecommendations.AsNoTracking()
                          join t in db.Tasks.AsNoTracking() on r.FollowUpTaskId equals t.Id
                          where reportIds.Contains(r.ReportId) && t.Status != TaskStatuses.Cancelled
                          group t by r.ReportId into g
                          select new { Id = g.Key, Done = g.Count(x => x.Status == TaskStatuses.Done), Total = g.Count() }).ToListAsync(ct);
        return rows.ToDictionary(x => x.Id, x => new FollowUpProgress(x.Done, x.Total));
    }

    public static IReadOnlyList<LabeledOption> Labels(IEnumerable<LabeledValue> v) => [.. v.Select(x => new LabeledOption(x.Key, x.NameEn, x.NameAr))];
}

/// <summary>Report reads (05-api, 09 §5). Every query starts from <see cref="IReportAccess.Visible"/>.</summary>
internal sealed class ReportQueryService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess itemAccess,
    PermissionHolders holders,
    IReportAccess access,
    ITaskAccess taskAccess,
    IPeopleQueryService people,
    WorkItemSettingsStore itemSettings,
    ReportSettingsStore settingsStore,
    AppCalendar calendar,
    IAuditService audit,
    Documents.DocumentRecordHooks documents) : IReportQueryService
{
    private Guid Me => currentUser.UserId;
    private WorkItemViewer Viewer => itemAccess.CurrentViewer;

    private sealed record Row(
        Guid Id, string Reference, string Title, Guid ReportTypeId, string Status, int VersionNumber, int? ApprovedVersion, string EffectiveLevel,
        Guid AuthorId, Guid? WorkItemId, DateOnly? DueDate, short? CurrentStep, DateOnly? IssuedOn, DateTime? ArchivedAtUtc, DateTime CreatedAtUtc,
        DateTime? UpdatedAtUtc);

    // ── meta ──

    public async Task<ReportMeta> MetaAsync(CancellationToken ct = default)
    {
        var settings = await settingsStore.GetAsync(ct);
        var types = await db.LookupItems.AsNoTracking().Where(l => l.ListKey == LookupLists.ReportTypes && l.IsActive)
            .OrderBy(l => l.SortOrder).ThenBy(l => l.NameEn)
            .Select(l => new CategoryRef(l.Id, l.Code, l.NameEn, l.NameAr, l.Color, l.IsActive)).ToListAsync(ct);
        var templates = await db.ReportTemplates.AsNoTracking().Include(t => t.Sections).Include(t => t.Steps).AsSplitQuery()
            .Where(t => t.IsActive).OrderBy(t => t.NameEn).ToListAsync(ct);
        var allTypes = await ReportTemplateService.TypesAsync(db, templates.Select(t => t.ReportTypeId), ct);
        var stepRefs = await ReportTemplateService.StepRefsAsync(db, templates.SelectMany(t => t.Steps), ct);
        var v = Viewer;
        return new ReportMeta(ReportReads.Labels(ReportStatuses.All), ReportReads.Labels(Confidentiality.All),
            [.. ReportStandardSections.All.Select(p => new LabeledOption(p.Key, p.TitleEn, p.TitleAr))],
            [.. templates.Select(t => new ReportTemplateOption(t.Id, t.NameEn, t.NameAr, t.Description, allTypes[t.ReportTypeId],
                ReportTemplateService.Sections(t), ReportTemplateService.Steps(t, stepRefs), t.RequiredAttachments))],
            types, await calendar.TodayAsync(ct), v.Has(Permissions.Reports.Create), v.Has(Permissions.Reports.Manage),
            v.Has(Permissions.Reports.Issue), v.Has(Permissions.Reports.Archive), v.Has(Permissions.Reports.Delete),
            v.Has(Permissions.ReportTemplates.Manage), ReportLimits.MaxContributors, ReportLimits.MaxRecommendations, ReportLimits.MaxSections,
            ReportLimits.MaxSteps, settings.MaxAttachmentsPerReport);
    }

    // ── list ──

    private IQueryable<Report> Base(bool includeArchived)
    {
        var q = access.Visible(db.Reports.AsNoTracking(), Viewer);
        return includeArchived ? q : q.Where(r => r.ArchivedAtUtc == null);
    }

    private IQueryable<Report> Mine(IQueryable<Report> q)
    {
        var me = Me;
        var writing = db.ReportPeople.Where(p => p.UserId == me && p.Role == ReportPersonRoles.Contributor).Select(p => p.ReportId);
        return q.Where(r => r.AuthorId == me || writing.Contains(r.Id));
    }

    private IQueryable<Report> Decide(IQueryable<Report> q)
    {
        var me = Me;
        return q.Where(r => r.Status == ReportStatuses.InApproval
                            && db.ReportApprovalSteps.Any(s => s.ReportId == r.Id && s.Position == r.CurrentStep && s.ApproverId == me));
    }

    private static IQueryable<Report> Approved(IQueryable<Report> q) =>
        q.Where(r => r.Status == ReportStatuses.Approved || r.Status == ReportStatuses.Issued || r.ApprovedVersion != null);

    public async Task<Result<PagedResult<ReportListItem>>> ListAsync(ReportListQuery query, CancellationToken ct = default)
    {
        if (query.Tab is not null && !ReportTabs.IsValid(query.Tab)) return Error.BadRequest("Report.TabInvalid", "Choose mine, decide, all or approved.");
        if (query.Status?.Any(s => !ReportStatuses.IsValid(s)) == true) return Error.BadRequest("Report.StatusInvalid", "Unknown status.");
        db.Database.SetCommandTimeout(5);
        var q = Base(query.IncludeArchived);
        q = query.Tab switch
        {
            ReportTabs.Mine => Mine(q),
            ReportTabs.Decide => Decide(q),
            ReportTabs.Approved => Approved(q),
            _ => q,
        };
        if (query.Status is { Count: > 0 } statuses) q = q.Where(r => statuses.Contains(r.Status));
        if (query.TypeId is { } type) q = q.Where(r => r.ReportTypeId == type);
        if (query.WorkItemId is { } wi) q = q.Where(r => r.WorkItemId == wi);
        if (query.AuthorId is { } author) q = q.Where(r => r.AuthorId == author);
        if (query.From is { } from)
        {
            var f = DateTime.SpecifyKind(from.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
            q = q.Where(r => r.CreatedAtUtc >= f);
        }
        if (query.To is { } to)
        {
            var t = DateTime.SpecifyKind(to.AddDays(1).ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
            q = q.Where(r => r.CreatedAtUtc < t);
        }
        if (!string.IsNullOrWhiteSpace(query.Q))
        {
            var term = query.Q.Trim();
            if (term.Length > 100) term = term[..100];
            var like = "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            q = q.Where(r => EF.Functions.ILike(r.Title, like) || EF.Functions.ILike(r.Reference, like));
        }
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.PageSize, 1, 100);
        var total = await q.CountAsync(ct);
        IOrderedQueryable<Report> sorted = query.Sort switch
        {
            "due" => q.OrderBy(r => r.DueDate == null).ThenBy(r => r.DueDate).ThenByDescending(r => r.Id),
            "reference" => q.OrderByDescending(r => r.ReferenceYear).ThenByDescending(r => r.ReferenceNumber),
            "created" => q.OrderByDescending(r => r.CreatedAtUtc).ThenByDescending(r => r.Id),
            _ => q.OrderByDescending(r => r.UpdatedAtUtc ?? r.CreatedAtUtc).ThenByDescending(r => r.Id),
        };
        var rows = await Project(sorted.Skip((page - 1) * size).Take(size)).ToListAsync(ct);
        return new PagedResult<ReportListItem>(await ToListItemsAsync(rows, ct), page, size, total);
    }

    public async Task<ReportCounts> CountsAsync(CancellationToken ct = default)
    {
        var q = Base(false);
        return new ReportCounts(await Mine(q).CountAsync(ct), await Decide(q).CountAsync(ct), await q.CountAsync(ct), await Approved(q).CountAsync(ct));
    }

    public async Task<Result<IReadOnlyList<ReportListItem>>> ForWorkItemAsync(Guid workItemId, CancellationToken ct = default)
    {
        if (!await itemAccess.Visible(db.WorkItems.AsNoTracking(), Viewer).AnyAsync(w => w.Id == workItemId, ct)) return ReportErrors.WorkItemNotFound;
        var rows = await Project(Base(true).Where(r => r.WorkItemId == workItemId).OrderByDescending(r => r.CreatedAtUtc).Take(100)).ToListAsync(ct);
        return Result.Success(await ToListItemsAsync(rows, ct));
    }

    public async Task<Result<IReadOnlyList<ReportListItem>>> ForTaskAsync(Guid taskId, CancellationToken ct = default)
    {
        if (!await taskAccess.Visible(db.Tasks.AsNoTracking(), Viewer).AnyAsync(t => t.Id == taskId, ct)) return ReportErrors.TaskNotFound;
        var rows = await Project(Base(true).Where(r => r.TaskId == taskId).OrderByDescending(r => r.CreatedAtUtc).Take(100)).ToListAsync(ct);
        return Result.Success(await ToListItemsAsync(rows, ct));
    }

    private static IQueryable<Row> Project(IQueryable<Report> q) => q.Select(r => new Row(r.Id, r.Reference, r.Title, r.ReportTypeId, r.Status,
        r.VersionNumber, r.ApprovedVersion, r.EffectiveLevel, r.AuthorId, r.WorkItemId, r.DueDate, r.CurrentStep, r.IssuedOn, r.ArchivedAtUtc,
        r.CreatedAtUtc, r.UpdatedAtUtc));

    private async Task<IReadOnlyList<ReportListItem>> ToListItemsAsync(IReadOnlyList<Row> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var today = await calendar.TodayAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var types = await ReportTemplateService.TypesAsync(db, rows.Select(r => r.ReportTypeId), ct);
        var items = await ItemsAsync(rows.Select(r => r.WorkItemId), ct);
        var steps = await db.ReportApprovalSteps.AsNoTracking().Where(s => ids.Contains(s.ReportId))
            .Select(s => new { s.ReportId, s.Position, s.NameEn, s.NameAr, s.ApproverId }).ToListAsync(ct);
        var byReport = steps.GroupBy(s => s.ReportId).ToDictionary(g => g.Key, g => g.OrderBy(s => s.Position).ToList());
        var progress = await ReportReads.ProgressAsync(db, ids, ct);
        var personIds = rows.Select(r => r.AuthorId).Concat(steps.Where(s => s.ApproverId is not null).Select(s => s.ApproverId!.Value));
        var refs = await People.RefsAsync(db, personIds, ct);
        return [.. rows.Select(r =>
        {
            ReportStepRef? current = null;
            UserReference? waiting = null;
            if (r.CurrentStep is { } p && byReport.TryGetValue(r.Id, out var list) && list.FirstOrDefault(s => s.Position == p) is { } s)
            {
                current = new ReportStepRef(p, list.Count, s.NameEn, s.NameAr);
                waiting = s.ApproverId is { } a ? refs.GetValueOrDefault(a) : null;
            }
            return new ReportListItem(r.Id, r.Reference, r.Title, types[r.ReportTypeId], r.Status, r.VersionNumber, r.ApprovedVersion,
                r.EffectiveLevel, refs.GetValueOrDefault(r.AuthorId), Ref(items, r.WorkItemId), r.DueDate, Overdue(r.Status, r.DueDate, today), current,
                waiting, progress.GetValueOrDefault(r.Id) ?? new FollowUpProgress(0, 0), r.IssuedOn, r.ArchivedAtUtc is not null, r.CreatedAtUtc,
                r.UpdatedAtUtc);
        })];
    }

    private static bool Overdue(string status, DateOnly? due, DateOnly today) => ReportStatuses.IsOpen(status) && due is { } d && d < today;

    private async Task<Dictionary<Guid, WorkItemRef>> ItemsAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        if (list.Count == 0) return [];
        return await db.WorkItems.AsNoTracking().Where(w => list.Contains(w.Id))
            .Select(w => new WorkItemRef(w.Id, w.Reference, w.Title, w.Confidentiality, w.Status)).ToDictionaryAsync(w => w.Id, ct);
    }

    private static WorkItemRef? Ref(IReadOnlyDictionary<Guid, WorkItemRef> items, Guid? id) => id is { } x ? items.GetValueOrDefault(x) : null;

    // ── detail ──

    /// <summary>Writers, reports.manage holders and the approvers of an open round see the revision draft; others see the version in force (Q14).</summary>
    private bool SeesDraft(Report report) =>
        report.IsWriter(Me) || Viewer.Has(Permissions.Reports.Manage)
        || (report.Status == ReportStatuses.InApproval && report.ApprovalSteps.Any(s => s.ApproverId == Me));

    public async Task<Result<ReportDetail>> GetAsync(string reference, CancellationToken ct = default)
    {
        var key = reference.Trim().ToUpperInvariant();
        var report = await access.Visible(db.Reports.AsNoTracking(), Viewer).Include(r => r.People).Include(r => r.Sections)
            .Include(r => r.Recommendations).Include(r => r.ApprovalSteps).AsSplitQuery().FirstOrDefaultAsync(r => r.Reference == key, ct);
        if (report is null) return ReportErrors.NotFound;
        var today = await calendar.TodayAsync(ct);
        var item = report.WorkItemId is { } wi
            ? await db.WorkItems.AsNoTracking().Where(w => w.Id == wi)
                .Select(w => new { Ref = new WorkItemRef(w.Id, w.Reference, w.Title, w.Confidentiality, w.Status), w.OwnerId, Archived = w.ArchivedAtUtc != null })
                .FirstOrDefaultAsync(ct)
            : null;
        TaskRef? task = null;
        if (report.TaskId is { } tid)
            task = await taskAccess.Visible(db.Tasks.AsNoTracking(), Viewer).Where(t => t.Id == tid)
                .Select(t => new TaskRef(t.Id, t.Reference, t.Title, t.Status)).FirstOrDefaultAsync(ct);
        var facts = new ReportFacts(report.Status, report.IsArchived, report.IsRevision, report.HasSteps, report.IsAuthor(Me), report.IsContributor(Me),
            report.IsCurrentApprover(Me), item?.OwnerId == Me, item?.Archived == true, item is not null && WorkItemStatuses.IsFinished(item.Ref.Status));

        var template = report.TemplateId is { } tmpl
            ? await db.ReportTemplates.AsNoTracking().Where(t => t.Id == tmpl).Select(t => new { t.NameEn, t.NameAr, t.RequiredAttachments }).FirstOrDefaultAsync(ct)
            : null;
        var types = await ReportTemplateService.TypesAsync(db, [report.ReportTypeId], ct);
        var roleIds = report.ApprovalSteps.Where(s => s.RoleId is not null).Select(s => s.RoleId!.Value).ToList();
        var roles = await db.Roles.AsNoTracking().Where(r => roleIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => new LabeledOption(r.Name ?? "", r.NameEn, r.NameAr), ct);
        var personIds = report.People.Select(p => p.UserId)
            .Concat(report.ApprovalSteps.SelectMany(s => new[] { s.UserId, s.ApproverId }).Where(x => x is not null).Select(x => x!.Value))
            .Concat(report.Sections.Where(s => s.UpdatedById is not null).Select(s => s.UpdatedById!.Value))
            .Concat(new[] { report.IssuedById, report.ArchivedById }.Where(x => x is not null).Select(x => x!.Value));
        var refs = await People.RefsAsync(db, personIds, ct);
        UserReference? P(Guid? id) => id is { } x ? refs.GetValueOrDefault(x) : null;

        // Q14: non-editors of a revision draft keep reading the version in force.
        var showSnapshot = report.IsRevision && !SeesDraft(report);
        ReportSnapshot? snapshot = null;
        if (showSnapshot)
        {
            var json = await db.ReportVersions.AsNoTracking().Where(v => v.ReportId == report.Id && v.VersionNumber == report.ApprovedVersion)
                .Select(v => v.Snapshot).FirstOrDefaultAsync(ct);
            snapshot = json is null ? null : ReportSnapshots.Parse(json);
            showSnapshot = snapshot is not null;
        }
        var guidance = report.Sections.ToDictionary(s => s.Key, s => s);
        IReadOnlyList<ReportSectionDto> sections = snapshot is not null
            ? [.. snapshot.Sections.Select(s => new ReportSectionDto(s.Key, s.TitleEn, s.TitleAr, s.Kind, guidance.GetValueOrDefault(s.Key)?.IsRequired ?? false,
                null, s.Body, 0, null, null))]
            : [.. report.Sections.OrderBy(s => s.Position).Select(s => new ReportSectionDto(s.Key, s.TitleEn, s.TitleAr, s.Kind, s.IsRequired, s.Guidance,
                s.Body, s.Version, P(s.UpdatedById), s.UpdatedAtUtc))];
        IReadOnlyList<RecommendationDto> recommendations;
        if (snapshot is not null)
        {
            var byId = report.Recommendations.ToDictionary(r => r.Id);
            var live = await ReportReads.RecommendationsAsync(db, taskAccess, Viewer,
                [.. snapshot.Recommendations.Where(x => byId.ContainsKey(x.Id)).Select(x => byId[x.Id])], ct);
            var follow = live.ToDictionary(x => x.Id, x => x.FollowUp);
            recommendations = [.. snapshot.Recommendations.OrderBy(x => x.Number).Select(x =>
                new RecommendationDto(x.Id, x.Number, x.Text, byId.GetValueOrDefault(x.Id)?.FirstVersion ?? report.ApprovedVersion!.Value, null,
                    follow.GetValueOrDefault(x.Id)))];
        }
        else
            recommendations = await ReportReads.RecommendationsAsync(db, taskAccess, Viewer, report.LiveRecommendations(), ct);
        var shown = recommendations.Select(r => r.Id).ToHashSet();
        var earlier = await ReportReads.RecommendationsAsync(db, taskAccess, Viewer,
            [.. report.Recommendations.Where(r => r.Position is null && !shown.Contains(r.Id)).OrderBy(r => r.FirstVersion)], ct);

        var steps = report.ApprovalSteps.OrderBy(s => s.Position).Select(s => new ReportStepDto(s.Position, s.NameEn, s.NameAr,
            s.RoleId is { } rid ? roles.GetValueOrDefault(rid) : null, P(s.UserId), P(s.ApproverId), StepState(report, s.Position))).ToList();
        var current = report.Current is { } c ? new ReportStepRef(c.Position, steps.Count, c.NameEn, c.NameAr) : null;
        string? lastReturn = null;
        if (report.Status == ReportStatuses.Draft && report.ReturnsCount > 0 && !showSnapshot)
            lastReturn = await db.ReportApprovalHistory.AsNoTracking()
                .Where(h => h.ReportId == report.Id && h.VersionNumber == report.VersionNumber && h.Action == ReportApprovalActions.Returned)
                .OrderByDescending(h => h.OccurredAtUtc).Select(h => h.Note).FirstOrDefaultAsync(ct);
        var progress = (await ReportReads.ProgressAsync(db, [report.Id], ct)).GetValueOrDefault(report.Id) ?? new FollowUpProgress(0, 0);
        var attachments = await db.ReportAttachments.CountAsync(a => a.ReportId == report.Id && a.RemovedAtUtc == null, ct);
        var comments = await db.ReportComments.CountAsync(x => x.ReportId == report.Id && x.DeletedAtUtc == null, ct);
        ReportArchiveInfo? archive = null;
        if (report.ArchivedAtUtc is { } at)
        {
            var settings = await itemSettings.GetAsync(ct);
            archive = new ReportArchiveInfo(at, P(report.ArchivedById), report.ArchiveReason, report.DeleteAvailableFrom(settings.DeleteAfterArchiveDays)!.Value);
        }

        if (report.EffectiveLevel != Confidentiality.Internal)
        {
            // FA4: the manager opened a report they are not assigned to.
            var fullAccess = Viewer.FullAccess && !await access.Visible(db.Reports.AsNoTracking(), Viewer.AsAssigned()).AnyAsync(x => x.Id == report.Id, ct);
            await audit.LogAsync(AuditAction.ReportConfidentialViewed, AuditOutcome.Success, ReportTexts.EntityName, report.Id.ToString(),
                $"Opened {report.EffectiveLevel} report {report.Reference}{(fullAccess ? " with full access" : "")}.",
                newValues: new { report.Reference, FullAccess = fullAccess }, ct: ct);
        }
        return new ReportDetail(report.Id, report.Reference, snapshot?.Title ?? report.Title, snapshot is not null ? snapshot.AddressedTo : report.AddressedTo,
            types[snapshot?.ReportTypeId ?? report.ReportTypeId] , report.TemplateId, template?.NameEn, template?.NameAr, report.TemplateVersion,
            item?.Ref, task, report.Level, report.EffectiveLevel, item?.Ref.Confidentiality, report.Status, report.VersionNumber, report.Round,
            report.ReturnsCount, report.ApprovedVersion, showSnapshot ? report.ApprovedVersion!.Value : report.VersionNumber, report.IsRevision,
            report.DueDate, Overdue(report.Status, report.DueDate, today), report.IssuedOn, P(report.IssuedById),
            showSnapshot ? null : report.StatusReason, P(report.AuthorId),
            [.. report.Contributors().Select(u => refs.GetValueOrDefault(u)).OfType<UserReference>()],
            [.. report.Readers().Select(u => refs.GetValueOrDefault(u)).OfType<UserReference>()],
            steps, current, lastReturn, sections, recommendations, earlier, progress, template?.RequiredAttachments ?? [], attachments, comments,
            showSnapshot && Viewer.Has(Permissions.Reports.Read)
                ? [ReportActions.Print, .. ReportPolicy.AllowedActions(facts, Viewer).Where(a => a is ReportActions.Comment or ReportActions.AddDocument)]
                : Viewer.Has(Permissions.Reports.Read) ? ReportPolicy.AllowedActions(facts, Viewer) : [],
            archive, report.CreatedAtUtc, report.UpdatedAtUtc, report.Version);
    }

    private static string? StepState(Report report, short position) => report.Status switch
    {
        ReportStatuses.InApproval => position < report.CurrentStep ? "approved" : position == report.CurrentStep ? "current" : "waiting",
        ReportStatuses.Approved or ReportStatuses.Issued => "approved",
        _ => null,
    };

    // ── versions and history ──

    private async Task<Report?> VisibleAsync(Guid id, CancellationToken ct) =>
        await access.Visible(db.Reports.AsNoTracking(), Viewer).Include(r => r.People).Include(r => r.ApprovalSteps).AsSplitQuery()
            .FirstOrDefaultAsync(r => r.Id == id, ct);

    public async Task<Result<IReadOnlyList<ReportVersionItem>>> VersionsAsync(Guid id, CancellationToken ct = default)
    {
        var report = await VisibleAsync(id, ct);
        if (report is null) return ReportErrors.NotFound;
        var draft = SeesDraft(report);
        var rows = await db.ReportVersions.AsNoTracking().Where(v => v.ReportId == id && (draft || v.ApprovedAtUtc != null))
            .OrderByDescending(v => v.VersionNumber).ToListAsync(ct);
        var refs = await People.RefsAsync(db, rows.SelectMany(v => new[] { (Guid?)v.SubmittedById, v.ApprovedById }).Where(x => x is not null).Select(x => x!.Value), ct);
        return Result.Success<IReadOnlyList<ReportVersionItem>>([.. rows.Select(v => ToItem(v, refs))]);
    }

    public async Task<Result<ReportVersionDetail>> VersionAsync(Guid id, int version, CancellationToken ct = default)
    {
        var report = await VisibleAsync(id, ct);
        if (report is null) return ReportErrors.NotFound;
        var row = await db.ReportVersions.AsNoTracking().FirstOrDefaultAsync(v => v.ReportId == id && v.VersionNumber == version, ct);
        if (row is null || (row.ApprovedAtUtc is null && !SeesDraft(report))) return ReportErrors.VersionNotFound;
        var refs = await People.RefsAsync(db, new[] { (Guid?)row.SubmittedById, row.ApprovedById }.Where(x => x is not null).Select(x => x!.Value), ct);
        return new ReportVersionDetail(ToItem(row, refs), ReportSnapshots.Parse(row.Snapshot));
    }

    private static ReportVersionItem ToItem(ReportVersion v, IReadOnlyDictionary<Guid, UserReference> refs) => new(v.VersionNumber, v.Status,
        v.RevisionReason, v.Rounds, v.Returns, v.SubmittedAtUtc, refs.GetValueOrDefault(v.SubmittedById),
        v.ApprovedAtUtc, v.ApprovedById is { } a ? refs.GetValueOrDefault(a) : null, v.IssuedOn);

    public async Task<Result<IReadOnlyList<ApprovalHistoryItem>>> HistoryAsync(Guid id, CancellationToken ct = default)
    {
        var report = await VisibleAsync(id, ct);
        if (report is null) return ReportErrors.NotFound;
        var rows = await db.ReportApprovalHistory.AsNoTracking().Where(h => h.ReportId == id).OrderBy(h => h.OccurredAtUtc).ThenBy(h => h.Id).ToListAsync(ct);
        var refs = await People.RefsAsync(db, rows.SelectMany(h => new[] { (Guid?)h.ActorId, h.ApproverId }).Where(x => x is not null).Select(x => x!.Value), ct);
        var steps = report.ApprovalSteps.ToDictionary(s => s.Position);
        return Result.Success<IReadOnlyList<ApprovalHistoryItem>>([.. rows.Select(h =>
        {
            var step = h.Position is { } p ? steps.GetValueOrDefault(p) : null;
            return new ApprovalHistoryItem(h.Id, h.VersionNumber, h.Position, step?.NameEn, step?.NameAr, h.Action, refs.GetValueOrDefault(h.ActorId),
                h.ApproverId is { } a ? refs.GetValueOrDefault(a) : null, h.Note, h.OccurredAtUtc);
        })]);
    }

    public async Task<Result<PagedResult<ActivityItem>>> ActivityAsync(Guid id, int page, int pageSize, CancellationToken ct = default)
    {
        if (!await access.Visible(db.Reports.AsNoTracking(), Viewer).AnyAsync(r => r.Id == id, ct)) return ReportErrors.NotFound;
        (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, 100));
        var q = db.ReportActivities.AsNoTracking().Where(a => a.ReportId == id);
        var hidden = await documents.HiddenRowsAsync(q.Where(a => a.Kind == ReportActivityKinds.DocumentAdded).Select(a => new Documents.DocumentAddedRow(a.Id, a.Data)), ct);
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

    public async Task<Result<PagedResult<CommentItem>>> CommentsAsync(Guid id, int page, int pageSize, CancellationToken ct = default)
    {
        var report = await access.Visible(db.Reports.AsNoTracking(), Viewer).Where(r => r.Id == id)
            .Select(r => new { r.Status, r.ArchivedAtUtc, r.WorkItemId }).FirstOrDefaultAsync(ct);
        if (report is null) return ReportErrors.NotFound;
        var itemArchived = report.WorkItemId is { } wi && await db.WorkItems.AnyAsync(w => w.Id == wi && w.ArchivedAtUtc != null, ct);
        (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, 200));
        var q = db.ReportComments.AsNoTracking().Where(c => c.ReportId == id);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderBy(c => c.CreatedAtUtc).ThenBy(c => c.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var refs = await People.RefsAsync(db, rows.SelectMany(r => r.MentionedUserIds.Append(r.AuthorId)), ct);
        var writable = report.ArchivedAtUtc is null && !itemArchived && report.Status != ReportStatuses.Cancelled;
        return new PagedResult<CommentItem>([.. rows.Select(c =>
        {
            var mine = c.AuthorId == Me && !c.IsDeleted && writable;
            return new CommentItem(c.Id, refs.GetValueOrDefault(c.AuthorId), c.Body,
                [.. c.MentionedUserIds.Where(refs.ContainsKey).Select(m => refs[m])], c.CreatedAtUtc, c.EditedAtUtc, c.IsDeleted, mine, mine);
        })], page, pageSize, total);
    }

    public async Task<Result<IReadOnlyList<PersonOption>>> MentionableAsync(Guid id, string? q, CancellationToken ct = default)
    {
        if (!await access.Visible(db.Reports.AsNoTracking(), Viewer).AnyAsync(r => r.Id == id, ct)) return ReportErrors.NotFound;
        var restricted = await db.Reports.Where(x => x.Id == id && x.EffectiveLevel != Confidentiality.Internal)
            .Select(x => new { x.WorkItemId, ReportId = (Guid?)x.Id }).FirstOrDefaultAsync(ct);
        // Restricted: its people, who may not hold the permission. Internal: whoever may read the module.
        var candidates = restricted is { } r
            ? await people.SearchAsync(q, null, await holders.RestrictedAudienceAsync(r.WorkItemId, r.ReportId, ct), 100, ct)
            : await people.SearchAsync(q, Permissions.Reports.Read, null, 100, ct);
        var seers = await access.WhoCanSeeAsync(id, candidates.Select(c => c.User.Id), ct);
        return Result.Success<IReadOnlyList<PersonOption>>([.. candidates.Where(c => seers.Contains(c.User.Id) && c.User.Id != Me).Take(20)]);
    }
}
