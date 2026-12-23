using System.Net;
using System.Net.Http.Json;
using Application.Abstractions.Pagination;
using Application.DTOs.Kpis;
using Application.DTOs.Tasks;
using Application.Interfaces;
using AwesomeAssertions;
using ClosedXML.Excel;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Notifications;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Kpis;

/// <summary>Feature 08 phase 4c gate: weekly digest (X4), load / overdue alerts (X5), Excel export (X6).</summary>
[Collection(ApiCollection.Name)]
public sealed class KpiJobExportTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    private static readonly string[] Employee = [P.Inbox.Read, P.WorkItems.Read, P.WorkItems.Create, P.Tasks.Read, P.Tasks.Create];
    private static readonly string[] TeamLead =
        [.. Employee, P.Workload.View, P.Performance.ViewTeam, P.Dashboard.View, P.Tasks.Assign, P.WorkItems.Manage];

    private sealed record Person(ApplicationUser User, string Token)
    {
        public Guid Id => User.Id;
    }

    private async Task<Person> PersonAsync(params string[] permissions)
    {
        var user = await _data.CreateUserWithPermissionsAsync(permissions);
        return new Person(user, (await _client.LoginAsync(user.Email!)).AccessToken);
    }

    private async Task<Guid> TaskTypeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var item = LookupItem.Create(LookupLists.TaskTypes, "k_" + suffix, "KPI " + suffix, "مؤشر " + suffix, null, 1);
        await _data.ExecuteAsync(async db => { db.LookupItems.Add(item); await db.SaveChangesAsync(); });
        return item.Id;
    }

    private async Task<T> OkAsync<T>(HttpMethod method, string url, Person who, object? body = null)
    {
        var response = await _client.SendAsBearerAsync(method, url, who.Token, body);
        response.IsSuccessStatusCode.Should().BeTrue($"{method} {url}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(AuthApi.Json))!;
    }

    private async Task<List<Guid>> ComplexTasksAsync(Person creator, Guid assignee, int count)
    {
        var type = await TaskTypeAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
            ids.Add((await OkAsync<CreateTaskResponse>(HttpMethod.Post, "/api/tasks", creator,
                new CreateTaskRequest("Prepare the memo", "Details", type, null, null, assignee, false, null, null,
                    Priorities.Medium, TaskComplexities.Complex, null, null, 4m, null, null, false, false))).Id);
        return ids;
    }

    private async Task<XLWorkbook> XlsxAsync(string url, Person who)
    {
        var response = await _client.SendAsBearerAsync(HttpMethod.Get, url, who.Token);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        response.Content.Headers.ContentType!.MediaType.Should().Be(KpiFile.ContentType);
        return new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
    }

    private Task<int> ExportAuditsAsync(Guid user) =>
        _data.QueryAsync(db => db.AuditLogs.AsNoTracking().CountAsync(a => a.UserId == user && a.Action == AuditAction.KpiExported));

    private async Task<List<Notification>> WaitForNotificationsAsync(Guid userId, string type, Func<Notification, bool> match, int timeoutMs = 8000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (true)
        {
            var rows = (await _data.QueryAsync(db => db.Notifications.AsNoTracking()
                .Where(n => n.RecipientUserId == userId && n.Type == type).ToListAsync())).Where(match).ToList();
            if (rows.Count > 0 || DateTime.UtcNow > until)
                return rows;
            await Task.Delay(50);
        }
    }

    private async Task<bool> WorkingDayAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var cal = await scope.ServiceProvider.GetRequiredService<WorkingTimeStore>().CalendarAsync(CancellationToken.None);
        return cal.IsWorkingDate(cal.LocalDate(DateTime.UtcNow));
    }

    [Fact]
    public async Task Workload_export_is_an_excel_copy_of_the_screen_in_the_chosen_language_and_audited()
    {
        var lead = await PersonAsync(TeamLead);
        var worker = await PersonAsync(Employee);
        await ComplexTasksAsync(lead, worker.Id, 2);

        // Test users share names, so find the worker by position: the sheet keeps the screen's order.
        var screen = await OkAsync<WorkloadTeam>(HttpMethod.Get, "/api/workload", lead);
        var index = screen.Rows.ToList().FindIndex(r => r.Person.User.Id == worker.Id);
        using (var en = await XlsxAsync("/api/workload?format=xlsx&lang=en", lead))
        {
            var ws = en.Worksheet("Workload");
            ws.RightToLeft.Should().BeFalse();
            ws.Cell(1, 1).GetString().Should().Be("Person");
            (ws.RowsUsed().Count() - 1).Should().Be(screen.Rows.Count);
            var row = ws.Row(index + 2);
            row.Cell(1).GetString().Should().Be(worker.User.FullNameEn);
            row.Cell(4).GetValue<int>().Should().Be(2);                 // open tasks
            row.Cell(20).GetValue<int>().Should().Be(6);                // load points: 2 complex x 3
        }
        using (var ar = await XlsxAsync("/api/workload?format=xlsx&lang=ar", lead))
        {
            var ws = ar.Worksheet("عبء العمل");
            ws.RightToLeft.Should().BeTrue();
            ws.RowsUsed().Should().Contain(r => r.Cell(1).GetString() == worker.User.FullNameAr);
        }
        (await ExportAuditsAsync(lead.Id)).Should().Be(2);

        // Same permission as the screen; unknown formats are refused; JSON still works.
        (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/workload?format=xlsx", worker.Token)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var bad = await _client.SendAsBearerAsync(HttpMethod.Get, "/api/workload?format=pdf", lead.Token);
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await bad.ErrorCodeAsync()).Should().Be("Kpi.ExportFormatInvalid");
        (await OkAsync<WorkloadTeam>(HttpMethod.Get, "/api/workload?format=json", lead)).Rows.Should().Contain(r => r.Person.User.Id == worker.Id);
    }

    [Fact]
    public async Task Records_team_and_dashboard_exports_follow_the_screens()
    {
        var lead = await PersonAsync(TeamLead);
        var worker = await PersonAsync(Employee);
        await ComplexTasksAsync(lead, worker.Id, 3);

        var json = await OkAsync<PagedResult<PerformanceRecord>>(HttpMethod.Get, $"/api/performance/{worker.Id}/records?kpi=assigned&preset=last_30", worker);
        using (var records = await XlsxAsync($"/api/performance/{worker.Id}/records?kpi=assigned&preset=last_30&format=xlsx&lang=en", worker))
            (records.Worksheet("Records").RowsUsed().Count() - 1).Should().Be(json.TotalCount).And.Be(3);
        // Someone else's records need performance.view_team, as on the screen.
        var other = await PersonAsync(Employee);
        (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/performance/{worker.Id}/records?format=xlsx", other.Token)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);

        using (var team = await XlsxAsync("/api/performance/team?preset=last_30&format=xlsx&lang=en", lead))
        {
            var ws = team.Worksheet("Performance");
            ws.Cell(1, 1).GetString().Should().StartWith("Period: ");
            ws.RowsUsed().Should().Contain(r => r.Cell(1).GetString() == worker.User.FullNameEn);
        }
        using (var dash = await XlsxAsync("/api/dashboard?preset=last_30&format=xlsx&lang=en", lead))
            dash.Worksheets.Select(w => w.Name).Should().Equal("Tiles", "Trend", "By category", "Overdue");
        (await ExportAuditsAsync(lead.Id)).Should().Be(2);
        (await ExportAuditsAsync(worker.Id)).Should().Be(1);
    }

    [Fact]
    public async Task Load_and_overdue_alerts_go_to_workload_viewers_once_a_day_never_to_the_person()
    {
        var lead = await PersonAsync(TeamLead);
        var worker = await PersonAsync(TeamLead);   // holds workload.view too: must still get no alert about themselves
        var threshold = await _data.QueryAsync(db => db.KpiSettings.AsNoTracking().Select(s => (int)s.OverdueAlertCount).FirstOrDefaultAsync());
        if (threshold == 0) threshold = 5;
        var ids = await ComplexTasksAsync(lead, worker.Id, Math.Max(8, threshold));          // 8 complex = 24 points > 20
        foreach (var id in ids.Take(threshold))
            await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
                $"UPDATE lawms.tasks SET start_date = (now() AT TIME ZONE 'Asia/Riyadh')::date - 30, due_date = (now() AT TIME ZONE 'Asia/Riyadh')::date - 3, original_due_date = (now() AT TIME ZONE 'Asia/Riyadh')::date - 3 WHERE id = {id}"));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var jobs = scope.ServiceProvider.GetRequiredService<IKpiJobRunner>();
            var first = await jobs.AlertsAsync();
            if (!await WorkingDayAsync())
            {
                first.Should().Be(0);   // alerts run on working days only
                return;
            }
            await jobs.AlertsAsync();
        }

        var link = $"/workload/{worker.Id}";
        (await WaitForNotificationsAsync(lead.Id, NotificationTypes.KpiOverloaded, n => n.Link == link)).Should().ContainSingle()
            .Which.Title.Should().Contain(worker.User.FullNameEn);
        (await WaitForNotificationsAsync(lead.Id, NotificationTypes.KpiOverdueThreshold, n => n.Link == link)).Should().ContainSingle()
            .Which.Title.Should().Contain(threshold.ToString());
        (await _data.QueryAsync(db => db.NotificationEvents.AsNoTracking()
            .CountAsync(e => e.DedupeKey != null && e.DedupeKey.StartsWith($"kpi-overloaded:{worker.Id:N}:")))).Should().Be(1);
        (await _data.QueryAsync(db => db.Notifications.AsNoTracking()
            .CountAsync(n => n.RecipientUserId == worker.Id && n.Link == link))).Should().Be(0);
    }

    [Fact]
    public async Task Weekly_digest_is_sent_once_per_week_with_the_recipients_own_numbers()
    {
        var lead = await PersonAsync(TeamLead);
        var plain = await PersonAsync(Employee);   // no team permission: no digest
        var worker = await PersonAsync(Employee);
        await ComplexTasksAsync(lead, worker.Id, 8);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var jobs = scope.ServiceProvider.GetRequiredService<IKpiJobRunner>();
            (await jobs.DigestAsync(true, [lead.Id, plain.Id])).Should().Be(1);
            (await jobs.DigestAsync(true, [lead.Id, plain.Id])).Should().Be(0);   // same week: already sent
        }
        var mail = (await factory.Emails.WaitForAsync(lead.User.Email!)).Should().ContainSingle().Which;
        mail.Subject.Should().Contain("weekly workload and performance digest");
        factory.Emails.To(plain.User.Email!).Should().BeEmpty();
        // In-app is off for the digest (email only).
        (await _data.QueryAsync(db => db.Notifications.AsNoTracking()
            .CountAsync(n => n.RecipientUserId == lead.Id && n.Type == NotificationTypes.KpiWeeklyDigest))).Should().Be(0);
    }
}
