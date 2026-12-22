using Application.Abstractions.Notifications;
using Application.Interfaces;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.Reports;

/// <summary>
/// Deadline notices (03-design §12): <c>report.due_soon</c> and <c>report.overdue</c> to the author of a draft report. One notice per
/// report, step and due date: the insert into <c>report_deadline_notices</c> claims it (<c>ON CONFLICT DO NOTHING</c>), so two app
/// instances never send twice and a moved due date starts again.
/// </summary>
internal sealed class ReportJobRunner(
    ApplicationDbContext db, INotificationPublisher publisher, ReportSettingsStore settingsStore, AppCalendar calendar, TimeProvider time)
    : IReportJobRunner
{
    public async Task<int> DueSoonAsync(CancellationToken ct = default)
    {
        var today = await calendar.TodayAsync(ct);
        var until = today.AddDays((await settingsStore.GetAsync(ct)).DueSoonDays);
        return await RunAsync(ReportDeadlineNotice.DueSoon, today, until, NotificationTypes.ReportDueSoon, ct);
    }

    public async Task<int> OverdueAsync(CancellationToken ct = default)
    {
        var today = await calendar.TodayAsync(ct);
        return await RunAsync(ReportDeadlineNotice.Overdue, DateOnly.MinValue, today.AddDays(-1), NotificationTypes.ReportOverdue, ct);
    }

    private async Task<int> RunAsync(string step, DateOnly from, DateOnly to, string type, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var claimed = await db.Database.SqlQuery<Guid>($"""
            INSERT INTO lawms.report_deadline_notices (report_id, step, due_date, sent_at_utc)
            SELECT id, {step}, due_date, {now} FROM lawms.reports
            WHERE status = 'draft' AND archived_at_utc IS NULL AND due_date IS NOT NULL AND due_date >= {from} AND due_date <= {to}
            ON CONFLICT DO NOTHING
            RETURNING report_id AS "Value"
            """).ToListAsync(ct);
        if (claimed.Count == 0)
        {
            await tx.CommitAsync(ct);
            return 0;
        }
        var reports = await db.Reports.AsNoTracking().Where(r => claimed.Contains(r.Id)).ToListAsync(ct);
        foreach (var r in reports)
            publisher.Publish(new NotificationRequest(type, RecipientSpec.Users([r.AuthorId]), null, ReportTexts.Subject(r),
                ReportTexts.Params(r, ("due", r.DueDate!.Value.ToString("yyyy-MM-dd")))));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return reports.Count;
    }
}

/// <summary>Runs both deadline steps every <c>Report:JobIntervalMinutes</c> (default 60). Off when <c>Report:JobEnabled</c> is false.</summary>
internal sealed class ReportDeadlineJob(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider time, ILogger<ReportDeadlineJob> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Report:JobEnabled", true))
            return;
        var interval = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("Report:JobIntervalMinutes", 60), 1, 1440));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var runner = scope.ServiceProvider.GetRequiredService<IReportJobRunner>();
                await runner.DueSoonAsync(stoppingToken);
                await runner.OverdueAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The report deadline job failed; it will run again later");
            }
            try { await Task.Delay(interval, time, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
