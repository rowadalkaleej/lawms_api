using Application.Abstractions.Authentication;
using Application.Abstractions.Files;
using Application.Abstractions.Notifications;
using Application.DTOs.Admin;
using Application.DTOs.Reports;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.Tasks;
using Infrastructure.WorkItems;

namespace Infrastructure.Reports;

/// <summary>
/// Report writes (feature 09, 03-design §5–§11, 09). Order in every command: change → activity → publish → track → audit last
/// (<see cref="IAuditService.LogAsync"/> saves). Commands that may add people to a work item (RP14 / F06 T4) run in a transaction,
/// because that step audits (and so saves) first. A stale <c>version</c> gives 409. Audit rows never hold section text.
/// </summary>
internal sealed partial class ReportService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess itemAccess,
    IReportAccess access,
    ITaskAccess taskAccess,
    ITaskService tasks,
    IRoutingService routings,
    PermissionHolders holders,
    IPeopleQueryService people,
    ReportReferenceGenerator references,
    ReportSettingsStore settingsStore,
    WorkItemSettingsStore itemSettings,
    AppCalendar calendar,
    WorkingTimeStore workingTime,
    TaskItemMembership membership,
    IKpiRecorder kpis,
    INotificationPublisher publisher,
    IPendingActionTracker tracker,
    IAuditService audit,
    IPasswordConfirmation passwords,
    IEnumerable<IDeleteGuard> deleteGuards,
    Documents.DocumentRecordHooks documents,
    Documents.DocumentSends documentSends,
    IAttachmentFileStore files,
    ILogger<ReportService> logger,
    TimeProvider time) : IReportService
{
    private Guid Me => currentUser.UserId;
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private WorkItemViewer Viewer => itemAccess.CurrentViewer;

    /// <summary>A report loaded for a write (tracked, with its rows) and its work item (tracked, with people).</summary>
    private sealed record Loaded(Report Report, WorkItem? Item, ReportFacts Facts);

    // ── create (03-design §9, RP2, RP6) ──

    public async Task<Result<CreateReportResponse>> CreateAsync(CreateReportRequest r, CancellationToken ct = default)
    {
        if (!Viewer.Has(Permissions.Reports.Create)) return ReportErrors.NotAllowed;
        if (!ValidText(r.Title, ReportLimits.TitleMin, ReportLimits.TitleMax)) return ReportErrors.TitleInvalid;
        if (r.AddressedTo is { } to && to.Trim().Length > ReportLimits.AddressedToMax) return Error.BadRequest("Report.AddressedToInvalid", "Addressed to can be at most 200 characters.");
        var level = r.Level ?? Confidentiality.Internal;
        if (!Confidentiality.IsValid(level)) return ReportErrors.LevelInvalid;
        var today = await calendar.TodayAsync(ct);
        if (r.DueDate is { } due && due < today) return ReportErrors.DueInPast;

        var template = await db.ReportTemplates.AsNoTracking().Include(t => t.Sections).Include(t => t.Steps).AsSplitQuery()
            .FirstOrDefaultAsync(t => t.Id == r.TemplateId, ct);
        if (template is null) return ReportErrors.TemplateNotFound;
        if (!template.IsActive) return ReportErrors.TemplateInactive;

        // the record: a task links its item too (task detail "Prepare as report")
        var workItemId = r.WorkItemId;
        if (r.TaskId is { } taskId)
        {
            var task = await taskAccess.Visible(db.Tasks.AsNoTracking(), Viewer).Where(t => t.Id == taskId)
                .Select(t => new { t.WorkItemId }).FirstOrDefaultAsync(ct);
            if (task is null) return ReportErrors.TaskNotFound;
            if (workItemId is not null && task.WorkItemId != workItemId) return ReportErrors.TaskNotFound;
            workItemId = task.WorkItemId;
        }
        WorkItem? item = null;
        if (workItemId is { } itemId)
        {
            item = await itemAccess.Visible(db.WorkItems.Include(w => w.People), Viewer).FirstOrDefaultAsync(w => w.Id == itemId, ct);
            if (item is null) return ReportErrors.WorkItemNotFound;
            if (item.IsArchived || WorkItemStatuses.IsFinished(item.Status)) return ReportErrors.WorkItemNotOpen;
        }
        // Q6: never less strict than the item.
        if (item is not null && Confidentiality.Level(level) < Confidentiality.Level(item.Confidentiality)) return ReportErrors.LevelLower;

        var contributors = (r.ContributorIds ?? []).Distinct().Where(c => c != Me).ToList();
        if (contributors.Count > ReportLimits.MaxContributors) return ReportErrors.PeopleInvalid;
        if (contributors.Count > 0 && (await holders.ActiveAmongAsync(Permissions.Reports.Read, contributors, ct)).Count != contributors.Count)
            return ReportErrors.PeopleInvalid;
        // RR1, RR2: a restricted report names its people now, and being named is enough to read it.
        var restricted = level != Confidentiality.Internal;
        var readers = (r.ReaderIds ?? []).Distinct().Where(u => u != Me && !contributors.Contains(u)).ToList();
        if (readers.Count > ReportLimits.MaxReaders || (await holders.AssignableAmongAsync(Permissions.Reports.Read, restricted, readers, ct)).Count != readers.Count)
            return ReportErrors.PeopleInvalid;
        if (restricted && !r.OnlyMe && contributors.Count + readers.Count == 0 && item?.People.Any(p => p.UserId != Me) != true)
            return ReportErrors.PeopleRequired;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var number = await references.NextAsync(today.Year, ct);
        var reference = Report.FormatReference(today.Year, number);
        var added = await EnsureOnItemAsync(item, [Me, .. contributors, .. readers], r.ConfirmAddToWorkItem, reference, ct);
        if (added.IsFailure) return added.Error;

        var report = Report.Create(today.Year, number, new ReportDraft(r.Title, r.AddressedTo, template.ReportTypeId, template.Id,
            template.TemplateVersion, workItemId, r.TaskId, Me, level, level, r.DueDate,
            [.. template.Sections.OrderBy(s => s.Position).Select(s => s.ToSpec())],
            [.. template.Steps.OrderBy(s => s.Position).Select(s => s.ToSpec())], contributors), Me, Now);
        report.SyncEffectiveLevel(item?.Confidentiality);
        report.AddReaders(readers, Me, Now);
        db.Reports.Add(report);
        Activity(report, ReportActivityKinds.Created, new { template = template.NameEn, templateAr = template.NameAr, level });
        if (contributors.Count > 0)
            Notify(report, NotificationTypes.ReportContributorAdded, contributors);
        NotifyReaders(report, readers);

        await audit.LogAsync(AuditAction.ReportCreated, AuditOutcome.Success, ReportTexts.EntityName, report.Id.ToString(),
            $"Created report {report.Reference}.", newValues: new
            {
                report.Reference, Template = template.Id, template.TemplateVersion, report.WorkItemId, report.TaskId, report.Level,
                report.EffectiveLevel, report.DueDate, Contributors = contributors.Count, Readers = readers.Count, Steps = template.Steps.Count, AddedToWorkItem = added.Value,
            }, ct: ct);
        await tx.CommitAsync(ct);
        return new CreateReportResponse(report.Id, report.Reference, report.Version, await TaskItemMembership.RefsAsync(db, added.Value, ct));
    }

    // ── content (03-design §8, Q17) ──

    public async Task<Result<ReportVersionResponse>> UpdateAsync(Guid id, UpdateReportRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Title, ReportLimits.TitleMin, ReportLimits.TitleMax)) return ReportErrors.TitleInvalid;
        if (r.AddressedTo is { } to && to.Trim().Length > ReportLimits.AddressedToMax) return Error.BadRequest("Report.AddressedToInvalid", "Addressed to can be at most 200 characters.");
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanEdit(l.Facts, Viewer)) return Denied(l);
        if (r.Version != l.Report.Version) return ReportErrors.Concurrency;
        var report = l.Report;
        if (r.ReportTypeId != report.ReportTypeId && !await ReportTypeIsActiveAsync(r.ReportTypeId, ct)) return ReportErrors.TypeInactive;
        if (r.DueDate is { } due && due != report.DueDate && due < await calendar.TodayAsync(ct)) return ReportErrors.DueInPast;

        var changes = new List<object>();
        void Track(string name, object? old, object? @new) { if (!Equals(old, @new)) changes.Add(new { name, old, @new }); }
        var addressed = string.IsNullOrWhiteSpace(r.AddressedTo) ? null : r.AddressedTo.Trim();
        Track("title", report.Title, r.Title.Trim());
        Track("addressedTo", report.AddressedTo, addressed);
        Track("typeId", report.ReportTypeId, r.ReportTypeId);
        Track("dueDate", report.DueDate, r.DueDate);
        if (changes.Count == 0) return new ReportVersionResponse(report.Version, []);
        var oldTitle = report.Title;
        var updated = report.UpdateHeader(r.Title, r.AddressedTo, r.ReportTypeId, r.DueDate, Now);
        if (updated.IsFailure) return updated.Error;
        Activity(report, ReportActivityKinds.DetailsChanged, new { fields = changes });
        if (oldTitle != report.Title && report.EffectiveLevel == Confidentiality.Internal)
            await RetitlePendingAsync(report, ct);
        return await SaveAsync(l, () => audit.LogAsync(AuditAction.ReportUpdated, AuditOutcome.Success, ReportTexts.EntityName, report.Id.ToString(),
            $"Changed report {report.Reference}.", newValues: new { report.Reference, Fields = changes }, ct: ct));
    }

    /// <summary>Per-section save with the section's own version (Q17, V2): no lock; a conflict returns the other person's text.</summary>
    public async Task<Result<SectionSavedResponse>> SaveSectionAsync(Guid id, string key, SaveSectionRequest r, CancellationToken ct = default)
    {
        if (r.Body is { Length: > ReportLimits.SectionBodyMax }) return ReportErrors.SectionTooLong;
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanEdit(l.Facts, Viewer)) return Denied(l);
        var section = l.Report.Sections.FirstOrDefault(s => s.Key == key);
        if (section is null || section.Kind != ReportSectionKinds.Text) return ReportErrors.SectionNotFound;
        if (section.Version != r.Version) return await SectionConflictAsync(section, ct);
        if (l.Report.BodyLength() - (section.Body?.Length ?? 0) + (r.Body?.Length ?? 0) > ReportLimits.ReportBodyMax) return ReportErrors.ReportTooLong;
        if (string.Equals(section.Body ?? "", r.Body?.Trim() is { Length: > 0 } ? r.Body : "", StringComparison.Ordinal))
            return new SectionSavedResponse(section.Key, section.Version, section.UpdatedAtUtc ?? l.Report.CreatedAtUtc);

        db.Entry(section).Property(x => x.Version).OriginalValue = r.Version;
        section.Save(r.Body, Me, Now);
        // Folded: one row per person per section per 10 minutes (03-design §15).
        var since = Now.AddMinutes(-10);
        var recent = (await db.ReportActivities.Where(a => a.ReportId == id && a.Kind == ReportActivityKinds.SectionSaved && a.ActorId == Me
                && a.OccurredAtUtc >= since).OrderByDescending(a => a.OccurredAtUtc).Take(20).ToListAsync(ct))
            .FirstOrDefault(a => a.Data.Contains("\"" + key + "\"", StringComparison.Ordinal));
        if (recent is not null) recent.Refresh(Now);
        else Activity(l.Report, ReportActivityKinds.SectionSaved, new { key, titleEn = section.TitleEn, titleAr = section.TitleAr });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            var fresh = await db.ReportSections.AsNoTracking().FirstAsync(s => s.Id == section.Id, ct);
            return await SectionConflictAsync(fresh, ct);
        }
        return new SectionSavedResponse(section.Key, section.Version, section.UpdatedAtUtc!.Value);
    }

    public async Task<Result<RecommendationsResponse>> SaveRecommendationsAsync(Guid id, RecommendationsRequest r, CancellationToken ct = default)
    {
        var rows = (r.Items ?? []).Select(i => (i.Id, Text: i.Text?.Trim() ?? "")).ToList();
        if (rows.Count > ReportLimits.MaxRecommendations || rows.Any(x => x.Text.Length is 0 or > ReportLimits.RecommendationMax)
            || rows.Where(x => x.Id is not null).GroupBy(x => x.Id).Any(g => g.Count() > 1))
            return ReportErrors.RecommendationsInvalid;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanEdit(l.Facts, Viewer)) return Denied(l);
        if (r.Version != l.Report.Version) return ReportErrors.Concurrency;
        var before = l.Report.LiveRecommendations().Count;
        var saved = l.Report.ReplaceRecommendations(rows, Now);
        if (saved.IsFailure) return saved.Error;
        Activity(l.Report, ReportActivityKinds.RecommendationsSaved, new { before, after = rows.Count });
        var done = await CommitAsync(() => db.SaveChangesAsync(ct));
        if (done.IsFailure) return done.Error;
        return new RecommendationsResponse(l.Report.Version, await RecommendationDtosAsync(l.Report, true, ct));
    }

    // ── people (03-design §2, Q5, RP14) ──

    public async Task<Result<ReportVersionResponse>> SetPeopleAsync(Guid id, ReportPeopleRequest r, CancellationToken ct = default)
    {
        var contributors = (r.ContributorIds ?? []).Distinct().ToList();
        var readers = (r.ReaderIds ?? []).Distinct().Where(u => !contributors.Contains(u)).ToList();
        if (contributors.Count > ReportLimits.MaxContributors || readers.Count > ReportLimits.MaxReaders) return ReportErrors.PeopleInvalid;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanManagePeople(l.Facts, Viewer)) return Denied(l);
        if (r.Version != l.Report.Version) return ReportErrors.Concurrency;
        var report = l.Report;
        var everyone = contributors.Concat(readers).ToList();
        if (everyone.Contains(report.AuthorId)) return ReportErrors.PeopleInvalid;
        // Contributors write, so they need the permission. Readers of a restricted report only need to be named (RR2, RR3).
        if ((await holders.ActiveAmongAsync(Permissions.Reports.Read, contributors, ct)).Count != contributors.Count
            || (await holders.AssignableAmongAsync(Permissions.Reports.Read, report.EffectiveLevel != Confidentiality.Internal, readers, ct)).Count != readers.Count)
            return ReportErrors.PeopleInvalid;
        // RP8 / AP3: a waiting approver can't become a writer.
        if (report.Current?.ApproverId is { } waiting && contributors.Contains(waiting)) return ReportErrors.SelfDecision;

        var oldContributors = report.Contributors().ToHashSet();
        var oldReaders = report.Readers().ToHashSet();
        var newContributors = contributors.Where(c => !oldContributors.Contains(c)).ToList();
        var removed = oldContributors.Concat(oldReaders).Where(u => !everyone.Contains(u)).ToList();
        var added = await EnsureOnItemAsync(l.Item, contributors.Where(c => !oldContributors.Contains(c)), r.ConfirmAddToWorkItem, report.Reference, ct);
        if (added.IsFailure) return added.Error;
        var set = report.SetPeople(contributors, readers, Me, Now);
        if (set.IsFailure) return set.Error;
        Activity(report, ReportActivityKinds.PeopleChanged, new
        {
            added = everyone.Where(u => !oldContributors.Contains(u) && !oldReaders.Contains(u)), removed, contributors = contributors.Count, readers = readers.Count,
        });
        if (newContributors.Count > 0)
            Notify(report, NotificationTypes.ReportContributorAdded, newContributors);
        NotifyReaders(report, readers.Where(u => !oldReaders.Contains(u) && !oldContributors.Contains(u)));
        var saved = await CommitAsync(() => audit.LogAsync(AuditAction.ReportPeopleChanged, AuditOutcome.Success, ReportTexts.EntityName,
            report.Id.ToString(), $"Changed the people of report {report.Reference}.",
            newValues: new { report.Reference, Contributors = contributors, Readers = readers, Removed = removed, AddedToWorkItem = added.Value }, ct: ct));
        if (saved.IsFailure) return saved.Error;
        await documentSends.OnRecordAccessChangedAsync(DocumentLinkKinds.Report, report.Id, ct);
        await tx.CommitAsync(ct);
        return new ReportVersionResponse(report.Version, await TaskItemMembership.RefsAsync(db, added.Value, ct));
    }

    public async Task<Result<ReportVersionResponse>> ChangeAuthorAsync(Guid id, ChangeAuthorRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Reason, ReportLimits.ReasonMin, ReportLimits.ReasonMax)) return ReportErrors.ReasonRequired;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanChangeAuthor(l.Facts, Viewer)) return Denied(l);
        if (r.Version != l.Report.Version) return ReportErrors.Concurrency;
        var report = l.Report;
        if (!(await holders.ActiveAmongAsync(Permissions.Reports.Create, [r.UserId], ct)).Contains(r.UserId)) return ReportErrors.AuthorInvalid;
        var added = await EnsureOnItemAsync(l.Item, [r.UserId], r.ConfirmAddToWorkItem, report.Reference, ct);
        if (added.IsFailure) return added.Error;
        var saved = await MoveAuthorAsync(report, r.UserId, r.Reason!.Trim(), AuditAction.ReportAuthorChanged, added.Value, ct);
        if (saved.IsFailure) return saved.Error;
        await tx.CommitAsync(ct);
        return new ReportVersionResponse(report.Version, await TaskItemMembership.RefsAsync(db, added.Value, ct));
    }

    public async Task<Result> HandOverAsync(string reference, Guid newAuthorId, string reason, CancellationToken ct = default)
    {
        if (!Viewer.Has(Permissions.Reports.Manage) || newAuthorId == Me) return HandoverErrors.NotFound;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var report = await Handovers.LeftBehind.Reports(db).Include(x => x.People).Include(x => x.ApprovalSteps).AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Reference == reference, ct);
        if (report is null) return HandoverErrors.NotFound;
        // On a restricted work item nobody is added silently: the new author must be on it already.
        if (!(await holders.ActiveAmongAsync(Permissions.Reports.Create, [newAuthorId], ct)).Contains(newAuthorId)
            || (report.WorkItemId is { } itemId && await db.WorkItems.AnyAsync(w => w.Id == itemId && w.Confidentiality != Confidentiality.Internal
                && !w.People.Any(p => p.UserId == newAuthorId), ct)))
            return HandoverErrors.NewOwnerInvalid;
        var saved = await MoveAuthorAsync(report, newAuthorId, reason, AuditAction.RecordHandedOver, [], ct);
        if (saved.IsSuccess) await tx.CommitAsync(ct);
        return saved;
    }

    private async Task<Result> MoveAuthorAsync(Report report, Guid to, string reason, AuditAction action, IReadOnlyList<Guid> addedToItem, CancellationToken ct)
    {
        var old = report.AuthorId;
        var changed = report.ChangeAuthor(to, Me, Now);
        if (changed.IsFailure) return changed.Error;
        Activity(report, ReportActivityKinds.AuthorChanged, new { from = old, to, reason });
        await tracker.ResolveAllAsync(ReportPendingKinds.Revise, report.Id.ToString(), PendingActionOutcome.Reassigned, ct);
        if (report.Status == ReportStatuses.Draft && report.ReturnsCount > 0 && report.Round > 0)
            await OpenReviseAsync(report, ct);
        Notify(report, NotificationTypes.ReportAuthorChanged, [to], ("change", "added"));
        Notify(report, NotificationTypes.ReportAuthorChanged, [old], ("change", "removed"));
        return await CommitAsync(() => audit.LogAsync(action, AuditOutcome.Success, ReportTexts.EntityName,
            report.Id.ToString(), $"Changed the author of report {report.Reference}.",
            oldValues: new { Author = old }, newValues: new { report.Reference, Author = to, Reason = reason, AddedToWorkItem = addedToItem }, ct: ct));
    }

    /// <summary>Q6: raise only. The effective level follows (RP2); open pending titles drop the title when it is no longer internal.</summary>
    public async Task<Result<ReportVersionResponse>> RaiseLevelAsync(Guid id, ReportLevelRequest r, CancellationToken ct = default)
    {
        if (!Confidentiality.IsValid(r.Level)) return ReportErrors.LevelInvalid;
        if (!ValidText(r.Reason, ReportLimits.ReasonMin, ReportLimits.ReasonMax)) return ReportErrors.ReasonRequired;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanRaiseLevel(l.Facts, Viewer)) return Denied(l);
        if (r.Version != l.Report.Version) return ReportErrors.Concurrency;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var report = l.Report;
        var old = report.Level;
        // RR1: someone is named, is already on the report or its item, or "only me" is confirmed.
        var readers = (r.ReaderIds ?? []).Distinct().Where(u => !report.IsPerson(u)).ToList();
        if (report.Readers().Count() + readers.Count > ReportLimits.MaxReaders
            || (await holders.AssignableAmongAsync(Permissions.Reports.Read, true, readers, ct)).Count != readers.Count)
            return ReportErrors.PeopleInvalid;
        if (!r.OnlyMe && !report.People.Select(p => p.UserId).Concat(readers).Concat(l.Item?.People.Select(p => p.UserId) ?? []).Any(u => u != Me))
            return ReportErrors.PeopleRequired;
        var raised = report.RaiseLevel(r.Level, l.Item?.Confidentiality, Now);
        if (raised.IsFailure) return raised.Error;
        var added = await EnsureOnItemAsync(l.Item, readers, r.ConfirmAddToWorkItem, report.Reference, ct);
        if (added.IsFailure) return added.Error;
        report.AddReaders(readers, Me, Now);
        NotifyReaders(report, readers);
        var reason = r.Reason!.Trim();
        Activity(report, ReportActivityKinds.ConfidentialityChanged, new { from = old, to = report.Level, reason });
        await RetitlePendingAsync(report, ct);
        var saved = await SaveAsync(l, () => audit.LogAsync(AuditAction.ReportConfidentialityChanged, AuditOutcome.Success, ReportTexts.EntityName,
            report.Id.ToString(), $"Raised the confidentiality of report {report.Reference}.", oldValues: new { Level = old },
            newValues: new { report.Reference, report.Level, report.EffectiveLevel, Reason = reason, ReadersAdded = readers, AddedToWorkItem = added.Value }, ct: ct));
        if (saved.IsFailure) return saved;
        await documentSends.OnRecordAccessChangedAsync(DocumentLinkKinds.Report, report.Id, ct);
        await tx.CommitAsync(ct);
        return saved;
    }

    // ── comments (Q22) ──

    public async Task<Result<CommentItem>> AddCommentAsync(Guid id, CommentRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Body, 1, TaskLimits.CommentMax)) return Error.BadRequest("Report.CommentInvalid", "Write 1 to 4,000 characters.");
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanComment(l.Facts)) return Denied(l);
        var mentions = (r.MentionedUserIds ?? []).Distinct().Where(u => u != Me).ToList();
        if (mentions.Count > TaskLimits.MaxMentions || !await AllCanSeeAsync(id, mentions, ct)) return ReportErrors.MentionInvalid;
        var comment = ReportComment.Create(id, Me, r.Body, mentions, Now);
        db.ReportComments.Add(comment);
        Notify(l.Report, NotificationTypes.ReportMentioned, mentions);
        await db.SaveChangesAsync(ct);
        return await ToCommentAsync(comment, ct);
    }

    public async Task<Result<CommentItem>> EditCommentAsync(Guid id, Guid commentId, CommentRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Body, 1, TaskLimits.CommentMax)) return Error.BadRequest("Report.CommentInvalid", "Write 1 to 4,000 characters.");
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (l.Facts.IsArchived || l.Facts.ItemArchived) return ReportErrors.Archived;
        var comment = await db.ReportComments.FirstOrDefaultAsync(c => c.Id == commentId && c.ReportId == id, ct);
        if (comment is null) return ReportErrors.CommentNotFound;
        if (comment.AuthorId != Me || comment.IsDeleted) return ReportErrors.CommentNotEditable;
        var mentions = (r.MentionedUserIds ?? []).Distinct().Where(u => u != Me).ToList();
        if (mentions.Count > TaskLimits.MaxMentions || !await AllCanSeeAsync(id, mentions, ct)) return ReportErrors.MentionInvalid;
        var before = comment.MentionedUserIds.ToHashSet();
        comment.Edit(r.Body, mentions, Now);
        Notify(l.Report, NotificationTypes.ReportMentioned, [.. mentions.Where(m => !before.Contains(m))]);
        await db.SaveChangesAsync(ct);
        return await ToCommentAsync(comment, ct);
    }

    public async Task<Result> DeleteCommentAsync(Guid id, Guid commentId, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (l.Facts.IsArchived || l.Facts.ItemArchived) return ReportErrors.Archived;
        var comment = await db.ReportComments.FirstOrDefaultAsync(c => c.Id == commentId && c.ReportId == id, ct);
        if (comment is null) return ReportErrors.CommentNotFound;
        if (comment.AuthorId != Me || comment.IsDeleted) return ReportErrors.CommentNotEditable;
        comment.Delete(Now);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>Q25 / V5: the print page tells us a non-internal report was printed (audit ReportExported, kind print).</summary>
    public async Task<Result> LogPrintAsync(Guid id, int? version, CancellationToken ct = default)
    {
        var report = await access.Visible(db.Reports.AsNoTracking(), Viewer).Where(x => x.Id == id)
            .Select(x => new { x.Id, x.Reference, x.EffectiveLevel, x.VersionNumber }).FirstOrDefaultAsync(ct);
        if (report is null) return ReportErrors.NotFound;
        if (report.EffectiveLevel == Confidentiality.Internal) return Result.Success();
        db.ReportActivities.Add(ReportActivity.Create(id, ReportActivityKinds.Printed, Me, ReportTexts.Data(new { version = version ?? report.VersionNumber }), Now));
        await audit.LogAsync(AuditAction.ReportExported, AuditOutcome.Success, ReportTexts.EntityName, id.ToString(),
            $"Printed report {report.Reference}.", newValues: new { report.Reference, Kind = "print", Version = version ?? report.VersionNumber, report.EffectiveLevel }, ct: ct);
        return Result.Success();
    }

    // ── loading ──

    /// <summary>Loads the report (tracked, with people, sections, recommendations and steps) and its item; invisible = 404.</summary>
    private async Task<(Loaded? Loaded, Error? Error)> LoadAsync(Guid id, uint? version, CancellationToken ct)
    {
        if (!await access.Visible(db.Reports.AsNoTracking(), Viewer).AnyAsync(x => x.Id == id, ct))
            return (null, ReportErrors.NotFound);
        var report = await db.Reports.Include(x => x.People).Include(x => x.Sections).Include(x => x.Recommendations).Include(x => x.ApprovalSteps)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (report is null) return (null, ReportErrors.NotFound);
        WorkItem? item = null;
        if (report.WorkItemId is { } itemId)
            item = await db.WorkItems.Include(w => w.People).FirstOrDefaultAsync(w => w.Id == itemId, ct);
        if (version is { } v)
            db.Entry(report).Property(x => x.Version).OriginalValue = v;
        return (new Loaded(report, item, Facts(report, item)), null);
    }

    private ReportFacts Facts(Report report, WorkItem? item) => new(report.Status, report.IsArchived, report.IsRevision, report.HasSteps,
        report.IsAuthor(Me), report.IsContributor(Me), report.IsCurrentApprover(Me), item?.OwnerId == Me, item?.IsArchived == true,
        item is not null && WorkItemStatuses.IsFinished(item.Status));

    private static Error Denied(Loaded l) =>
        l.Facts.IsArchived || l.Facts.ItemArchived ? ReportErrors.Archived
        : l.Facts.Status == ReportStatuses.Cancelled ? ReportErrors.InvalidState
        : ReportErrors.NotAllowed;

    // ── helpers ──

    /// <summary>RP14 (F06 T4): people on a report of a restricted item must be on the item.</summary>
    private async Task<Result<IReadOnlyList<Guid>>> EnsureOnItemAsync(WorkItem? item, IEnumerable<Guid> who, bool confirm, string reference,
        CancellationToken ct)
    {
        var result = await membership.EnsureAsync(item, who, confirm, Viewer, reference, ct);
        if (result.IsSuccess || result.Error.Code != "Task.PersonNotOnItem") return result;
        var people0 = result.Error.Metadata?["people"] as IReadOnlyList<Guid> ?? [];
        var canAdd = result.Error.Metadata?["canAdd"] is true;
        return ReportErrors.PersonNotOnItem(people0, canAdd);
    }

    private async Task<Result<SectionSavedResponse>> SectionConflictAsync(ReportSection section, CancellationToken ct)
    {
        string? by = null;
        if (section.UpdatedById is { } u && (await People.RefsAsync(db, [u], ct)).TryGetValue(u, out var person)) by = person.FullNameEn;
        return ReportErrors.SectionConflict(section.Body, by, section.Version);
    }

    private async Task<bool> ReportTypeIsActiveAsync(Guid typeId, CancellationToken ct) =>
        await db.LookupItems.AnyAsync(x => x.Id == typeId && x.ListKey == LookupLists.ReportTypes && x.IsActive, ct);

    private async Task<bool> AllCanSeeAsync(Guid id, IReadOnlyList<Guid> users, CancellationToken ct) =>
        users.Count == 0 || (await access.WhoCanSeeAsync(id, users, ct)).Count == users.Count;

    private void Activity(Report report, string kind, object data) =>
        db.ReportActivities.Add(ReportActivity.Create(report.Id, kind, Me, ReportTexts.Data(data), Now));

    /// <summary>RR6: whoever is named on a restricted report is told, by reference and with a link. Readers of internal reports are not.</summary>
    private void NotifyReaders(Report report, IEnumerable<Guid> readers)
    {
        var to = readers.ToList();
        if (to.Count > 0 && report.EffectiveLevel != Confidentiality.Internal)
            Notify(report, NotificationTypes.ReportContributorAdded, to, ("role", ReportPersonRoles.Reader));
    }

    private void Notify(Report report, string type, IReadOnlyCollection<Guid> userIds, params (string Key, string Value)[] extra)
    {
        var to = userIds.Where(u => u != Me).Distinct().ToList();
        if (to.Count == 0) return;
        publisher.Publish(new NotificationRequest(type, RecipientSpec.Users(to), Me, ReportTexts.Subject(report), ReportTexts.Params(report, extra)));
    }

    private async Task RetitlePendingAsync(Report report, CancellationToken ct)
    {
        var subject = report.Id.ToString();
        var (en, ar) = ReportTexts.PendingTitle(report);
        var open = await db.PendingActions.Where(p => p.SubjectId == subject && p.ResolvedAtUtc == null && p.Kind.StartsWith("report.")).ToListAsync(ct);
        foreach (var p in open)
            p.Retitle(en, ar);
    }

    private async Task OpenReviseAsync(Report report, CancellationToken ct)
    {
        var (en, ar) = ReportTexts.PendingTitle(report);
        await tracker.OpenAsync(new PendingActionRequest(ReportPendingKinds.Revise, report.Id.ToString(), report.Reference, en, ar,
            ReportTexts.Link(report.Reference), report.AuthorId, Me, Priorities.High, null), ct);
    }

    private async Task<Result<ReportVersionResponse>> SaveAsync(Loaded l, Func<Task> auditLast, IReadOnlyList<Guid>? added = null,
        CancellationToken ct = default)
    {
        var saved = await CommitAsync(auditLast);
        if (saved.IsFailure) return saved.Error;
        return new ReportVersionResponse(l.Report.Version, added is null ? [] : await TaskItemMembership.RefsAsync(db, added, ct));
    }

    private async Task<Result> CommitAsync(Func<Task> auditLast)
    {
        try
        {
            await auditLast();
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return ReportErrors.Concurrency;
        }
    }

    private async Task<IReadOnlyList<RecommendationDto>> RecommendationDtosAsync(Report report, bool live, CancellationToken ct) =>
        await ReportReads.RecommendationsAsync(db, taskAccess, Viewer,
            live ? report.LiveRecommendations() : [.. report.Recommendations.Where(x => x.Position is null)], ct);

    private async Task<CommentItem> ToCommentAsync(ReportComment c, CancellationToken ct)
    {
        var refs = await People.RefsAsync(db, [c.AuthorId, .. c.MentionedUserIds], ct);
        return new CommentItem(c.Id, refs.GetValueOrDefault(c.AuthorId), c.Body,
            [.. c.MentionedUserIds.Where(refs.ContainsKey).Select(m => refs[m])], c.CreatedAtUtc, c.EditedAtUtc, c.IsDeleted, !c.IsDeleted, !c.IsDeleted);
    }

    private static bool ValidText(string? value, int min, int max) =>
        value is not null && value.Trim().Length >= min && value.Trim().Length <= max;
}
