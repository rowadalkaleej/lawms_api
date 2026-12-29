using Application.Abstractions.Notifications;
using Application.DTOs.Correspondence;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Tasks;

namespace Infrastructure.Correspondence;

/// <summary>Letters we send (03-design §6, §7): one approver, approve or return, recall, mark as sent and answer the original.</summary>
internal sealed partial class CorrespondenceService
{
    public async Task<Result<IReadOnlyList<PersonOption>>> ApproversAsync(Guid id, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, null, ct);
        if (l is null) return error!;
        if (!CorrespondencePolicy.CanSubmit(l.Facts, Viewer)) return Denied(l);
        var active = await db.Users.AsNoTracking().Where(u => u.IsActive).Select(u => u.Id).ToListAsync(ct);
        var approvers = await holders.AmongAsync(Permissions.Approvals.Perform, active, ct);
        approvers.IntersectWith(await holders.AmongAsync(Permissions.Correspondence.Read, approvers, ct));   // deciding needs it
        approvers.ExceptWith([l.Letter.CreatedById, l.Letter.ResponsibleId, Me, .. await CorrespondenceTexts.WhoChanged(db, id).ToListAsync(ct)]);
        var ids = (await access.WhoCanBeAssignedAsync(l.Letter.WorkItemId, approvers, ct)).ToList();
        return Result.Success(ids.Count == 0 ? [] : await people.SearchAsync(null, null, ids, CorrespondenceLimits.MaxCandidates, ct));
    }

    /// <summary>
    /// The row lock is the one uploads take (§9): a file still being saved either lands before the submit or is refused after it.
    /// </summary>
    public async Task<Result<LetterVersionResponse>> SubmitAsync(Guid id, SubmitLetterRequest r, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LetterLocks.LockAsync(db, [id], ct);
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!CorrespondencePolicy.CanSubmit(l.Facts, Viewer)) return Denied(l);
        if (r.Version != l.Letter.Version) return CorrespondenceErrors.Concurrency;
        var letter = l.Letter;
        if (r.ApproverId is not { } approverId)
        {
            if (!Viewer.FullAccess) return CorrespondenceErrors.ApproverInvalid;
            if (!await HasFileAsync(id, ct)) return CorrespondenceErrors.FileRequired;
            var done = await ApproveByDefaultAsync(l, ct);
            if (done.IsSuccess) await tx.CommitAsync(ct);
            return done;
        }
        if (approverId == letter.CreatedById || approverId == letter.ResponsibleId || approverId == Me
            || await CorrespondenceTexts.WhoChanged(db, id).ContainsAsync(approverId, ct))
            return CorrespondenceErrors.SelfDecision;
        if (!(await holders.ActiveAmongAsync(Permissions.Approvals.Perform, [approverId], ct)).Contains(approverId)
            || !(await holders.AmongAsync(Permissions.Correspondence.Read, [approverId], ct)).Contains(approverId)
            || !(await access.WhoCanBeAssignedAsync(letter.WorkItemId, [approverId], ct)).Contains(approverId))
            return CorrespondenceErrors.ApproverInvalid;
        if (!await HasFileAsync(id, ct)) return CorrespondenceErrors.FileRequired;

        var submitted = letter.Submit(approverId, Me, Now);
        if (submitted.IsFailure) return submitted.Error;
        Activity(letter, CorrespondenceActivityKinds.Submitted, new { approver = approverId });
        Notify(letter, l.Level, NotificationTypes.CorrespondenceApprovalRequested, [approverId]);
        await tracker.ResolveAllAsync(CorrespondencePendingKinds.Revise, id.ToString(), PendingActionOutcome.Acted, ct);
        var due = TaskClock.AddWorkingDays(await workingTime.CalendarAsync(ct), await calendar.TodayAsync(ct), CorrespondenceLimits.ApprovalDays);
        await OpenPendingAsync(letter, CorrespondencePendingKinds.Approval, approverId, due, ct);
        var saved = await SaveAsync(letter, () => audit.LogAsync(AuditAction.CorrespondenceSubmitted, AuditOutcome.Success, CorrespondenceTexts.EntityName,
            id.ToString(), $"Submitted letter {letter.Reference} for approval.", newValues: new { letter.Reference, Approver = approverId }, ct: ct));
        if (saved.IsSuccess) await tx.CommitAsync(ct);
        return saved;
    }

    /// <summary>The department manager submits: approved in the same step, nobody is asked (feature 11, 09 §4). Not a review for KPIs.</summary>
    private async Task<Result<LetterVersionResponse>> ApproveByDefaultAsync(Loaded l, CancellationToken ct)
    {
        var letter = l.Letter;
        var id = letter.Id;
        var done = letter.ApproveByDefault(Me, Now);
        if (done.IsFailure) return done.Error;
        await LetterApprovedFactAsync(letter, ct);
        Activity(letter, CorrespondenceActivityKinds.Approved, new { approver = Me, byDefault = true });
        Notify(letter, l.Level, NotificationTypes.CorrespondenceApproved, [letter.ResponsibleId, letter.CreatedById]);
        await tracker.ResolveAllAsync(CorrespondencePendingKinds.Revise, id.ToString(), PendingActionOutcome.Acted, ct);
        return await SaveAsync(letter, () => audit.LogAsync(AuditAction.CorrespondenceDecided, AuditOutcome.Success, CorrespondenceTexts.EntityName,
            id.ToString(), $"Letter {letter.Reference} approved by default.", newValues: new { letter.Reference, ByDefault = true }, ct: ct));
    }

    private async Task LetterApprovedFactAsync(Letter letter, CancellationToken ct) =>
        await kpis.LetterStepAsync(letter, KpiFactKinds.LetterApproved, letter.ResponsibleId, outcome: KpiOutcomes.Approved, returns:
            (short)await db.LetterActivities.CountAsync(a => a.LetterId == letter.Id && a.Kind == CorrespondenceActivityKinds.Returned, ct), ct: ct);

    public async Task<Result<LetterVersionResponse>> DecideAsync(Guid id, LetterDecisionRequest r, CancellationToken ct = default)
    {
        if (!CorrespondenceDecisions.IsValid(r.Decision)) return CorrespondenceErrors.DecisionInvalid;
        var note = Clean(r.Note);
        var approve = r.Decision == CorrespondenceDecisions.Approve;
        if (note is { Length: > CorrespondenceLimits.NoteMax } || (!approve && note is not { Length: >= CorrespondenceLimits.NoteMin }))
            return CorrespondenceErrors.NoteRequired;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!CorrespondencePolicy.CanDecide(l.Facts, Viewer))
            return l.Facts.IsArchived || l.Facts.ItemArchived ? CorrespondenceErrors.Archived
                : l.Facts.Status != CorrespondenceStatuses.InApproval ? CorrespondenceErrors.InvalidState
                : CorrespondencePolicy.IsSelfDecision(l.Facts) ? CorrespondenceErrors.SelfDecision : CorrespondenceErrors.NotAllowed;
        if (r.Version != l.Letter.Version) return CorrespondenceErrors.Concurrency;
        var letter = l.Letter;
        var waitingSince = letter.SubmittedAtUtc;
        var done = approve ? letter.Approve(Me, Now) : letter.BackToDraft(Now);
        if (done.IsFailure) return done.Error;
        await kpis.LetterStepAsync(letter, KpiFactKinds.ReviewDecided, Me, waitingSince, approve ? KpiOutcomes.Approved : KpiOutcomes.ChangesRequested, ct: ct);
        if (approve)
            await LetterApprovedFactAsync(letter, ct);
        Activity(letter, approve ? CorrespondenceActivityKinds.Approved : CorrespondenceActivityKinds.Returned, new { approver = Me, note });
        Notify(letter, l.Level, approve ? NotificationTypes.CorrespondenceApproved : NotificationTypes.CorrespondenceReturned,
            [letter.ResponsibleId, letter.CreatedById]);
        await tracker.ResolveAllAsync(CorrespondencePendingKinds.Approval, id.ToString(), PendingActionOutcome.Acted, ct);
        if (!approve)
            await OpenPendingAsync(letter, CorrespondencePendingKinds.Revise, letter.ResponsibleId, null, ct);
        return await SaveAccessAsync(letter, () => audit.LogAsync(AuditAction.CorrespondenceDecided, AuditOutcome.Success, CorrespondenceTexts.EntityName,
            id.ToString(), $"{(approve ? "Approved" : "Returned")} letter {letter.Reference}.",
            newValues: new { letter.Reference, r.Decision, HasNote = note is not null }, ct: ct), ct);
    }

    /// <summary>AP4, AP5, CR11: back to draft from approval, or after it while the letter has not gone out.</summary>
    public async Task<Result<LetterVersionResponse>> RecallAsync(Guid id, uint version, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, version, ct);
        if (l is null) return error!;
        if (!CorrespondencePolicy.CanRecall(l.Facts, Viewer)) return Denied(l);
        if (version != l.Letter.Version) return CorrespondenceErrors.Concurrency;
        var letter = l.Letter;
        var from = letter.Status;
        var approver = letter.ApproverId;
        var done = letter.BackToDraft(Now);
        if (done.IsFailure) return done.Error;
        Activity(letter, CorrespondenceActivityKinds.Recalled, new { from, approver });
        await tracker.ResolveAllAsync(CorrespondencePendingKinds.Approval, id.ToString(), PendingActionOutcome.Cancelled, ct);
        if (approver is { } told && told != Me)   // D9: also after approval, their decision no longer stands
            Notify(letter, l.Level, NotificationTypes.CorrespondenceRecalled, [told]);
        return await SaveAccessAsync(letter, () => audit.LogAsync(AuditAction.CorrespondenceRecalled, AuditOutcome.Success, CorrespondenceTexts.EntityName,
            id.ToString(), $"Took letter {letter.Reference} back to draft.", oldValues: new { Status = from, Approver = approver },
            newValues: new { letter.Reference, letter.Status }, ct: ct), ct);
    }

    /// <summary>Q10, Q12: record the sent date; the final answer turns the original letter into "answered".</summary>
    public async Task<Result<LetterVersionResponse>> MarkSentAsync(Guid id, MarkSentRequest r, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var replyTo = await access.Visible(db.Letters.AsNoTracking(), Viewer).Where(x => x.Id == id).Select(x => x.ReplyToId).FirstOrDefaultAsync(ct);
        await LetterLocks.LockAsync(db, replyTo is { } o ? [o, id] : [id], ct);
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!CorrespondencePolicy.CanMarkSent(l.Facts, Viewer))
            return l.Facts is { Received: false, IsArchived: false, ItemArchived: false, Status: CorrespondenceStatuses.Draft or CorrespondenceStatuses.InApproval }
                   && CorrespondencePolicy.ActsAsResponsible(l.Facts, Viewer)
                ? CorrespondenceErrors.ApprovalRequired : Denied(l);
        if (r.Version != l.Letter.Version) return CorrespondenceErrors.Concurrency;
        var letter = l.Letter;
        var today = await calendar.TodayAsync(ct);
        var sentOn = r.SentOn ?? today;
        if (sentOn > today) return CorrespondenceErrors.SentDateInvalid;
        if (letter.ApprovedAtUtc is { } approved && sentOn < (await workingTime.CalendarAsync(ct)).LocalDate(approved)) return CorrespondenceErrors.SentDateInvalid;
        if (!await HasFileAsync(id, ct)) return CorrespondenceErrors.FileRequired;
        var done = letter.MarkSent(sentOn, Now);
        if (done.IsFailure) return done.Error;
        await kpis.LetterStepAsync(letter, KpiFactKinds.LetterSent, letter.ResponsibleId, letter.ApprovedAtUtc, ct: ct);

        // The original is only touched by a final answer to a letter we received that still waits for one.
        Letter? answered = null;
        if (replyTo is { } originalId && r.FinalAnswer != false)
        {
            var original = await db.Letters.FirstAsync(x => x.Id == originalId, ct);
            if (original.MarkAnswered(Now))
            {
                answered = original;
                var reopened = await db.LetterActivities.Where(a => a.LetterId == originalId && a.Kind == CorrespondenceActivityKinds.Reopened)
                    .MaxAsync(a => (DateTime?)a.OccurredAtUtc, ct);
                await kpis.LetterStepAsync(original, KpiFactKinds.LetterAnswered, original.ResponsibleId, reopened ?? original.CreatedAtUtc, ct: ct);
                Activity(original, CorrespondenceActivityKinds.Answered, new { reference = letter.Reference });
                Notify(original, l.Level, NotificationTypes.CorrespondenceAnswered, [original.ResponsibleId], ("reply", letter.Reference));
                await tracker.ResolveAllAsync(CorrespondencePendingKinds.Overdue, originalId.ToString(), PendingActionOutcome.Acted, ct);
            }
        }
        Activity(letter, CorrespondenceActivityKinds.Sent, new { sentOn, finalAnswer = answered is not null, answers = answered?.Reference });
        await tracker.ResolveAllAsync(CorrespondencePendingKinds.Revise, id.ToString(), PendingActionOutcome.Acted, ct);
        var saved = await CommitAsync(async () =>
        {
            if (answered is not null)
                await audit.LogAsync(AuditAction.CorrespondenceAnswered, AuditOutcome.Success, CorrespondenceTexts.EntityName, answered.Id.ToString(),
                    $"Letter {answered.Reference} was answered.", newValues: new { answered.Reference, Reply = letter.Reference }, ct: ct);
            await audit.LogAsync(AuditAction.CorrespondenceSent, AuditOutcome.Success, CorrespondenceTexts.EntityName, id.ToString(),
                $"Marked letter {letter.Reference} as sent.", newValues: new { letter.Reference, letter.SentOn, Answered = answered?.Reference }, ct: ct);
        });
        if (saved.IsFailure) return saved.Error;
        await tx.CommitAsync(ct);
        return new LetterVersionResponse(letter.Version, []);
    }

    private Task<bool> HasFileAsync(Guid id, CancellationToken ct) =>
        db.LetterAttachments.AnyAsync(a => a.LetterId == id && a.RemovedAtUtc == null && a.PurgedAtUtc == null, ct);
}
