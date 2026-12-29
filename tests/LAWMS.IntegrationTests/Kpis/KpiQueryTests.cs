using System.Net;
using System.Net.Http.Json;
using Application.Abstractions.Pagination;
using Application.DTOs.Kpis;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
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

/// <summary>Feature 08 phase 4 gate: workload, performance, dashboard, settings, redistribute, rule V.</summary>
[Collection(ApiCollection.Name)]
public sealed class KpiQueryTests(LawmsApiFactory factory)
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
    public async Task Workload_totals_count_confidential_work_but_lists_never_name_it()
    {
        var lead = await PersonAsync(TeamLead);
        var worker = await PersonAsync(Employee);
        var owner = await PersonAsync(Employee);
        var secret = await ItemAsync(owner, Confidentiality.Restricted, members: [worker.Id]);
        var a = await TaskOfAsync(lead, null, worker.Id, TaskComplexities.Moderate);
        await TaskOfAsync(lead, null, worker.Id, TaskComplexities.Complex);
        await TaskOfAsync(owner, secret.Id, worker.Id, TaskComplexities.Complex);
        await SetDueAsync(a.Id, -2);
        var closed = await ItemAsync(owner, Confidentiality.Restricted, members: [worker.Id]);
        await TaskOfAsync(owner, closed.Id, worker.Id, TaskComplexities.Simple);

        (await FailAsync(HttpMethod.Get, "/api/workload", worker)).Status.Should().Be(HttpStatusCode.Forbidden);
        var team = await OkAsync<WorkloadTeam>(HttpMethod.Get, "/api/workload", lead);
        var row = team.Rows.Single(r => r.Person.User.Id == worker.Id);
        row.OpenTasks.Total.Should().Be(4, "totals include restricted work (feature 11, 09 §1)");
        row.Overdue.Should().Be(1);
        row.LoadPoints.Should().Be(2 + 3 + 3 + 1, "the load level counts all of the person's work (Q10)");
        row.Capacity.Should().Be(20);
        row.LoadPercent.Should().Be(45);
        row.LoadLevel.Should().Be(LoadLevels.Light);

        var me = await OkAsync<WorkloadRow>(HttpMethod.Get, "/api/workload/me", worker);
        me.OpenTasks.Total.Should().Be(4, "own numbers count everything, restricted work too");

        var person = await OkAsync<PersonWorkload>(HttpMethod.Get, $"/api/workload/{worker.Id}", lead);
        person.OpenTasks.Should().HaveCount(2, "the list names tasks, so not the restricted ones").And.Contain(t => t.Id == a.Id && t.Overdue);
        person.CanRedistribute.Should().BeTrue();
        (await FailAsync(HttpMethod.Get, $"/api/workload/{lead.Id}", worker)).Status.Should().Be(HttpStatusCode.Forbidden);
        (await FailAsync(HttpMethod.Get, $"/api/workload/{Guid.NewGuid()}", lead)).Status.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Performance_counts_facts_by_rule_V_and_viewing_someone_else_is_audited()
    {
        var lead = await PersonAsync(TeamLead);
        var worker = await PersonAsync(Employee);
        var owner = await PersonAsync(Employee);
        var secret = await ItemAsync(owner, Confidentiality.Restricted, members: [worker.Id]);
        var onTime = await TaskOfAsync(lead, null, worker.Id, TaskComplexities.Simple, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(20));
        var late = await TaskOfAsync(lead, null, worker.Id, TaskComplexities.Simple);
        var hidden = await TaskOfAsync(owner, secret.Id, worker.Id, TaskComplexities.Simple);
        await SetDueAsync(late.Id, -1);
        await FinishAsync(onTime, worker);
        await FinishAsync(late, worker);
        await FinishAsync(hidden, worker);

        var mine = await OkAsync<PersonPerformance>(HttpMethod.Get, "/api/performance/me", worker);
        mine.IsSelf.Should().BeTrue();
        mine.Kpis.Completed.Should().Be(3);
        mine.Kpis.Assigned.Should().Be(3);
        mine.Kpis.OnTimeRate.Should().Be(new KpiRate(50, 2, true));
        mine.Kpis.WithoutDeadline.Should().Be(1);
        mine.Kpis.CompletionDays.Base.Should().Be(3);

        var seen = await OkAsync<PersonPerformance>(HttpMethod.Get, $"/api/performance/{worker.Id}", lead);
        seen.Kpis.Completed.Should().Be(3, "the lead's totals include restricted work");
        var done = await OkAsync<PagedResult<PerformanceRecord>>(HttpMethod.Get, $"/api/performance/{worker.Id}/records?kpi=completed", lead);
        done.Items.Should().HaveCount(3);
        done.Items.Should().ContainSingle(x => x.Reference == null && x.Title == null && x.Link == null, "the lead sees that it was done, not what it is");
        (await _data.QueryAsync(db => db.AuditLogs.AsNoTracking()
            .AnyAsync(x => x.Action == AuditAction.PerformanceViewed && x.EntityId == worker.Id.ToString() && x.UserId == lead.Id))).Should().BeTrue();

        var team = await OkAsync<PerformanceTeam>(HttpMethod.Get, "/api/performance/team?preset=last_30", lead);
        team.Period.Preset.Should().Be(KpiPeriods.Last30);
        team.Rows.Single(r => r.Person.User.Id == worker.Id).Kpis.Completed.Should().Be(3);
        (await FailAsync(HttpMethod.Get, "/api/performance/team", worker)).Status.Should().Be(HttpStatusCode.Forbidden);
        (await FailAsync(HttpMethod.Get, $"/api/performance/{lead.Id}", worker)).Code.Should().Be("Kpi.Forbidden");
        (await FailAsync(HttpMethod.Get, "/api/performance/me?from=2026-01-01&to=2025-01-01", worker)).Code.Should().Be("Kpi.PeriodInvalid");

        var trend = await OkAsync<PerformanceTrend>(HttpMethod.Get, $"/api/performance/{worker.Id}/trend?months=3", lead);
        trend.Months.Should().HaveCount(3);
        trend.Months[^1].Completed.Should().Be(3);
        var records = await OkAsync<PagedResult<PerformanceRecord>>(HttpMethod.Get, $"/api/performance/{worker.Id}/records?kpi=on_time_rate", lead);
        records.Items.Should().ContainSingle(x => x.Reference == late.Reference && x.OnTime == false);

        var defs = await OkAsync<KpiDefinitions>(HttpMethod.Get, "/api/performance/definitions", worker);
        defs.Kpis.Should().Contain(k => k.Code == KpiCatalog.OnTimeRate);
        defs.CanViewTeam.Should().BeFalse();
    }

    [Fact]
    public async Task Dashboard_needs_the_permission_and_shows_tiles_trend_and_overdue()
    {
        var lead = await PersonAsync(TeamLead);
        var worker = await PersonAsync(Employee);
        var t = await TaskOfAsync(lead, null, worker.Id, TaskComplexities.Simple);
        await SetDueAsync(t.Id, -4);

        (await FailAsync(HttpMethod.Get, "/api/dashboard", worker)).Status.Should().Be(HttpStatusCode.Forbidden);
        var d = await OkAsync<Dashboard>(HttpMethod.Get, $"/api/dashboard?userId={worker.Id}", lead);
        d.Tiles.Single(x => x.Code == "overdue_tasks").Value.Should().Be(1);
        d.Tiles.Single(x => x.Code == "open_tasks").Value.Should().Be(1);
        d.Trend.Should().HaveCount(6);
        d.Trend[^1].Assigned.Should().Be(1);
        var row = d.Overdue.Should().ContainSingle().Subject;
        row.Reference.Should().Be(t.Reference);
        row.DaysLate.Should().Be(4);
    }

    /// <summary>The list request the web client makes from a tile link: <c>queryFromParams</c> and <c>listParams</c> in lawms_web.</summary>
    private static string ListUrl(string link)
    {
        link.Should().StartWith("/work-items?");
        return "/api" + link.Replace("&category=", "&categoryId=").Replace("&owner=", "&ownerId=") + "&pageSize=100";
    }

    [Fact]
    public async Task Work_item_tiles_link_to_the_items_they_count()
    {
        var lead = await PersonAsync(TeamLead);
        var worker = await PersonAsync(Employee);
        var from = new DateOnly(2026, 3, 1);
        var to = new DateOnly(2026, 3, 31);
        Task StatusAsync(Guid id, string status, string? closedAt = null) => _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE lawms.work_items SET status = {status}, closed_at_utc = {closedAt}::timestamptz WHERE id = {id}"));
        async Task<CreateWorkItemResponse> MineAsync(string status, string? closedAt = null, string level = Confidentiality.Internal)
        {
            var item = await ItemAsync(worker, level, level == Confidentiality.Internal ? [lead.Id] : null);
            await StatusAsync(item.Id, status, closedAt);
            return item;
        }

        // The period is whole days in Riyadh, both ends included.
        var open = await MineAsync(WorkItemStatuses.Open);
        var onHold = await MineAsync(WorkItemStatuses.OnHold);
        await MineAsync(WorkItemStatuses.Cancelled);
        await MineAsync(WorkItemStatuses.Closed, "2026-02-28 23:59:59+03");
        var first = await MineAsync(WorkItemStatuses.Closed, "2026-03-01 00:00:00+03");
        var last = await MineAsync(WorkItemStatuses.Closed, "2026-03-31 23:59:59+03");
        await MineAsync(WorkItemStatuses.Closed, "2026-04-01 00:00:00+03");
        await ItemAsync(lead);   // someone else's item: the person filter leaves it out of the tile and of the list

        var url = $"/api/dashboard?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&userId={worker.Id}";
        async Task<(DashboardTile Active, DashboardTile Closed)> TilesAsync(string dashboard)
        {
            var tiles = (await OkAsync<Dashboard>(HttpMethod.Get, dashboard, lead)).Tiles;
            return (tiles.Single(x => x.Code == "active_items"), tiles.Single(x => x.Code == "items_closed"));
        }
        async Task<PagedResult<WorkItemListItem>> ListAsync(DashboardTile tile) =>
            await OkAsync<PagedResult<WorkItemListItem>>(HttpMethod.Get, ListUrl(tile.Link!), lead);

        var (active, closed) = await TilesAsync(url);
        active.Link.Should().Be($"/work-items?tab=active&owner={worker.Id}");
        closed.Link.Should().Be($"/work-items?tab=closed&status=closed&closedFrom=2026-03-01&closedTo=2026-03-31&owner={worker.Id}");
        var activeList = await ListAsync(active);
        activeList.Items.Select(i => i.Id).Should().BeEquivalentTo([open.Id, onHold.Id]);
        active.Value.Should().Be(activeList.TotalCount);
        var closedList = await ListAsync(closed);
        closedList.Items.Select(i => i.Id).Should().BeEquivalentTo([first.Id, last.Id]);
        closed.Value.Should().Be(closedList.TotalCount);
        (await OkAsync<WorkItemCounts>(HttpMethod.Get, ListUrl(closed.Link!).Replace("/work-items?", "/work-items/counts?"), lead)).Closed
            .Should().Be(2, "the tab counts use the same filters");

        // With a category too: every test item has its own category, so one item is left.
        var category = await _data.QueryAsync(db => db.WorkItems.Where(w => w.Id == first.Id).Select(w => w.CategoryId).SingleAsync());
        var (_, inCategory) = await TilesAsync($"{url}&categoryId={category}");
        inCategory.Link.Should().Contain($"&category={category}");
        (await ListAsync(inCategory)).Items.Should().ContainSingle(i => i.Id == first.Id);
        inCategory.Value.Should().Be(1);

        // Totals count restricted work, the list never names it: here the two differ on purpose (feature 11, 09 §1).
        await MineAsync(WorkItemStatuses.Closed, "2026-03-15 12:00:00+03", Confidentiality.Restricted);
        var (_, withSecret) = await TilesAsync(url);
        withSecret.Value.Should().Be(3);
        (await ListAsync(withSecret)).TotalCount.Should().Be(2);
    }

    [Fact]
    public async Task The_closed_period_accepts_any_date()
    {
        var worker = await PersonAsync(Employee);
        await ItemAsync(worker);
        var all = await OkAsync<PagedResult<WorkItemListItem>>(HttpMethod.Get,
            $"/api/work-items?tab=all&ownerId={worker.Id}&closedFrom=0001-01-01&closedTo=9999-12-31", worker);
        all.TotalCount.Should().Be(0, "an item that was never closed is in no closed period");
        (await FailAsync(HttpMethod.Get, "/api/work-items?closedFrom=yesterday", worker)).Status.Should().Be(HttpStatusCode.BadRequest);
    }

    /// <summary>The list request the web client makes from a task tile: <c>taskQueryFromParams</c> and <c>listParams</c> in lawms_web.</summary>
    private static string TaskListUrl(string link)
    {
        link.Should().StartWith("/tasks?");
        return "/api" + link.Replace("&category=", "&categoryId=").Replace("&assignee=", "&assigneeId=") + "&pageSize=100";
    }

    private static readonly string[] TaskTiles = ["open_tasks", "tasks_completed", "overdue_tasks", "unassigned_tasks", "due_soon"];

    private async Task<Dictionary<string, DashboardTile>> TaskTilesAsync(string dashboard, Person viewer) =>
        (await OkAsync<Dashboard>(HttpMethod.Get, dashboard, viewer)).Tiles.Where(t => TaskTiles.Contains(t.Code)).ToDictionary(t => t.Code);

    [Fact]
    public async Task Task_tiles_link_to_the_tasks_they_count()
    {
        var lead = await PersonAsync([.. TeamLead, P.Tasks.ReadAll]);
        var worker = await PersonAsync(Employee);
        var item = await ItemAsync(worker);
        var category = await _data.QueryAsync(db => db.WorkItems.Where(w => w.Id == item.Id).Select(w => w.CategoryId).SingleAsync());

        async Task<Guid> MakeAsync(string status, Guid? assignee, int? dueIn = null, string? completedAt = null, Guid? on = null)
        {
            var t = await TaskOfAsync(lead, on ?? item.Id, worker.Id, TaskComplexities.Simple);
            if (dueIn is { } days) await SetDueAsync(t.Id, days);
            await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
                $"UPDATE lawms.tasks SET status = {status}, assignee_id = {assignee}, completed_at_utc = {completedAt}::timestamptz, released_at_utc = NULL, release_at_utc = CASE WHEN {status} = 'scheduled' THEN now() + interval '1 day' END WHERE id = {t.Id}"));
            return t.Id;
        }

        // Due dates: only to do and in progress can be late or due soon; the default window is 7 days, both ends included.
        var todo = await MakeAsync(TaskStatuses.Todo, worker.Id);
        var late = await MakeAsync(TaskStatuses.InProgress, worker.Id, dueIn: -1);
        var lateInReview = await MakeAsync(TaskStatuses.InReview, worker.Id, dueIn: -1);
        var dueToday = await MakeAsync(TaskStatuses.Todo, worker.Id, dueIn: 0);
        var dueLast = await MakeAsync(TaskStatuses.InProgress, worker.Id, dueIn: 7);
        var dueLater = await MakeAsync(TaskStatuses.Todo, worker.Id, dueIn: 8);
        var onHold = await MakeAsync(TaskStatuses.OnHold, worker.Id, dueIn: 3);
        // Without an assignee: scheduled and cancelled tasks are not open work.
        var free = await MakeAsync(TaskStatuses.Todo, null);
        await MakeAsync(TaskStatuses.Scheduled, null);
        await MakeAsync(TaskStatuses.Cancelled, null);
        // The period is whole days in Riyadh, both ends included, and older than the 90 days the list shows by default.
        await MakeAsync(TaskStatuses.Done, worker.Id, completedAt: "2026-02-28 23:59:59+03");
        var first = await MakeAsync(TaskStatuses.Done, worker.Id, completedAt: "2026-03-01 00:00:00+03");
        var last = await MakeAsync(TaskStatuses.Done, worker.Id, completedAt: "2026-03-31 23:59:59+03");
        await MakeAsync(TaskStatuses.Done, worker.Id, completedAt: "2026-04-01 00:00:00+03");
        // Same category, another person; and the same person outside the category.
        var other = await MakeAsync(TaskStatuses.Todo, lead.Id, dueIn: -1);
        var elsewhere = await MakeAsync(TaskStatuses.Todo, worker.Id, dueIn: -1, on: (await ItemAsync(worker)).Id);

        async Task<Dictionary<string, DashboardTile>> CheckAsync(string filters, Dictionary<string, Guid[]> expected)
        {
            var tiles = await TaskTilesAsync($"/api/dashboard?from=2026-03-01&to=2026-03-31{filters}", lead);
            foreach (var code in TaskTiles)
            {
                var list = await OkAsync<PagedResult<TaskListItem>>(HttpMethod.Get, TaskListUrl(tiles[code].Link!), lead);
                list.Items.Select(t => t.Id).Should().BeEquivalentTo(expected[code], $"{code} with {filters}");
                tiles[code].Value.Should().Be(list.TotalCount, $"{code} with {filters}");
            }
            return tiles;
        }

        const string open = "status=todo,in_progress,in_review,on_hold";
        Guid[] workersOpen = [todo, late, lateInReview, dueToday, dueLast, dueLater, onHold];
        var tiles = await CheckAsync($"&categoryId={category}", new()
        {
            ["open_tasks"] = [.. workersOpen, free, other], ["tasks_completed"] = [first, last], ["overdue_tasks"] = [late, other],
            ["unassigned_tasks"] = [free], ["due_soon"] = [dueToday, dueLast],
        });
        tiles["open_tasks"].Link.Should().Be($"/tasks?scope=all&{open}&category={category}");
        tiles["tasks_completed"].Link.Should().Be($"/tasks?scope=all&status=done&completedFrom=2026-03-01&completedTo=2026-03-31&category={category}");
        tiles["overdue_tasks"].Link.Should().Be($"/tasks?scope=all&overdue=true&category={category}");
        tiles["unassigned_tasks"].Link.Should().Be($"/tasks?scope=all&{open}&unassigned=true&category={category}");
        tiles["due_soon"].Link.Should().Be($"/tasks?scope=all&dueWithin=7&category={category}");
        (await OkAsync<TaskCounts>(HttpMethod.Get, TaskListUrl(tiles["tasks_completed"].Link!).Replace("/tasks?", "/tasks/counts?"), lead)).All
            .Should().Be(2, "the tab counts use the same filters");

        tiles = await CheckAsync($"&userId={worker.Id}", new()
        {
            ["open_tasks"] = [.. workersOpen, elsewhere], ["tasks_completed"] = [first, last], ["overdue_tasks"] = [late, elsewhere],
            ["unassigned_tasks"] = [], ["due_soon"] = [dueToday, dueLast],
        });
        tiles["overdue_tasks"].Link.Should().Be($"/tasks?scope=all&overdue=true&assignee={worker.Id}");
        tiles = await CheckAsync($"&categoryId={category}&userId={worker.Id}", new()
        {
            ["open_tasks"] = workersOpen, ["tasks_completed"] = [first, last], ["overdue_tasks"] = [late], ["unassigned_tasks"] = [],
            ["due_soon"] = [dueToday, dueLast],
        });
        tiles["overdue_tasks"].Link.Should().Be($"/tasks?scope=all&overdue=true&category={category}&assignee={worker.Id}");
        tiles = await CheckAsync($"&userId={lead.Id}", new()
        {
            ["open_tasks"] = [other], ["tasks_completed"] = [], ["overdue_tasks"] = [other], ["unassigned_tasks"] = [], ["due_soon"] = [],
        });
        tiles["overdue_tasks"].Link.Should().Be("/tasks?scope=mine&overdue=true", "one's own tasks are the default tab");

        // Totals count restricted work, the list never names it: here the two differ on purpose (feature 11, 09 §1).
        var secret = await ItemAsync(worker, Confidentiality.Restricted);
        await OkAsync<CreateTaskResponse>(HttpMethod.Post, "/api/tasks", worker,
            new CreateTaskRequest("Prepare the memo", "Details", await LookupAsync(LookupLists.TaskTypes), secret.Id, null, worker.Id, false, null, null,
                Priorities.Medium, TaskComplexities.Simple, null, null, 4m, null, null, false, false));
        var withSecret = (await TaskTilesAsync($"/api/dashboard?userId={worker.Id}", lead))["open_tasks"];
        withSecret.Value.Should().Be(workersOpen.Length + 2);
        (await OkAsync<PagedResult<TaskListItem>>(HttpMethod.Get, TaskListUrl(withSecret.Link!), lead)).TotalCount.Should().Be(workersOpen.Length + 1);
    }

    [Fact]
    public async Task Task_tiles_link_only_to_lists_the_viewer_may_open()
    {
        var lead = await PersonAsync(TeamLead);
        var worker = await PersonAsync(Employee);
        var item = await ItemAsync(worker);
        var category = await _data.QueryAsync(db => db.WorkItems.Where(w => w.Id == item.Id).Select(w => w.CategoryId).SingleAsync());
        var task = await TaskOfAsync(lead, item.Id, worker.Id, TaskComplexities.Simple);
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.tasks SET assignee_id = NULL WHERE id = {task.Id}"));

        // The administrator and executive viewer roles: the dashboard, but not everyone's tasks.
        var viewer = await PersonAsync(P.Dashboard.View, P.WorkItems.Read, P.Tasks.Read);
        (await FailAsync(HttpMethod.Get, "/api/tasks?scope=all", viewer)).Status.Should().Be(HttpStatusCode.Forbidden);
        var team = await TaskTilesAsync($"/api/dashboard?categoryId={category}", viewer);
        team["open_tasks"].Value.Should().Be(1);
        team.Values.Should().OnlyContain(t => t.Link == null, "no scope of theirs lists these tasks");
        var own = await TaskTilesAsync($"/api/dashboard?userId={viewer.Id}", viewer);
        foreach (var tile in own.Values)
        {
            tile.Link.Should().StartWith("/tasks?scope=mine&");
            (await OkAsync<PagedResult<TaskListItem>>(HttpMethod.Get, TaskListUrl(tile.Link!), viewer)).TotalCount.Should().Be(tile.Value);
        }

        // Someone who assigns tasks sees every task without an assignee, though not everyone's tasks.
        var assigner = await TaskTilesAsync($"/api/dashboard?categoryId={category}", lead);
        assigner.Where(t => t.Value.Link != null).Should().ContainSingle(t => t.Key == "unassigned_tasks");
        var free = await OkAsync<PagedResult<TaskListItem>>(HttpMethod.Get, TaskListUrl(assigner["unassigned_tasks"].Link!), lead);
        free.Items.Should().ContainSingle(t => t.Id == task.Id);
        assigner["unassigned_tasks"].Value.Should().Be(1);

        var noTasks = await PersonAsync(P.Dashboard.View);
        (await TaskTilesAsync("/api/dashboard", noTasks)).Values.Should().OnlyContain(t => t.Link == null);
    }

    [Fact]
    public async Task Task_list_filters_reject_bad_values_and_accept_any_date()
    {
        var worker = await PersonAsync(Employee);
        await TaskOfAsync(worker, null, worker.Id, TaskComplexities.Simple);
        foreach (var path in new[] { "/api/tasks", "/api/tasks/counts" })
        {
            (await FailAsync(HttpMethod.Get, $"{path}?dueWithin=-1", worker)).Status.Should().Be(HttpStatusCode.BadRequest);
            (await FailAsync(HttpMethod.Get, $"{path}?dueWithin={int.MaxValue}", worker)).Status.Should().Be(HttpStatusCode.BadRequest);
            (await FailAsync(HttpMethod.Get, $"{path}?completedFrom=yesterday", worker)).Status.Should().Be(HttpStatusCode.BadRequest);
        }
        (await OkAsync<PagedResult<TaskListItem>>(HttpMethod.Get, "/api/tasks?completedFrom=0001-01-01&completedTo=9999-12-31", worker)).TotalCount
            .Should().Be(0, "a task that is not done is in no completion period");
    }

    [Fact]
    public async Task Settings_are_validated_saved_with_a_stamp_and_audited()
    {
        var admin = await PersonAsync(P.Configuration.Manage);
        var other = await PersonAsync(Employee);
        (await FailAsync(HttpMethod.Get, "/api/kpi-settings", other)).Status.Should().Be(HttpStatusCode.Forbidden);
        var s = await OkAsync<KpiSettingsDto>(HttpMethod.Get, "/api/kpi-settings", admin);
        KpiSettingsRequest With(int capacity, DateTime? stamp) => new(capacity, s.WeightSimple, s.WeightModerate, s.WeightComplex, s.LightBelowPercent,
            s.HighAbovePercent, s.DueSoonDays, s.MinRecords, s.GoodRatePercent, s.WarnRatePercent, s.DefaultPeriod, s.EvaluationEditDays,
            s.OverdueAlertCount, s.DigestEnabled, stamp);
        try
        {
            (await FailAsync(HttpMethod.Put, "/api/kpi-settings", admin, With(0, s.UpdatedAtUtc))).Code.Should().Be("Kpi.SettingsInvalid");
            var saved = await OkAsync<KpiSettingsDto>(HttpMethod.Put, "/api/kpi-settings", admin, With(24, s.UpdatedAtUtc));
            saved.CapacityPoints.Should().Be(24);
            (await FailAsync(HttpMethod.Put, "/api/kpi-settings", admin, With(25, s.UpdatedAtUtc ?? DateTime.UtcNow.AddDays(-1)))).Code
                .Should().Be("Kpi.Concurrency");
            (await _data.QueryAsync(db => db.AuditLogs.AsNoTracking().AnyAsync(x => x.Action == AuditAction.KpiSettingsChanged && x.UserId == admin.Id)))
                .Should().BeTrue();
            s = saved;
        }
        finally
        {
            await OkAsync<KpiSettingsDto>(HttpMethod.Put, "/api/kpi-settings", admin, With(20, s.UpdatedAtUtc));
        }
    }

    [Fact]
    public async Task Redistribute_is_all_or_nothing()
    {
        var lead = await PersonAsync(TeamLead);
        var worker = await PersonAsync(Employee);
        var other = await PersonAsync(Employee);
        var a = await TaskOfAsync(lead, null, worker.Id, TaskComplexities.Simple);
        var b = await TaskOfAsync(lead, null, worker.Id, TaskComplexities.Simple);
        var va = (await DetailAsync(a.Reference, lead)).Version;
        var vb = (await DetailAsync(b.Reference, lead)).Version;

        var refused = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/workload/redistribute", lead.Token,
            new RedistributeRequest([new(a.Id, other.Id, va), new(b.Id, other.Id, vb + 99)]));
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await refused.Content.ReadAsStringAsync()).Should().Contain(b.Id.ToString());
        (await DetailAsync(a.Reference, lead)).Assignee!.Id.Should().Be(worker.Id, "nothing changes when one row is refused");

        var done = await OkAsync<RedistributeResult>(HttpMethod.Post, "/api/workload/redistribute", lead,
            new RedistributeRequest([new(a.Id, other.Id, va), new(b.Id, other.Id, vb)]));
        done.Reassigned.Should().Be(2);
        (await DetailAsync(b.Reference, lead)).Assignee!.Id.Should().Be(other.Id);
        (await FailAsync(HttpMethod.Post, "/api/workload/redistribute", worker, new RedistributeRequest([new(a.Id, worker.Id, 0)]))).Status
            .Should().BeOneOf(HttpStatusCode.Conflict, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task History_count_tells_the_delete_dialog_how_many_KPI_records_go()
    {
        var lead = await PersonAsync([.. TeamLead, P.Tasks.Delete]);
        var t = await TaskOfAsync(lead, null, lead.Id, TaskComplexities.Simple);
        await FinishAsync(t, lead);
        var count = await OkAsync<KpiHistoryCount>(HttpMethod.Get, $"/api/kpi-history/count?taskId={t.Id}", lead);
        count.Should().Be(new KpiHistoryCount(2, 1));
        var worker = await PersonAsync(Employee);
        (await FailAsync(HttpMethod.Get, $"/api/kpi-history/count?taskId={t.Id}", worker)).Status.Should().Be(HttpStatusCode.Forbidden);
    }
}
