using Application.Abstractions.Authentication;
using Application.Abstractions.Notifications;
using Application.Interfaces;
using Infrastructure.Persistence;

namespace Infrastructure.Reports;

/// <summary>
/// How reports react to their work item (03-design §11, Q26). Runs in the work item service's unit of work and never saves; the
/// work item command saves and audits once.
/// </summary>
internal sealed class ReportWorkItemHooks(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    INotificationPublisher publisher,
    IPendingActionTracker tracker,
    TimeProvider time) : IWorkItemCloseGuard, IWorkItemArchiveGuard, IWorkItemLifecycleHook
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private Guid? Me => currentUser.IsAuthenticated ? currentUser.UserId : null;

    private IQueryable<Report> Open(Guid workItemId) =>
        db.Reports.Where(r => r.WorkItemId == workItemId && ReportStatuses.Open.Contains(r.Status));

    /// <summary>Reports in draft or in approval block closing without an exception reason (Q26); close leaves them open.</summary>
    public async Task<IReadOnlyList<string>> BlockingWorkAsync(Guid workItemId, CancellationToken ct = default) =>
        await Open(workItemId).AsNoTracking().OrderBy(r => r.ReferenceNumber).Select(r => r.Reference).Take(50).ToListAsync(ct);

    /// <summary>Archive needs every report approved, issued or cancelled (Q26).</summary>
    public Task<IReadOnlyList<string>> BlockingArchiveAsync(Guid workItemId, CancellationToken ct = default) => BlockingWorkAsync(workItemId, ct);

    /// <summary>Item cancelled: open reports are cancelled (cause record_cancelled); a revision draft goes back to the version in force.</summary>
    public async Task OnFinishedAsync(WorkItem item, string reason, CancellationToken ct = default)
    {
        if (item.Status != WorkItemStatuses.Cancelled) return;
        var text = $"Work item cancelled: {reason}".Trim();
        if (text.Length > ReportLimits.ReasonMax) text = text[..ReportLimits.ReasonMax];
        var open = await Open(item.Id).Include(r => r.People).Include(r => r.Sections).Include(r => r.Recommendations).Include(r => r.ApprovalSteps)
            .AsSplitQuery().ToListAsync(ct);
        foreach (var report in open)
        {
            var waiting = report.Current?.ApproverId;
            var revision = report.IsRevision;
            var done = revision ? await ReportRevisions.DiscardAsync(db, report, Now, ct) : report.Cancel(text, Now);
            if (done.IsFailure) continue;
            db.ReportActivities.Add(ReportActivity.Create(report.Id, revision ? ReportActivityKinds.RevisionDiscarded : ReportActivityKinds.Cancelled, Me,
                ReportTexts.Data(new { reason = text, cause = "record_cancelled", workItem = item.Reference }), Now));
            foreach (var kind in ReportPendingKinds.All)
                await tracker.ResolveAllAsync(kind, report.Id.ToString(), PendingActionOutcome.Cancelled, ct);
            if (revision) continue;
            var to = report.Writers().Concat(waiting is { } w ? [w] : []).Where(u => u != Me).Distinct().ToList();
            if (to.Count > 0)
                publisher.Publish(new NotificationRequest(NotificationTypes.ReportCancelled, RecipientSpec.Users(to), Me, ReportTexts.Subject(report),
                    ReportTexts.Params(report, ("cause", "record_cancelled"))));
        }
    }

    /// <summary>On a restricted item, writers and waiting approvers of open reports can't leave it (F06 Q6).</summary>
    public async Task<IReadOnlyList<string>> BlockingPeopleRemovalAsync(WorkItem item, IReadOnlyCollection<Guid> leaving, CancellationToken ct = default)
    {
        if (item.Confidentiality == Confidentiality.Internal || leaving.Count == 0) return [];
        var ids = leaving.ToList();
        return await Open(item.Id).AsNoTracking()
            .Where(r => ids.Contains(r.AuthorId)
                        || db.ReportPeople.Any(p => p.ReportId == r.Id && p.Role == ReportPersonRoles.Contributor && ids.Contains(p.UserId))
                        || db.ReportApprovalSteps.Any(s => s.ReportId == r.Id && s.Position == r.CurrentStep && s.ApproverId != null
                                                           && ids.Contains(s.ApproverId.Value)))
            .OrderBy(r => r.ReferenceNumber).Select(r => r.Reference).Take(50).ToListAsync(ct);
    }

    /// <summary>Raising the item: the people of its live reports (and waiting approvers) must join it (RP14).</summary>
    public async Task<IReadOnlyList<Guid>> PeopleToAddOnRaiseAsync(WorkItem item, string level, CancellationToken ct = default)
    {
        if (level == Confidentiality.Internal) return [];
        var live = db.Reports.Where(r => r.WorkItemId == item.Id && r.Status != ReportStatuses.Cancelled && r.ArchivedAtUtc == null).Select(r => r.Id);
        var people = await db.ReportPeople.AsNoTracking().Where(p => live.Contains(p.ReportId)).Select(p => p.UserId).Distinct().ToListAsync(ct);
        var approvers = await (from s in db.ReportApprovalSteps.AsNoTracking()
                               join r in db.Reports.AsNoTracking() on s.ReportId equals r.Id
                               where r.WorkItemId == item.Id && r.Status == ReportStatuses.InApproval && s.ApproverId != null
                               select s.ApproverId!.Value).Distinct().ToListAsync(ct);
        return [.. people.Concat(approvers).Distinct().Where(u => !item.IsOnItem(u))];
    }

    /// <summary>Confidentiality changed: each report's effective level follows (RP2) and reminder titles drop the title when needed.</summary>
    public async Task OnChangedAsync(WorkItem item, CancellationToken ct = default)
    {
        var reports = await db.Reports.Where(r => r.WorkItemId == item.Id).ToListAsync(ct);
        var changed = reports.Where(r => r.SyncEffectiveLevel(item.Confidentiality)).ToDictionary(r => r.Id.ToString());
        if (changed.Count == 0) return;
        var subjects = changed.Keys.ToList();
        var pending = await db.PendingActions.Where(p => subjects.Contains(p.SubjectId) && p.ResolvedAtUtc == null && p.Kind.StartsWith("report."))
            .ToListAsync(ct);
        foreach (var p in pending)
        {
            var (en, ar) = ReportTexts.PendingTitle(changed[p.SubjectId]);
            p.Retitle(en, ar);
        }
    }

    public async Task<IReadOnlyDictionary<string, object>> DeleteSummaryAsync(Guid workItemId, CancellationToken ct = default)
    {
        var ids = db.Reports.Where(r => r.WorkItemId == workItemId).Select(r => r.Id);
        var reports = await ids.CountAsync(ct);
        var files = await db.ReportAttachments.CountAsync(a => ids.Contains(a.ReportId) && a.PurgedAtUtc == null, ct);
        return new Dictionary<string, object> { ["reports"] = reports, ["reportAttachments"] = files };
    }

    /// <summary>Inside the delete transaction: the reports go with the item (FK cascade); remove their pending actions, notifications, routings.</summary>
    public async Task OnDeletingAsync(Guid workItemId, string reason, CancellationToken ct = default)
    {
        var ids = await db.Reports.Where(r => r.WorkItemId == workItemId).Select(r => r.Id).ToListAsync(ct);
        if (ids.Count == 0) return;
        var subjects = ids.Select(i => i.ToString()).ToList();
        await db.PendingActions.Where(p => subjects.Contains(p.SubjectId) && p.Kind.StartsWith("report.")).ExecuteDeleteAsync(ct);
        await db.Notifications.Where(n => n.SubjectKind == ReportTexts.SubjectKind && subjects.Contains(n.SubjectId!)).ExecuteDeleteAsync(ct);
        await ReportRoutingCleanup.RemoveAsync(db, ids, ct);
    }

    public async Task<IReadOnlyList<string>> StorageKeysAsync(Guid workItemId, CancellationToken ct = default) =>
        await db.ReportAttachments.AsNoTracking()
            .Where(a => a.PurgedAtUtc == null && db.Reports.Any(r => r.Id == a.ReportId && r.WorkItemId == workItemId))
            .Select(a => a.StorageKey).ToListAsync(ct);

    /// <summary>Writers and approvers block removal instead, so nothing to do after it.</summary>
    public Task OnPeopleRemovedAsync(WorkItem item, IReadOnlyCollection<Guid> removed, CancellationToken ct = default) => Task.CompletedTask;
}
