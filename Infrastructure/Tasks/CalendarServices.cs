using Application.Abstractions.Authentication;
using Application.Abstractions.Notifications;
using Application.DTOs.Admin;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Tasks;

/// <summary>
/// Event visibility (03-design §12.2): the item's rule when on an item, and then creator, invitee, verifier, or
/// <c>tasks.read_all</c>. The item's owner and <c>work_items.manage</c> holders may also see (and change) item events.
/// </summary>
internal sealed class CalendarEventAccess(ApplicationDbContext db, IWorkItemAccess items)
{
    public IQueryable<CalendarEvent> Visible(IQueryable<CalendarEvent> events, WorkItemViewer viewer, bool everyone)
    {
        var me = viewer.UserId;
        var visibleItems = items.VisibleIds(viewer);
        var q = events.Where(e => e.WorkItemId == null || visibleItems.Contains(e.WorkItemId.Value));
        if (everyone && viewer.Has(Permissions.Tasks.ReadAll))
            return q;
        var owned = db.WorkItemPeople.Where(p => p.UserId == me && p.Role == WorkItemRoles.Owner).Select(p => p.WorkItemId);
        if (viewer.Manages)
            return q.Where(e => e.CreatedById == me || e.VerifierId == me || e.People.Any(p => p.UserId == me) || e.WorkItemId != null);
        return q.Where(e => e.CreatedById == me || e.VerifierId == me || e.People.Any(p => p.UserId == me)
                            || (e.WorkItemId != null && owned.Contains(e.WorkItemId.Value)));
    }

    public static bool CanManage(CalendarEvent e, WorkItem? item, WorkItemViewer viewer) =>
        e.CreatedById == viewer.UserId || (item is not null && (item.OwnerId == viewer.UserId || viewer.Manages));
}

/// <summary>Open tasks with a due date (03-design §12.1).</summary>
internal sealed class TaskCalendarSource(ApplicationDbContext db, ITaskAccess access, IWorkItemAccess items) : ICalendarSource
{
    public string Kind => CalendarEntryKinds.Task;

    public async Task<IReadOnlyList<CalendarEntry>> GetAsync(DateOnly from, DateOnly to, bool everyone, Guid? workItemId, DateOnly today,
        CancellationToken ct = default)
    {
        var viewer = items.CurrentViewer;
        var me = viewer.UserId;
        var q = access.Visible(db.Tasks.AsNoTracking(), viewer)
            .Where(t => t.ArchivedAtUtc == null && t.DueDate != null && t.DueDate >= from && t.DueDate <= to
                        && t.Status != TaskStatuses.Scheduled && TaskStatuses.Open.Contains(t.Status));
        if (!everyone) q = q.Where(t => t.AssigneeId == me);
        if (workItemId is { } wi) q = q.Where(t => t.WorkItemId == wi);
        var rows = await q.OrderBy(t => t.DueDate).Take(2000)
            .Select(t => new
            {
                t.Id, t.Reference, t.Title, t.DueDate, t.Priority, t.Status, t.WorkItemId,
                Item = db.WorkItems.Where(w => w.Id == t.WorkItemId).Select(w => new { w.Reference, w.Confidentiality }).FirstOrDefault(),
            }).ToListAsync(ct);
        return [.. rows.Select(r => new CalendarEntry(Kind, r.Id, r.Reference, r.Title, r.DueDate!.Value, null, null, r.Priority, r.Status,
            TaskStatuses.IsActive(r.Status) && r.DueDate < today, r.Item?.Confidentiality ?? Confidentiality.Internal, TaskTexts.Link(r.Reference),
            WorkItemReference: r.Item?.Reference))];
    }
}

/// <summary>Open work items on their due date (03-design §12.1).</summary>
internal sealed class WorkItemCalendarSource(ApplicationDbContext db, IWorkItemAccess items) : ICalendarSource
{
    private static readonly string[] Finished = [WorkItemStatuses.Closed, WorkItemStatuses.Cancelled];

    public string Kind => CalendarEntryKinds.WorkItem;

    public async Task<IReadOnlyList<CalendarEntry>> GetAsync(DateOnly from, DateOnly to, bool everyone, Guid? workItemId, DateOnly today,
        CancellationToken ct = default)
    {
        var viewer = items.CurrentViewer;
        var me = viewer.UserId;
        var q = items.Visible(db.WorkItems.AsNoTracking(), viewer)
            .Where(w => w.ArchivedAtUtc == null && !Finished.Contains(w.Status) && w.DueDate >= from && w.DueDate <= to);
        if (!everyone) q = q.Where(w => w.OwnerId == me);
        if (workItemId is { } wi) q = q.Where(w => w.Id == wi);
        var rows = await q.OrderBy(w => w.DueDate).Take(1000)
            .Select(w => new { w.Id, w.Reference, w.Title, w.DueDate, w.Priority, w.Status, w.Confidentiality }).ToListAsync(ct);
        return [.. rows.Select(r => new CalendarEntry(Kind, r.Id, r.Reference, r.Title, r.DueDate, null, null, r.Priority, r.Status,
            r.DueDate < today, r.Confidentiality, WorkItemTexts.Link(r.Reference)))];
    }
}

/// <summary>Event occurrences in the range (03-design §12.2). Cancelled events show for 30 days after cancelling (Q38).</summary>
internal sealed class EventCalendarSource(ApplicationDbContext db, CalendarEventAccess access, IWorkItemAccess items, TimeProvider time) : ICalendarSource
{
    public string Kind => CalendarEntryKinds.Event;

    public async Task<IReadOnlyList<CalendarEntry>> GetAsync(DateOnly from, DateOnly to, bool everyone, Guid? workItemId, DateOnly today,
        CancellationToken ct = default)
    {
        var viewer = items.CurrentViewer;
        var me = viewer.UserId;
        var cancelledSince = time.GetUtcNow().UtcDateTime.AddDays(-CalendarLimits.CancelledVisibleDays);
        var q = access.Visible(db.CalendarEvents.AsNoTracking(), viewer, everyone)
            .Where(e => (e.Status != CalendarEventStatuses.Cancelled || e.CancelledAtUtc >= cancelledSince)
                        && e.EventDate <= to && (e.Frequency == null ? e.EventDate >= from : (e.RepeatUntil == null || e.RepeatUntil >= from)));
        if (!everyone) q = q.Where(e => e.CreatedById == me || e.VerifierId == me || e.People.Any(p => p.UserId == me));
        if (workItemId is { } wi) q = q.Where(e => e.WorkItemId == wi);
        var rows = await q.Take(2000).ToListAsync(ct);
        var itemIds = rows.Where(r => r.WorkItemId is not null).Select(r => r.WorkItemId!.Value).Distinct().ToList();
        var itemInfo = await db.WorkItems.AsNoTracking().Where(w => itemIds.Contains(w.Id))
            .ToDictionaryAsync(w => w.Id, w => new { w.Reference, w.Confidentiality }, ct);
        var entries = new List<CalendarEntry>();
        foreach (var e in rows)
        {
            var item = e.WorkItemId is { } id ? itemInfo.GetValueOrDefault(id) : null;
            foreach (var date in e.OccurrencesIn(from, to.AddDays(1)))
                entries.Add(new CalendarEntry(Kind, e.Id, null, e.Title, date, e.StartTime, e.EndTime, null, e.Status, false,
                    item?.Confidentiality ?? Confidentiality.Internal, $"/calendar?date={date:yyyy-MM-dd}&event={e.Id}", e.Type, e.Verification,
                    e.IsRecurring, e.IsCancelled, item?.Reference));
        }
        return entries;
    }
}

/// <summary>Calendar reads (05-api §1.2, §4): sources + non-working days, range ≤ 42 days.</summary>
internal sealed class CalendarQueryService(
    ApplicationDbContext db,
    IWorkItemAccess items,
    CalendarEventAccess access,
    IEnumerable<ICalendarSource> sources,
    AppCalendar calendar,
    WorkingTimeStore workingTime,
    IPeopleQueryService people) : ICalendarQueryService
{
    public async Task<Result<CalendarRange>> RangeAsync(CalendarQuery query, CancellationToken ct = default)
    {
        if (query.To < query.From) return CalendarErrors.RangeInvalid;
        if (query.To.DayNumber - query.From.DayNumber > CalendarLimits.MaxRangeDays) return CalendarErrors.RangeTooLarge;
        var everyone = query.Scope == "everyone";
        var viewer = items.CurrentViewer;
        if (everyone && !viewer.Has(Permissions.Tasks.ReadAll)) return CalendarErrors.ScopeNotAllowed;
        var kinds = query.Kinds is { Count: > 0 } k ? k : CalendarEntryKinds.All;
        var today = await calendar.TodayAsync(ct);

        var entries = new List<CalendarEntry>();
        foreach (var source in sources.Where(s => kinds.Contains(s.Kind)))
            entries.AddRange(await source.GetAsync(query.From, query.To, everyone, query.WorkItemId, today, ct));

        var nonWorking = new List<NonWorkingEntry>();
        if (kinds.Contains(CalendarEntryKinds.NonWorking))
        {
            var cal = await workingTime.CalendarAsync(ct);
            var labels = await db.NonWorkingDays.AsNoTracking().Where(d => d.Date >= query.From && d.Date <= query.To)
                .ToDictionaryAsync(d => d.Date, ct);
            for (var d = query.From; d <= query.To; d = d.AddDays(1))
            {
                if (labels.TryGetValue(d, out var day))
                    nonWorking.Add(new NonWorkingEntry(d, false, day.LabelEn, day.LabelAr));
                else if (!cal.IsWorkingDate(d))
                    nonWorking.Add(new NonWorkingEntry(d, true, null, null));
            }
        }
        return new CalendarRange(query.From, query.To,
            [.. entries.OrderBy(e => e.Date).ThenBy(e => e.Start ?? TimeOnly.MinValue).ThenBy(e => e.Kind)], nonWorking);
    }

    public async Task<Result<CalendarEventDetail>> GetEventAsync(Guid id, CancellationToken ct = default)
    {
        var viewer = items.CurrentViewer;
        var e = await access.Visible(db.CalendarEvents.AsNoTracking().Include(x => x.People), viewer, true).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return CalendarErrors.EventNotFound;
        WorkItem? item = e.WorkItemId is { } wi ? await db.WorkItems.AsNoTracking().FirstOrDefaultAsync(w => w.Id == wi, ct) : null;
        var ids = e.People.Select(p => p.UserId).Append(e.CreatedById).ToList();
        if (e.VerifierId is { } v) ids.Add(v);
        var refs = await People.RefsAsync(db, ids, ct);
        var actions = new List<string>();
        if (!e.IsCancelled && CalendarEventAccess.CanManage(e, item, viewer)) actions.AddRange(["edit", "cancel"]);
        if (!e.IsCancelled && e.IsLegalDate && e.VerifierId == viewer.UserId && e.Verification != LegalDateVerification.Verified)
            actions.Add("verify");
        return new CalendarEventDetail(e.Id, e.Type, e.Title, e.EventDate, e.StartTime, e.EndTime,
            item is null ? null : new WorkItemRef(item.Id, item.Reference, item.Title, item.Confidentiality, item.Status),
            [.. e.People.Where(p => refs.ContainsKey(p.UserId)).Select(p => refs[p.UserId])], e.LocationNote, e.SourceNote,
            e.VerifierId is { } vr ? refs.GetValueOrDefault(vr) : null, e.Verification, e.VerifiedAtUtc, e.VerificationNote, e.Frequency,
            e.DayValue, e.RepeatUntil, e.Status, e.CancelReason, refs[e.CreatedById], e.CreatedAtUtc, actions, e.Version);
    }

    public async Task<IReadOnlyList<PersonOption>> VerifiersAsync(Guid? workItemId, CancellationToken ct = default)
    {
        var me = items.CurrentViewer.UserId;
        var candidates = await people.SearchAsync(null, Permissions.Reviews.Perform, null, 200, ct);
        // workItemId: every holder may be picked; T4 adds one who is not on a confidential item (with the caller's confirmation).
        _ = workItemId;
        return [.. candidates.Where(c => c.User.Id != me)];
    }
}

/// <summary>Calendar event writes (03-design §12.2, §12.3). Order: change → publish → track → audit last.</summary>
internal sealed class CalendarEventService(
    ApplicationDbContext db,
    IWorkItemAccess items,
    CalendarEventAccess access,
    PermissionHolders holders,
    TaskItemMembership membership,
    AppCalendar calendar,
    WorkingTimeStore workingTime,
    INotificationPublisher publisher,
    IPendingActionTracker tracker,
    IAuditService audit,
    TimeProvider time) : ICalendarEventService
{
    private WorkItemViewer Viewer => items.CurrentViewer;
    private Guid Me => Viewer.UserId;
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public async Task<Result<CreateEventResponse>> CreateAsync(CreateEventRequest r, CancellationToken ct = default)
    {
        if (!Viewer.Has(Permissions.Tasks.Create)) return CalendarErrors.NotAllowed;
        if (!CalendarEventTypes.IsValid(r.Type)) return CalendarErrors.TypeInvalid;
        var check = Validate(r.Title, r.Start, r.End, r.LocationNote, r.Recurrence, r.Date);
        if (check.IsFailure) return check.Error;
        var invitees = (r.InviteeIds ?? []).Distinct().Where(u => u != Me).ToList();
        var inviteCheck = await InviteesAsync(invitees, ct);
        if (inviteCheck.IsFailure) return inviteCheck.Error;
        var legal = r.Type == CalendarEventTypes.LegalDate;
        if (legal)
        {
            if (!ValidText(r.SourceNote, 3, CalendarLimits.SourceNoteMax)) return CalendarErrors.SourceNoteRequired;
            if (r.VerifierId is not { } v || !await ValidVerifierAsync(v, ct)) return CalendarErrors.VerifierInvalid;
        }

        WorkItem? item = null;
        if (r.WorkItemId is { } itemId)
        {
            item = await items.Visible(db.WorkItems.Include(w => w.People), Viewer).FirstOrDefaultAsync(w => w.Id == itemId, ct);
            if (item is null) return TaskErrors.WorkItemNotFound;
            if (item.IsArchived || WorkItemStatuses.IsFinished(item.Status)) return TaskErrors.WorkItemNotOpen;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var people = new List<Guid>(invitees);
        if (legal) people.Add(r.VerifierId!.Value);
        var added = await membership.EnsureAsync(item, people, r.ConfirmAddToWorkItem, Viewer, r.Title.Trim(), ct);
        if (added.IsFailure) return added.Error;

        var e = CalendarEvent.Create(r.Type, r.Title, r.Date, r.Start, r.End, r.WorkItemId, r.LocationNote, r.SourceNote,
            legal ? r.VerifierId : null, r.Recurrence?.Frequency, r.Recurrence?.DayValue, r.Recurrence?.EndsOn, invitees, Me, Now);
        db.CalendarEvents.Add(e);
        var conf = item?.Confidentiality ?? Confidentiality.Internal;
        Notify(e, conf, NotificationTypes.CalendarEventInvited, invitees, ("change", "created"));
        if (legal) await AskVerifierAsync(e, conf, ct);
        await audit.LogAsync(AuditAction.CalendarEventCreated, AuditOutcome.Success, CalendarTexts.EntityName, e.Id.ToString(),
            $"Created a calendar event ({e.Type}).", newValues: new
            {
                e.Type, e.EventDate, e.StartTime, e.WorkItemId, Invitees = invitees.Count, e.VerifierId, Repeats = e.IsRecurring,
                AddedToWorkItem = added.Value,
            }, ct: ct);
        await tx.CommitAsync(ct);
        return new CreateEventResponse(e.Id, e.Version, await TaskItemMembership.RefsAsync(db, added.Value, ct));
    }

    public async Task<Result<UpdateEventResponse>> UpdateAsync(Guid id, UpdateEventRequest r, CancellationToken ct = default)
    {
        var check = Validate(r.Title, r.Start, r.End, r.LocationNote, r.Recurrence, r.Date);
        if (check.IsFailure) return check.Error;
        var invitees = (r.InviteeIds ?? []).Distinct().ToList();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (e, item, error) = await LoadAsync(id, r.Version, ct);
        if (e is null) return error!;
        invitees.Remove(e.CreatedById);
        var newcomers = invitees.Where(u => !e.IsInvited(u)).ToList();
        var inviteCheck = await InviteesAsync(newcomers, ct, invitees.Count);
        if (inviteCheck.IsFailure) return inviteCheck.Error;
        if (e.IsLegalDate)
        {
            if (!ValidText(r.SourceNote, 3, CalendarLimits.SourceNoteMax)) return CalendarErrors.SourceNoteRequired;
            if (r.VerifierId is not { } v || (v != e.VerifierId && !await ValidVerifierAsync(v, ct)) || v == e.CreatedById)
                return CalendarErrors.VerifierInvalid;
        }
        var people = new List<Guid>(newcomers);
        if (e.IsLegalDate && r.VerifierId != e.VerifierId) people.Add(r.VerifierId!.Value);
        var added = await membership.EnsureAsync(item, people, r.ConfirmAddToWorkItem, Viewer, e.Title, ct);
        if (added.IsFailure) return added.Error;

        var whenChanged = r.Date != e.EventDate || r.Start != e.StartTime || r.End != e.EndTime || r.Recurrence?.Frequency != e.Frequency
                          || r.Recurrence?.DayValue != e.DayValue || r.Recurrence?.EndsOn != e.RepeatUntil;
        var oldVerifier = e.VerifierId;
        var hadRejection = e.VerificationNote is not null;
        var updated = e.Update(r.Title, r.Date, r.Start, r.End, r.LocationNote, r.SourceNote, e.IsLegalDate ? r.VerifierId : null,
            r.Recurrence?.Frequency, r.Recurrence?.DayValue, r.Recurrence?.EndsOn, Now);
        if (updated.IsFailure) return updated.Error;
        var (newInvitees, _) = e.SetInvitees(invitees, Now);
        var conf = item?.Confidentiality ?? Confidentiality.Internal;
        Notify(e, conf, NotificationTypes.CalendarEventInvited, newInvitees, ("change", "created"));
        if (whenChanged)
            Notify(e, conf, NotificationTypes.CalendarEventInvited, [.. e.People.Select(p => p.UserId).Where(u => !newInvitees.Contains(u))],
                ("change", "time"));
        if (e.IsLegalDate && e.Verification != LegalDateVerification.Verified && (whenChanged || oldVerifier != e.VerifierId || hadRejection))
        {
            await tracker.ResolveAllAsync(TaskPendingKinds.VerifyLegalDate, e.Id.ToString(), PendingActionOutcome.Reassigned, ct);
            await AskVerifierAsync(e, conf, ct);
        }
        var saved = await CommitAsync(() => audit.LogAsync(AuditAction.CalendarEventChanged, AuditOutcome.Success, CalendarTexts.EntityName,
            e.Id.ToString(), "Changed a calendar event.", newValues: new
            {
                e.EventDate, e.StartTime, e.EndTime, Invitees = e.People.Count, e.VerifierId, VerificationReset = updated.Value,
                AddedToWorkItem = added.Value,
            }, ct: ct));
        if (saved.IsFailure) return saved.Error;
        await tx.CommitAsync(ct);
        return new UpdateEventResponse(e.Version, updated.Value, await TaskItemMembership.RefsAsync(db, added.Value, ct));
    }

    public async Task<Result<UpdateEventResponse>> CancelAsync(Guid id, ReasonRequest r, CancellationToken ct = default)
    {
        if (!ValidText(r.Reason, 3, TaskLimits.ReasonMax)) return TaskErrors.ReasonRequired;
        var (e, item, error) = await LoadAsync(id, r.Version, ct);
        if (e is null) return error!;
        var cancelled = e.Cancel(r.Reason!, Now);
        if (cancelled.IsFailure) return cancelled.Error;
        Notify(e, item?.Confidentiality ?? Confidentiality.Internal, NotificationTypes.CalendarEventInvited, [.. e.People.Select(p => p.UserId)],
            ("change", "cancelled"));
        await tracker.ResolveAllAsync(TaskPendingKinds.VerifyLegalDate, e.Id.ToString(), PendingActionOutcome.Cancelled, ct);
        var saved = await CommitAsync(() => audit.LogAsync(AuditAction.CalendarEventCancelled, AuditOutcome.Success, CalendarTexts.EntityName,
            e.Id.ToString(), "Cancelled a calendar event.", newValues: new { e.Type, e.EventDate, Reason = e.CancelReason }, ct: ct));
        return saved.IsFailure ? saved.Error : new UpdateEventResponse(e.Version, false, []);
    }

    public async Task<Result<UpdateEventResponse>> VerifyAsync(Guid id, VerifyEventRequest r, CancellationToken ct = default)
    {
        if (r.Decision is not ("verify" or "reject")) return Error.BadRequest("Calendar.DecisionInvalid", "Choose verify or reject.");
        if (r.Decision == "reject" && !ValidText(r.Note, 3, CalendarLimits.NoteMax)) return TaskErrors.NoteRequired;
        if (r.Note is { Length: > CalendarLimits.NoteMax }) return CalendarErrors.NoteTooLong;
        var e = await access.Visible(db.CalendarEvents.Include(x => x.People), Viewer, true).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return CalendarErrors.EventNotFound;
        if (r.Version != e.Version) return CalendarErrors.Concurrency;
        db.Entry(e).Property(x => x.Version).OriginalValue = r.Version;
        var verified = r.Decision == "verify";
        var done = e.Verify(verified, r.Note, Me, Now);
        if (done.IsFailure) return done.Error;
        var conf = e.WorkItemId is { } wi
            ? await db.WorkItems.Where(w => w.Id == wi).Select(w => w.Confidentiality).FirstAsync(ct)
            : Confidentiality.Internal;
        await tracker.ResolveAsync(TaskPendingKinds.VerifyLegalDate, e.Id.ToString(), Me, PendingActionOutcome.Acted, ct);
        Notify(e, conf, NotificationTypes.LegalDateDecided, [e.CreatedById], ("decision", verified ? "verified" : "rejected"));
        var saved = await CommitAsync(() => audit.LogAsync(verified ? AuditAction.LegalDateVerified : AuditAction.LegalDateRejected,
            AuditOutcome.Success, CalendarTexts.EntityName, e.Id.ToString(), verified ? "Verified a legal date." : "Rejected a legal date.",
            newValues: new { e.EventDate, e.StartTime, Note = r.Note?.Trim() }, ct: ct));
        return saved.IsFailure ? saved.Error : new UpdateEventResponse(e.Version, false, []);
    }

    // ── helpers ──

    private async Task<(CalendarEvent? Event, WorkItem? Item, Error? Error)> LoadAsync(Guid id, uint version, CancellationToken ct)
    {
        var e = await access.Visible(db.CalendarEvents.Include(x => x.People), Viewer, true).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return (null, null, CalendarErrors.EventNotFound);
        WorkItem? item = e.WorkItemId is { } wi ? await db.WorkItems.Include(w => w.People).FirstOrDefaultAsync(w => w.Id == wi, ct) : null;
        if (!CalendarEventAccess.CanManage(e, item, Viewer)) return (null, null, CalendarErrors.NotAllowed);
        if (e.IsCancelled) return (null, null, CalendarErrors.Cancelled);
        if (version != e.Version) return (null, null, CalendarErrors.Concurrency);
        db.Entry(e).Property(x => x.Version).OriginalValue = version;
        return (e, item, null);
    }

    private static Result Validate(string? title, TimeOnly? start, TimeOnly? end, string? note, RecurrenceRequest? rule, DateOnly date)
    {
        if (!ValidText(title, CalendarLimits.TitleMin, CalendarLimits.TitleMax)) return CalendarErrors.TitleInvalid;
        if (start is { } s && end is { } en && en <= s) return CalendarErrors.TimeInvalid;
        if (start is null && end is not null) return CalendarErrors.TimeInvalid;
        if (note is { Length: > CalendarLimits.NoteMax }) return CalendarErrors.NoteTooLong;
        if (rule is not null && (!RecurrenceFrequencies.IsValid(rule.Frequency) || !RecurrenceFrequencies.IsValidDay(rule.Frequency, rule.DayValue)
                                 || (rule.EndsOn is { } until && until < date)))
            return TaskErrors.RecurrenceInvalid;
        return Result.Success();
    }

    private async Task<Result> InviteesAsync(List<Guid> newcomers, CancellationToken ct, int? total = null)
    {
        if ((total ?? newcomers.Count) > CalendarLimits.MaxInvitees) return CalendarErrors.TooManyInvitees;
        if (newcomers.Count > 0 && (await holders.ActiveAmongAsync(Permissions.Tasks.Read, newcomers, ct)).Count != newcomers.Count)
            return CalendarErrors.InviteeInvalid;
        return Result.Success();
    }

    private async Task<bool> ValidVerifierAsync(Guid verifier, CancellationToken ct) =>
        verifier != Me && (await holders.ActiveAmongAsync(Permissions.Reviews.Perform, [verifier], ct)).Contains(verifier);

    /// <summary>§12.3: pending action (high, due = the working day before the event, or today) + notification.</summary>
    private async Task AskVerifierAsync(CalendarEvent e, string conf, CancellationToken ct)
    {
        if (e.VerifierId is not { } verifier) return;
        var today = await calendar.TodayAsync(ct);
        var cal = await workingTime.CalendarAsync(ct);
        var due = e.EventDate.AddDays(-1);
        for (var i = 0; i < 30 && !cal.IsWorkingDate(due); i++) due = due.AddDays(-1);
        if (due < today) due = today;
        var (en, ar) = conf == Confidentiality.Internal
            ? ($"Verify legal date: {e.Title}", $"تحقق من الموعد النظامي: {e.Title}")
            : ("Verify a confidential legal date", "تحقق من موعد نظامي سري");
        await tracker.OpenAsync(new PendingActionRequest(TaskPendingKinds.VerifyLegalDate, e.Id.ToString(), e.EventDate.ToString("yyyy-MM-dd"),
            en, ar, CalendarTexts.Link(e), verifier, e.CreatedById, Priorities.High, due), ct);
        Notify(e, conf, NotificationTypes.LegalDateVerifyRequested, [verifier]);
    }

    private void Notify(CalendarEvent e, string conf, string type, IReadOnlyCollection<Guid> userIds, params (string Key, string Value)[] extra)
    {
        var to = userIds.Where(u => u != Me).Distinct().ToList();
        if (to.Count == 0) return;
        var p = new Dictionary<string, string> { ["date"] = e.EventDate.ToString("yyyy-MM-dd"), ["conf"] = conf, ["type"] = e.Type };
        if (conf == Confidentiality.Internal) p["title"] = e.Title;
        if (e.StartTime is { } s) p["time"] = s.ToString("HH:mm");
        foreach (var (k, v) in extra) p[k] = v;
        publisher.Publish(new NotificationRequest(type, RecipientSpec.Users(to), Me, CalendarTexts.Subject(e), p));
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
            return CalendarErrors.Concurrency;
        }
    }

    private static bool ValidText(string? value, int min, int max) =>
        value is not null && value.Trim().Length >= min && value.Trim().Length <= max;
}

/// <summary>Notification recipients of an event must still be able to see it at dispatch.</summary>
internal sealed class CalendarNotificationSubjectAccess(ApplicationDbContext db, IWorkItemAccess items) : INotificationSubjectAccess
{
    public string Kind => CalendarTexts.SubjectKind;

    public async Task<IReadOnlySet<Guid>> WhoCanSeeAsync(string subjectId, IReadOnlyCollection<Guid> userIds, CancellationToken ct = default)
    {
        if (!Guid.TryParse(subjectId, out var id)) return new HashSet<Guid>();
        var e = await db.CalendarEvents.AsNoTracking().Where(x => x.Id == id).Select(x => new { x.WorkItemId }).FirstOrDefaultAsync(ct);
        if (e is null) return new HashSet<Guid>();
        return e.WorkItemId is { } wi ? await items.WhoCanSeeAsync(wi, userIds, ct) : userIds.ToHashSet();
    }
}
