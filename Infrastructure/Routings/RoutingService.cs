using Application.Abstractions.Authentication;
using Application.Abstractions.Notifications;
using Application.DTOs.Admin;
using Application.DTOs.Routings;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Correspondence;
using Infrastructure.Documents;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.Tasks;
using Infrastructure.WorkItems;

namespace Infrastructure.Routings;

/// <summary>
/// Routing writes (feature 07, 03-design §4–§8). A send runs in one transaction: numbers → members added → module transfer
/// (F05 / F06 commands) → rows → activity → notices → pending actions → audit last (<see cref="IAuditService.LogAsync"/>
/// saves). Recipient and sender actions check the same <see cref="RoutingPolicy.AllowedActions"/> the inbox shows.
/// </summary>
internal sealed class RoutingService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess itemAccess,
    PermissionHolders holders,
    RoutingSubjects subjects,
    RoutingReferenceGenerator references,
    RoutingSettingsStore settingsStore,
    RoutingCountsCache counts,
    RoutingEffects effects,
    DocumentSends documents,
    AppCalendar calendar,
    WorkingTimeStore workingTime,
    IWorkItemService workItems,
    ITaskService tasks,
    INotificationPublisher publisher,
    IAvailabilityReader availability,
    IAuditService audit,
    IKpiRecorder kpis,
    TimeProvider time) : IRoutingService
{
    private Guid Me => currentUser.UserId;
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private WorkItemViewer Viewer => itemAccess.CurrentViewer;

    private sealed record Classified(List<Guid> Ok, List<Guid> WillBeAdded, List<RecipientRefusal> Refused);

    // ── preview and send ──

    public async Task<Result<RoutingPreview>> PreviewAsync(PreviewRoutingRequest r, CancellationToken ct = default)
    {
        if (!RoutingSubjectKinds.IsValid(r.SubjectKind)) return RoutingErrors.SubjectKindInvalid;
        if (!RoutingPurposes.IsValid(r.Purpose)) return RoutingErrors.PurposeInvalid;
        var s = await subjects.LoadAsync(r.SubjectKind, r.SubjectId, Viewer, ct);
        if (s is null) return RoutingErrors.SubjectNotFound;
        var c = await ClassifyAsync(s, r.Purpose, r.RecipientIds ?? [], ct);
        var refs = await People.RefsAsync(db, c.Ok.Concat(c.WillBeAdded), ct);
        var warnings = await RecipientWarningsAsync(c.Ok.Concat(c.WillBeAdded), ct);
        return new RoutingPreview([.. c.Ok.Where(refs.ContainsKey).Select(u => refs[u])], [.. c.WillBeAdded.Where(refs.ContainsKey).Select(u => refs[u])],
            c.Refused, warnings, await PrefillAsync(r.Purpose, ct));
    }

    public async Task<Result<SendRoutingResponse>> SendAsync(SendRoutingRequest r, CancellationToken ct = default)
    {
        if (!RoutingSubjectKinds.IsValid(r.SubjectKind)) return RoutingErrors.SubjectKindInvalid;
        if (!RoutingPurposes.IsValid(r.Purpose)) return RoutingErrors.PurposeInvalid;
        var s = await subjects.LoadAsync(r.SubjectKind, r.SubjectId, Viewer, ct);
        if (s is null) return RoutingErrors.SubjectNotFound;

        Guid? resentFrom = null;
        if (r.ResendOf is { } originalId)
        {
            var original = await db.Routings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == originalId, ct);
            if (original is null || original.FromUserId != Me || original.SubjectId != s.Id) return RoutingErrors.NotFound;
            var settings0 = await settingsStore.GetAsync(ct);
            if (!AllowedFor(original, s, settings0).Contains(RoutingActions.Resend)) return RoutingErrors.InvalidTransition;
            resentFrom = original.Id;
        }
        return await SendCoreAsync(s, r.Purpose, r.RecipientIds ?? [], r.Instructions, r.Priority, r.DueDate, r.RequiresAck, r.AddAsMembers,
            null, resentFrom, ct);
    }

    public async Task<Result<SendRoutingResponse>> ForwardAsync(Guid id, ForwardRoutingRequest r, CancellationToken ct = default)
    {
        var (parent, s, error) = await LoadAsync(id, ct);
        if (parent is null) return error!;
        if (parent.ToUserId != Me) return RoutingErrors.NotAllowed;
        var settings = await settingsStore.GetAsync(ct);
        if (!settings.AllowForward) return RoutingErrors.ForwardDisabled;
        if (!AllowedFor(parent, s!, settings).Contains(RoutingActions.Forward)) return RoutingErrors.InvalidTransition;
        if (!RoutingPurposes.Forwardable.Contains(r.Purpose)) return RoutingErrors.ForwardPurposeInvalid;
        if (parent.ChainDepth + 1 > RoutingLimits.MaxChainDepth) return RoutingErrors.ChainTooDeep;
        return await SendCoreAsync(s!, r.Purpose, r.RecipientIds ?? [], r.Instructions, r.Priority, r.DueDate, r.RequiresAck, r.AddAsMembers,
            parent, null, ct);
    }

    private async Task<Result<SendRoutingResponse>> SendCoreAsync(RoutingSubject s, string purpose, IReadOnlyList<Guid> recipientIds,
        string? instructions, string? priority, DateOnly? due, bool? requiresAck, bool addAsMembers, Routing? parent, Guid? resentFrom,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (s.Kind == RoutingSubjectKinds.Document)
        {
            // Checked again under the locks: a document or record that is archived, restricted or given other people meanwhile is not sent by
            // the old state, and a change that comes later sees this send and ends it.
            if (!await DocumentLocks.LockWithRecordAsync(db, s.Id, ct)) return RoutingErrors.Concurrency;
            if (await subjects.LoadAsync(s.Kind, s.Id, Viewer, ct) is not { } current) return RoutingErrors.SubjectNotFound;
            s = current;
        }
        var rule = RoutingPurposes.Get(purpose);
        if (!s.Routable) return RoutingErrors.SubjectNotOpen;
        if (!RoutingPolicy.CanSend(purpose, await subjects.SenderFactsAsync(s, Viewer, parent is not null, ct), Viewer)) return RoutingErrors.NotAllowed;
        if (priority is not null && !Priorities.IsValid(priority)) return RoutingErrors.PriorityInvalid;
        var text = string.IsNullOrWhiteSpace(instructions) ? null : instructions.Trim();
        if (text is { Length: > RoutingLimits.InstructionsMax }) return RoutingErrors.InstructionsTooLong;
        if (rule.NeedsInstructions && (text is null || text.Length < RoutingLimits.InstructionsMin)) return RoutingErrors.InstructionsRequired;
        var today = await calendar.TodayAsync(ct);
        if (due is { } d && (!rule.AllowsDue || d < today)) return RoutingErrors.DueNotAllowed;

        var settings = await settingsStore.GetAsync(ct);
        var wanted = recipientIds.Distinct().ToList();
        if (wanted.Count == 0) return RoutingErrors.RecipientRequired;
        var max = RoutingPolicy.MaxRecipients(purpose, settings.MaxRecipients);
        if (wanted.Count > max) return RoutingErrors.TooManyRecipients(max);
        if (purpose == RoutingPurposes.Delegation && await HasActiveDelegationAsync(s, ct)) return RoutingErrors.DelegationActive;

        var c = await ClassifyAsync(s, purpose, wanted, ct);
        var invalid = c.Refused.Where(x => x.Reason is not (RecipientRefusals.NoRecordAccess or RecipientRefusals.CannotAdd)).ToList();
        if (invalid.Count > 0) return RoutingErrors.RecipientInvalid([.. invalid]);
        if (c.Refused.Count > 0) return RoutingErrors.RecipientNoAccess([.. c.Refused], c.WillBeAdded);
        if (c.WillBeAdded.Count > 0 && !addAsMembers) return RoutingErrors.RecipientNoAccess([], c.WillBeAdded);

        var warnings = await RecipientWarningsAsync(wanted, ct);
        if (due is { } dd && s.DueDate is { } recordDue && dd > recordDue) warnings.Add("due_after_record_due");

        var first = await references.NextBlockAsync(today.Year, wanted.Count, ct);
        var send = RoutingSend.Create(s.Kind, s.Id, s.WorkItemId, purpose, Me, wanted.Count, Now);
        var rows = wanted.Select((to, i) => Routing.Create(today.Year, first + i, new RoutingDraft(send.Id, s.Kind, s.Id, s.WorkItemId, purpose,
            Me, to, text, priority ?? s.Priority, due, requiresAck ?? rule.AckDefault, parent?.Id,
            (short)(parent is null ? 0 : parent.ChainDepth + 1), resentFrom), Now)).ToList();
        var refList = rows.Select(x => x.Reference).ToList();

        // 1. Transfer: the module does it with all its rules and notices (03-design §6). It saves, inside this transaction.
        var added = new List<Guid>();
        if (purpose == RoutingPurposes.Transfer)
        {
            var moved = await TransferAsync(s, wanted[0], text!, addAsMembers, ct);
            if (moved.IsFailure) return moved.Error;
            added.AddRange(moved.Value);
        }
        else if (s.Kind == RoutingSubjectKinds.Document)
        {
            // Nobody joins the work item of a document: the recipient becomes a reader of the document (feature 11, 03-design §10).
            if (c.WillBeAdded.Count > 0)
            {
                var readers = await documents.AddReadersAsync(s, c.WillBeAdded, ct);
                if (readers.IsFailure) return readers.Error;
            }
        }
        else
        {
            // 2. A letter outside a restricted item is opened by the forward itself. Otherwise: members for recipients who can't see a restricted item (R5), and the delegate (§7).
            var members = new List<Guid>(c.WillBeAdded);
            if (purpose == RoutingPurposes.Delegation && s.Kind == RoutingSubjectKinds.WorkItem) members.Add(wanted[0]);
            if (members.Count > 0 && !s.OpenedByForward && s.WorkItemId is { } itemId)
            {
                var item = await db.WorkItems.Include(w => w.People).FirstAsync(w => w.Id == itemId, ct);
                var newOnes = members.Distinct().Where(u => !item.IsOnItem(u)).ToList();
                if (item.People.Count + newOnes.Count > WorkItemLimits.MaxPeople) return WorkItemErrors.TooManyPeople;
                var joined = item.AddMembers(newOnes, Me, Now);
                if (joined.Count > 0)
                {
                    db.WorkItemActivities.Add(WorkItemActivity.Create(item.Id, RoutingTexts.AddedAsMemberForRouting, Me,
                        RoutingTexts.Data(new { people = joined.Select(u => new { userId = u, role = WorkItemRoles.Member }), references = refList, purpose }), Now));
                    var tell = purpose == RoutingPurposes.Delegation ? [] : joined.ToList();   // V4: the delegate gets only inbox.received
                    if (tell.Count > 0)
                        publisher.Publish(new NotificationRequest(NotificationTypes.WorkItemPeopleAdded, RecipientSpec.Users(tell), Me,
                            WorkItemTexts.Subject(item), WorkItemTexts.Params(item, ("role", WorkItemRoles.Member))));
                    added.AddRange(joined);
                }
            }
            // 3. Task delegate becomes a participant, without task.participant_added (V4).
            if (purpose == RoutingPurposes.Delegation && s.Kind == RoutingSubjectKinds.Task)
            {
                var task = await db.Tasks.Include(t => t.Participants).FirstAsync(t => t.Id == s.Id, ct);
                if (!task.IsParticipant(wanted[0]))
                {
                    var everyone = task.Participants.Select(p => p.UserId).Append(wanted[0]).ToList();
                    if (everyone.Count > TaskLimits.MaxParticipants) return TaskErrors.TooManyParticipants;
                    var (plus, _) = task.SetParticipants(everyone, Me, Now);
                    if (plus.Count > 0)
                        db.TaskActivities.Add(TaskActivity.Create(task.Id, TaskActivityKinds.ParticipantsChanged, Me,
                            TaskTexts.Data(new { added = plus, removed = Array.Empty<Guid>(), forRouting = refList[0] }), Now));
                }
            }
        }

        // 4. Rows, activity, notices, pending actions.
        db.RoutingSends.Add(send);
        db.Routings.AddRange(rows);
        effects.Activity(s, purpose == RoutingPurposes.Delegation ? RoutingActivityKinds.Delegated : RoutingActivityKinds.Sent, Me,
            new { references = refList, purpose, toUserIds = wanted, parent = parent?.Reference });
        foreach (var row in rows)
        {
            if (purpose != RoutingPurposes.Transfer)
                effects.Notify(row, s, NotificationTypes.InboxReceived, row.ToUserId, Me);
            await effects.OpenPendingAsync(row, s, ct);
        }
        if (parent is not null && parent.FromUserId != Me)
            effects.Notify(rows[0], s, NotificationTypes.InboxForwarded, parent.FromUserId, Me, ("parent", parent.Reference));

        // 5. Audit last (saves). The one-delegation unique index settles a race between two delegations (R10).
        var action = purpose == RoutingPurposes.Delegation ? AuditAction.DelegationStarted
            : parent is not null ? AuditAction.RoutingForwarded : AuditAction.RoutingSent;
        try
        {
            if (s.Kind == RoutingSubjectKinds.Document)   // also in the log of the document itself (feature 11, 03-design §12)
                await audit.LogAsync(AuditAction.DocumentSent, AuditOutcome.Success, DocumentTexts.EntityName, s.Id.ToString(),
                    $"Sent document {s.Reference} to {wanted.Count} person(s).",
                    newValues: new { s.Reference, References = refList, To = wanted, Parent = parent?.Reference, ReadersAdded = c.WillBeAdded }, ct: ct);
            await audit.LogAsync(action, AuditOutcome.Success, RoutingTexts.EntityName, send.Id.ToString(),
                $"{RoutingPurposes.Get(purpose).NameEn}: {s.Reference} to {wanted.Count} person(s).",
                newValues: new { References = refList, Purpose = purpose, Subject = s.Reference, To = wanted, Parent = parent?.Reference, AddedToWorkItem = added },
                ct: ct);
        }
        catch (DbUpdateException e) when (IsUniqueViolation(e, "ux_routings_one_delegation"))
        {
            db.ChangeTracker.Clear();
            return RoutingErrors.DelegationActive;
        }
        await tx.CommitAsync(ct);
        counts.Invalidate([Me, .. wanted, .. parent is null ? Array.Empty<Guid>() : [parent.FromUserId]]);

        var people = await People.RefsAsync(db, wanted.Concat(added), ct);
        return new SendRoutingResponse(send.Id, [.. rows.Select(x => new SentRouting(x.Id, x.Reference, people[x.ToUserId]))],
            [.. added.Distinct().Where(people.ContainsKey).Select(u => people[u])], warnings);
    }

    /// <summary>Transfer through the module (F05 TransferAsync / F06 AssignAsync). Returns people the module added to the item.</summary>
    private async Task<Result<IReadOnlyList<Guid>>> TransferAsync(RoutingSubject s, Guid to, string reason, bool confirm, CancellationToken ct)
    {
        if (s.Kind == RoutingSubjectKinds.WorkItem)
        {
            var version = await db.WorkItems.Where(w => w.Id == s.Id).Select(w => w.Version).FirstAsync(ct);
            var moved = await workItems.TransferAsync(s.Id, new TransferWorkItemRequest(to, reason, version), ct);
            return moved.IsFailure ? moved.Error : Result.Success<IReadOnlyList<Guid>>([]);
        }
        var taskVersion = await db.Tasks.Where(t => t.Id == s.Id).Select(t => t.Version).FirstAsync(ct);
        var assigned = await tasks.AssignAsync(s.Id, new AssignTaskRequest(to, reason, taskVersion, confirm), ct);
        return assigned.IsFailure ? assigned.Error : Result.Success<IReadOnlyList<Guid>>([.. assigned.Value.AddedToWorkItem.Select(u => u.Id)]);
    }

    // ── recipient and sender actions (03-design §5) ──

    public Task<Result<RoutingVersionResponse>> AcknowledgeAsync(Guid id, uint version, CancellationToken ct = default) =>
        ActAsync(id, version, RoutingActions.Acknowledge, true, r => r.Acknowledge(Now), async (r, s) =>
        {
            if (r.Status == RoutingStatuses.Completed)   // a transfer is done once acknowledged (Q19)
                effects.Activity(s, RoutingActivityKinds.Completed, Me, new { reference = r.Reference, purpose = r.Purpose });
            await Task.CompletedTask;
        }, AuditAction.RoutingAcknowledged, ct);

    public Task<Result<RoutingVersionResponse>> StartAsync(Guid id, uint version, CancellationToken ct = default) =>
        ActAsync(id, version, RoutingActions.Start, true, r => r.Start(Now), (_, _) => Task.CompletedTask, AuditAction.RoutingStarted, ct);

    public Task<Result<RoutingVersionResponse>> MarkReadAsync(Guid id, uint version, CancellationToken ct = default) =>
        ActAsync(id, version, RoutingActions.MarkRead, true, r => r.MarkRead(Now), (_, _) => Task.CompletedTask, AuditAction.RoutingCompleted, ct);

    public Task<Result<RoutingVersionResponse>> CompleteAsync(Guid id, CompleteRoutingRequest req, CancellationToken ct = default) =>
        ActAsync(id, req.Version, RoutingActions.Complete, true, r => r.Complete(req.Response, Now), async (r, s) =>
        {
            await effects.ResolvePendingAsync(r, PendingActionOutcome.Acted, ct);
            effects.Activity(s, RoutingActivityKinds.Completed, Me, new { reference = r.Reference, purpose = r.Purpose });
            await kpis.RoutingFinishedAsync(r, ct);   // feature 08: routing response time (Q24)
            var removable = r.Purpose == RoutingPurposes.Delegation && await AddedForRoutingAsync(r, s, ct);
            effects.Notify(r, s, NotificationTypes.InboxCompleted, r.FromUserId, Me,
                ("responded", (r.Response is not null).ToString().ToLowerInvariant()), ("removable", removable.ToString().ToLowerInvariant()));
        }, AuditAction.RoutingCompleted, ct);

    public Task<Result<RoutingVersionResponse>> ReturnAsync(Guid id, ReturnRoutingRequest req, CancellationToken ct = default) =>
        ActAsync(id, req.Version, RoutingActions.Return, true, r => r.Return(req.Reason ?? "", Now), async (r, s) =>
        {
            await effects.ResolvePendingAsync(r, PendingActionOutcome.Acted, ct);
            effects.Activity(s, RoutingActivityKinds.Returned, Me, new { reference = r.Reference, purpose = r.Purpose });
            await kpis.RoutingFinishedAsync(r, ct);
            effects.Notify(r, s, NotificationTypes.InboxReturned, r.FromUserId, Me);
        }, AuditAction.RoutingReturned, ct);

    public Task<Result<RoutingVersionResponse>> CancelAsync(Guid id, CancelRoutingRequest req, CancellationToken ct = default)
    {
        if (req.Reason is { Length: > RoutingLimits.ReasonMax }) return Task.FromResult<Result<RoutingVersionResponse>>(RoutingErrors.ReasonRequired);
        return ActAsync(id, req.Version, RoutingActions.Cancel, false, r => r.Cancel(RoutingCancelCauses.Sender, req.Reason, Me, Now), async (r, s) =>
        {
            await effects.ResolvePendingAsync(r, PendingActionOutcome.Cancelled, ct);
            effects.Activity(s, RoutingActivityKinds.Cancelled, Me, new { reference = r.Reference, purpose = r.Purpose, cause = RoutingCancelCauses.Sender });
            effects.Notify(r, s, NotificationTypes.InboxCancelled, r.ToUserId, Me, ("cause", RoutingCancelCauses.Sender));
        }, AuditAction.RoutingCancelled, ct);
    }

    private async Task<Result<RoutingVersionResponse>> ActAsync(Guid id, uint version, string action, bool byRecipient, Func<Routing, Result> change,
        Func<Routing, RoutingSubject, Task> after, AuditAction auditAction, CancellationToken ct)
    {
        var (r, s, error) = await LoadAsync(id, ct);
        if (r is null) return error!;
        if (byRecipient ? r.ToUserId != Me : r.FromUserId != Me) return RoutingErrors.NotAllowed;
        var settings = await settingsStore.GetAsync(ct);
        if (!AllowedFor(r, s!, settings).Contains(action)) return RoutingErrors.InvalidTransition;
        if (r.Version != version) return RoutingErrors.Concurrency;
        db.Entry(r).Property(x => x.Version).OriginalValue = version;
        var from = r.Status;
        var changed = change(r);
        if (changed.IsFailure) return changed.Error;
        await after(r, s!);
        // A forward that is taken back or returned no longer opens the letter, so sends of its documents may end too (feature 11, LK6).
        var letterClosed = s!.Kind == RoutingSubjectKinds.Correspondence && r.Status is (RoutingStatuses.Cancelled or RoutingStatuses.Returned);
        await using var tx = letterClosed ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            if (letterClosed) await LetterLocks.LockAsync(db, [r.SubjectId], ct);   // a document of it that is being sent right now is waited for
            if (r.Purpose == RoutingPurposes.Delegation && !r.IsOpen)
                await audit.LogAsync(AuditAction.DelegationEnded, AuditOutcome.Success, RoutingTexts.EntityName, r.Id.ToString(),
                    $"Delegation {r.Reference} on {s!.Reference} ended ({r.Status}).", newValues: new { r.Reference, Subject = s.Reference, r.Status }, ct: ct);
            await audit.LogAsync(auditAction, AuditOutcome.Success, RoutingTexts.EntityName, r.Id.ToString(),
                $"Routing {r.Reference}: {from} → {r.Status}.", oldValues: new { Status = from },
                newValues: new { r.Reference, r.Purpose, Subject = s!.Reference, r.Status, r.FromUserId, r.ToUserId }, ct: ct);
            if (letterClosed) await documents.OnRecordAccessChangedAsync(DocumentLinkKinds.Correspondence, r.SubjectId, ct);
            if (tx is not null) await tx.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return RoutingErrors.Concurrency;
        }
        counts.Invalidate([r.FromUserId, r.ToUserId]);
        return new RoutingVersionResponse(r.Version);
    }

    // ── helpers ──

    /// <summary>The routing (tracked) and its record; 404 when the caller is not a party or can no longer open the record.</summary>
    private async Task<(Routing? Routing, RoutingSubject? Subject, Error? Error)> LoadAsync(Guid id, CancellationToken ct)
    {
        var r = await db.Routings.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null || (r.FromUserId != Me && r.ToUserId != Me)) return (null, null, RoutingErrors.NotFound);
        var s = await subjects.LoadAsync(r.SubjectKind, r.SubjectId, Viewer, ct);
        return s is null ? (null, null, RoutingErrors.NotFound) : (r, s, null);
    }

    private IReadOnlyList<string> AllowedFor(Routing r, RoutingSubject s, RoutingSettings settings) =>
        RoutingPolicy.AllowedActions(new RoutingFacts(r.Purpose, r.Status, r.CancelCause, r.RequiresAck, r.IsAcknowledged,
            r.FromUserId == Me, r.ToUserId == Me, settings.AllowForward, s.State, s.Kind == RoutingSubjectKinds.Correspondence));

    private Task<bool> HasActiveDelegationAsync(RoutingSubject s, CancellationToken ct) =>
        db.Routings.AnyAsync(r => r.SubjectKind == s.Kind && r.SubjectId == s.Id && r.Purpose == RoutingPurposes.Delegation
                                  && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction), ct);

    /// <summary>03-design §4 recipient table, plus the checks every recipient needs (active, inbox.read, not the sender).</summary>
    private async Task<Classified> ClassifyAsync(RoutingSubject s, string purpose, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var result = new Classified([], [], []);
        var wanted = ids.Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => wanted.Contains(u.Id)).Select(u => new { u.Id, u.IsActive }).ToListAsync(ct);
        var candidates = new List<Guid>();
        foreach (var id in wanted)
        {
            var u = users.FirstOrDefault(x => x.Id == id);
            if (u is null) result.Refused.Add(new(id, RecipientRefusals.NotFound));
            else if (id == Me) result.Refused.Add(new(id, RecipientRefusals.Self));
            else if (!u.IsActive) result.Refused.Add(new(id, RecipientRefusals.Inactive));
            else candidates.Add(id);
        }
        var inbox = await holders.AmongAsync(Permissions.Inbox.Read, candidates, ct);
        foreach (var id in candidates.Where(u => !inbox.Contains(u)))
            result.Refused.Add(new(id, RecipientRefusals.NoInboxAccess));
        candidates = [.. candidates.Where(inbox.Contains)];
        if (purpose == RoutingPurposes.Delegation && s.Kind == RoutingSubjectKinds.Task && s.TaskAssigneeId is { } assignee && candidates.Remove(assignee))
            result.Refused.Add(new(assignee, "already_responsible"));
        if (purpose == RoutingPurposes.Transfer)
        {
            var current = s.Kind == RoutingSubjectKinds.Task ? s.TaskAssigneeId : s.ItemOwnerId;
            if (current is { } cur && candidates.Remove(cur)) result.Refused.Add(new(cur, "already_responsible"));
        }
        if (candidates.Count == 0) return result;

        var sees = await subjects.WhoCanSeeAsync(s, candidates, ct);
        var readPermission = s.Kind switch
        {
            RoutingSubjectKinds.Task => Permissions.Tasks.Read,
            RoutingSubjectKinds.Report => Permissions.Reports.Read,
            RoutingSubjectKinds.Correspondence => Permissions.Correspondence.Read,
            RoutingSubjectKinds.Document => Permissions.Documents.Read,
            _ => Permissions.WorkItems.Read,
        };
        // Being sent a restricted record is enough to read it, unless reading was denied (feature 11, 09 RR2, RR4). Whoever takes the
        // work over needs the permission itself.
        var restricted = s.Confidentiality != Confidentiality.Internal;
        var assignable = restricted && purpose is not (RoutingPurposes.Delegation or RoutingPurposes.Transfer);
        var read = await holders.AssignableAmongAsync(readPermission, assignable, candidates, ct);
        if (s.Kind is RoutingSubjectKinds.Task or RoutingSubjectKinds.Correspondence && s.WorkItemId is not null && !s.OpenedByForward)
            read.IntersectWith(await holders.AssignableAmongAsync(Permissions.WorkItems.Read, assignable, candidates, ct));
        // Reports add their readers in the report module (Distribute), never item members here.
        var managesPeople = s.Kind == RoutingSubjectKinds.Document ? await documents.MayAddReadersAsync(s.Id, ct)
            : s.OpenedByForward || s.Kind != RoutingSubjectKinds.Report && s.WorkItemId is not null && !s.Archived && !s.Finished && !s.Cancelled
                            && !s.ItemFinished && (s.ItemOwnerId == Me || Viewer.Manages);
        foreach (var id in candidates)
        {
            var state = RoutingPolicy.RecipientAccess(s.Confidentiality, sees.Contains(id), read.Contains(id), managesPeople);
            if (state == RecipientAccessStates.Ok) result.Ok.Add(id);
            else if (state == RecipientAccessStates.WillBeAdded) result.WillBeAdded.Add(id);
            else result.Refused.Add(new(id, read.Contains(id) || assignable ? RecipientRefusals.CannotAdd : RecipientRefusals.NoRecordAccess));
        }
        return result;
    }

    private async Task<List<string>> RecipientWarningsAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var away = await availability.GetUnavailableAsync(ids.Distinct().ToList(), ct);
        return [.. away.Select(a => $"recipient_not_available:{a.Key}:{a.Value?.ToString("yyyy-MM-dd") ?? ""}")];
    }

    /// <summary>V1: no deadline unless the admin set default working days (&gt; 0).</summary>
    private async Task<DateOnly?> PrefillAsync(string purpose, CancellationToken ct)
    {
        var settings = await settingsStore.GetAsync(ct);
        if (settings.DefaultResponseWorkingDays <= 0 || !RoutingPurposes.Get(purpose).AllowsDue) return null;
        return TaskClock.AddWorkingDays(await workingTime.CalendarAsync(ct), await calendar.TodayAsync(ct), settings.DefaultResponseWorkingDays);
    }

    /// <summary>V6: was the delegate added to a restricted item for this delegation?</summary>
    private async Task<bool> AddedForRoutingAsync(Routing r, RoutingSubject s, CancellationToken ct)
    {
        if (s.WorkItemId is not { } itemId || s.Confidentiality == Confidentiality.Internal) return false;
        var pattern = $"%\"{r.Reference}\"%";   // quoted: RT-2026-1000 must not match RT-2026-10001
        var kinds = new[] { RoutingTexts.AddedAsMemberForRouting, WorkItemActivityKinds.AddedAsMemberForTask };
        var n = (await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM lawms.work_item_activities
            WHERE work_item_id = {itemId} AND kind = ANY({kinds}) AND data::text LIKE {pattern}
            """).ToListAsync(ct)).Single();
        return n > 0;
    }

    private static bool IsUniqueViolation(DbUpdateException e, string constraint) =>
        e.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation } pg && pg.ConstraintName == constraint;
}
