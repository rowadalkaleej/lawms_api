using Application.Abstractions.Notifications;
using Application.Interfaces;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.Tasks;
using Infrastructure.WorkItems;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.Correspondence;

/// <summary>
/// Reply dates (03-design §6): one due-soon and one overdue notice per letter and date, claimed by an insert into
/// <c>correspondence_deadline_notices</c> (<c>ON CONFLICT DO NOTHING</c>), so two app instances never send twice. The
/// "Needs your action" entry is opened only here and only once the reply is overdue: reminder clocks start when it opens.
/// </summary>
internal sealed class CorrespondenceJobRunner(
    ApplicationDbContext db, INotificationPublisher publisher, IPendingActionTracker tracker, AppCalendar calendar, WorkingTimeStore workingTime,
    TimeProvider time) : ICorrespondenceJobRunner
{
    private const int Batch = 500;

    /// <summary>Same condition as the filter of <c>ix_correspondence_reply_due</c>.</summary>
    private IQueryable<Letter> Waiting() => db.Letters.AsNoTracking().Where(l => l.ReplyRequired && l.AnsweredAtUtc == null
        && (l.Status == CorrespondenceStatuses.Registered || l.Status == CorrespondenceStatuses.InProgress) && l.ArchivedAtUtc == null
        && !db.WorkItems.Any(w => w.Id == l.WorkItemId && w.ArchivedAtUtc != null));

    public async Task<int> DueSoonAsync(CancellationToken ct = default)
    {
        var today = await calendar.TodayAsync(ct);
        var until = TaskClock.AddWorkingDays(await workingTime.CalendarAsync(ct), today, CorrespondenceLimits.DueSoonDays);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var sent = await NotifyAsync(LetterDeadlineNotice.DueSoon, today, until, NotificationTypes.CorrespondenceDueSoon, ct);
        await tx.CommitAsync(ct);
        return sent;
    }

    public async Task<int> OverdueAsync(CancellationToken ct = default)
    {
        var today = await calendar.TodayAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var sent = await NotifyAsync(LetterDeadlineNotice.Overdue, DateOnly.MinValue, today.AddDays(-1), NotificationTypes.CorrespondenceOverdue, ct);
        await tx.CommitAsync(ct);
        await OpenActionsAsync(today, ct);
        return sent;
    }

    private async Task<int> NotifyAsync(string step, DateOnly from, DateOnly to, string type, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var claimed = await db.Database.SqlQuery<Guid>($"""
            INSERT INTO lawms.correspondence_deadline_notices (correspondence_id, step, due_date, sent_at_utc)
            SELECT l.id, {step}, l.reply_due_date, {now} FROM lawms.correspondence l
            WHERE l.reply_required AND l.answered_at_utc IS NULL AND l.status IN ('registered','in_progress') AND l.archived_at_utc IS NULL
              AND l.reply_due_date >= {from} AND l.reply_due_date <= {to}
              AND NOT EXISTS (SELECT 1 FROM lawms.work_items w WHERE w.id = l.work_item_id AND w.archived_at_utc IS NOT NULL)
            ON CONFLICT DO NOTHING
            RETURNING correspondence_id AS "Value"
            """).ToListAsync(ct);
        if (claimed.Count == 0) return 0;
        var letters = await db.Letters.AsNoTracking().Where(l => claimed.Contains(l.Id)).ToListAsync(ct);
        var levels = await LevelsAsync(letters, ct);
        foreach (var l in letters)
            publisher.Publish(new NotificationRequest(type, RecipientSpec.Users([l.ResponsibleId]), null, CorrespondenceTexts.Subject(l),
                CorrespondenceTexts.Params(l, levels[l.Id])));
        await db.SaveChangesAsync(ct);
        return letters.Count;
    }

    /// <summary>
    /// Every overdue letter without an open entry gets one: newly late ones, and those reopened or moved back to a date that was
    /// already announced. The row lock makes a letter answered in this moment wait or be skipped, and keeps two servers apart.
    /// </summary>
    private async Task OpenActionsAsync(DateOnly today, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var missing = await Waiting().Where(l => l.ReplyDueDate < today
                && !db.PendingActions.Any(p => p.Kind == CorrespondencePendingKinds.Overdue && p.SubjectId == l.Id.ToString() && p.ResolvedAtUtc == null))
            .OrderBy(l => l.ReplyDueDate).Select(l => l.Id).Take(Batch).ToListAsync(ct);
        if (missing.Count == 0) return;
        await LetterLocks.LockAsync(db, missing, ct);
        var letters = await Waiting().Where(l => missing.Contains(l.Id) && l.ReplyDueDate < today
            && !db.PendingActions.Any(p => p.Kind == CorrespondencePendingKinds.Overdue && p.SubjectId == l.Id.ToString() && p.ResolvedAtUtc == null)).ToListAsync(ct);
        var levels = await LevelsAsync(letters, ct);
        foreach (var l in letters)
        {
            var (en, ar) = CorrespondenceTexts.PendingTitle(l, levels[l.Id]);
            await tracker.OpenAsync(new PendingActionRequest(CorrespondencePendingKinds.Overdue, l.Id.ToString(), l.Reference, en, ar,
                CorrespondenceTexts.Link(l.Reference), l.ResponsibleId, l.CreatedById, Priorities.High, l.ReplyDueDate), ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task<Dictionary<Guid, string>> LevelsAsync(IReadOnlyCollection<Letter> letters, CancellationToken ct)
    {
        var ids = letters.Where(l => l.WorkItemId is not null).Select(l => l.WorkItemId!.Value).Distinct().ToList();
        var items = ids.Count == 0 ? [] : await db.WorkItems.AsNoTracking().Where(w => ids.Contains(w.Id))
            .Select(w => new { w.Id, w.Confidentiality }).ToDictionaryAsync(w => w.Id, w => w.Confidentiality, ct);
        return letters.ToDictionary(l => l.Id, l => l.WorkItemId is { } wi ? items[wi] : Confidentiality.Internal);
    }
}

/// <summary>Runs both steps every <c>Correspondence:JobIntervalMinutes</c> (default 60). Off when <c>Correspondence:JobEnabled</c> is false.</summary>
internal sealed class CorrespondenceDeadlineJob(
    IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider time, ILogger<CorrespondenceDeadlineJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Correspondence:JobEnabled", true))
            return;
        var interval = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("Correspondence:JobIntervalMinutes", 60), 1, 1440));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var runner = scope.ServiceProvider.GetRequiredService<ICorrespondenceJobRunner>();
                await runner.DueSoonAsync(stoppingToken);
                await runner.OverdueAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The correspondence deadline job failed; it will run again later");
            }
            try { await Task.Delay(interval, time, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
