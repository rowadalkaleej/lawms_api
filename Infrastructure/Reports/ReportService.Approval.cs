using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Notifications;
using Application.DTOs.Reports;
using Application.DTOs.Routings;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Tasks;
using Infrastructure.WorkItems;

namespace Infrastructure.Reports;

/// <summary>
/// Report approval (09: basic steps, approve / return, recall, change approver), versions (revise, discard revision), issue,
/// distribution (V4: information routing), cancel, follow-up tasks (RP11, RP12, Q19–Q21), archive and delete (Q30 / V7).
/// </summary>
internal sealed partial class ReportService
{
    // ── submit (09 AP2) ──

    public async Task<Result<SubmitOptions>> SubmitOptionsAsync(Guid id, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        var canFinalise = ReportPolicy.CanFinalise(l.Facts, Viewer);
        if (!ReportPolicy.CanSubmit(l.Facts, Viewer) && !canFinalise) return Denied(l);
        var report = l.Report;
        var writers = report.Writers().ToHashSet();
        var roleIds = report.ApprovalSteps.Where(s => s.RoleId is not null).Select(s => s.RoleId!.Value).Distinct().ToList();
        var roles = await db.Roles.AsNoTracking().Where(r => roleIds.Contains(r.Id))
            .Select(r => new { r.Id, r.Name, r.NameEn, r.NameAr }).ToDictionaryAsync(r => r.Id, ct);
        var fixedIds = report.ApprovalSteps.Where(s => s.UserId is not null).Select(s => s.UserId!.Value).ToList();
        var fixedRefs = await People.RefsAsync(db, fixedIds, ct);
        var validFixed = await holders.ActiveAmongAsync(Permissions.Reports.Read, fixedIds, ct);

        var steps = new List<SubmitStepOption>();
        foreach (var step in report.ApprovalSteps.OrderBy(s => s.Position))
        {
            IReadOnlyList<PersonOption> candidates = [];
            LabeledOption? role = null;
            if (step.RoleId is { } roleId)
            {
                if (roles.TryGetValue(roleId, out var r)) role = new LabeledOption(r.Name ?? "", r.NameEn, r.NameAr);
                var ids = await CandidatesAsync(roleId, writers, ct);
                candidates = ids.Count == 0 ? [] : await people.SearchAsync(null, null, ids, ReportLimits.MaxCandidates, ct);
            }
            var fixedUser = step.UserId is { } u ? fixedRefs.GetValueOrDefault(u) : null;
            var fixedInvalid = step.UserId is { } f && (!validFixed.Contains(f) || writers.Contains(f));
            var last = step.ApproverId is { } a && (step.UserId is null ? candidates.Any(c => c.User.Id == a) : a == step.UserId) ? a : (Guid?)null;
            steps.Add(new SubmitStepOption(step.Position, step.NameEn, step.NameAr, role, fixedUser, fixedInvalid, candidates, last));
        }
        var template = report.TemplateId is { } tid
            ? await db.ReportTemplates.AsNoTracking().Where(t => t.Id == tid).Select(t => t.RequiredAttachments).FirstOrDefaultAsync(ct)
            : null;
        var attachments = await db.ReportAttachments.CountAsync(a => a.ReportId == id && a.RemovedAtUtc == null, ct);
        return new SubmitOptions(steps, report.EmptyRequiredSections(), template ?? [], attachments, canFinalise,
            report.HasSteps && Viewer.FullAccess);
    }

    public async Task<Result<ReportVersionResponse>> SubmitAsync(Guid id, SubmitReportRequest r, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanSubmit(l.Facts, Viewer))
            return l.Facts.Status == ReportStatuses.Draft && !l.Facts.HasSteps ? ReportErrors.NoSteps : Denied(l);
        if (r.Version != l.Report.Version) return ReportErrors.Concurrency;
        var report = l.Report;
        var empty = report.EmptyRequiredSections();
        if (empty.Count > 0) return ReportErrors.RequiredSectionsEmpty(empty);
        if (Viewer.FullAccess && !r.AskForApproval)
        {
            var done = await ApproveByDefaultAsync(l, ct);
            if (done.IsSuccess) await tx.CommitAsync(ct);
            return done;
        }

        // approvers: a role step takes the picked person (in the role); a user step is fixed (09 §1)
        var writers = report.Writers().ToHashSet();
        var picked = new Dictionary<short, Guid>();
        foreach (var step in report.ApprovalSteps.OrderBy(s => s.Position))
        {
            Guid who;
            if (step.UserId is { } fixedUser) who = fixedUser;
            else if (r.Approvers?.TryGetValue(step.Position, out var chosen) == true) who = chosen;
            else return ReportErrors.ApproverRequired;
            if (writers.Contains(who)) return ReportErrors.SelfDecision;
            if (step.RoleId is { } roleId && !(await CandidatesAsync(roleId, writers, ct)).Contains(who)) return ReportErrors.ApproverInvalid;
            picked[step.Position] = who;
        }
        var approvers = picked.Values.Distinct().ToList();
        if ((await holders.ActiveAmongAsync(Permissions.Reports.Read, approvers, ct)).Count != approvers.Count) return ReportErrors.ApproverInvalid;
        var added = await EnsureOnItemAsync(l.Item, approvers, r.ConfirmAddToWorkItem, report.Reference, ct);
        if (added.IsFailure) return added.Error;
        var seers = await access.WhoCanSeeAsync(id, approvers, ct);
        report.AddReaders(approvers.Where(a => !seers.Contains(a)), Me, Now);

        var reason = report.StatusReason;
        var submitted = report.Submit(picked, Now);
        if (submitted.IsFailure) return submitted.Error;
        var isNewVersion = await StoreVersionAsync(report, reason, ct);
        if (isNewVersion.IsFailure) return isNewVersion.Error;
        var first = report.Current!;
        db.ReportApprovalHistory.Add(ReportApprovalHistory.Create(id, report.VersionNumber, null, ReportApprovalActions.Submitted, Me,
            first.ApproverId, null, Now));
        Activity(report, ReportActivityKinds.Submitted, new { version = report.VersionNumber, round = report.Round, steps = picked.Count });
        await tracker.ResolveAllAsync(ReportPendingKinds.Revise, id.ToString(), PendingActionOutcome.Acted, ct);
        await OpenApprovalAsync(report, first, ct);
        if (isNewVersion.Value)
            await kpis.ReportSubmittedAsync(id, report.AuthorId, report.WorkItemId, report.EffectiveLevel, report.DueDate, ct);
        var saved = await CommitAsync(() => audit.LogAsync(AuditAction.ReportSubmitted, AuditOutcome.Success, ReportTexts.EntityName, id.ToString(),
            $"Submitted report {report.Reference} for approval.", newValues: new
            {
                report.Reference, Version = report.VersionNumber, report.Round, Approvers = picked.OrderBy(p => p.Key).Select(p => p.Value),
                AddedToWorkItem = added.Value,
            }, ct: ct));
        if (saved.IsFailure) return saved.Error;
        await tx.CommitAsync(ct);
        return new ReportVersionResponse(report.Version, await TaskItemMembership.RefsAsync(db, added.Value, ct));
    }

    /// <summary>The department manager submits: approved at once, the steps are skipped, nobody is asked (feature 11, 09 §4). Not a review for KPIs.</summary>
    private async Task<Result<ReportVersionResponse>> ApproveByDefaultAsync(Loaded l, CancellationToken ct)
    {
        var report = l.Report;
        var reason = report.StatusReason;
        var previous = report.ApprovedVersion;
        var done = report.Finalise(Now, skipSteps: true);
        if (done.IsFailure) return done.Error;
        var isNewVersion = await StoreVersionAsync(report, reason, ct);
        if (isNewVersion.IsFailure) return isNewVersion.Error;
        await MarkApprovedAsync(report, previous, ct);
        db.ReportApprovalHistory.Add(ReportApprovalHistory.Create(report.Id, report.VersionNumber, null, ReportApprovalActions.ApprovedByDefault, Me, null, null, Now));
        Activity(report, ReportActivityKinds.Approved, new { version = report.VersionNumber, final = true, byDefault = true });
        await tracker.ResolveAllAsync(ReportPendingKinds.Revise, report.Id.ToString(), PendingActionOutcome.Acted, ct);
        if (isNewVersion.Value)
            await kpis.ReportSubmittedAsync(report.Id, report.AuthorId, report.WorkItemId, report.EffectiveLevel, report.DueDate, ct);
        await kpis.ReportDecidedAsync(report.Id, report.AuthorId, report.WorkItemId, report.EffectiveLevel, true, report.ReturnsCount, ct);
        Notify(report, NotificationTypes.ReportApproved, [.. report.Writers()]);
        return await SaveAsync(l, () => audit.LogAsync(AuditAction.ReportDecided, AuditOutcome.Success, ReportTexts.EntityName, report.Id.ToString(),
            $"Report {report.Reference} approved by default.", newValues: new { report.Reference, Version = report.VersionNumber, ByDefault = true }, ct: ct), ct: ct);
    }

    /// <summary>A template with no steps: the author approves it directly (09 §3). Counts as submitted for KPIs, not as decided.</summary>
    public async Task<Result<ReportVersionResponse>> FinaliseAsync(Guid id, uint version, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, version, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanFinalise(l.Facts, Viewer))
            return l.Facts.Status == ReportStatuses.Draft && l.Facts.HasSteps ? ReportErrors.HasSteps : Denied(l);
        if (version != l.Report.Version) return ReportErrors.Concurrency;
        var report = l.Report;
        var empty = report.EmptyRequiredSections();
        if (empty.Count > 0) return ReportErrors.RequiredSectionsEmpty(empty);
        var reason = report.StatusReason;
        var previous = report.ApprovedVersion;
        var done = report.Finalise(Now);
        if (done.IsFailure) return done.Error;
        var isNewVersion = await StoreVersionAsync(report, reason, ct);
        if (isNewVersion.IsFailure) return isNewVersion.Error;
        await MarkApprovedAsync(report, previous, ct);
        db.ReportApprovalHistory.Add(ReportApprovalHistory.Create(id, report.VersionNumber, null, ReportApprovalActions.Finalised, Me, null, null, Now));
        Activity(report, ReportActivityKinds.Finalised, new { version = report.VersionNumber });
        await tracker.ResolveAllAsync(ReportPendingKinds.Revise, id.ToString(), PendingActionOutcome.Acted, ct);
        if (isNewVersion.Value)
            await kpis.ReportSubmittedAsync(id, report.AuthorId, report.WorkItemId, report.EffectiveLevel, report.DueDate, ct);
        return await SaveAsync(l, () => audit.LogAsync(AuditAction.ReportFinalised, AuditOutcome.Success, ReportTexts.EntityName, id.ToString(),
            $"Finalised report {report.Reference}.", newValues: new { report.Reference, Version = report.VersionNumber }, ct: ct), ct: ct);
    }

    // ── decide (09 AP4, AP5) ──

    public async Task<Result<ReportVersionResponse>> DecideAsync(Guid id, ReportDecisionRequest r, CancellationToken ct = default)
    {
        if (!ReportDecisions.IsValid(r.Decision)) return ReportErrors.DecisionInvalid;
        var note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim();
        if (note is { Length: > ReportLimits.NoteMax }) return ReportErrors.NoteTooLong;
        if (r.Decision == ReportDecisions.Return && (note is null || note.Length < ReportLimits.NoteMin)) return ReportErrors.NoteRequired;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanDecide(l.Facts, Viewer))
            return l.Facts.Status != ReportStatuses.InApproval ? Denied(l)
                : ReportPolicy.IsWriter(l.Facts) ? ReportErrors.SelfDecision
                : !l.Facts.ViewerIsCurrentApprover ? ReportErrors.NotApprover : Denied(l);
        if (r.Version != l.Report.Version) return ReportErrors.Concurrency;
        var report = l.Report;
        var step = report.Current!;
        var position = step.Position;
        var stepNames = new { en = step.NameEn, ar = step.NameAr };
        var waitingSince = await db.ReportApprovalHistory.Where(h => h.ReportId == id).MaxAsync(h => (DateTime?)h.OccurredAtUtc, ct) ?? Now;
        var approved = r.Decision == ReportDecisions.Approve;
        var finallyApproved = false;

        if (approved)
        {
            var previous = report.ApprovedVersion;
            var result = report.ApproveStep(Me, Now, Viewer.FullAccess);
            if (result.IsFailure) return result.Error;
            finallyApproved = result.Value;
            await tracker.ResolveAllAsync(ReportPendingKinds.Approval, id.ToString(), PendingActionOutcome.Acted, ct);
            if (finallyApproved)
            {
                await MarkApprovedAsync(report, previous, ct);
                await kpis.ReportDecidedAsync(id, report.AuthorId, report.WorkItemId, report.EffectiveLevel, true, report.ReturnsCount, ct);
                Notify(report, NotificationTypes.ReportApproved, [.. report.Writers()]);
            }
            else
                await OpenApprovalAsync(report, report.Current!, ct);
        }
        else
        {
            var result = report.ReturnForChanges(Me, Now, Viewer.FullAccess);
            if (result.IsFailure) return result.Error;
            var row = await db.ReportVersions.FirstOrDefaultAsync(v => v.ReportId == id && v.VersionNumber == report.VersionNumber, ct);
            row?.MarkReturned(report.ReturnsCount);
            await tracker.ResolveAllAsync(ReportPendingKinds.Approval, id.ToString(), PendingActionOutcome.Acted, ct);
            await OpenReviseAsync(report, ct);
            Notify(report, NotificationTypes.ReportReturned, [.. report.Writers()]);
        }
        db.ReportApprovalHistory.Add(ReportApprovalHistory.Create(id, report.VersionNumber, position,
            approved ? ReportApprovalActions.Approved : ReportApprovalActions.Returned, Me, Me, note, Now));
        Activity(report, approved ? ReportActivityKinds.Approved : ReportActivityKinds.Returned,
            new { version = report.VersionNumber, position, step = stepNames.en, stepAr = stepNames.ar, final = finallyApproved });
        await kpis.ReportStepDecidedAsync(id, report.WorkItemId, report.EffectiveLevel, Me, approved, waitingSince, ct);
        return await SaveAsync(l, () => audit.LogAsync(AuditAction.ReportDecided, AuditOutcome.Success, ReportTexts.EntityName, id.ToString(),
            $"{(approved ? "Approved" : "Returned")} report {report.Reference} at step {position}.", newValues: new
            {
                report.Reference, Version = report.VersionNumber, Step = position, r.Decision, Final = finallyApproved, HasNote = note is not null,
            }, ct: ct), ct: ct);
    }

    public async Task<Result<ReportVersionResponse>> RecallAsync(Guid id, uint version, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, version, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanRecall(l.Facts, Viewer)) return Denied(l);
        if (version != l.Report.Version) return ReportErrors.Concurrency;
        var report = l.Report;
        var waiting = report.Current?.ApproverId;
        var position = report.CurrentStep;
        var done = report.Recall(Now);
        if (done.IsFailure) return done.Error;
        db.ReportApprovalHistory.Add(ReportApprovalHistory.Create(id, report.VersionNumber, position, ReportApprovalActions.Recalled, Me, waiting, null, Now));
        Activity(report, ReportActivityKinds.Recalled, new { version = report.VersionNumber, position });
        await tracker.ResolveAllAsync(ReportPendingKinds.Approval, id.ToString(), PendingActionOutcome.Cancelled, ct);
        if (waiting is { } w)
            Notify(report, NotificationTypes.ReportRecalled, [w]);
        return await SaveAsync(l, () => audit.LogAsync(AuditAction.ReportRecalled, AuditOutcome.Success, ReportTexts.EntityName, id.ToString(),
            $"Took report {report.Reference} back from approval.", newValues: new { report.Reference, Version = report.VersionNumber, Step = position }, ct: ct), ct: ct);
    }

    public async Task<Result<ReportVersionResponse>> ChangeApproverAsync(Guid id, ChangeApproverRequest r, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanChangeApprover(l.Facts, Viewer)) return Denied(l);
        if (r.Version != l.Report.Version) return ReportErrors.Concurrency;
        var report = l.Report;
        var step = report.Current!;
        var writers = report.Writers().ToHashSet();
        if (writers.Contains(r.UserId)) return ReportErrors.SelfDecision;
        if (step.RoleId is { } roleId ? !(await CandidatesAsync(roleId, writers, ct)).Contains(r.UserId)
                : !(await holders.ActiveAmongAsync(Permissions.Reports.Read, [r.UserId], ct)).Contains(r.UserId))
            return ReportErrors.ApproverInvalid;
        var added = await EnsureOnItemAsync(l.Item, [r.UserId], r.ConfirmAddToWorkItem, report.Reference, ct);
        if (added.IsFailure) return added.Error;
        if (!(await access.WhoCanSeeAsync(id, [r.UserId], ct)).Contains(r.UserId))
            report.AddReaders([r.UserId], Me, Now);
        var changed = report.ChangeApprover(r.UserId, Now);
        if (changed.IsFailure) return changed.Error;
        var old = changed.Value;
        db.ReportApprovalHistory.Add(ReportApprovalHistory.Create(id, report.VersionNumber, step.Position, ReportApprovalActions.ApproverChanged, Me,
            r.UserId, null, Now));
        Activity(report, ReportActivityKinds.ApproverChanged, new { position = step.Position, from = old, to = r.UserId });
        if (old is { } o)
        {
            await tracker.ResolveAsync(ReportPendingKinds.Approval, id.ToString(), o, PendingActionOutcome.Reassigned, ct);
            Notify(report, NotificationTypes.ReportRecalled, [o]);
        }
        await OpenApprovalAsync(report, step, ct);
        var saved = await CommitAsync(() => audit.LogAsync(AuditAction.ReportApproverChanged, AuditOutcome.Success, ReportTexts.EntityName,
            id.ToString(), $"Changed the approver of report {report.Reference}.",
            oldValues: new { Approver = old }, newValues: new { report.Reference, Step = step.Position, Approver = r.UserId, AddedToWorkItem = added.Value }, ct: ct));
        if (saved.IsFailure) return saved.Error;
        await tx.CommitAsync(ct);
        return new ReportVersionResponse(report.Version, await TaskItemMembership.RefsAsync(db, added.Value, ct));
    }

    // ── versions (Q14, Q15) ──

    public async Task<Result<ReportVersionResponse>> ReviseAsync(Guid id, ReasonRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Reason, ReportLimits.ReasonMin, ReportLimits.ReasonMax)) return ReportErrors.ReasonRequired;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanRevise(l.Facts, Viewer)) return Denied(l);
        if (r.Version != l.Report.Version) return ReportErrors.Concurrency;
        var report = l.Report;
        var reason = r.Reason!.Trim();
        var done = report.Revise(reason, Now);
        if (done.IsFailure) return done.Error;
        Activity(report, ReportActivityKinds.Revised, new { version = report.VersionNumber, inForce = report.ApprovedVersion, reason });
        return await SaveAsync(l, () => audit.LogAsync(AuditAction.ReportRevised, AuditOutcome.Success, ReportTexts.EntityName, id.ToString(),
            $"Started version {report.VersionNumber} of report {report.Reference}.",
            newValues: new { report.Reference, Version = report.VersionNumber, InForce = report.ApprovedVersion, Reason = reason }, ct: ct), ct: ct);
    }

    /// <summary>Q15: drop the revision draft; the live rows go back to the version in force.</summary>
    public async Task<Result<ReportVersionResponse>> DiscardRevisionAsync(Guid id, uint version, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, version, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanDiscardRevision(l.Facts, Viewer)) return Denied(l);
        if (version != l.Report.Version) return ReportErrors.Concurrency;
        var report = l.Report;
        var revision = report.VersionNumber;
        var discarded = await ReportRevisions.DiscardAsync(db, report, Now, ct);
        if (discarded.IsFailure) return discarded.Error;
        Activity(report, ReportActivityKinds.RevisionDiscarded, new { discarded = revision, inForce = report.VersionNumber });
        await tracker.ResolveAllAsync(ReportPendingKinds.Revise, id.ToString(), PendingActionOutcome.Cancelled, ct);
        return await SaveAsync(l, () => audit.LogAsync(AuditAction.ReportRevisionDiscarded, AuditOutcome.Success, ReportTexts.EntityName,
            id.ToString(), $"Discarded version {revision} of report {report.Reference}.",
            newValues: new { report.Reference, Discarded = revision, InForce = report.VersionNumber }, ct: ct), ct: ct);
    }

    // ── issue and distribution (Q16, Q24, V4) ──

    public async Task<Result<ReportVersionResponse>> IssueAsync(Guid id, IssueReportRequest r, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanIssue(l.Facts, Viewer)) return Denied(l);
        if (r.Version != l.Report.Version) return ReportErrors.Concurrency;
        var report = l.Report;
        var today = await calendar.TodayAsync(ct);
        var issuedOn = r.IssuedOn ?? today;
        var row = await db.ReportVersions.FirstOrDefaultAsync(v => v.ReportId == id && v.VersionNumber == report.VersionNumber, ct);
        if (row?.ApprovedAtUtc is not { } approvedAt) return ReportErrors.VersionNotFound;
        var cal = await workingTime.CalendarAsync(ct);
        var approvedOn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(approvedAt, cal.Zone));
        if (issuedOn > today || issuedOn < approvedOn) return ReportErrors.IssueDateInvalid;
        var distributeTo = (r.DistributeTo ?? []).Distinct().Where(u => u != Me).ToList();
        if (distributeTo.Count > ReportLimits.MaxDistribution) return ReportErrors.DistributionInvalid;
        var done = report.Issue(issuedOn, Me, Now);
        if (done.IsFailure) return done.Error;
        row.MarkIssued(issuedOn);
        Activity(report, ReportActivityKinds.Issued, new { version = report.VersionNumber, issuedOn });
        Notify(report, NotificationTypes.ReportIssued, [.. report.Writers()], ("date", issuedOn.ToString("yyyy-MM-dd")));
        var saved = await SaveAsync(l, () => audit.LogAsync(AuditAction.ReportIssued, AuditOutcome.Success, ReportTexts.EntityName, id.ToString(),
            $"Issued report {report.Reference}.", newValues: new { report.Reference, Version = report.VersionNumber, IssuedOn = issuedOn }, ct: ct), ct: ct);
        if (saved.IsFailure || distributeTo.Count == 0) return saved;
        var sent = await DistributeAsync(id, new DistributeReportRequest(distributeTo, r.Message), ct);
        if (sent.IsFailure) logger.LogInformation("Report {Reference} was issued, but the distribution failed: {Code}", report.Reference, sent.Error.Code);
        var current = await db.Reports.AsNoTracking().Where(x => x.Id == id).Select(x => x.Version).FirstAsync(ct);
        return new ReportVersionResponse(current, []);
    }

    /// <summary>
    /// V4: an approved / issued report goes out as an <c>information</c> routing. People who can't see it are added as readers,
    /// unless the report is on a restricted work item they are not on (then they are refused, RP14).
    /// </summary>
    public async Task<Result<DistributeResponse>> DistributeAsync(Guid id, DistributeReportRequest r, CancellationToken ct = default)
    {
        var to = (r.UserIds ?? []).Distinct().Where(u => u != Me).ToList();
        if (to.Count is 0 or > ReportLimits.MaxDistribution) return ReportErrors.DistributionInvalid;
        if (r.Message is { Length: > ReportLimits.MessageMax }) return ReportErrors.DistributionInvalid;
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanDistribute(l.Facts, Viewer)) return Denied(l);
        var report = l.Report;
        var readers = await holders.AssignableAmongAsync(Permissions.Reports.Read, report.EffectiveLevel != Confidentiality.Internal, to, ct);
        var seers = (await access.WhoCanSeeAsync(id, readers, ct)).ToHashSet();
        var strictItem = l.Item is { } item && item.Confidentiality != Confidentiality.Internal;
        var onItem = l.Item?.People.Select(p => p.UserId).ToHashSet() ?? [];
        var addReaders = readers.Where(u => !seers.Contains(u) && (!strictItem || onItem.Contains(u))).ToList();
        if (addReaders.Count > 0)
        {
            report.AddReaders(addReaders, Me, Now);
            report.Touch(Now);
            var saved = await CommitAsync(() => db.SaveChangesAsync(ct));
            if (saved.IsFailure) return saved.Error;
            seers.UnionWith(await access.WhoCanSeeAsync(id, addReaders, ct));
        }
        var send = to.Where(seers.Contains).ToList();
        var refused = to.Where(u => !seers.Contains(u)).ToList();
        if (send.Count > 0)
        {
            var routed = await routings.SendAsync(new SendRoutingRequest(ReportTexts.SubjectKind, id, RoutingPurposes.Information, send,
                string.IsNullOrWhiteSpace(r.Message) ? null : r.Message.Trim(), null, null, null, false), ct);
            if (routed.IsFailure) return routed.Error;
        }
        db.ChangeTracker.Clear();
        db.ReportActivities.Add(ReportActivity.Create(id, ReportActivityKinds.Distributed, Me,
            ReportTexts.Data(new { sent = send.Count, refused = refused.Count, readersAdded = addReaders.Count }), Now));
        await audit.LogAsync(AuditAction.ReportDistributed, AuditOutcome.Success, ReportTexts.EntityName, id.ToString(),
            $"Sent report {report.Reference} for information.", newValues: new
            {
                report.Reference, Sent = send, Refused = refused, ReadersAdded = addReaders,
            }, ct: ct);
        var refs = await People.RefsAsync(db, refused, ct);
        return new DistributeResponse(send.Count, [.. refused.Where(refs.ContainsKey).Select(u => refs[u])]);
    }

    /// <summary>Q15: only a report never approved can be cancelled (a revision draft is discarded instead).</summary>
    public async Task<Result<ReportVersionResponse>> CancelAsync(Guid id, ReasonRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Reason, ReportLimits.ReasonMin, ReportLimits.ReasonMax)) return ReportErrors.ReasonRequired;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanCancel(l.Facts, Viewer)) return l.Facts.IsRevision ? ReportErrors.UseDiscardRevision : Denied(l);
        if (r.Version != l.Report.Version) return ReportErrors.Concurrency;
        var report = l.Report;
        var waiting = report.Current?.ApproverId;
        var reason = r.Reason!.Trim();
        var done = report.Cancel(reason, Now);
        if (done.IsFailure) return done.Error;
        Activity(report, ReportActivityKinds.Cancelled, new { reason });
        await tracker.ResolveAllAsync(ReportPendingKinds.Approval, id.ToString(), PendingActionOutcome.Cancelled, ct);
        await tracker.ResolveAllAsync(ReportPendingKinds.Revise, id.ToString(), PendingActionOutcome.Cancelled, ct);
        Notify(report, NotificationTypes.ReportCancelled, [.. report.Writers(), .. waiting is { } w ? new[] { w } : []]);
        return await SaveAsync(l, () => audit.LogAsync(AuditAction.ReportCancelled, AuditOutcome.Success, ReportTexts.EntityName, id.ToString(),
            $"Cancelled report {report.Reference}.", newValues: new { report.Reference, Reason = reason }, ct: ct), ct: ct);
    }

    // ── follow-up tasks (RP11, RP12, Q19–Q21) ──

    public async Task<Result<FollowUpResponse>> CreateFollowUpAsync(Guid id, Guid recommendationId, FollowUpRequest r, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanCreateFollowUp(l.Facts, Viewer)) return Denied(l);
        var report = l.Report;
        var rec = report.Recommendations.FirstOrDefault(x => x.Id == recommendationId);
        if (rec is null) return ReportErrors.RecommendationNotFound;
        if (rec.FollowUpTaskId is { } existing
            && await db.Tasks.AnyAsync(t => t.Id == existing && t.Status != TaskStatuses.Cancelled, ct))
            return ReportErrors.FollowUpExists;

        // RP12: never less strict than the report.
        var workItemId = r.WorkItemId ?? report.WorkItemId;
        if (report.EffectiveLevel != Confidentiality.Internal)
        {
            if (workItemId is null) return ReportErrors.FollowUpNeedsItem;
            if (workItemId != report.WorkItemId)
            {
                var level = await itemAccess.Visible(db.WorkItems.AsNoTracking(), Viewer).Where(w => w.Id == workItemId)
                    .Select(w => w.Confidentiality).FirstOrDefaultAsync(ct);
                if (level is null || Confidentiality.Level(level) < Confidentiality.Level(report.EffectiveLevel)) return ReportErrors.FollowUpNeedsItem;
            }
        }
        var typeId = r.TypeId ?? await DefaultFollowUpTypeAsync(ct);
        var description = string.IsNullOrWhiteSpace(r.Description)
            ? $"{rec.Text}\n\nFrom {report.Reference}" + (rec.Position is { } n ? $" recommendation {n}." : ".")
            : r.Description;
        var created = await tasks.CreateAsync(new CreateTaskRequest(r.Title, description, typeId ?? Guid.Empty, workItemId, null, r.AssigneeId,
            r.RequiresReview, null, null, r.Priority ?? Priorities.Medium, r.Complexity ?? TaskComplexities.Moderate, null, r.DueDate, null, null, null,
            false, r.ConfirmAddToWorkItem), ct);
        if (created.IsFailure) return created.Error;

        db.ChangeTracker.Clear();
        var task = await db.Tasks.FirstAsync(t => t.Id == created.Value.Id, ct);
        task.LinkReport(id, recommendationId);
        var row = await db.ReportRecommendations.FirstAsync(x => x.Id == recommendationId, ct);
        row.LinkFollowUp(task.Id, Me, Now);
        db.ReportActivities.Add(ReportActivity.Create(id, ReportActivityKinds.FollowUpCreated, Me,
            ReportTexts.Data(new { task = task.Reference, taskId = task.Id, recommendation = rec.Position }), Now));
        await audit.LogAsync(AuditAction.ReportFollowUpCreated, AuditOutcome.Success, ReportTexts.EntityName, id.ToString(),
            $"Created follow-up task {task.Reference} from report {report.Reference}.",
            newValues: new { report.Reference, Recommendation = recommendationId, Task = task.Reference, Replaced = rec.FollowUpTaskId }, ct: ct);
        return new FollowUpResponse(task.Id, task.Reference);
    }

    // ── archive and delete (Q30 / V7: same rules as work items) ──

    public async Task<Result<ReportVersionResponse>> ArchiveAsync(Guid id, ReasonRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Reason, ReportLimits.ReasonMin, ReportLimits.ReasonMax)) return ReportErrors.ReasonRequired;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!Viewer.Has(Permissions.Reports.Archive)) return ReportErrors.NotAllowed;
        if (!ReportPolicy.CanArchive(l.Facts, Viewer)) return l.Facts.IsArchived ? ReportErrors.Archived : ReportErrors.ArchiveNotAllowed;
        if (r.Version != l.Report.Version) return ReportErrors.Concurrency;
        var reason = r.Reason!.Trim();
        var done = l.Report.Archive(Me, reason, Now);
        if (done.IsFailure) return done.Error;
        Activity(l.Report, ReportActivityKinds.Archived, new { reason });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var saved = await SaveAsync(l, () => audit.LogAsync(AuditAction.ReportArchived, AuditOutcome.Success, ReportTexts.EntityName, id.ToString(),
            $"Archived report {l.Report.Reference}.", newValues: new { l.Report.Reference, l.Report.Status, Reason = reason }, ct: ct), ct: ct);
        if (saved.IsFailure) return saved;
        await documentSends.OnRecordArchivedAsync(DocumentLinkKinds.Report, id, reason, ct);
        await tx.CommitAsync(ct);
        return saved;
    }

    public async Task<Result<ReportVersionResponse>> UnarchiveAsync(Guid id, ReasonRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Reason, ReportLimits.ReasonMin, ReportLimits.ReasonMax)) return ReportErrors.ReasonRequired;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanUnarchive(l.Facts, Viewer))
            return !Viewer.Has(Permissions.Reports.Archive) ? ReportErrors.NotAllowed : l.Facts.IsArchived ? ReportErrors.Archived : ReportErrors.NotArchived;
        if (r.Version != l.Report.Version) return ReportErrors.Concurrency;
        var reason = r.Reason!.Trim();
        var done = l.Report.Unarchive(Now);
        if (done.IsFailure) return done.Error;
        Activity(l.Report, ReportActivityKinds.Unarchived, new { reason });
        return await SaveAsync(l, () => audit.LogAsync(AuditAction.ReportUnarchived, AuditOutcome.Success, ReportTexts.EntityName, id.ToString(),
            $"Restored report {l.Report.Reference} from the archive.", newValues: new { l.Report.Reference, Reason = reason }, ct: ct), ct: ct);
    }

    public async Task<Result<ReportDeletePreview>> DeletePreviewAsync(Guid id, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (!ReportPolicy.CanDelete(l.Facts, Viewer)) return l.Facts.IsArchived ? ReportErrors.NotAllowed : ReportErrors.NotArchived;
        var settings = await itemSettings.GetAsync(ct);
        var versions = await db.ReportVersions.CountAsync(v => v.ReportId == id, ct);
        var attachments = await db.ReportAttachments.CountAsync(a => a.ReportId == id && a.PurgedAtUtc == null, ct);
        var comments = await db.ReportComments.CountAsync(c => c.ReportId == id, ct);
        var followUps = l.Report.Recommendations.Count(x => x.FollowUpTaskId is not null);
        var (facts, _) = await kpis.CountForReportsAsync([id], ct);
        return new ReportDeletePreview(versions, attachments, comments, followUps, facts, l.Report.DeleteAvailableFrom(settings.DeleteAfterArchiveDays)!.Value,
            await documents.CountAsync(DocumentLinkKinds.Report, id, ct));
    }

    /// <summary>Permanent delete of an archived report (F05 D-rules): wait, typed reference, password, guards, tombstone, KPI choice.</summary>
    public Task<Result> DeleteAsync(Guid id, DeleteReportRequest r, CancellationToken ct = default) =>
        documents.GuardedAsync(DocumentLinkKinds.Report, id, () => DeleteCoreAsync(id, r, ct), ReportErrors.DeleteBlocked, ct);

    private async Task<Result> DeleteCoreAsync(Guid id, DeleteReportRequest r, CancellationToken ct)
    {
        if (!ValidText(r.Reason, ReportLimits.ReasonMin, ReportLimits.ReasonMax)) return ReportErrors.ReasonRequired;
        if (!KpiHistoryChoices.IsValid(r.KpiHistory)) return KpiErrors.HistoryChoiceInvalid;
        var kpiHistory = r.KpiHistory ?? KpiHistoryChoices.Keep;
        if (!Viewer.Has(Permissions.Reports.Delete)) return ReportErrors.NotAllowed;
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        var report = l.Report;
        if (!report.IsArchived) return ReportErrors.NotArchived;
        var settings = await itemSettings.GetAsync(ct);
        if (Now < report.ArchivedAtUtc!.Value.AddDays(settings.DeleteAfterArchiveDays))
            return ReportErrors.DeleteTooEarly(report.DeleteAvailableFrom(settings.DeleteAfterArchiveDays)!.Value);
        if (!string.Equals(r.ConfirmReference?.Trim(), report.Reference, StringComparison.OrdinalIgnoreCase))
        {
            await RejectDeleteAsync(report, "reference_mismatch", ct);
            return ReportErrors.ConfirmMismatch;
        }
        var check = await passwords.ConfirmAsync(Me, r.Password ?? "", ct);
        if (check != PasswordConfirmationResult.Confirmed)
        {
            await RejectDeleteAsync(report, check == PasswordConfirmationResult.LockedOut ? "locked_out" : "wrong_password", ct);
            return check == PasswordConfirmationResult.LockedOut ? AuthErrors.LockedOut(null) : ReportErrors.PasswordIncorrect;
        }
        var blockers = new List<string>();
        foreach (var guard in deleteGuards.Where(g => g.RecordKind == ReportTexts.SubjectKind))
            blockers.AddRange(await guard.BlockersAsync(id, ct));
        if (blockers.Count > 0) return ReportErrors.DeleteBlocked(blockers);
        if (await documents.HasHiddenAsync(DocumentLinkKinds.Report, id, ct)) return DocumentErrors.HasHiddenDocuments;

        var reason = r.Reason!.Trim();
        var subjectId = id.ToString();
        var attachments = await db.ReportAttachments.AsNoTracking().Where(a => a.ReportId == id && a.PurgedAtUtc == null)
            .Select(a => new { a.Sha256, a.SizeBytes, a.StorageKey }).ToListAsync(ct);
        var versions = await db.ReportVersions.CountAsync(v => v.ReportId == id, ct);
        var comments = await db.ReportComments.CountAsync(c => c.ReportId == id, ct);
        var typeCode = await db.LookupItems.Where(x => x.Id == report.ReportTypeId).Select(x => x.Code).FirstOrDefaultAsync(ct);
        var summary = JsonSerializer.Serialize(new
        {
            people = report.People.Count, versions, comments, recommendations = report.Recommendations.Count,
            followUps = report.Recommendations.Count(x => x.FollowUpTaskId is not null), attachments = attachments.Count,
            bytes = attachments.Sum(a => a.SizeBytes), files = attachments.Select(a => new { sha256 = a.Sha256, size = a.SizeBytes, key = a.StorageKey }),
        });
        var tombstone = DeletedRecord.ForReport(report, typeCode, summary, Me, reason, Now, attachments.Count > 0);
        var reference = report.Reference;

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            db.ChangeTracker.Clear();
            if (await documents.HasHiddenAsync(DocumentLinkKinds.Report, id, ct)) return DocumentErrors.HasHiddenDocuments;   // added since
            await db.PendingActions.Where(p => p.SubjectId == subjectId && p.Kind.StartsWith("report.")).ExecuteDeleteAsync(ct);
            await db.Notifications.Where(n => n.SubjectKind == ReportTexts.SubjectKind && n.SubjectId == subjectId).ExecuteDeleteAsync(ct);
            var kpiRemoved = kpiHistory == KpiHistoryChoices.Remove ? await kpis.RemoveForReportsAsync([id], ct) : 0;
            await ReportRoutingCleanup.RemoveAsync(db, [id], ct);
            await documents.DeleteForRecordsAsync(DocumentLinkKinds.Report, id, reason, ct);
            var removed = await db.Reports.Where(x => x.Id == id && x.ArchivedAtUtc != null).ExecuteDeleteAsync(ct);
            if (removed == 0) return ReportErrors.NotFound;
            tombstone.RecordKpiChoice(kpiHistory, kpiRemoved);
            db.DeletedRecords.Add(tombstone);
            await audit.LogAsync(AuditAction.ReportDeleted, AuditOutcome.Success, ReportTexts.EntityName, subjectId,
                $"Permanently deleted report {reference}.", newValues: new
                {
                    Reference = reference, Reason = reason, TombstoneId = tombstone.Id, Versions = versions, Comments = comments,
                    Attachments = attachments.Count, Bytes = attachments.Sum(a => a.SizeBytes), KpiHistory = kpiHistory, KpiFactsRemoved = kpiRemoved,
                }, ct: ct);
            await tx.CommitAsync(ct);
        }

        var failed = 0;
        foreach (var a in attachments)
        {
            try { files.Delete(a.StorageKey); }
            catch (IOException e) { failed++; logger.LogWarning(e, "Could not delete file {Key} of a deleted report; the job will retry", a.StorageKey); }
        }
        if (attachments.Count > 0 && failed == 0)
        {
            tombstone.MarkFilesPurged(Now);
            await db.SaveChangesAsync(ct);
        }
        return Result.Success();
    }

    private Task RejectDeleteAsync(Report report, string why, CancellationToken ct) =>
        audit.LogAsync(AuditAction.ReportDeleteRejected, AuditOutcome.Failure, ReportTexts.EntityName, report.Id.ToString(),
            $"Refused to delete report {report.Reference}.", newValues: new { report.Reference }, failureReason: why, ct: ct);

    // ── approval helpers ──

    /// <summary>Active people in the role who hold reports.read, minus the report's writers (09 §1, RP8).</summary>
    private async Task<IReadOnlyList<Guid>> CandidatesAsync(Guid roleId, IReadOnlySet<Guid> writers, CancellationToken ct)
    {
        var inRole = await db.UserRoles.AsNoTracking().Where(ur => ur.RoleId == roleId).Select(ur => ur.UserId).Take(ReportLimits.MaxCandidates * 4)
            .ToListAsync(ct);
        if (inRole.Count == 0) return [];
        var readers = await holders.ActiveAmongAsync(Permissions.Reports.Read, inRole, ct);
        return [.. readers.Where(u => !writers.Contains(u))];
    }

    /// <summary>Creates the version row at the first submit of a version, or replaces its snapshot on a later round. True = new version.</summary>
    private async Task<Result<bool>> StoreVersionAsync(Report report, string? reason, CancellationToken ct)
    {
        var type = await db.LookupItems.AsNoTracking().Where(x => x.Id == report.ReportTypeId).Select(x => new { x.NameEn, x.NameAr }).FirstOrDefaultAsync(ct);
        var snapshot = ReportSnapshots.Build(report, type?.NameEn ?? "", type?.NameAr ?? "");
        var row = await db.ReportVersions.FirstOrDefaultAsync(v => v.ReportId == report.Id && v.VersionNumber == report.VersionNumber, ct);
        if (row is null)
        {
            db.ReportVersions.Add(ReportVersion.Create(report.Id, report.VersionNumber, snapshot, reason, report.Round, report.ReturnsCount, Me, Now));
            return true;
        }
        var again = row.Resubmit(snapshot, report.Round, report.ReturnsCount, Me, Now);
        return again.IsFailure ? again.Error : false;
    }

    /// <summary>The version row of the report's current version is approved; the one in force before is superseded (Q14).</summary>
    private async Task MarkApprovedAsync(Report report, int? previous, CancellationToken ct)
    {
        var rows = await db.ReportVersions.Where(v => v.ReportId == report.Id
            && (v.VersionNumber == report.VersionNumber || (previous != null && v.VersionNumber == previous))).ToListAsync(ct);
        foreach (var row in rows)
        {
            if (row.VersionNumber == report.VersionNumber) row.MarkApproved(Me, Now);
            else row.MarkSuperseded();
        }
    }

    private async Task OpenApprovalAsync(Report report, ReportApprovalStep step, CancellationToken ct)
    {
        if (step.ApproverId is not { } approver) return;
        var settings = await settingsStore.GetAsync(ct);
        var cal = await workingTime.CalendarAsync(ct);
        var due = TaskClock.AddWorkingDays(cal, await calendar.TodayAsync(ct), settings.DecisionDays);
        var (en, ar) = ReportTexts.PendingTitle(report);
        await tracker.OpenAsync(new PendingActionRequest(ReportPendingKinds.Approval, report.Id.ToString(), report.Reference, en, ar,
            ReportTexts.Link(report.Reference), approver, Me, Priorities.High, due), ct);
        Notify(report, NotificationTypes.ReportApprovalRequested, [approver], ("stepEn", step.NameEn), ("stepAr", step.NameAr),
            ("position", step.Position.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    private async Task<Guid?> DefaultFollowUpTypeAsync(CancellationToken ct)
    {
        var types = await db.LookupItems.AsNoTracking().Where(x => x.ListKey == LookupLists.TaskTypes && x.IsActive)
            .OrderBy(x => x.Code == "followup" ? 0 : 1).ThenBy(x => x.SortOrder).Select(x => x.Id).Take(1).ToListAsync(ct);
        return types.Count == 0 ? null : types[0];
    }
}
