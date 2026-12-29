using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Application.Abstractions.Pagination;
using Application.DTOs.Kpis;
using Application.DTOs.Routings;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using AwesomeAssertions.Execution;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Kpis;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Kpis;

/// <summary>Feature 08 phase 4b gate: capacity (X2), targets (X3), overview (X7), forecast (X8), candidates (X9), categories (X10), benchmarks (X15), routing report (X16), summary audit (X14).</summary>
[Collection(ApiCollection.Name)]
public sealed class KpiExtrasTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    private static readonly string[] Employee = [P.Inbox.Read, P.WorkItems.Read, P.WorkItems.Create, P.Tasks.Read, P.Tasks.Create];
    private static readonly string[] Supervisor = [.. Employee, P.Reviews.Perform];
    private static readonly string[] TeamLead =
        [.. Employee, P.Workload.View, P.Performance.ViewTeam, P.Dashboard.View, P.Tasks.Assign, P.WorkItems.Manage];
    private static readonly string[] Manager =
        [P.Inbox.Read, P.WorkItems.Read, P.WorkItems.Create, P.WorkItems.Manage, P.WorkItems.Archive, P.WorkItems.Delete,
         P.WorkItems.CloseWithoutApproval, P.Tasks.Read, P.Tasks.Create, P.Tasks.Assign, P.Tasks.ReadAll, P.Tasks.Archive, P.Tasks.Delete];

    private sealed record Person(ApplicationUser User, string Token)
    {
        public Guid Id => User.Id;
    }

    private async Task<Person> PersonAsync(params string[] permissions)
    {
        var user = await _data.CreateUserWithPermissionsAsync(permissions);
        return new Person(user, (await _client.LoginAsync(user.Email!)).AccessToken);
    }

    private async Task<Guid> LookupAsync(string list)
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var item = LookupItem.Create(list, "k_" + suffix, "KPI " + suffix, "مؤشر " + suffix, null, 1);
        await _data.ExecuteAsync(async db => { db.LookupItems.Add(item); await db.SaveChangesAsync(); });
        return item.Id;
    }

    private async Task<T> OkAsync<T>(HttpMethod method, string url, Person who, object? body = null)
    {
        var response = await _client.SendAsBearerAsync(method, url, who.Token, body);
        response.IsSuccessStatusCode.Should().BeTrue($"{method} {url}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(AuthApi.Json))!;
    }

    private async Task NoContentAsync(HttpMethod method, string url, Person who, object? body = null)
    {
        var response = await _client.SendAsBearerAsync(method, url, who.Token, body);
        response.IsSuccessStatusCode.Should().BeTrue($"{method} {url}: {await response.Content.ReadAsStringAsync()}");
    }

    private async Task<CreateWorkItemResponse> ItemAsync(Person owner, string level = Confidentiality.Internal, Guid[]? members = null) =>
        await OkAsync<CreateWorkItemResponse>(HttpMethod.Post, "/api/work-items", owner,
            new CreateWorkItemRequest("Lease renewal file", "Details", await LookupAsync(LookupLists.WorkItemCategories), owner.Id, members, null,
                Priorities.Medium, level, null, null, OnlyMe: true));

    private async Task<CreateTaskResponse> TaskAsync(Person creator, Guid? itemId, Guid assignee, bool review = false, DateOnly? due = null) =>
        await OkAsync<CreateTaskResponse>(HttpMethod.Post, "/api/tasks", creator,
            new CreateTaskRequest("Draft the notice", "Details", await LookupAsync(LookupLists.TaskTypes), itemId, null, assignee, review, null, null,
                Priorities.High, TaskComplexities.Moderate, null, due, 2m, null, null, false, false));

    private Task<TaskDetail> DetailAsync(string reference, Person who) => OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{reference}", who);

    /// <summary>Start then complete (or submit for review) as the assignee.</summary>
    private async Task<uint> FinishAsync(CreateTaskResponse task, Person worker, bool review = false)
    {
        var d = await DetailAsync(task.Reference, worker);
        var started = await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/start", worker, new { version = d.Version });
        return review
            ? (await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/submit-review", worker,
                new SubmitReviewRequest(null, "Ready", started.Version))).Version
            : (await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/complete", worker,
                new { version = started.Version })).Version;
    }

    private Task<List<KpiFact>> FactsAsync(params Guid[] subjects) =>
        _data.QueryAsync(db => db.KpiFacts.AsNoTracking().Where(f => subjects.Contains(f.SubjectId) || subjects.Contains(f.RecordId)).ToListAsync());

    private async Task<(HttpStatusCode Status, string? Code)> FailAsync(HttpMethod method, string url, Person who, object? body = null)
    {
        var response = await _client.SendAsBearerAsync(method, url, who.Token, body);
        response.IsSuccessStatusCode.Should().BeFalse($"{method} {url} should fail: {await response.Content.ReadAsStringAsync()}");
        return (response.StatusCode, await response.ErrorCodeAsync());
    }

    private async Task<CreateTaskResponse> TaskOfAsync(Person creator, Guid? itemId, Guid assignee, string complexity, DateOnly? due = null) =>
        await OkAsync<CreateTaskResponse>(HttpMethod.Post, "/api/tasks", creator,
            new CreateTaskRequest("Prepare the memo", "Details", await LookupAsync(LookupLists.TaskTypes), itemId, null, assignee, false, null, null,
                Priorities.Medium, complexity, null, due, 4m, null, null, false, false));

    private Task SetDueAsync(Guid taskId, int daysFromToday) => _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
        $"UPDATE lawms.tasks SET start_date = (now() AT TIME ZONE 'Asia/Riyadh')::date - 30, due_date = (now() AT TIME ZONE 'Asia/Riyadh')::date + {daysFromToday}, original_due_date = (now() AT TIME ZONE 'Asia/Riyadh')::date + {daysFromToday} WHERE id = {taskId}"));

    [Fact]
    public async Task Own_capacity_changes_the_load_level_until_removed()
    {
        var lead = await PersonAsync(TeamLead);
        var worker = await PersonAsync(Employee);
        await TaskOfAsync(lead, null, worker.Id, TaskComplexities.Complex);
        await TaskOfAsync(lead, null, worker.Id, TaskComplexities.Complex);

        (await FailAsync(HttpMethod.Put, $"/api/workload/{worker.Id}/capacity", worker, new CapacityRequest(4, "Part time", null))).Status
            .Should().Be(HttpStatusCode.Forbidden);
        (await FailAsync(HttpMethod.Put, $"/api/workload/{worker.Id}/capacity", lead, new CapacityRequest(4, "x", null))).Code.Should().Be("Kpi.CapacityInvalid");
        var set = await OkAsync<PersonCapacity>(HttpMethod.Put, $"/api/workload/{worker.Id}/capacity", lead, new CapacityRequest(4, "Part time this month", null));
        set.CapacityPoints.Should().Be(4);
        var row = (await OkAsync<WorkloadTeam>(HttpMethod.Get, "/api/workload", lead)).Rows.Single(r => r.Person.User.Id == worker.Id);
        row.Capacity.Should().Be(4);
        row.LoadPercent.Should().Be(150);
        row.LoadLevel.Should().Be(LoadLevels.High);
        (await _data.QueryAsync(db => db.AuditLogs.AsNoTracking().AnyAsync(a => a.Action == AuditAction.KpiCapacityChanged && a.EntityId == worker.Id.ToString())))
            .Should().BeTrue();

        await NoContentAsync(HttpMethod.Delete, $"/api/workload/{worker.Id}/capacity", lead);
        (await OkAsync<WorkloadRow>(HttpMethod.Get, "/api/workload/me", worker)).Capacity.Should().Be(20);
    }

    [Fact]
    public async Task Targets_are_validated_shown_in_definitions_and_removed_with_null()
    {
        var lead = await PersonAsync(TeamLead);
        var worker = await PersonAsync(Employee);
        try
        {
            (await FailAsync(HttpMethod.Put, "/api/kpi-targets", worker, new KpiTargetsRequest([new(KpiCatalog.OnTimeRate, 90, 5)]))).Status
                .Should().Be(HttpStatusCode.Forbidden);
            (await FailAsync(HttpMethod.Put, "/api/kpi-targets", lead, new KpiTargetsRequest([new(KpiCatalog.OnTimeRate, 120, 5)]))).Code
                .Should().Be("Kpi.TargetInvalid");
            (await FailAsync(HttpMethod.Put, "/api/kpi-targets", lead, new KpiTargetsRequest([new(KpiCatalog.Assigned, 10, 0)]))).Code
                .Should().Be("Kpi.TargetInvalid", "neutral KPIs have no target");
            var saved = await OkAsync<List<KpiTargetDto>>(HttpMethod.Put, "/api/kpi-targets", lead,
                new KpiTargetsRequest([new(KpiCatalog.OnTimeRate, 90, 5), new(KpiCatalog.CompletionDays, 3, 1)]));
            saved.Should().Contain(t => t.KpiCode == KpiCatalog.CompletionDays && t.Direction == KpiDirections.Lower);
            var defs = await OkAsync<KpiDefinitions>(HttpMethod.Get, "/api/performance/definitions", worker);
            defs.Kpis.Single(k => k.Code == KpiCatalog.OnTimeRate).Target.Should().Be(90);
        }
        finally
        {
            await OkAsync<List<KpiTargetDto>>(HttpMethod.Put, "/api/kpi-targets", lead,
                new KpiTargetsRequest([new(KpiCatalog.OnTimeRate, null, 0), new(KpiCatalog.CompletionDays, null, 0)]));
        }
        (await OkAsync<List<KpiTargetDto>>(HttpMethod.Get, "/api/kpi-targets", worker)).Should().NotContain(t => t.KpiCode == KpiCatalog.OnTimeRate);
    }

    [Fact]
    public async Task Forecast_and_candidates_use_all_work_and_flag_people_outside_a_confidential_item()
    {
        var lead = await PersonAsync(TeamLead);
        var worker = await PersonAsync(Employee);
        var outsider = await PersonAsync(Employee);
        var t = await TaskOfAsync(lead, null, worker.Id, TaskComplexities.Complex);
        await SetDueAsync(t.Id, 1);
        await TaskOfAsync(lead, null, worker.Id, TaskComplexities.Simple);

        var forecast = await OkAsync<WorkloadForecast>(HttpMethod.Get, "/api/workload/forecast?weeks=3", lead);
        forecast.WeekStarts.Should().HaveCount(3);
        var row = forecast.Rows.Single(r => r.Person.User.Id == worker.Id);
        row.Weeks.Sum(w => w.Points).Should().Be(3);
        row.UndatedPoints.Should().Be(1);
        (await FailAsync(HttpMethod.Get, "/api/workload/forecast", worker)).Status.Should().Be(HttpStatusCode.Forbidden);

        var secret = await ItemAsync(lead, Confidentiality.Restricted, members: [worker.Id]);
        var candidates = await OkAsync<List<AssignCandidate>>(HttpMethod.Get, $"/api/workload/candidates?workItemId={secret.Id}", lead);
        candidates.Single(c => c.Person.User.Id == worker.Id).OnItem.Should().BeTrue();
        candidates.Single(c => c.Person.User.Id == outsider.Id).OnItem.Should().BeFalse();
        candidates.Select(c => c.LoadPercent).Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task Categories_routing_report_benchmarks_overview_and_summary()
    {
        var lead = await PersonAsync(TeamLead);
        var worker = await PersonAsync(Employee);
        var item = await ItemAsync(lead, members: [worker.Id]);
        var t = await TaskOfAsync(lead, item.Id, worker.Id, TaskComplexities.Simple, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(5));
        await FinishAsync(t, worker);
        var sent = await OkAsync<SendRoutingResponse>(HttpMethod.Post, "/api/routings", lead,
            new SendRoutingRequest(RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Response, [worker.Id], "Your view?", null, null, null, false));
        var rid = sent.Routings[0].Id;
        var version = await _data.QueryAsync(db => db.Routings.Where(r => r.Id == rid).Select(r => r.Version).SingleAsync());
        await OkAsync<RoutingVersionResponse>(HttpMethod.Post, $"/api/routings/{rid}/return", worker, new ReturnRoutingRequest("Not mine", version));

        var cats = await OkAsync<CategoryKpis>(HttpMethod.Get, "/api/dashboard/categories?preset=last_30", lead);
        var category = await _data.QueryAsync(db => db.WorkItems.Where(w => w.Id == item.Id).Select(w => w.CategoryId).SingleAsync());
        cats.Categories.Single(c => c.Id == category).Completed.Should().Be(1);
        cats.TaskTypes.Should().Contain(c => c.Completed == 1);

        var report = await OkAsync<RoutingReport>(HttpMethod.Get, "/api/performance/team/routings", lead);
        var mine = report.Rows.Single(r => r.Person.User.Id == worker.Id);
        mine.Returned.Should().Be(1);
        mine.ReturnedRate.Value.Should().Be(100);
        mine.ByPurpose[RoutingPurposes.Response].Should().Be(1);
        (await OkAsync<RoutingReport>(HttpMethod.Get, "/api/performance/me/routings", worker)).Rows.Should().ContainSingle();

        var team = await OkAsync<PerformanceTeam>(HttpMethod.Get, "/api/performance/team", lead);
        team.TeamMedians.Should().ContainKey(KpiCatalog.Completed);

        var overview = await OkAsync<OverviewKpis>(HttpMethod.Get, "/api/overview/kpis", worker);
        overview.OnTimeRate.Should().Be(new KpiRate(100, 1, true));
        overview.Team.Should().BeNull();
        (await OkAsync<OverviewKpis>(HttpMethod.Get, "/api/overview/kpis", lead)).Team.Should().NotBeNull();

        await NoContentAsync(HttpMethod.Post, $"/api/performance/{worker.Id}/summary-generated", lead,
            new SummaryGeneratedRequest(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30), DateOnly.FromDateTime(DateTime.UtcNow)));
        (await _data.QueryAsync(db => db.AuditLogs.AsNoTracking()
            .AnyAsync(a => a.Action == AuditAction.PerformanceSummaryGenerated && a.EntityId == worker.Id.ToString()))).Should().BeTrue();
    }

    [Fact]
    public async Task Overview_tells_the_due_soon_days_its_count_used()
    {
        var admin = await PersonAsync(P.Configuration.Manage);
        var lead = await PersonAsync(TeamLead);
        var worker = await PersonAsync(Employee);
        var inside = await TaskOfAsync(lead, null, worker.Id, TaskComplexities.Simple);
        await SetDueAsync(inside.Id, 3);
        var outside = await TaskOfAsync(lead, null, worker.Id, TaskComplexities.Simple);
        await SetDueAsync(outside.Id, 4);

        var s = await OkAsync<KpiSettingsDto>(HttpMethod.Get, "/api/kpi-settings", admin);
        KpiSettingsRequest With(int dueSoonDays, DateTime? stamp) => new(s.CapacityPoints, s.WeightSimple, s.WeightModerate, s.WeightComplex,
            s.LightBelowPercent, s.HighAbovePercent, dueSoonDays, s.MinRecords, s.GoodRatePercent, s.WarnRatePercent, s.DefaultPeriod,
            s.EvaluationEditDays, s.OverdueAlertCount, s.DigestEnabled, stamp);
        try
        {
            await OkAsync<KpiSettingsDto>(HttpMethod.Put, "/api/kpi-settings", admin, With(3, s.UpdatedAtUtc));

            // Raw JSON: the web client reads these names.
            var overview = await OkAsync<JsonElement>(HttpMethod.Get, "/api/overview/kpis", worker);
            overview.GetProperty("dueSoon").GetInt32().Should().Be(1, "the task due in 4 days is outside the 3 days");
            overview.TryGetProperty("dueSoonDays", out var days).Should().BeTrue("the card needs the number of days behind the count");
            days.GetInt32().Should().Be(3);
        }
        finally
        {
            // The settings row is shared by all tests: put it back with the stamp it has now.
            var now = await OkAsync<KpiSettingsDto>(HttpMethod.Get, "/api/kpi-settings", admin);
            await OkAsync<KpiSettingsDto>(HttpMethod.Put, "/api/kpi-settings", admin, With(s.DueSoonDays, now.UpdatedAtUtc));
        }
    }

    [Fact]
    public async Task Overview_team_overdue_total_counts_the_tasks_the_overdue_list_shows()
    {
        async Task<int> TotalAsync(Person who) => (await OkAsync<OverviewKpis>(HttpMethod.Get, "/api/overview/kpis", who)).Team!.OverdueTotal;

        // Other tests' tasks are in the total too: compare before and after.
        var lead = await PersonAsync([.. TeamLead, P.Tasks.ReadAll]);
        var before = await TotalAsync(lead);

        var worker = await PersonAsync(Employee);
        var item = await ItemAsync(worker);
        var category = await _data.QueryAsync(db => db.WorkItems.Where(w => w.Id == item.Id).Select(w => w.CategoryId).SingleAsync());
        var late = await TaskOfAsync(lead, item.Id, worker.Id, TaskComplexities.Simple);
        await SetDueAsync(late.Id, -1);
        var free = await TaskOfAsync(lead, item.Id, worker.Id, TaskComplexities.Simple);
        await SetDueAsync(free.Id, -1);
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.tasks SET assignee_id = NULL WHERE id = {free.Id}"));
        // Past its due date but in review: not overdue.
        var inReview = await TaskOfAsync(lead, item.Id, worker.Id, TaskComplexities.Simple);
        await SetDueAsync(inReview.Id, -1);
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE lawms.tasks SET status = {TaskStatuses.InReview} WHERE id = {inReview.Id}"));

        var viewer = await PersonAsync([.. TeamLead, P.Tasks.ReadAll]);
        var list = await OkAsync<PagedResult<TaskListItem>>(HttpMethod.Get,
            $"/api/tasks?scope=all&overdue=true&pageSize=100&categoryId={category}", viewer);
        list.Items.Select(t => t.Id).Should().BeEquivalentTo([late.Id, free.Id]);

        var after = await TotalAsync(viewer);
        var performanceOnly = await TotalAsync(await PersonAsync(P.Performance.ViewTeam));
        using (new AssertionScope())
        {
            (after - before).Should().Be(2, "the task without an assignee counts, the one in review does not");
            performanceOnly.Should().Be(after, "the total does not need workload.view");
        }
    }
}
