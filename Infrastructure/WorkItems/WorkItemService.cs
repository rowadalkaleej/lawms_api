using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Files;
using Application.Abstractions.Notifications;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;

namespace Infrastructure.WorkItems;

/// <summary>
/// Work item writes (03-design §5–§10). Order in every command (C4): change entities → activity → publish → track →
/// audit last (<see cref="IAuditService.LogAsync"/> saves the unit of work). A stale <c>version</c> gives 409.
/// </summary>
internal sealed class WorkItemService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess access,
    PermissionHolders holders,
    WorkItemReferenceGenerator references,
    WorkItemSettingsStore settingsStore,
    AppCalendar calendar,
    IAvailabilityReader availability,
    IEnumerable<IWorkItemCloseGuard> closeGuards,
    IEnumerable<IWorkItemArchiveGuard> archiveGuards,
    IEnumerable<IWorkItemLifecycleHook> hooks,
    IKpiRecorder kpis,
    INotificationPublisher publisher,
    IPendingActionTracker tracker,
    IAuditService audit,
    IPasswordConfirmation passwords,
    IEnumerable<IDeleteGuard> deleteGuards,
    Documents.DocumentRecordHooks documents,
    IAttachmentFileStore files,
    ILogger<WorkItemService> logger,
    TimeProvider time) : IWorkItemService
{
    private Guid Me => currentUser.UserId;
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private WorkItemViewer Viewer => access.CurrentViewer;

    // ── create / edit ──

    public async Task<Result<CreateWorkItemResponse>> CreateAsync(CreateWorkItemRequest request, CancellationToken ct = default)
    {
        var members = (request.MemberIds ?? []).Distinct().ToList();
        var viewers = (request.ViewerIds ?? []).Distinct().Where(v => !members.Contains(v)).ToList();
        members.Remove(request.OwnerId);
        viewers.Remove(request.OwnerId);
        if (1 + members.Count + viewers.Count > WorkItemLimits.MaxPeople)
            return WorkItemErrors.TooManyPeople;

        if (!await CategoryIsActiveAsync(request.CategoryId, ct))
            return WorkItemErrors.CategoryInvalid;
        if (!(await holders.ActiveAmongAsync(Permissions.WorkItems.Read, [request.OwnerId], ct)).Contains(request.OwnerId))
            return WorkItemErrors.OwnerInvalid;
        // RR1, RR2: a restricted item names its people now, and being named is enough to read it.
        var restricted = request.Confidentiality == Confidentiality.Restricted;
        if (restricted && !request.OnlyMe && !members.Concat(viewers).Append(request.OwnerId).Any(u => u != Me))
            return WorkItemErrors.PeopleRequired;
        var readers = await holders.AssignableAmongAsync(Permissions.WorkItems.Read, restricted, [.. members, .. viewers], ct);
        if (members.Concat(viewers).Any(id => !readers.Contains(id)))
            return WorkItemErrors.PersonInvalid;

        var settings = await settingsStore.GetAsync(ct);
        var today = await calendar.TodayAsync(ct);
        var start = request.StartDate ?? today;
        var due = request.DueDate ?? start.AddDays(settings.DefaultDueDays);
        if (due < start)
            return Error.BadRequest("WorkItem.DueBeforeStart", "The due date must be on or after the start date.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var number = await references.NextAsync(today.Year, ct);
        var item = WorkItem.Create(today.Year, number, request.Title, request.Description, request.CategoryId, request.Priority,
            request.Confidentiality, request.OwnerId, Me, start, due, Now);
        item.SetPeople(members, viewers, Me, Now);
        db.WorkItems.Add(item);
        Activity(item, WorkItemActivityKinds.Created, new { });

        if (item.OwnerId != Me)
            Notify(item, NotificationTypes.WorkItemOwnerAssigned, [item.OwnerId]);
        Notify(item, NotificationTypes.WorkItemPeopleAdded, members, ("role", WorkItemRoles.Member));
        Notify(item, NotificationTypes.WorkItemPeopleAdded, viewers, ("role", WorkItemRoles.Viewer));
        await OpenStartActionAsync(item, ct);

        await audit.LogAsync(AuditAction.WorkItemCreated, AuditOutcome.Success, WorkItemTexts.EntityName, item.Id.ToString(),
            $"Created work item {item.Reference}.", newValues: new
            {
                item.Reference, item.CategoryId, item.Priority, item.Confidentiality, item.OwnerId,
                Members = members.Count, Viewers = viewers.Count, item.StartDate, item.DueDate,
            }, ct: ct);
        await tx.CommitAsync(ct);

        return new CreateWorkItemResponse(item.Id, item.Reference, await WarningsAsync(item, ct));
    }

    public async Task<Result<VersionResponse>> UpdateAsync(Guid id, UpdateWorkItemRequest request, CancellationToken ct = default)
    {
        var (item, error) = await LoadAsOwnerAsync(id, request.Version, ct);
        if (item is null) return error!;

        if (request.CategoryId != item.CategoryId && !await CategoryIsActiveAsync(request.CategoryId, ct))
            return WorkItemErrors.CategoryInvalid;
        if (request.DueDate < request.StartDate)
            return Error.BadRequest("WorkItem.DueBeforeStart", "The due date must be on or after the start date.");

        var changes = new List<object>();
        void Track(string name, object? old, object? @new, bool hide = false)
        {
            if (!Equals(old, @new))
                changes.Add(hide ? new { name, changed = true } : new { name, old, @new });
        }
        var newTitle = request.Title.Trim();
        var newDescription = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        Track("title", item.Title, newTitle);
        Track("description", item.Description, newDescription, hide: true);
        Track("categoryId", item.CategoryId, request.CategoryId);
        Track("priority", item.Priority, request.Priority);
        Track("startDate", item.StartDate, request.StartDate);
        Track("dueDate", item.DueDate, request.DueDate);
        if (changes.Count == 0)
            return new VersionResponse(item.Version, await WarningsAsync(item, ct));

        var oldPriority = item.Priority;
        var oldDue = item.DueDate;
        var oldTitle = item.Title;
        var updated = item.UpdateDetails(newTitle, newDescription, request.CategoryId, request.Priority, request.StartDate, request.DueDate, Now);
        if (updated.IsFailure) return updated.Error;

        Activity(item, WorkItemActivityKinds.DetailsChanged, new { fields = changes });
        if (oldPriority != item.Priority)
        {
            if (Priorities.Rank(item.Priority) > Priorities.Rank(Priorities.High))
                await tracker.ResolveAllAsync(WorkItemPendingKinds.Start, item.Id.ToString(), PendingActionOutcome.Cancelled, ct);
            foreach (var kind in WorkItemPendingKinds.All)
                await tracker.ChangePriorityAsync(kind, item.Id.ToString(), item.Priority, ct);
        }
        if (oldDue != item.DueDate)
            foreach (var kind in WorkItemPendingKinds.All)
                await tracker.ChangeDueAsync(kind, item.Id.ToString(), item.DueDate, ct);
        if (oldTitle != item.Title && item.Confidentiality == Confidentiality.Internal)
            await RetitlePendingAsync(item, ct);

        var saved = await CommitAsync(() => audit.LogAsync(AuditAction.WorkItemUpdated, AuditOutcome.Success, WorkItemTexts.EntityName,
            item.Id.ToString(), $"Changed work item {item.Reference}.",
            newValues: new { item.Reference, Fields = changes }, ct: ct));
        return saved.IsFailure ? saved.Error : new VersionResponse(item.Version, await WarningsAsync(item, ct));
    }

    // ── lifecycle ──

    public Task<Result<VersionResponse>> StartAsync(Guid id, uint version, CancellationToken ct = default) =>
        ChangeStatusAsync(id, version, null, (i, _) => i.Start(Now), PendingActionOutcome.Acted, ct);

    public Task<Result<VersionResponse>> HoldAsync(Guid id, ReasonRequest request, CancellationToken ct = default) =>
        ChangeStatusAsync(id, request.Version, request.Reason, (i, r) => i.Hold(r!, Now), PendingActionOutcome.Acted, ct, reasonRequired: true);

    public Task<Result<VersionResponse>> ResumeAsync(Guid id, uint version, CancellationToken ct = default) =>
        ChangeStatusAsync(id, version, null, (i, _) => i.Resume(Now), null, ct);

    public Task<Result<VersionResponse>> CancelAsync(Guid id, ReasonRequest request, CancellationToken ct = default) =>
        ChangeStatusAsync(id, request.Version, request.Reason, (i, r) => i.Cancel(r!, Now), PendingActionOutcome.Cancelled, ct, reasonRequired: true);

    public Task<Result<VersionResponse>> ReopenAsync(Guid id, ReasonRequest request, CancellationToken ct = default) =>
        ChangeStatusAsync(id, request.Version, request.Reason, (i, r) => i.Reopen(r!, Now), null, ct, reasonRequired: true,
            after: i => kpis.WorkItemReopenedAsync(i, ct));   // feature 08: the result fact leaves the KPIs

    private async Task<Result<VersionResponse>> ChangeStatusAsync(Guid id, uint version, string? reason, Func<WorkItem, string?, Result> move,
        PendingActionOutcome? resolveStart, CancellationToken ct, bool reasonRequired = false, Func<WorkItem, Task>? after = null)
    {
        if (reasonRequired && !ValidText(reason, WorkItemLimits.ReasonMin, WorkItemLimits.ReasonMax))
            return WorkItemErrors.ReasonRequired;
        var (item, error) = await LoadAsOwnerAsync(id, version, ct, allowFinished: true);
        if (item is null) return error!;

        var from = item.Status;
        var moved = move(item, reason?.Trim());
        if (moved.IsFailure) return moved.Error;

        Activity(item, WorkItemActivityKinds.StatusChanged, new { from, to = item.Status, reason = reason?.Trim() });
        NotifyStatus(item);
        if (resolveStart is { } outcome)
            await tracker.ResolveAllAsync(WorkItemPendingKinds.Start, item.Id.ToString(), outcome, ct);
        if (item.Status == WorkItemStatuses.Cancelled)
        {
            await CloseUpdateRequestsAsync(item, WorkItemUpdateRequest.ClosedCancelled, PendingActionOutcome.Cancelled, ct);
            await FinishedAsync(item, reason!.Trim(), ct);
        }
        if (after is not null) await after(item);

        return await SaveStatusAsync(item, from, reason, ct);
    }

    private async Task<Result<VersionResponse>> SaveStatusAsync(WorkItem item, string from, string? reason, CancellationToken ct)
    {
        var saved = await CommitAsync(() => audit.LogAsync(AuditAction.WorkItemStatusChanged, AuditOutcome.Success, WorkItemTexts.EntityName,
            item.Id.ToString(), $"Work item {item.Reference}: {from} → {item.Status}.",
            oldValues: new { Status = from }, newValues: new { item.Status, Reason = reason?.Trim() }, ct: ct));
        return saved.IsFailure ? saved.Error : new VersionResponse(item.Version, []);
    }

    public async Task<Result<CloseWorkItemResponse>> CloseAsync(Guid id, CloseWorkItemRequest request, CancellationToken ct = default)
    {
        if (!ValidText(request.Outcome, WorkItemLimits.ReasonMin, WorkItemLimits.OutcomeMax))
            return Error.BadRequest("WorkItem.OutcomeRequired", "Describe the outcome (3 to 4,000 characters).");
        var (item, error) = await LoadAsOwnerAsync(id, request.Version, ct);
        if (item is null) return error!;
        if (item.Status == WorkItemStatuses.InReview) return WorkItemErrors.ClosurePending;
        if (!item.CanClose) return WorkItemErrors.InvalidTransition;

        var blocking = new List<string>();
        foreach (var guard in closeGuards)
            blocking.AddRange(await guard.BlockingWorkAsync(item.Id, ct));
        if (blocking.Count > 0 && !ValidText(request.ExceptionReason, WorkItemLimits.ReasonMin, WorkItemLimits.ReasonMax))
            return WorkItemErrors.ExceptionRequiredFor(blocking);
        var exception = blocking.Count > 0 ? request.ExceptionReason!.Trim() : null;

        var settings = await settingsStore.GetAsync(ct);
        var direct = settings.ClosureApproval == ClosureApprovalModes.None || Viewer.Has(Permissions.WorkItems.CloseWithoutApproval);
        var from = item.Status;

        if (direct)
        {
            var closed = item.Close(request.Outcome, exception, Me, Now);
            if (closed.IsFailure) return closed.Error;
            Activity(item, WorkItemActivityKinds.StatusChanged, new { from, to = item.Status, outcome = item.Outcome, exceptionReason = exception });
            NotifyStatus(item);
            await tracker.ResolveAllAsync(WorkItemPendingKinds.Start, item.Id.ToString(), PendingActionOutcome.Acted, ct);
            await CloseUpdateRequestsAsync(item, WorkItemUpdateRequest.ClosedCancelled, PendingActionOutcome.Cancelled, ct);
            await FinishedAsync(item, exception ?? item.Outcome ?? "", ct);
            var saved = await SaveStatusAsync(item, from, null, ct);
            return saved.IsFailure ? saved.Error : new CloseWorkItemResponse(item.Status, item.Version);
        }

        if (request.ApproverId is not { } approverId)
            return WorkItemErrors.ApproverRequired;
        if (!await IsValidApproverAsync(item.Id, approverId, ct))
            return WorkItemErrors.ApproverInvalid;

        var sent = item.SendForClosureApproval(Now);
        if (sent.IsFailure) return sent.Error;
        var closure = WorkItemClosureRequest.Create(item.Id, Me, approverId, request.Outcome, exception, Now);
        db.WorkItemClosureRequests.Add(closure);
        Activity(item, WorkItemActivityKinds.ClosureRequested, new { approverId, outcome = closure.Outcome, exceptionReason = exception });
        Notify(item, NotificationTypes.WorkItemClosureRequested, [approverId]);
        var (titleEn, titleAr) = WorkItemTexts.PendingTitle(item);
        await tracker.OpenAsync(new PendingActionRequest(WorkItemPendingKinds.ClosureApproval, item.Id.ToString(), item.Reference,
            titleEn, titleAr, WorkItemTexts.Link(item.Reference), approverId, Me, item.Priority, item.DueDate), ct);

        var result = await CommitAsync(() => audit.LogAsync(AuditAction.WorkItemClosureRequested, AuditOutcome.Success, WorkItemTexts.EntityName,
            item.Id.ToString(), $"Asked to approve closing work item {item.Reference}.",
            newValues: new { item.Reference, ApproverId = approverId, HasException = exception is not null }, ct: ct));
        return result.IsFailure ? result.Error : new CloseWorkItemResponse(item.Status, item.Version);
    }

    public async Task<Result> ApproveClosureAsync(Guid id, string? note, CancellationToken ct = default)
    {
        if (note is { Length: > WorkItemLimits.ReasonMax }) return WorkItemErrors.ReasonRequired;
        var (item, closure, error) = await LoadPendingClosureForApproverAsync(id, ct);
        if (item is null) return error!;

        var closed = item.Close(closure!.Outcome, closure.ExceptionReason, Me, Now);
        if (closed.IsFailure) return closed.Error;
        closure.Decide(ClosureRequestStatuses.Approved, Me, note, Now);
        Activity(item, WorkItemActivityKinds.ClosureApproved, new { note = closure.DecisionNote });
        Notify(item, NotificationTypes.WorkItemClosureDecided, [item.OwnerId, closure.RequestedById], ("decision", ClosureRequestStatuses.Approved));
        NotifyStatus(item);
        await tracker.ResolveAllAsync(WorkItemPendingKinds.ClosureApproval, item.Id.ToString(), PendingActionOutcome.Acted, ct);
        await tracker.ResolveAllAsync(WorkItemPendingKinds.Start, item.Id.ToString(), PendingActionOutcome.Acted, ct);
        await CloseUpdateRequestsAsync(item, WorkItemUpdateRequest.ClosedCancelled, PendingActionOutcome.Cancelled, ct);
        await FinishedAsync(item, closure.ExceptionReason ?? closure.Outcome, ct);

        return await CommitAsync(() => audit.LogAsync(AuditAction.WorkItemClosureDecided, AuditOutcome.Success, WorkItemTexts.EntityName,
            item.Id.ToString(), $"Approved closing work item {item.Reference}.",
            newValues: new { item.Reference, Decision = ClosureRequestStatuses.Approved }, ct: ct));
    }

    public async Task<Result> RejectClosureAsync(Guid id, string note, CancellationToken ct = default)
    {
        if (!ValidText(note, WorkItemLimits.ReasonMin, WorkItemLimits.ReasonMax)) return WorkItemErrors.ReasonRequired;
        var (item, closure, error) = await LoadPendingClosureForApproverAsync(id, ct);
        if (item is null) return error!;

        var back = item.BackFromReview(Now);
        if (back.IsFailure) return back.Error;
        closure!.Decide(ClosureRequestStatuses.Rejected, Me, note, Now);
        Activity(item, WorkItemActivityKinds.ClosureRejected, new { note = closure.DecisionNote });
        Notify(item, NotificationTypes.WorkItemClosureDecided, [item.OwnerId, closure.RequestedById], ("decision", ClosureRequestStatuses.Rejected));
        await tracker.ResolveAllAsync(WorkItemPendingKinds.ClosureApproval, item.Id.ToString(), PendingActionOutcome.Acted, ct);

        return await CommitAsync(() => audit.LogAsync(AuditAction.WorkItemClosureDecided, AuditOutcome.Success, WorkItemTexts.EntityName,
            item.Id.ToString(), $"Rejected closing work item {item.Reference}.",
            newValues: new { item.Reference, Decision = ClosureRequestStatuses.Rejected }, ct: ct));
    }

    public async Task<Result> WithdrawClosureAsync(Guid id, CancellationToken ct = default)
    {
        var (item, error) = await LoadAsOwnerAsync(id, null, ct, allowFinished: true);
        if (item is null) return error!;
        var closure = await db.WorkItemClosureRequests.FirstOrDefaultAsync(r => r.WorkItemId == item.Id && r.Status == ClosureRequestStatuses.Pending, ct);
        if (closure is null) return WorkItemErrors.NoPendingClosure;

        var back = item.BackFromReview(Now);
        if (back.IsFailure) return back.Error;
        closure.Decide(ClosureRequestStatuses.Withdrawn, Me, null, Now);
        Activity(item, WorkItemActivityKinds.ClosureWithdrawn, new { });
        await tracker.ResolveAllAsync(WorkItemPendingKinds.ClosureApproval, item.Id.ToString(), PendingActionOutcome.Cancelled, ct);

        return await CommitAsync(() => audit.LogAsync(AuditAction.WorkItemClosureDecided, AuditOutcome.Success, WorkItemTexts.EntityName,
            item.Id.ToString(), $"Withdrew the closure request of work item {item.Reference}.",
            newValues: new { item.Reference, Decision = ClosureRequestStatuses.Withdrawn }, ct: ct));
    }

    // ── ownership, people, confidentiality ──

    public async Task<Result<VersionResponse>> TransferAsync(Guid id, TransferWorkItemRequest request, CancellationToken ct = default)
    {
        if (!ValidText(request.Reason, WorkItemLimits.ReasonMin, WorkItemLimits.ReasonMax)) return WorkItemErrors.ReasonRequired;
        var (item, error) = await LoadVisibleAsync(id, request.Version, ct);
        if (item is null) return error!;
        if (!Viewer.Has(Permissions.WorkItems.Transfer)) return WorkItemErrors.NotOwner;
        if (!(await holders.ActiveAmongAsync(Permissions.WorkItems.Read, [request.NewOwnerId], ct)).Contains(request.NewOwnerId))
            return WorkItemErrors.OwnerInvalid;
        var saved = await MoveOwnerAsync(item, request.NewOwnerId, request.Reason.Trim(), AuditAction.WorkItemOwnershipTransferred, ct);
        return saved.IsFailure ? saved.Error : new VersionResponse(item.Version, await WarningsAsync(item, ct));
    }

    public async Task<Result> HandOverAsync(string reference, Guid newOwnerId, string reason, CancellationToken ct = default)
    {
        if (!Viewer.Has(Permissions.WorkItems.Transfer) || newOwnerId == Me) return HandoverErrors.NotFound;
        var item = await Handovers.LeftBehind.WorkItems(db).Include(w => w.People).FirstOrDefaultAsync(w => w.Reference == reference, ct);
        if (item is null) return HandoverErrors.NotFound;
        if (!(await holders.ActiveAmongAsync(Permissions.WorkItems.Read, [newOwnerId], ct)).Contains(newOwnerId)) return HandoverErrors.NewOwnerInvalid;
        return await MoveOwnerAsync(item, newOwnerId, reason, AuditAction.RecordHandedOver, ct);
    }

    private async Task<Result> MoveOwnerAsync(WorkItem item, Guid newOwnerId, string reason, AuditAction action, CancellationToken ct)
    {
        var previous = item.OwnerId;
        var moved = item.TransferTo(newOwnerId, Me, Now);
        if (moved.IsFailure) return moved.Error;

        Activity(item, WorkItemActivityKinds.OwnershipTransferred, new { fromUserId = previous, toUserId = item.OwnerId, reason });
        if (item.OwnerId != Me) Notify(item, NotificationTypes.WorkItemOwnerAssigned, [item.OwnerId]);
        Notify(item, NotificationTypes.WorkItemOwnershipRemoved, [previous]);
        await tracker.ResolveAllAsync(WorkItemPendingKinds.Start, item.Id.ToString(), PendingActionOutcome.Reassigned, ct);
        await CloseUpdateRequestsAsync(item, WorkItemUpdateRequest.ClosedReassigned, PendingActionOutcome.Reassigned, ct);
        await OpenStartActionAsync(item, ct);

        return await CommitAsync(() => audit.LogAsync(action, AuditOutcome.Success, WorkItemTexts.EntityName,
            item.Id.ToString(), $"Transferred work item {item.Reference}.",
            oldValues: new { OwnerId = previous }, newValues: new { item.OwnerId, Reason = reason }, ct: ct));
    }

    public async Task<Result<VersionResponse>> SetPeopleAsync(Guid id, SetPeopleRequest request, CancellationToken ct = default)
    {
        var (item, error) = await LoadAsOwnerAsync(id, request.Version, ct);
        if (item is null) return error!;

        var members = (request.Members ?? []).Distinct().ToList();
        var viewers = (request.Viewers ?? []).Distinct().Where(v => !members.Contains(v)).ToList();
        if (members.Contains(item.OwnerId) || viewers.Contains(item.OwnerId))
        {
            members.Remove(item.OwnerId);
            viewers.Remove(item.OwnerId);
        }
        var removeCreator = request.RemoveCreator && item.CreatedById != item.OwnerId && !members.Contains(item.CreatedById) && !viewers.Contains(item.CreatedById);
        if (request.RemoveCreator && item.Confidentiality != Confidentiality.Restricted)
            return Error.BadRequest("WorkItem.CreatorRemovalNotAllowed", "The creator can only be removed from a restricted work item.");
        if (removeCreator && !ValidText(request.RemovalReason, WorkItemLimits.ReasonMin, WorkItemLimits.ReasonMax))
            return WorkItemErrors.ReasonRequired;

        var keepsCreator = !removeCreator && item.IsOnItem(item.CreatedById) && item.CreatedById != item.OwnerId
                           && !members.Contains(item.CreatedById) && !viewers.Contains(item.CreatedById);
        if (1 + members.Count + viewers.Count + (keepsCreator ? 1 : 0) > WorkItemLimits.MaxPeople)
            return WorkItemErrors.TooManyPeople;

        var current = item.People.Where(p => p.Role is WorkItemRoles.Member or WorkItemRoles.Viewer).Select(p => p.UserId).ToHashSet();
        var newcomers = members.Concat(viewers).Where(u => !current.Contains(u)).ToList();
        var readers = await holders.AssignableAmongAsync(Permissions.WorkItems.Read, item.Confidentiality != Confidentiality.Internal, newcomers, ct);
        if (newcomers.Any(u => !readers.Contains(u)))
            return WorkItemErrors.PersonInvalid;

        var staying = new HashSet<Guid>(members.Concat(viewers)) { item.OwnerId };
        if (!removeCreator) staying.Add(item.CreatedById);
        var leaving = item.People.Select(p => p.UserId).Where(u => !staying.Contains(u)).ToList();
        var blockingTasks = new List<string>();
        foreach (var hook in hooks)
            blockingTasks.AddRange(await hook.BlockingPeopleRemovalAsync(item, leaving, ct));
        if (blockingTasks.Count > 0)
            return WorkItemErrors.PersonHasOpenTasks([.. blockingTasks.Distinct()]);

        var rolesBefore = item.People.ToDictionary(p => p.UserId, p => p.Role);
        var (added, removed) = item.SetPeople(members, viewers, Me, Now);
        var creatorRemoved = removeCreator && item.RemoveCreatorAccess(Now);
        var rolesAfter = item.People.ToDictionary(p => p.UserId, p => p.Role);
        if (rolesBefore.Count == rolesAfter.Count && rolesBefore.All(kv => rolesAfter.TryGetValue(kv.Key, out var r) && r == kv.Value))
        {
            db.Entry(item).State = EntityState.Unchanged;
            return new VersionResponse(item.Version, await WarningsAsync(item, ct));
        }

        var reason = string.IsNullOrWhiteSpace(request.RemovalReason) ? null : request.RemovalReason.Trim();
        if (added.Count > 0)
            Activity(item, WorkItemActivityKinds.PeopleAdded, new
            {
                people = added.Select(u => new { userId = u, role = item.RoleOf(u) }),
            });
        var gone = creatorRemoved ? [.. removed, item.CreatedById] : removed;
        if (gone.Count > 0)
            Activity(item, WorkItemActivityKinds.PeopleRemoved, new { userIds = gone.Distinct(), reason });

        Notify(item, NotificationTypes.WorkItemPeopleAdded, [.. added.Where(u => item.RoleOf(u) == WorkItemRoles.Member)], ("role", WorkItemRoles.Member));
        Notify(item, NotificationTypes.WorkItemPeopleAdded, [.. added.Where(u => item.RoleOf(u) == WorkItemRoles.Viewer)], ("role", WorkItemRoles.Viewer));
        foreach (var userId in gone.Distinct().Where(u => !item.IsOnItem(u)))
            foreach (var kind in WorkItemPendingKinds.All)
                await tracker.ResolveAsync(kind, item.Id.ToString(), userId, PendingActionOutcome.Reassigned, ct);
        var left = gone.Distinct().Where(u => !item.IsOnItem(u)).ToList();
        if (left.Count > 0)
            foreach (var hook in hooks)
                await hook.OnPeopleRemovedAsync(item, left, ct);

        var saved = await CommitAccessAsync(item, () => audit.LogAsync(AuditAction.WorkItemPeopleChanged, AuditOutcome.Success, WorkItemTexts.EntityName,
            item.Id.ToString(), $"Changed the people on work item {item.Reference}.",
            newValues: new { item.Reference, Added = added, Removed = gone, CreatorRemoved = creatorRemoved, Reason = reason }, ct: ct), ct);
        return saved.IsFailure ? saved.Error : new VersionResponse(item.Version, await WarningsAsync(item, ct));
    }

    public async Task<Result<VersionResponse>> ChangeConfidentialityAsync(Guid id, ChangeConfidentialityRequest request, CancellationToken ct = default)
    {
        var (item, error) = await LoadAsOwnerAsync(id, request.Version, ct);
        if (item is null) return error!;
        if (request.Confidentiality == item.Confidentiality)
            return new VersionResponse(item.Version, []);
        var lowering = Confidentiality.Level(request.Confidentiality) < Confidentiality.Level(item.Confidentiality);
        if (lowering && !ValidText(request.Reason, WorkItemLimits.ReasonMin, WorkItemLimits.ReasonMax))
            return WorkItemErrors.ReasonRequired;

        var from = item.Confidentiality;
        // Q5 (feature 06): raising adds the people of open tasks and events as members.
        var toAdd = new List<Guid>();
        if (!lowering)
            foreach (var hook in hooks)
                toAdd.AddRange(await hook.PeopleToAddOnRaiseAsync(item, request.Confidentiality, ct));
        if (!lowering)   // RR1: someone is named, is already on the item, or "only me" is confirmed
        {
            var named = (request.MemberIds ?? []).Distinct().Where(u => !item.IsOnItem(u)).ToList();
            if ((await holders.AssignableAmongAsync(Permissions.WorkItems.Read, true, named, ct)).Count != named.Count)
                return WorkItemErrors.PersonInvalid;
            toAdd.AddRange(named);
            if (!request.OnlyMe && !item.People.Select(p => p.UserId).Concat(toAdd).Any(u => u != Me))
                return WorkItemErrors.PeopleRequired;
        }
        toAdd = [.. toAdd.Distinct()];
        if (item.People.Count + toAdd.Count > WorkItemLimits.MaxPeople)
            return WorkItemErrors.TooManyPeople;
        var changed = item.ChangeConfidentiality(request.Confidentiality, Now);
        if (changed.IsFailure) return changed.Error;
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        Activity(item, WorkItemActivityKinds.ConfidentialityChanged, new { from, to = item.Confidentiality, reason });
        var addedMembers = item.AddMembers(toAdd, Me, Now);
        if (addedMembers.Count > 0)
        {
            Activity(item, WorkItemActivityKinds.AddedAsMemberForTask, new
            {
                people = addedMembers.Select(u => new { userId = u, role = WorkItemRoles.Member }), reason = "confidentiality_raised",
            });
            Notify(item, NotificationTypes.WorkItemPeopleAdded, [.. addedMembers], ("role", WorkItemRoles.Member));
        }
        foreach (var hook in hooks)
            await hook.OnChangedAsync(item, ct);
        Notify(item, NotificationTypes.WorkItemConfidentialityChanged, [item.OwnerId, .. item.PeopleWithRole(WorkItemRoles.Member)]);
        await RetitlePendingAsync(item, ct);

        var saved = await CommitAccessAsync(item, () => audit.LogAsync(AuditAction.WorkItemConfidentialityChanged, AuditOutcome.Success, WorkItemTexts.EntityName,
            item.Id.ToString(), $"Confidentiality of work item {item.Reference}: {from} → {item.Confidentiality}.",
            oldValues: new { Confidentiality = from }, newValues: new { item.Confidentiality, Reason = reason, AddedMembers = addedMembers }, ct: ct), ct);
        return saved.IsFailure ? saved.Error : new VersionResponse(item.Version, []);
    }

    // ── updates, update requests, comments ──

    public async Task<Result<UpdateItem>> PostUpdateAsync(Guid id, PostUpdateRequest request, CancellationToken ct = default)
    {
        if (!WorkItemUpdateKinds.IsValid(request.Kind) || !ValidText(request.Body, WorkItemLimits.ReasonMin, WorkItemLimits.UpdateMax))
            return Error.BadRequest("WorkItem.UpdateInvalid", "Choose a kind and write 3 to 2,000 characters.");
        var (item, error) = await LoadVisibleAsync(id, null, ct);
        if (item is null) return error!;
        if (item.IsArchived) return WorkItemErrors.Archived;
        if (!WorkItemPolicy.CanPostUpdate(State(item), Viewer))
            return item.Status == WorkItemStatuses.Cancelled ? WorkItemErrors.InvalidTransition : WorkItemErrors.NotOwner;

        var update = WorkItemUpdate.Create(item.Id, request.Kind, request.Body, Me, Now);
        db.WorkItemUpdates.Add(update);
        Activity(item, WorkItemActivityKinds.UpdatePosted, new { kind = update.Kind, updateId = update.Id });
        if (item.OwnerId == Me)
        {
            var open = await db.WorkItemUpdateRequests.Where(r => r.WorkItemId == item.Id && r.ClosedAtUtc == null).ToListAsync(ct);
            foreach (var r in open)
                r.Close(WorkItemUpdateRequest.ClosedAnswered, update.Id, Now);
            if (open.Count > 0)
                await tracker.ResolveAsync(WorkItemPendingKinds.UpdateRequest, item.Id.ToString(), Me, PendingActionOutcome.Acted, ct);
        }
        await db.SaveChangesAsync(ct);

        var author = (await People.RefsAsync(db, [Me], ct)).GetValueOrDefault(Me);
        return new UpdateItem(update.Id, update.Kind, update.Body, author, update.CreatedAtUtc);
    }

    public async Task<Result> RequestUpdateAsync(Guid id, string? message, CancellationToken ct = default)
    {
        if (message is { Length: > WorkItemLimits.ReasonMax })
            return Error.BadRequest("WorkItem.MessageTooLong", "The message can be at most 1,000 characters.");
        var (item, error) = await LoadVisibleAsync(id, null, ct);
        if (item is null) return error!;
        if (item.IsArchived) return WorkItemErrors.Archived;
        if (!Viewer.Manages) return WorkItemErrors.NotOwner;
        if (item.OwnerId == Me) return WorkItemErrors.CannotRequestOwnUpdate;
        if (!item.CanEdit) return WorkItemErrors.InvalidTransition;
        if (await db.WorkItemUpdateRequests.AnyAsync(r => r.WorkItemId == item.Id && r.RequestedById == Me && r.ClosedAtUtc == null, ct))
            return WorkItemErrors.UpdateRequestOpen;

        var request = WorkItemUpdateRequest.Create(item.Id, Me, item.OwnerId, message, Now);
        db.WorkItemUpdateRequests.Add(request);
        Activity(item, WorkItemActivityKinds.UpdateRequested, new { requestId = request.Id });
        Notify(item, NotificationTypes.WorkItemUpdateRequested, [item.OwnerId]);
        var (titleEn, titleAr) = WorkItemTexts.PendingTitle(item);
        await tracker.OpenAsync(new PendingActionRequest(WorkItemPendingKinds.UpdateRequest, item.Id.ToString(), item.Reference,
            titleEn, titleAr, WorkItemTexts.Link(item.Reference), item.OwnerId, Me, item.Priority, item.DueDate), ct);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result<CommentItem>> AddCommentAsync(Guid id, CommentRequest request, CancellationToken ct = default)
    {
        if (!ValidText(request.Body, 1, WorkItemLimits.CommentMax))
            return Error.BadRequest("WorkItem.CommentInvalid", "Write 1 to 4,000 characters.");
        var (item, error) = await LoadVisibleAsync(id, null, ct);
        if (item is null) return error!;
        if (item.IsArchived) return WorkItemErrors.Archived;
        if (!WorkItemPolicy.CanComment(State(item))) return WorkItemErrors.InvalidTransition;

        var mentions = (request.MentionedUserIds ?? []).Distinct().Where(u => u != Me).ToList();
        if (mentions.Count > 20 || !await AllCanSeeAsync(item.Id, mentions, ct))
            return WorkItemErrors.MentionInvalid;

        var comment = WorkItemComment.Create(item.Id, Me, request.Body, mentions, Now);
        db.WorkItemComments.Add(comment);
        Notify(item, NotificationTypes.WorkItemMentioned, mentions);
        await db.SaveChangesAsync(ct);
        return await ToCommentAsync(comment, ct);
    }

    public async Task<Result<CommentItem>> EditCommentAsync(Guid id, Guid commentId, CommentRequest request, CancellationToken ct = default)
    {
        if (!ValidText(request.Body, 1, WorkItemLimits.CommentMax))
            return Error.BadRequest("WorkItem.CommentInvalid", "Write 1 to 4,000 characters.");
        var (item, error) = await LoadVisibleAsync(id, null, ct);
        if (item is null) return error!;
        if (item.IsArchived) return WorkItemErrors.Archived;
        var comment = await db.WorkItemComments.FirstOrDefaultAsync(c => c.Id == commentId && c.WorkItemId == item.Id, ct);
        if (comment is null) return WorkItemErrors.CommentNotFound;
        if (comment.AuthorId != Me || comment.IsDeleted) return WorkItemErrors.CommentNotEditable;

        var mentions = (request.MentionedUserIds ?? []).Distinct().Where(u => u != Me).ToList();
        if (mentions.Count > 20 || !await AllCanSeeAsync(item.Id, mentions, ct))
            return WorkItemErrors.MentionInvalid;
        var before = comment.MentionedUserIds.ToHashSet();
        comment.Edit(request.Body, mentions, Now);
        Notify(item, NotificationTypes.WorkItemMentioned, [.. mentions.Where(m => !before.Contains(m))]);
        await db.SaveChangesAsync(ct);
        return await ToCommentAsync(comment, ct);
    }

    public async Task<Result> DeleteCommentAsync(Guid id, Guid commentId, CancellationToken ct = default)
    {
        var (item, error) = await LoadVisibleAsync(id, null, ct);
        if (item is null) return error!;
        if (item.IsArchived) return WorkItemErrors.Archived;
        var comment = await db.WorkItemComments.FirstOrDefaultAsync(c => c.Id == commentId && c.WorkItemId == item.Id, ct);
        if (comment is null) return WorkItemErrors.CommentNotFound;
        if (comment.AuthorId != Me || comment.IsDeleted) return WorkItemErrors.CommentNotEditable;
        comment.Delete(Now);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    // ── helpers ──

    private WorkItemState State(WorkItem item, Guid? pendingApprover = null) =>
        new(item.Status, item.Confidentiality, item.IsArchived, item.OwnerId, item.RoleOf(Me), pendingApprover, false, false);

    // ── archive and delete (11) ──

    public async Task<Result<VersionResponse>> ArchiveAsync(Guid id, ReasonRequest request, CancellationToken ct = default)
    {
        if (!ValidText(request.Reason, WorkItemLimits.ReasonMin, WorkItemLimits.ReasonMax))
            return WorkItemErrors.ReasonRequired;
        var (item, error) = await LoadVisibleAsync(id, request.Version, ct);
        if (item is null) return error!;
        if (request.Version != item.Version) return WorkItemErrors.Concurrency;
        var reason = request.Reason!.Trim();
        var blocking = new List<string>();
        foreach (var guard in archiveGuards)
            blocking.AddRange(await guard.BlockingArchiveAsync(item.Id, ct));
        if (blocking.Count > 0 && !item.IsArchived && WorkItemStatuses.IsFinished(item.Status)) return WorkItemErrors.ArchiveBlocked(blocking);
        var archived = item.Archive(reason, Me, Now);
        if (archived.IsFailure) return archived.Error;

        Activity(item, WorkItemActivityKinds.Archived, new { reason });
        foreach (var hook in hooks)
            await hook.OnChangedAsync(item, ct);
        Notify(item, NotificationTypes.WorkItemArchived, [item.OwnerId, .. item.PeopleWithRole(WorkItemRoles.Member)]);
        var saved = await CommitAccessAsync(item, () => audit.LogAsync(AuditAction.WorkItemArchived, AuditOutcome.Success, WorkItemTexts.EntityName,
            item.Id.ToString(), $"Archived work item {item.Reference}.", newValues: new { item.Reference, item.Status, Reason = reason }, ct: ct), ct);
        return saved.IsFailure ? saved.Error : new VersionResponse(item.Version, []);
    }

    public async Task<Result<VersionResponse>> UnarchiveAsync(Guid id, ReasonRequest request, CancellationToken ct = default)
    {
        if (!ValidText(request.Reason, WorkItemLimits.ReasonMin, WorkItemLimits.ReasonMax))
            return WorkItemErrors.ReasonRequired;
        var (item, error) = await LoadVisibleAsync(id, request.Version, ct);
        if (item is null) return error!;
        if (request.Version != item.Version) return WorkItemErrors.Concurrency;
        var reason = request.Reason!.Trim();
        var restored = item.Unarchive(Now);
        if (restored.IsFailure) return restored.Error;

        Activity(item, WorkItemActivityKinds.Unarchived, new { reason });
        Notify(item, NotificationTypes.WorkItemUnarchived, [item.OwnerId, .. item.PeopleWithRole(WorkItemRoles.Member)]);
        var saved = await CommitAsync(() => audit.LogAsync(AuditAction.WorkItemUnarchived, AuditOutcome.Success, WorkItemTexts.EntityName,
            item.Id.ToString(), $"Restored work item {item.Reference} from the archive.", newValues: new { item.Reference, item.Status, Reason = reason },
            ct: ct));
        return saved.IsFailure ? saved.Error : new VersionResponse(item.Version, []);
    }

    /// <summary>
    /// Permanent delete (11 §6): archived long enough, typed reference, password step-up, guards; then one transaction that
    /// writes the tombstone, removes the item (children cascade), its pending actions and in-app notifications, and audits.
    /// Files are deleted after commit; the maintenance job finishes any that failed. Its documents go with it, unless one is under
    /// legal hold (feature 11).
    /// </summary>
    public Task<Result> DeleteAsync(Guid id, DeleteWorkItemRequest request, CancellationToken ct = default) =>
        documents.GuardedAsync(DocumentLinkKinds.WorkItem, id, () => DeleteCoreAsync(id, request, ct), WorkItemErrors.DeleteBlocked, ct);

    private async Task<Result> DeleteCoreAsync(Guid id, DeleteWorkItemRequest request, CancellationToken ct)
    {
        if (!ValidText(request.Reason, WorkItemLimits.ReasonMin, WorkItemLimits.ReasonMax))
            return WorkItemErrors.ReasonRequired;
        if (!KpiHistoryChoices.IsValid(request.KpiHistory)) return KpiErrors.HistoryChoiceInvalid;
        var kpiHistory = request.KpiHistory ?? KpiHistoryChoices.Keep;   // Q8: older clients keep the history
        var (item, error) = await LoadVisibleAsync(id, null, ct);
        if (item is null) return error!;
        if (!item.IsArchived) return WorkItemErrors.NotArchived;
        var settings = await settingsStore.GetAsync(ct);
        if (Now < item.ArchivedAtUtc!.Value.AddDays(settings.DeleteAfterArchiveDays))
            return WorkItemErrors.DeleteTooEarly(item.DeleteAvailableFrom(settings.DeleteAfterArchiveDays)!.Value);

        if (!string.Equals(request.ConfirmReference?.Trim(), item.Reference, StringComparison.OrdinalIgnoreCase))
        {
            await RejectDeleteAsync(item, "reference_mismatch", ct);
            return WorkItemErrors.ConfirmMismatch;
        }
        var check = await passwords.ConfirmAsync(Me, request.Password ?? "", ct);
        if (check != PasswordConfirmationResult.Confirmed)
        {
            await RejectDeleteAsync(item, check == PasswordConfirmationResult.LockedOut ? "locked_out" : "wrong_password", ct);
            return check == PasswordConfirmationResult.LockedOut ? AuthErrors.LockedOut(null) : WorkItemErrors.PasswordIncorrect;
        }
        var blockers = new List<string>();
        foreach (var guard in deleteGuards.Where(g => g.RecordKind == WorkItemTexts.SubjectKind))
            blockers.AddRange(await guard.BlockersAsync(item.Id, ct));
        if (blockers.Count > 0) return WorkItemErrors.DeleteBlocked(blockers);
        if (await documents.HasHiddenAsync(DocumentLinkKinds.WorkItem, id, ct)) return DocumentErrors.HasHiddenDocuments;

        // Everything the tombstone and the messages need, read before the rows go.
        var reason = request.Reason!.Trim();
        var subjectId = item.Id.ToString();
        var attachments = await db.WorkItemAttachments.AsNoTracking().Where(a => a.WorkItemId == item.Id && a.PurgedAtUtc == null)
            .Select(a => new { a.Sha256, a.SizeBytes, a.StorageKey }).ToListAsync(ct);
        var comments = await db.WorkItemComments.CountAsync(c => c.WorkItemId == item.Id, ct);
        var updates = await db.WorkItemUpdates.CountAsync(u => u.WorkItemId == item.Id, ct);
        var categoryCode = await db.LookupItems.Where(l => l.Id == item.CategoryId).Select(l => l.Code).FirstOrDefaultAsync(ct);
        var moduleSummary = new Dictionary<string, object>();
        var moduleKeys = new List<string>();
        foreach (var hook in hooks)
        {
            foreach (var (k, v) in await hook.DeleteSummaryAsync(item.Id, ct)) moduleSummary[k] = v;
            moduleKeys.AddRange(await hook.StorageKeysAsync(item.Id, ct));
        }
        var summary = JsonSerializer.Serialize(new
        {
            modules = moduleSummary,
            people = item.People.Count,
            comments,
            updates,
            attachments = attachments.Count,
            bytes = attachments.Sum(a => a.SizeBytes),
            files = attachments.Select(a => new { sha256 = a.Sha256, size = a.SizeBytes, key = a.StorageKey }),
        });
        var tombstone = DeletedRecord.ForWorkItem(item, categoryCode, summary, Me, reason, Now, attachments.Count > 0);
        var recipients = new List<Guid> { item.OwnerId };
        recipients.AddRange(item.PeopleWithRole(WorkItemRoles.Member));
        var parameters = WorkItemTexts.Params(item);
        var reference = item.Reference;
        var confidentiality = item.Confidentiality;

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            db.ChangeTracker.Clear();
            if (await documents.HasHiddenAsync(DocumentLinkKinds.WorkItem, id, ct)) return DocumentErrors.HasHiddenDocuments;   // added since
            await db.PendingActions.Where(p => p.SubjectId == subjectId && p.Kind.StartsWith("work_item.")).ExecuteDeleteAsync(ct);
            await db.Notifications.Where(n => n.SubjectKind == WorkItemTexts.SubjectKind && n.SubjectId == subjectId).ExecuteDeleteAsync(ct);
            foreach (var hook in hooks)
                await hook.OnDeletingAsync(id, reason, ct);
            // Q8: the facts of the item, its tasks and their routings go in this transaction, or stay with their level snapshot.
            var kpiRemoved = kpiHistory == KpiHistoryChoices.Remove ? await kpis.RemoveForWorkItemAsync(id, ct) : 0;
            var removed = await db.WorkItems.Where(w => w.Id == id && w.ArchivedAtUtc != null).ExecuteDeleteAsync(ct);
            if (removed == 0)
                return WorkItemErrors.NotFound;   // deleted or restored meanwhile (the transaction rolls back)
            tombstone.RecordKpiChoice(kpiHistory, kpiRemoved);
            db.DeletedRecords.Add(tombstone);
            // No subject: the item is gone, so the message links nowhere and the subject filter can't drop it.
            publisher.Publish(new NotificationRequest(NotificationTypes.WorkItemDeleted, RecipientSpec.Users(recipients.Distinct().ToList()), Me,
                null, parameters));
            await audit.LogAsync(AuditAction.WorkItemDeleted, AuditOutcome.Success, WorkItemTexts.EntityName, subjectId,
                $"Permanently deleted work item {reference}.",
                newValues: new
                {
                    Reference = reference, Confidentiality = confidentiality, Reason = reason, TombstoneId = tombstone.Id,
                    People = recipients.Count, Comments = comments, Updates = updates, Attachments = attachments.Count,
                    Bytes = attachments.Sum(a => a.SizeBytes), KpiHistory = kpiHistory, KpiFactsRemoved = kpiRemoved,
                }, ct: ct);
            await tx.CommitAsync(ct);
        }

        var failed = 0;
        foreach (var a in attachments)
        {
            try { files.Delete(a.StorageKey); }
            catch (IOException e) { failed++; logger.LogWarning(e, "Could not delete file {Key} of a deleted work item; the job will retry", a.StorageKey); }
        }
        foreach (var key in moduleKeys)
        {
            try { files.Delete(key); }
            catch (IOException e) { failed++; logger.LogWarning(e, "Could not delete task file {Key} of a deleted work item", key); }
        }
        if (attachments.Count > 0 && failed == 0)
        {
            tombstone.MarkFilesPurged(Now);
            await db.SaveChangesAsync(ct);
        }
        return Result.Success();
    }

    private async Task FinishedAsync(WorkItem item, string reason, CancellationToken ct)
    {
        foreach (var hook in hooks)
            await hook.OnFinishedAsync(item, reason, ct);
    }

    private Task RejectDeleteAsync(WorkItem item, string why, CancellationToken ct) =>
        audit.LogAsync(AuditAction.WorkItemDeleteRejected, AuditOutcome.Failure, WorkItemTexts.EntityName, item.Id.ToString(),
            $"Refused to delete work item {item.Reference}.", newValues: new { item.Reference }, failureReason: why, ct: ct);

    /// <summary>Loads the item with its people; missing and not visible give the same 404 (W10).</summary>
    private async Task<(WorkItem? Item, Error? Error)> LoadVisibleAsync(Guid id, uint? version, CancellationToken ct)
    {
        var item = await db.WorkItems.Include(w => w.People).FirstOrDefaultAsync(w => w.Id == id, ct);
        if (item is null || !WorkItemPolicy.CanSee(State(item), Viewer))
            return (null, WorkItemErrors.NotFound);
        if (version is { } v)
            db.Entry(item).Property(x => x.Version).OriginalValue = v;
        return (item, null);
    }

    /// <summary>Visible, not archived, and the caller is the owner or holds work_items.manage.</summary>
    private async Task<(WorkItem? Item, Error? Error)> LoadAsOwnerAsync(Guid id, uint? version, CancellationToken ct, bool allowFinished = false)
    {
        var (item, error) = await LoadVisibleAsync(id, version, ct);
        if (item is null) return (null, error);
        if (item.IsArchived) return (null, WorkItemErrors.Archived);
        if (!WorkItemPolicy.ActsAsOwner(State(item), Viewer)) return (null, WorkItemErrors.NotOwner);
        if (!allowFinished && !item.CanEdit) return (null, WorkItemErrors.InvalidTransition);
        if (version is { } v && v != item.Version) return (null, WorkItemErrors.Concurrency);
        return (item, null);
    }

    private async Task<(WorkItem? Item, WorkItemClosureRequest? Closure, Error? Error)> LoadPendingClosureForApproverAsync(Guid id, CancellationToken ct)
    {
        var closure = await db.WorkItemClosureRequests.FirstOrDefaultAsync(r => r.WorkItemId == id && r.Status == ClosureRequestStatuses.Pending, ct);
        var (item, error) = await LoadVisibleAsync(id, null, ct);
        if (item is null) return (null, null, error);
        if (item.IsArchived) return (null, null, WorkItemErrors.Archived);
        if (closure is null) return (null, null, WorkItemErrors.NoPendingClosure);
        if (closure.ApproverId != Me && !Viewer.FullAccess) return (null, null, WorkItemErrors.NotApprover);
        return (item, closure, null);
    }

    private async Task<bool> IsValidApproverAsync(Guid workItemId, Guid approverId, CancellationToken ct)
    {
        if (approverId == Me) return false;
        var approvers = await holders.ActiveAmongAsync(Permissions.Approvals.Perform, [approverId], ct);
        return approvers.Contains(approverId) && (await access.WhoCanSeeAsync(workItemId, [approverId], ct)).Contains(approverId);
    }

    private async Task<bool> AllCanSeeAsync(Guid workItemId, List<Guid> userIds, CancellationToken ct) =>
        userIds.Count == 0 || (await access.WhoCanSeeAsync(workItemId, userIds, ct)).Count == userIds.Count;

    private Task<bool> CategoryIsActiveAsync(Guid categoryId, CancellationToken ct) =>
        db.LookupItems.AnyAsync(l => l.Id == categoryId && l.ListKey == LookupLists.WorkItemCategories && l.IsActive, ct);

    private async Task<IReadOnlyList<string>> WarningsAsync(WorkItem item, CancellationToken ct)
    {
        var people = item.People.Where(p => p.Role is WorkItemRoles.Owner or WorkItemRoles.Member).Select(p => p.UserId).ToList();
        var away = await availability.GetUnavailableAsync(people, ct);
        var warnings = new List<string>();
        if (away.ContainsKey(item.OwnerId)) warnings.Add("owner_not_available");
        if (people.Any(p => p != item.OwnerId && away.ContainsKey(p))) warnings.Add("member_not_available");
        return warnings;
    }

    private void Activity(WorkItem item, string kind, object data) =>
        db.WorkItemActivities.Add(WorkItemActivity.Create(item.Id, kind, Me, WorkItemTexts.Data(data), Now));

    private void Notify(WorkItem item, string type, IReadOnlyCollection<Guid> userIds, params (string Key, string Value)[] extra)
    {
        if (userIds.Count == 0) return;
        publisher.Publish(new NotificationRequest(type, RecipientSpec.Users(userIds), Me, WorkItemTexts.Subject(item),
            WorkItemTexts.Params(item, extra), DedupeKey(type, item)));
    }

    /// <summary>Throttled types need a stable key (status 10 min per item, 03-design §8); others none (a key without throttle dedupes forever).</summary>
    private static string? DedupeKey(string type, WorkItem item) => type switch
    {
        NotificationTypes.WorkItemStatusChanged => $"wi:{item.Id:N}:status",
        NotificationTypes.WorkItemAttachmentAdded => $"wi:{item.Id:N}:files",
        _ => null,
    };

    private void NotifyStatus(WorkItem item) =>
        Notify(item, NotificationTypes.WorkItemStatusChanged, [item.OwnerId, .. item.PeopleWithRole(WorkItemRoles.Member)], ("status", item.Status));

    /// <summary>High / urgent item not started, owner is someone else: wait for them to start it (Q16).</summary>
    private async Task OpenStartActionAsync(WorkItem item, CancellationToken ct)
    {
        if (item.OwnerId == Me || item.Status != WorkItemStatuses.Open || Priorities.Rank(item.Priority) > Priorities.Rank(Priorities.High))
            return;
        var (titleEn, titleAr) = WorkItemTexts.PendingTitle(item);
        await tracker.OpenAsync(new PendingActionRequest(WorkItemPendingKinds.Start, item.Id.ToString(), item.Reference, titleEn, titleAr,
            WorkItemTexts.Link(item.Reference), item.OwnerId, Me, item.Priority, item.DueDate), ct);
    }

    private async Task CloseUpdateRequestsAsync(WorkItem item, string reason, PendingActionOutcome outcome, CancellationToken ct)
    {
        var open = await db.WorkItemUpdateRequests.Where(r => r.WorkItemId == item.Id && r.ClosedAtUtc == null).ToListAsync(ct);
        foreach (var r in open)
            r.Close(reason, null, Now);
        await tracker.ResolveAllAsync(WorkItemPendingKinds.UpdateRequest, item.Id.ToString(), outcome, ct);
    }

    /// <summary>Open pending actions show the title in reminder emails: keep them in line with the level (W14).</summary>
    private async Task RetitlePendingAsync(WorkItem item, CancellationToken ct)
    {
        var subject = item.Id.ToString();
        var (en, ar) = WorkItemTexts.PendingTitle(item);
        var open = await db.PendingActions.Where(p => p.SubjectId == subject && p.ResolvedAtUtc == null && p.Kind.StartsWith("work_item.")).ToListAsync(ct);
        foreach (var p in open)
            p.Retitle(en, ar);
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
            return WorkItemErrors.Concurrency;
        }
    }

    /// <summary>The same for a change of people or level, and for the archive: once it is saved, the modules end what people can no longer see. One transaction.</summary>
    private async Task<Result> CommitAccessAsync(WorkItem item, Func<Task> auditLast, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var saved = await CommitAsync(async () =>
        {
            await auditLast();
            foreach (var hook in hooks)
                await hook.OnAccessChangedAsync(item, ct);
        });
        if (saved.IsSuccess) await tx.CommitAsync(ct);
        return saved;
    }

    private async Task<CommentItem> ToCommentAsync(WorkItemComment c, CancellationToken ct)
    {
        var refs = await People.RefsAsync(db, [c.AuthorId, .. c.MentionedUserIds], ct);
        return new CommentItem(c.Id, refs.GetValueOrDefault(c.AuthorId), c.Body,
            [.. c.MentionedUserIds.Where(refs.ContainsKey).Select(m => refs[m])], c.CreatedAtUtc, c.EditedAtUtc, c.IsDeleted,
            !c.IsDeleted, !c.IsDeleted);
    }

    private static bool ValidText(string? value, int min, int max) =>
        value is not null && value.Trim().Length >= min && value.Trim().Length <= max;
}
