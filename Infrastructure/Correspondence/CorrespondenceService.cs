using Application.Abstractions.Authentication;
using Application.Abstractions.Notifications;
using Application.DTOs.Admin;
using Application.DTOs.Correspondence;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.Tasks;
using Infrastructure.WorkItems;

namespace Infrastructure.Correspondence;

/// <summary>
/// Letter writes (feature 10, 03-design §5–§10, §13). Order in every command: change → activity → publish → track → audit last
/// (<see cref="IAuditService.LogAsync"/> saves). A stale <c>version</c> gives 409. Nobody is added to a work item silently: the
/// people who handle a letter on a restricted item must already be on it (09 §1). Audit rows hold the reference, never the
/// subject or the summary. Every step is measured in the same transaction (09 §4).
/// </summary>
internal sealed partial class CorrespondenceService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess itemAccess,
    ICorrespondenceAccess access,
    ITaskAccess taskAccess,
    ITaskService tasks,
    LetterRoutings routings,
    Documents.DocumentSends documentSends,
    PermissionHolders holders,
    IPeopleQueryService people,
    CorrespondenceReferenceGenerator references,
    AppCalendar calendar,
    WorkingTimeStore workingTime,
    IKpiRecorder kpis,
    TaskItemMembership membership,
    INotificationPublisher publisher,
    IPendingActionTracker tracker,
    IAuditService audit,
    TimeProvider time) : ICorrespondenceService
{
    private Guid Me => currentUser.UserId;
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private WorkItemViewer Viewer => itemAccess.CurrentViewer;

    /// <summary>The letter's work item as the rules need it.</summary>
    private sealed record ItemInfo(Guid Id, string Reference, string Level, string Status, bool Archived)
    {
        public bool Open => !Archived && !WorkItemStatuses.IsFinished(Status);
    }

    /// <summary>A letter loaded for a write (tracked) with its work item and what the policy needs.</summary>
    private sealed record Loaded(Letter Letter, ItemInfo? Item, CorrespondenceFacts Facts)
    {
        public string Level => Confidentiality.OfLetters;
    }

    // ── register (03-design §2, §6) ──

    public async Task<Result<RegisterLetterResponse>> RegisterAsync(RegisterLetterRequest r, CancellationToken ct = default)
    {
        if (!Viewer.Has(Permissions.Correspondence.Create)) return CorrespondenceErrors.NotAllowed;
        if (CorrespondenceTypes.Direction(r.Type, r.Direction) is not { } direction) return CorrespondenceErrors.TypeDirectionInvalid;
        if (TextError(r.Subject, r.Party) is { } textError) return textError;
        var today = await calendar.TodayAsync(ct);
        var received = direction == CorrespondenceDirections.Received;
        if (received && r.LetterDate > today) return CorrespondenceErrors.LetterDateInFuture;
        var due = await ReplyDateAsync(received, r.ReplyRequired, r.ReplyDueDate, r.LetterDate, today, ct);
        if (due.IsFailure) return due.Error;
        if (r.ReplyToId is not null && (r.WorkItemId is not null || r.TaskId is not null)) return CorrespondenceErrors.ReplyTakesLinks;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        Loaded? original = null;
        ItemInfo? item;
        var taskId = r.TaskId;
        if (r.ReplyToId is { } originalId)
        {
            // The lock keeps "same work item as its original" true while someone links that original (§10).
            await LetterLocks.LockAsync(db, [originalId], ct);
            (original, _) = await LoadAsync(originalId, null, ct);
            if (original is null || original.Letter.Status == CorrespondenceStatuses.Cancelled || original.Letter.Direction == direction
                || !ReplyTypeFits(original.Letter.Type, r.Type))
                return CorrespondenceErrors.ReplyInvalid;
            if (original.Item?.Archived == true) return CorrespondenceErrors.Archived;
            // Answering a letter, and registering the other side's answer, are for its responsible side (Q15, RV3).
            if (!(received ? CorrespondencePolicy.CanRegisterAnswer(original.Facts, Viewer) : CorrespondencePolicy.CanReply(original.Facts, Viewer)))
                return Denied(original);
            item = original.Item;
            taskId = original.Letter.TaskId;
        }
        else
        {
            var record = await RecordAsync(r.WorkItemId, r.TaskId, ct);
            if (record.IsFailure) return record.Error;
            item = record.Value;
        }

        var responsible = r.ResponsibleId ?? Me;
        if (!await CanBeResponsibleAsync(responsible, item?.Id, ct)) return CorrespondenceErrors.ResponsibleInvalid;

        var number = await references.NextAsync(today.Year, ct);
        var letter = Letter.Create(today.Year, number, new LetterDraft(r.Type, direction, r.Subject, r.Party, r.PartyReference, r.LetterDate,
            r.Summary, responsible, item?.Id, taskId, r.ReplyToId, due.Value), Me, Now);
        db.Letters.Add(letter);
        const string level = Confidentiality.OfLetters;
        Activity(letter, CorrespondenceActivityKinds.Registered, new { letter.Type, letter.Direction, replyTo = original?.Letter.Reference });
        if (original is not null)
            Activity(original.Letter, CorrespondenceActivityKinds.Replied, new { reference = letter.Reference });
        Notify(letter, level, NotificationTypes.CorrespondenceAssigned, [responsible]);
        await audit.LogAsync(AuditAction.CorrespondenceRegistered, AuditOutcome.Success, CorrespondenceTexts.EntityName, letter.Id.ToString(),
            $"Registered letter {letter.Reference}.", newValues: new
            {
                letter.Reference, letter.Type, letter.Direction, letter.LetterDate, Responsible = responsible,
                WorkItem = item?.Reference, letter.TaskId, ReplyTo = original?.Letter.Reference, letter.ReplyDueDate,
            }, ct: ct);
        await tx.CommitAsync(ct);
        return new RegisterLetterResponse(letter.Id, letter.Reference, letter.Version);
    }

    /// <summary>Outgoing answers incoming and the other way round; internal letters answer internal ones (§6).</summary>
    private static bool ReplyTypeFits(string original, string reply) => original switch
    {
        CorrespondenceTypes.Incoming => reply == CorrespondenceTypes.Outgoing,
        CorrespondenceTypes.Outgoing => reply == CorrespondenceTypes.Incoming,
        _ => reply == CorrespondenceTypes.Internal,
    };

    /// <summary>The visible, open work item of a new letter; a task brings its own (§2).</summary>
    private async Task<Result<ItemInfo?>> RecordAsync(Guid? workItemId, Guid? taskId, CancellationToken ct)
    {
        if (taskId is { } tid)
        {
            if (!Viewer.Has(Permissions.Tasks.Read)) return CorrespondenceErrors.LinkInvalid;
            var task = await taskAccess.Visible(db.Tasks.AsNoTracking(), Viewer).Where(t => t.Id == tid).Select(t => new { t.WorkItemId })
                .FirstOrDefaultAsync(ct);
            if (task is null || (workItemId is not null && task.WorkItemId != workItemId)) return CorrespondenceErrors.LinkInvalid;
            workItemId = task.WorkItemId;
        }
        if (workItemId is not { } itemId) return Result.Success<ItemInfo?>(null);
        if (!await itemAccess.Visible(db.WorkItems.AsNoTracking(), Viewer).AnyAsync(w => w.Id == itemId, ct)) return CorrespondenceErrors.LinkInvalid;
        var item = await ItemAsync(itemId, ct);
        return item!.Open ? Result.Success<ItemInfo?>(item) : CorrespondenceErrors.WorkItemNotOpen;
    }

    // ── details and deadline ──

    public async Task<Result<LetterVersionResponse>> UpdateAsync(Guid id, UpdateLetterRequest r, CancellationToken ct = default)
    {
        if (TextError(r.Subject, r.Party) is { } textError) return textError;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!CorrespondencePolicy.CanEdit(l.Facts, Viewer)) return Denied(l);
        if (r.Version != l.Letter.Version) return CorrespondenceErrors.Concurrency;
        var letter = l.Letter;
        if (letter.IsReceived && r.LetterDate > await calendar.TodayAsync(ct)) return CorrespondenceErrors.LetterDateInFuture;
        if (letter.ReplyDueDate is { } due && r.LetterDate != letter.LetterDate && r.LetterDate > due) return CorrespondenceErrors.ReplyDateInvalid;

        var before = (letter.Subject, letter.Party, letter.PartyReference, letter.LetterDate, letter.Summary);
        var updated = letter.UpdateDetails(r.Subject, r.Party, r.PartyReference, r.LetterDate, r.Summary, Now);
        if (updated.IsFailure) return updated.Error;
        var changes = new List<object>();
        var names = new List<string>();
        void Track(string name, object? old, object? @new)
        {
            if (Equals(old, @new)) return;
            changes.Add(new { name, old, @new });
            names.Add(name);
        }
        Track("subject", before.Subject, letter.Subject);
        Track("party", before.Party, letter.Party);
        Track("partyReference", before.PartyReference, letter.PartyReference);
        Track("letterDate", before.LetterDate, letter.LetterDate);
        if (before.Summary != letter.Summary)
        {
            changes.Add(new { name = "summary" });   // the text itself stays out of the history
            names.Add("summary");
        }
        if (changes.Count == 0)
        {
            db.ChangeTracker.Clear();
            return new LetterVersionResponse(r.Version, []);
        }
        Activity(letter, CorrespondenceActivityKinds.DetailsChanged, new { fields = changes });
        return await SaveAsync(letter, () => audit.LogAsync(AuditAction.CorrespondenceUpdated, AuditOutcome.Success, CorrespondenceTexts.EntityName,
            id.ToString(), $"Changed letter {letter.Reference}.", newValues: new { letter.Reference, Fields = names }, ct: ct));
    }

    public async Task<Result<LetterVersionResponse>> SetReplyDeadlineAsync(Guid id, ReplyDeadlineRequest r, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!CorrespondencePolicy.CanChangeDeadline(l.Facts, Viewer)) return Denied(l);
        if (r.Version != l.Letter.Version) return CorrespondenceErrors.Concurrency;
        var letter = l.Letter;
        var today = await calendar.TodayAsync(ct);
        var due = await ReplyDateAsync(true, r.ReplyRequired, r.ReplyDueDate, letter.LetterDate, today, ct);
        if (due.IsFailure) return due.Error;
        var old = letter.ReplyDueDate;
        if (due.Value == old) return new LetterVersionResponse(letter.Version, []);
        var reason = Clean(r.Reason);
        if (old is not null && !ValidReason(reason)) return CorrespondenceErrors.ReasonRequired;   // CR14
        var changed = letter.SetReplyDeadline(due.Value, Now);
        if (changed.IsFailure) return changed.Error;
        Activity(letter, CorrespondenceActivityKinds.DeadlineChanged, new { from = old, to = due.Value, reason });
        await kpis.LetterStepAsync(letter, KpiFactKinds.LetterDeadlineChanged, letter.ResponsibleId, ct: ct);
        if (due.Value is { } date && date < today)
            await tracker.ChangeDueAsync(CorrespondencePendingKinds.Overdue, id.ToString(), date, ct);
        else
            await tracker.ResolveAllAsync(CorrespondencePendingKinds.Overdue, id.ToString(), PendingActionOutcome.Cancelled, ct);
        return await SaveAsync(letter, () => audit.LogAsync(AuditAction.CorrespondenceDeadlineChanged, AuditOutcome.Success,
            CorrespondenceTexts.EntityName, id.ToString(), $"Changed the reply date of letter {letter.Reference}.",
            oldValues: new { ReplyDueDate = old }, newValues: new { letter.Reference, letter.ReplyDueDate, Reason = reason }, ct: ct));
    }

    // ── received letters ──

    public async Task<Result<LetterVersionResponse>> StartAsync(Guid id, uint version, CancellationToken ct = default)
    {
        var (l, error) = await LoadAsync(id, version, ct);
        if (l is null) return error!;
        if (!CorrespondencePolicy.CanStart(l.Facts, Viewer)) return Denied(l);
        if (version != l.Letter.Version) return CorrespondenceErrors.Concurrency;
        var done = l.Letter.Start(Now);
        if (done.IsFailure) return done.Error;
        Activity(l.Letter, CorrespondenceActivityKinds.Started, new { });
        await kpis.LetterStepAsync(l.Letter, KpiFactKinds.LetterStarted, l.Letter.ResponsibleId, l.Letter.CreatedAtUtc, ct: ct);
        return await SaveAsync(l.Letter, () => audit.LogAsync(AuditAction.CorrespondenceStarted, AuditOutcome.Success, CorrespondenceTexts.EntityName,
            id.ToString(), $"Started letter {l.Letter.Reference}.", newValues: new { l.Letter.Reference }, ct: ct));
    }

    public async Task<Result<LetterVersionResponse>> CloseAsync(Guid id, ReasonRequest r, CancellationToken ct = default)
    {
        var reason = Clean(r.Reason);
        if (reason is not null && !ValidReason(reason)) return CorrespondenceErrors.ReasonRequired;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!CorrespondencePolicy.CanClose(l.Facts, Viewer)) return Denied(l);
        if (r.Version != l.Letter.Version) return CorrespondenceErrors.Concurrency;
        var unanswered = l.Letter.AwaitsReply;
        var done = l.Letter.Close(reason, Now);
        if (done.IsFailure) return done.Error;
        Activity(l.Letter, CorrespondenceActivityKinds.Closed, new { reason, withoutReply = unanswered });
        await tracker.ResolveAllAsync(CorrespondencePendingKinds.Overdue, id.ToString(), PendingActionOutcome.Acted, ct);
        await routings.OnClosedAsync(l.Letter, reason, ct);
        return await SaveAccessAsync(l.Letter, () => audit.LogAsync(AuditAction.CorrespondenceClosed, AuditOutcome.Success, CorrespondenceTexts.EntityName,
            id.ToString(), $"Closed letter {l.Letter.Reference}.", newValues: new { l.Letter.Reference, WithoutReply = unanswered, Reason = reason }, ct: ct), ct);
    }

    public async Task<Result<LetterVersionResponse>> ReopenAsync(Guid id, ReopenLetterRequest r, CancellationToken ct = default)
    {
        if (!ValidReason(r.Reason)) return CorrespondenceErrors.ReasonRequired;
        if (r.ReplyDueDate is null != r.NoReplyNeeded) return CorrespondenceErrors.ReopenNeedsReplyChoice;   // D2
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!CorrespondencePolicy.CanReopen(l.Facts, Viewer)) return Denied(l);
        if (r.Version != l.Letter.Version) return CorrespondenceErrors.Concurrency;
        var reason = r.Reason!.Trim();
        if (r.ReplyDueDate < l.Letter.LetterDate) return CorrespondenceErrors.ReplyDateInvalid;
        var done = l.Letter.Reopen(reason, r.ReplyDueDate, Now);
        if (done.IsFailure) return done.Error;
        // A reply that is already late gets its reminder back from the job's next run.
        Activity(l.Letter, CorrespondenceActivityKinds.Reopened, new { reason, replyDueDate = r.ReplyDueDate });
        await kpis.LetterStepAsync(l.Letter, KpiFactKinds.LetterReopened, l.Letter.ResponsibleId, ct: ct);
        return await SaveAsync(l.Letter, () => audit.LogAsync(AuditAction.CorrespondenceReopened, AuditOutcome.Success, CorrespondenceTexts.EntityName,
            id.ToString(), $"Reopened letter {l.Letter.Reference}.", newValues: new { l.Letter.Reference, l.Letter.ReplyDueDate, Reason = reason }, ct: ct));
    }

    // ── both directions ──

    public async Task<Result<LetterVersionResponse>> CancelAsync(Guid id, ReasonRequest r, CancellationToken ct = default)
    {
        if (!ValidReason(r.Reason)) return CorrespondenceErrors.ReasonRequired;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!CorrespondencePolicy.CanCancel(l.Facts, Viewer)) return Denied(l);
        if (r.Version != l.Letter.Version) return CorrespondenceErrors.Concurrency;
        var letter = l.Letter;
        var from = letter.Status;
        var waiting = from == CorrespondenceStatuses.InApproval ? letter.ApproverId : null;
        var reason = r.Reason!.Trim();
        var done = letter.Cancel(reason, Now);
        if (done.IsFailure) return done.Error;
        Activity(letter, CorrespondenceActivityKinds.Cancelled, new { from, reason });
        Notify(letter, l.Level, NotificationTypes.CorrespondenceCancelled, waiting is { } w ? [letter.ResponsibleId, w] : [letter.ResponsibleId]);
        foreach (var kind in CorrespondencePendingKinds.All)
            await tracker.ResolveAllAsync(kind, id.ToString(), PendingActionOutcome.Cancelled, ct);
        await routings.OnCancelledAsync(letter, reason, ct);
        return await SaveAccessAsync(letter, () => audit.LogAsync(AuditAction.CorrespondenceCancelled, AuditOutcome.Success, CorrespondenceTexts.EntityName,
            id.ToString(), $"Cancelled letter {letter.Reference}.", oldValues: new { Status = from },
            newValues: new { letter.Reference, letter.Status, Reason = reason }, ct: ct), ct);
    }

    public async Task<Result<LetterVersionResponse>> ChangeResponsibleAsync(Guid id, ChangeResponsibleRequest r, CancellationToken ct = default)
    {
        if (!ValidReason(r.Reason)) return CorrespondenceErrors.ReasonRequired;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!CorrespondencePolicy.CanChangeResponsible(l.Facts, Viewer)) return Denied(l);
        if (r.Version != l.Letter.Version) return CorrespondenceErrors.Concurrency;
        if (!await CanBeResponsibleAsync(r.UserId, l.Letter.WorkItemId, ct)) return CorrespondenceErrors.ResponsibleInvalid;
        var old = l.Letter.ResponsibleId;
        var changed = l.Letter.ChangeResponsible(r.UserId, Now);
        if (changed.IsFailure) return changed.Error;
        return await ResponsibleMovedAsync(l.Letter, l.Level, old, r.Reason!.Trim(), AuditAction.CorrespondenceResponsibleChanged, ct);
    }

    public async Task<Result> HandOverAsync(string reference, Guid newResponsibleId, string reason, CancellationToken ct = default)
    {
        if (!Viewer.Has(Permissions.Correspondence.Manage) || newResponsibleId == Me) return HandoverErrors.NotFound;
        var letter = await Handovers.LeftBehind.Letters(db).FirstOrDefaultAsync(x => x.Reference == reference, ct);
        if (letter is null) return HandoverErrors.NotFound;
        if (!await CanBeResponsibleAsync(newResponsibleId, letter.WorkItemId, ct)) return HandoverErrors.NewOwnerInvalid;
        var old = letter.ResponsibleId;
        var changed = letter.HandOver(newResponsibleId, Now);
        if (changed.IsFailure) return changed.Error;
        var saved = await ResponsibleMovedAsync(letter, Confidentiality.OfLetters, old, reason, AuditAction.RecordHandedOver, ct);
        return saved.IsSuccess ? Result.Success() : saved.Error;
    }

    private async Task<Result<LetterVersionResponse>> ResponsibleMovedAsync(Letter letter, string level, Guid old, string reason, AuditAction action,
        CancellationToken ct)
    {
        Activity(letter, CorrespondenceActivityKinds.ResponsibleChanged, new { from = old, to = letter.ResponsibleId, reason });
        Notify(letter, level, NotificationTypes.CorrespondenceAssigned, [letter.ResponsibleId]);
        Notify(letter, level, NotificationTypes.CorrespondenceUnassigned, [old]);
        await MovePendingAsync(letter, old, ct);
        return await SaveAccessAsync(letter, () => audit.LogAsync(action, AuditOutcome.Success, CorrespondenceTexts.EntityName, letter.Id.ToString(),
            $"Changed the responsible person of letter {letter.Reference}.", oldValues: new { Responsible = old },
            newValues: new { letter.Reference, Responsible = letter.ResponsibleId, Reason = reason }, ct: ct), ct);
    }

    /// <summary>The overdue and revise reminders belong to the responsible person, so they move with the letter (§6).</summary>
    private async Task MovePendingAsync(Letter letter, Guid from, CancellationToken ct)
    {
        var subject = letter.Id.ToString();
        string[] kinds = [CorrespondencePendingKinds.Overdue, CorrespondencePendingKinds.Revise];
        var open = await db.PendingActions.Where(p => p.SubjectId == subject && kinds.Contains(p.Kind) && p.AssigneeUserId == from && p.ResolvedAtUtc == null)
            .Select(p => new { p.Kind, p.DueDate }).ToListAsync(ct);
        foreach (var p in open)
        {
            await tracker.ResolveAsync(p.Kind, subject, from, PendingActionOutcome.Reassigned, ct);
            await OpenPendingAsync(letter, p.Kind, letter.ResponsibleId, p.DueDate, ct);
        }
    }

    // ── archive (§13) ──

    public async Task<Result<LetterVersionResponse>> ArchiveAsync(Guid id, ReasonRequest r, CancellationToken ct = default)
    {
        if (!ValidReason(r.Reason)) return CorrespondenceErrors.ReasonRequired;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!Viewer.Has(Permissions.Correspondence.Manage)) return CorrespondenceErrors.NotAllowed;
        if (!CorrespondencePolicy.CanArchive(l.Facts, Viewer))
            return l.Facts.IsArchived || l.Facts.ItemArchived ? CorrespondenceErrors.Archived : CorrespondenceErrors.ArchiveNotAllowed;
        if (r.Version != l.Letter.Version) return CorrespondenceErrors.Concurrency;
        var reason = r.Reason!.Trim();
        var done = l.Letter.Archive(Me, reason, Now);
        if (done.IsFailure) return done.Error;
        Activity(l.Letter, CorrespondenceActivityKinds.Archived, new { reason });
        await routings.OnArchivedAsync(l.Letter, reason, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var saved = await SaveAsync(l.Letter, () => audit.LogAsync(AuditAction.CorrespondenceArchived, AuditOutcome.Success, CorrespondenceTexts.EntityName,
            id.ToString(), $"Archived letter {l.Letter.Reference}.", newValues: new { l.Letter.Reference, l.Letter.Status, Reason = reason }, ct: ct));
        if (saved.IsFailure) return saved;
        await documentSends.OnRecordArchivedAsync(DocumentLinkKinds.Correspondence, id, reason, ct);
        await tx.CommitAsync(ct);
        return saved;
    }

    public async Task<Result<LetterVersionResponse>> UnarchiveAsync(Guid id, ReasonRequest r, CancellationToken ct = default)
    {
        if (!ValidReason(r.Reason)) return CorrespondenceErrors.ReasonRequired;
        var (l, error) = await LoadAsync(id, r.Version, ct);
        if (l is null) return error!;
        if (!CorrespondencePolicy.CanUnarchive(l.Facts, Viewer))
            return !Viewer.Has(Permissions.Correspondence.Manage) ? CorrespondenceErrors.NotAllowed
                : l.Facts.ItemArchived ? CorrespondenceErrors.Archived : CorrespondenceErrors.InvalidState;
        if (r.Version != l.Letter.Version) return CorrespondenceErrors.Concurrency;
        var reason = r.Reason!.Trim();
        var done = l.Letter.Unarchive(Now);
        if (done.IsFailure) return done.Error;
        Activity(l.Letter, CorrespondenceActivityKinds.Unarchived, new { reason });
        return await SaveAsync(l.Letter, () => audit.LogAsync(AuditAction.CorrespondenceUnarchived, AuditOutcome.Success, CorrespondenceTexts.EntityName,
            id.ToString(), $"Restored letter {l.Letter.Reference} from the archive.", newValues: new { l.Letter.Reference, Reason = reason }, ct: ct));
    }

    // ── loading ──

    /// <summary>Loads the letter (tracked) and its item; invisible = 404.</summary>
    private async Task<(Loaded? Loaded, Error? Error)> LoadAsync(Guid id, uint? version, CancellationToken ct)
    {
        var letter = await access.Visible(db.Letters, Viewer).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (letter is null) return (null, CorrespondenceErrors.NotFound);
        var item = letter.WorkItemId is { } itemId ? await ItemAsync(itemId, ct) : null;
        if (version is { } v)
            db.Entry(letter).Property(x => x.Version).OriginalValue = v;
        return (new Loaded(letter, item, await CorrespondenceTexts.FactsAsync(db, letter, Me, item?.Archived == true, ct)), null);
    }

    private Task<ItemInfo?> ItemAsync(Guid id, CancellationToken ct) => db.WorkItems.AsNoTracking().Where(w => w.Id == id)
        .Select(w => new ItemInfo(w.Id, w.Reference, w.Confidentiality, w.Status, w.ArchivedAtUtc != null)).FirstOrDefaultAsync(ct);

    /// <summary>Why an action was refused: read-only, not this person, or not in this status.</summary>
    private Error Denied(Loaded l) =>
        l.Facts.IsArchived || l.Facts.ItemArchived ? CorrespondenceErrors.Archived
        : CorrespondencePolicy.ActsAsResponsible(l.Facts, Viewer) ? CorrespondenceErrors.InvalidState
        : CorrespondenceErrors.NotAllowed;

    // ── helpers ──

    /// <summary>§2: active, may open and register letters, and on the work item when it is restricted.</summary>
    private async Task<bool> CanBeResponsibleAsync(Guid userId, Guid? workItemId, CancellationToken ct) =>
        (await holders.ActiveAmongAsync(Permissions.Correspondence.Create, [userId], ct)).Contains(userId)
        && (await holders.AmongAsync(Permissions.Correspondence.Read, [userId], ct)).Contains(userId)
        && (await access.WhoCanBeAssignedAsync(workItemId, [userId], ct)).Contains(userId);

    /// <summary>The reply date, or null when no reply is needed. Default: five working days from today (Q18).</summary>
    private async Task<Result<DateOnly?>> ReplyDateAsync(bool received, bool required, DateOnly? due, DateOnly letterDate, DateOnly today,
        CancellationToken ct)
    {
        if (!required) return due is null ? Result.Success<DateOnly?>(null) : CorrespondenceErrors.ReplyDateInvalid;
        if (!received) return CorrespondenceErrors.ReplyDateInvalid;
        var date = due ?? TaskClock.AddWorkingDays(await workingTime.CalendarAsync(ct), today, CorrespondenceLimits.ReplyDays);
        return date < letterDate ? CorrespondenceErrors.ReplyDateInvalid : Result.Success<DateOnly?>(date);
    }

    private void Activity(Letter letter, string kind, object data) =>
        db.LetterActivities.Add(LetterActivity.Create(letter.Id, kind, Me, CorrespondenceTexts.Data(data), Now));

    private void Notify(Letter letter, string level, string type, IReadOnlyCollection<Guid> userIds, params (string Key, string Value)[] extra)
    {
        var to = userIds.Where(u => u != Me).Distinct().ToList();
        if (to.Count == 0) return;
        publisher.Publish(new NotificationRequest(type, RecipientSpec.Users(to), Me, CorrespondenceTexts.Subject(letter),
            CorrespondenceTexts.Params(letter, level, extra)));
    }

    private async Task OpenPendingAsync(Letter letter, string kind, Guid assignee, DateOnly? due, CancellationToken ct)
    {
        var (en, ar) = CorrespondenceTexts.PendingTitle(letter);
        await tracker.OpenAsync(new PendingActionRequest(kind, letter.Id.ToString(), letter.Reference, en, ar,
            CorrespondenceTexts.Link(letter.Reference), assignee, Me, Priorities.High, due), ct);
    }

    private async Task<Result<LetterVersionResponse>> SaveAsync(Letter letter, Func<Task> auditLast)
    {
        var saved = await CommitAsync(auditLast);
        return saved.IsFailure ? saved.Error : new LetterVersionResponse(letter.Version, []);
    }

    /// <summary>
    /// The same when the letter's own people changed: the responsible person, the approver, or a forward that ended. Once that is saved, sends of its
    /// documents to people who no longer see them end (feature 11, LK6). One transaction.
    /// </summary>
    private async Task<Result<LetterVersionResponse>> SaveAccessAsync(Letter letter, Func<Task> auditLast, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var saved = await SaveAsync(letter, auditLast);
        if (saved.IsFailure) return saved;
        await documentSends.OnRecordAccessChangedAsync(DocumentLinkKinds.Correspondence, letter.Id, ct);
        await tx.CommitAsync(ct);
        return saved;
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
            return CorrespondenceErrors.Concurrency;
        }
    }

    private static Error? TextError(string? subject, string? party) =>
        !ValidText(subject, CorrespondenceLimits.SubjectMin, CorrespondenceLimits.SubjectMax) ? CorrespondenceErrors.SubjectInvalid
        : !ValidText(party, CorrespondenceLimits.PartyMin, CorrespondenceLimits.PartyMax) ? CorrespondenceErrors.PartyInvalid : null;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool ValidReason(string? value) => ValidText(value, CorrespondenceLimits.ReasonMin, CorrespondenceLimits.ReasonMax);

    private static bool ValidText(string? value, int min, int max) =>
        value is not null && value.Trim().Length >= min && value.Trim().Length <= max;
}
