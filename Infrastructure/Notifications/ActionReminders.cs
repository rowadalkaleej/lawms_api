using System.Globalization;
using Application.Abstractions.Notifications;
using Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.Notifications;

/// <summary>Loads the configurable working time (09 §3, Q18): database row + non-working dates, or the default.</summary>
internal sealed class WorkingTimeStore(ApplicationDbContext db)
{
    public async Task<(WorkingTimeSettings? Row, IReadOnlyList<NonWorkingDay> Days)> LoadAsync(CancellationToken ct)
    {
        var row = await db.WorkingTimeSettings.AsNoTracking().FirstOrDefaultAsync(w => w.Id == 1, ct);
        var days = await db.NonWorkingDays.AsNoTracking().OrderBy(d => d.Date).ToListAsync(ct);
        return (row, days);
    }

    public async Task<WorkingTimeCalendar> CalendarAsync(CancellationToken ct)
    {
        var (row, days) = await LoadAsync(ct);
        return new WorkingTimeCalendar(row?.TimeZone ?? WorkingTime.DefaultTimeZone, row?.Week ?? WorkingTime.DefaultWeek, days.Select(d => d.Date));
    }
}

/// <summary>Reminder policies of the 4 priorities: database rows merged with the in-code defaults (09 §3).</summary>
internal sealed class ActionPolicyStore(ApplicationDbContext db)
{
    public sealed record Effective(ActionReminderPolicy Policy, IReadOnlyList<Guid> Step1RoleIds, IReadOnlyList<Guid> Step2RoleIds);

    public async Task<IReadOnlyDictionary<string, Effective>> LoadAsync(CancellationToken ct)
    {
        var rows = await db.ActionReminderPolicies.AsNoTracking().ToDictionaryAsync(p => p.Priority, ct);
        var roleIdsByName = await db.Roles.AsNoTracking()
            .Where(r => r.Name == DefaultRoles.Leader || r.Name == DefaultRoles.Manager)
            .ToDictionaryAsync(r => r.Name!, r => r.Id, ct);

        var result = new Dictionary<string, Effective>(StringComparer.Ordinal);
        foreach (var priority in Priorities.All)
        {
            if (rows.TryGetValue(priority, out var row))
            {
                result[priority] = new(row, row.EscalationRoleIds, row.SecondEscalationRoleIds);
                continue;
            }
            var d = ActionReminderPolicy.Default(priority);
            result[priority] = new(d,
                [.. d.DefaultEscalationRoles.Where(roleIdsByName.ContainsKey).Select(n => roleIdsByName[n])],
                [.. d.DefaultSecondEscalationRoles.Where(roleIdsByName.ContainsKey).Select(n => roleIdsByName[n])]);
        }
        return result;
    }
}

/// <summary>Records what waits for whom (09 §4). Changes the current unit of work only; the caller saves.</summary>
internal sealed class PendingActionTracker(ApplicationDbContext db, TimeProvider time) : IPendingActionTracker
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public async Task OpenAsync(PendingActionRequest r, CancellationToken ct = default)
    {
        var existing = await FindOpenAsync(r.Kind, r.SubjectId, r.AssigneeUserId, ct);
        if (existing is not null)
        {
            existing.ChangePriority(r.Priority, Now);
            existing.ChangeDue(r.DueDate);
            return;
        }
        db.PendingActions.Add(PendingAction.Open(r.Kind, r.SubjectId, r.Reference, r.TitleEn, r.TitleAr, r.Link,
            r.AssigneeUserId, r.AssignedByUserId, r.Priority, r.DueDate, Now));
    }

    public async Task ResolveAsync(string kind, string subjectId, Guid assigneeUserId, PendingActionOutcome outcome, CancellationToken ct = default) =>
        (await FindOpenAsync(kind, subjectId, assigneeUserId, ct))?.Resolve(Code(outcome), Now);

    public async Task ResolveAllAsync(string kind, string subjectId, PendingActionOutcome outcome, CancellationToken ct = default)
    {
        foreach (var a in await OpenForSubjectAsync(kind, subjectId, ct))
            a.Resolve(Code(outcome), Now);
    }

    public async Task ChangePriorityAsync(string kind, string subjectId, string priority, CancellationToken ct = default)
    {
        foreach (var a in await OpenForSubjectAsync(kind, subjectId, ct))
            a.ChangePriority(priority, Now);
    }

    public async Task ChangeDueAsync(string kind, string subjectId, DateOnly? due, CancellationToken ct = default)
    {
        foreach (var a in await OpenForSubjectAsync(kind, subjectId, ct))
            a.ChangeDue(due);
    }

    private async Task<PendingAction?> FindOpenAsync(string kind, string subjectId, Guid assignee, CancellationToken ct) =>
        db.PendingActions.Local.FirstOrDefault(a => a.Kind == kind && a.SubjectId == subjectId && a.AssigneeUserId == assignee && a.IsOpen)
        ?? await db.PendingActions.FirstOrDefaultAsync(a => a.Kind == kind && a.SubjectId == subjectId && a.AssigneeUserId == assignee && a.ResolvedAtUtc == null, ct);

    private async Task<List<PendingAction>> OpenForSubjectAsync(string kind, string subjectId, CancellationToken ct) =>
        await db.PendingActions.Where(a => a.Kind == kind && a.SubjectId == subjectId && a.ResolvedAtUtc == null).ToListAsync(ct);

    private static string Code(PendingActionOutcome outcome) => outcome switch
    {
        PendingActionOutcome.Acted => PendingAction.OutcomeActed,
        PendingActionOutcome.Reassigned => PendingAction.OutcomeReassigned,
        _ => PendingAction.OutcomeCancelled,
    };
}

/// <summary>
/// The reminder / escalation job (09 §5). One mail per person per run listing all their open high-priority items
/// (AR4); escalations grouped per late person and level. Steps are stored on the actions so each is sent once.
/// </summary>
internal sealed class ActionReminderProcessor(
    ApplicationDbContext db,
    ActionPolicyStore policies,
    WorkingTimeStore workingTime,
    INotificationPublisher publisher,
    TimeProvider time,
    ILogger<ActionReminderProcessor> logger)
{
    private const int MaxItemsPerMail = 20;

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var effective = await policies.LoadAsync(ct);
        var enabled = effective.Values.Where(e => e.Policy.IsEnabled).Select(e => e.Policy.Priority).ToList();
        if (enabled.Count == 0)
            return 0;

        var calendar = await workingTime.CalendarAsync(ct);
        var open = await db.PendingActions.Where(a => a.ResolvedAtUtc == null && enabled.Contains(a.Priority)).ToListAsync(ct);
        if (open.Count == 0)
            return 0;

        var assigneeIds = open.Select(a => a.AssigneeUserId).Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => assigneeIds.Contains(u.Id))
            .Select(u => new { u.Id, u.IsActive, En = u.FirstNameEn + " " + u.LastNameEn, Ar = u.FirstNameAr + " " + u.LastNameAr })
            .ToDictionaryAsync(u => u.Id, ct);

        var steps = new List<(PendingAction Action, ReminderStep Step)>();
        foreach (var action in open)
        {
            var active = people.TryGetValue(action.AssigneeUserId, out var p) && p.IsActive;
            var step = ActionReminderSchedule.Next(action, effective[action.Priority].Policy, calendar, now, active);
            if (step.Any)
                steps.Add((action, step));
        }
        if (steps.Count == 0)
            return 0;

        // Reminders: one per assignee, listing all their open items of enabled priorities.
        foreach (var group in steps.Where(s => s.Step.Remind).GroupBy(s => s.Action.AssigneeUserId))
        {
            var all = open.Where(a => a.AssigneeUserId == group.Key)
                .OrderBy(a => Priorities.Rank(a.Priority)).ThenBy(a => a.ClockStartUtc).ToList();
            publisher.Publish(new NotificationRequest(
                NotificationTypes.ActionReminder, RecipientSpec.User(group.Key), ActorId: null,
                new NotificationSubject("pending_actions", group.Key.ToString("D"), Link: "/notifications?tab=actions"),
                ListParameters(all, calendar, now)));
            foreach (var (action, _) in group)
                action.RecordReminder(now);
        }

        // Escalations: per late person and level.
        foreach (var group in steps.Where(s => s.Step.Escalate).GroupBy(s => (s.Action.AssigneeUserId, s.Step.EscalateToLevel)))
        {
            var actions = group.Select(g => g.Action).OrderBy(a => Priorities.Rank(a.Priority)).ThenBy(a => a.ClockStartUtc).ToList();
            var roleIds = new HashSet<Guid>();
            var userIds = new HashSet<Guid>();
            foreach (var a in actions)
            {
                var e = effective[a.Priority];
                roleIds.UnionWith(e.Step1RoleIds);
                if (group.Key.EscalateToLevel >= 2)
                    roleIds.UnionWith(e.Step2RoleIds);
                if (e.Policy.NotifyAssigner && a.AssignedByUserId is { } by)
                    userIds.Add(by);
            }

            var person = people.GetValueOrDefault(group.Key.AssigneeUserId);
            var parameters = ListParameters(actions, calendar, now, escalated: true);
            parameters["assigneeEn"] = person?.En ?? "-";
            parameters["assigneeAr"] = person?.Ar ?? "-";
            parameters["level"] = group.Key.EscalateToLevel.ToString(CultureInfo.InvariantCulture);
            // Actor = the late person: the escalation type never notifies its actor, so they are excluded.
            publisher.Publish(new NotificationRequest(
                NotificationTypes.ActionEscalation, new RecipientSpec([.. userIds], [.. roleIds]), ActorId: group.Key.AssigneeUserId,
                new NotificationSubject("pending_actions", group.Key.AssigneeUserId.ToString("D"), Link: "/notifications?tab=actions"),
                parameters));
            foreach (var a in actions)
                a.RecordEscalation(group.Key.EscalateToLevel, now);
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Action reminders: {Reminders} reminder step(s), {Escalations} escalation step(s)",
            steps.Count(s => s.Step.Remind), steps.Count(s => s.Step.Escalate));
        return steps.Count;
    }

    private static Dictionary<string, string> ListParameters(
        IReadOnlyList<PendingAction> actions, WorkingTimeCalendar calendar, DateTime now, bool escalated = false)
    {
        var items = actions.Take(MaxItemsPerMail).Select(a => new ActionListItem(
            a.Reference, a.TitleEn, a.TitleAr, a.Priority, a.Link, calendar.WorkingMinutesBetween(a.ClockStartUtc, now), a.DueDate,
            escalated || a.EscalationLevel > 0)).ToList();
        return new()
        {
            ["items"] = NotificationTemplates.SerializeItems(items),
            ["total"] = actions.Count.ToString(CultureInfo.InvariantCulture),
        };
    }
}

/// <summary>Runs the reminder job every <c>Notifications:ReminderIntervalMinutes</c> (default 15).</summary>
internal sealed class ActionReminderWorker(
    IServiceScopeFactory scopes,
    IOptions<NotificationOptions> options,
    TimeProvider time,
    ILogger<ActionReminderWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, options.Value.ReminderIntervalMinutes)), time);
        try
        {
            do
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<ActionReminderProcessor>().RunOnceAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Action reminder run failed; it runs again at the next interval");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // shutdown
        }
    }
}
