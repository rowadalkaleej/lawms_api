using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AwesomeAssertions;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using P = Domain.Constants.Permissions;

namespace LAWMS.PerformanceTests;

/// <summary>
/// Feature 06 performance gate (07-implementation-plan phase 4, R6): 50,000 work items + 200,000 tasks + 5,000 events.
/// p95 budgets: list ≤ 150 ms, counts ≤ 100 ms, board ≤ 200 ms, detail ≤ 80 ms, calendar month ≤ 150 ms.
/// Plans go to <c>TestResults/task-plans.txt</c> (or LAWMS_TASK_PLANS_PATH) for the PR.
/// </summary>
[Collection(LoadTestCollection.Name)]
public sealed class TaskLoadTests(PerformanceApiFactory factory) : IClassFixture<PerformanceApiFactory>
{
    private const int Items = 50_000;
    private const int Tasks = 200_000;
    private const int Events = 5_000;
    private const int Runs = 200;
    private readonly HttpClient _client = factory.CreateApiClient();

    [Fact]
    public async Task List_counts_board_detail_and_calendar_stay_within_budget_on_200k_tasks()
    {
        var data = factory.Data;
        var employee = await data.CreateUserWithPermissionsAsync(P.WorkItems.Read, P.Tasks.Read, P.Tasks.Create);
        var leader = await data.CreateUserWithPermissionsAsync(P.WorkItems.Read, P.WorkItems.Manage,
            P.Tasks.Read, P.Tasks.Create, P.Tasks.ReadAll, P.Tasks.Assign, P.Reviews.Perform);
        var users = new List<Guid> { employee.Id, leader.Id };
        for (var i = 0; i < 28; i++)
            users.Add((await data.CreateUserWithPermissionsAsync(P.WorkItems.Read, P.Tasks.Read)).Id);

        var seed = Stopwatch.StartNew();
        await SeedAsync(users);
        var seedTime = seed.Elapsed;

        var asEmployee = (await _client.LoginAsync(employee.Email!)).AccessToken;
        var asLeader = (await _client.LoginAsync(leader.Email!)).AccessToken;
        var employeeId = employee.Id;
        var references = await data.QueryAsync(db => db.Tasks.AsNoTracking()
            .Where(t => t.AssigneeId == employeeId && t.WorkItemId == null && t.Status != "scheduled").OrderBy(t => t.Id).Select(t => t.Reference).Take(Runs).ToListAsync());
        references.Should().NotBeEmpty();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        var results = new List<(string Name, double P95, double Budget)>();
        async Task MeasureAsync(string name, double budgetMs, string token, Func<int, string> url)
        {
            for (var i = 0; i < 5; i++)                                 // warm-up (JIT, pool, plan cache)
                await SendAsync(token, url(i));
            factory.Plans.Label = name;
            await SendAsync(token, url(0));
            factory.Plans.Label = null;
            var times = new double[Runs];
            for (var i = 0; i < Runs; i++)
            {
                var sw = Stopwatch.StartNew();
                await SendAsync(token, url(i));
                times[i] = sw.Elapsed.TotalMilliseconds;
            }
            Array.Sort(times);
            results.Add((name, times[(int)Math.Ceiling(Runs * 0.95) - 1], budgetMs));
        }

        foreach (var scope in new[] { "mine", "created", "review", "my_items", "participating", "overdue" })
            await MeasureAsync($"list (employee, {scope}, page 1-4)", 150, asEmployee, i => $"/api/tasks?scope={scope}&page={1 + i % 4}&pageSize=25");
        await MeasureAsync("list (leader, everyone + filters)", 150, asLeader,
            i => $"/api/tasks?scope=all&priority=high,urgent&status=todo,in_progress&sort=due&page={1 + i % 4}&pageSize=25");
        var category = await data.QueryAsync(db => db.WorkItems.AsNoTracking().OrderBy(w => w.Id).Select(w => w.CategoryId).FirstAsync());
        await MeasureAsync("list (leader, completed tile + category)", 150, asLeader,
            _ => $"/api/tasks?scope=all&status=done&completedFrom={today.AddDays(-90):yyyy-MM-dd}&completedTo={today:yyyy-MM-dd}&categoryId={category}");
        await MeasureAsync("list search (leader)", 150, asLeader, i => $"/api/tasks?scope=all&q=draft%20{i * 37}&pageSize=25");
        await MeasureAsync("counts (employee)", 100, asEmployee, _ => "/api/tasks/counts");
        await MeasureAsync("counts (leader)", 100, asLeader, _ => "/api/tasks/counts");
        await MeasureAsync("board (employee, mine)", 200, asEmployee, _ => "/api/tasks/board?scope=mine&showOnHold=true");
        await MeasureAsync("board (leader, everyone)", 200, asLeader, _ => "/api/tasks/board?scope=all&showOnHold=true");
        await MeasureAsync("detail (employee)", 80, asEmployee, i => $"/api/tasks/{references[i % references.Count]}");
        var from = today.AddDays(-today.Day + 1);
        await MeasureAsync("calendar month (employee, mine)", 150, asEmployee,
            i => $"/api/calendar?from={from.AddMonths(i % 3 - 1):yyyy-MM-dd}&to={from.AddMonths(i % 3 - 1).AddDays(41):yyyy-MM-dd}&scope=mine");
        await MeasureAsync("calendar month (leader, everyone)", 150, asLeader,
            i => $"/api/calendar?from={from.AddMonths(i % 3 - 1):yyyy-MM-dd}&to={from.AddMonths(i % 3 - 1).AddDays(41):yyyy-MM-dd}&scope=everyone");

        var report = new StringBuilder()
            .AppendLine($"Seeded {Items:N0} items, {Tasks:N0} tasks and {Events:N0} events in {seedTime.TotalSeconds:N1} s; {Runs} runs each; p95 in ms (budget)")
            .AppendLine(string.Join(Environment.NewLine, results.Select(r => $"{r.Name,-40} {r.P95,8:N1}  ({r.Budget})")))
            .AppendLine()
            .AppendLine(string.Join(Environment.NewLine, factory.Plans.Recorded.OrderBy(p => p.Key).Select(p => p.Value)));
        var path = Environment.GetEnvironmentVariable("LAWMS_TASK_PLANS_PATH") ?? Path.Combine(AppContext.BaseDirectory, "TestResults", "task-plans.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, report.ToString());
        TestContext.Current.SendDiagnosticMessage(report.ToString()[..Math.Min(report.Length, 2000)]);

        // CI sets its own margin for this test (LAWMS_TASK_PERF_TOLERANCE, owner decision 2026-12-16): its scans of 120,000
        // rows run about 2.7x slower on a shared GitHub runner than on a developer machine.
        var tolerance = double.TryParse(Environment.GetEnvironmentVariable("LAWMS_TASK_PERF_TOLERANCE")
                                        ?? Environment.GetEnvironmentVariable("LAWMS_PERF_TOLERANCE"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var t) && t >= 1 ? t : 1;
        results.Should().AllSatisfy(r => r.P95.Should().BeLessThanOrEqualTo(r.Budget * tolerance, $"{r.Name} p95 (see {path}, tolerance {tolerance})"));
    }

    private async Task SendAsync(string token, string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK, url);
        await response.Content.ReadAsByteArrayAsync();
    }

    private async Task SeedAsync(IReadOnlyList<Guid> users)
    {
        await factory.Data.ExecuteAsync(async db =>
        {
            var categories = new List<Guid>();
            for (var i = 0; i < 10; i++)
            {
                var c = Domain.Entities.LookupItem.Create(Domain.Constants.LookupLists.WorkItemCategories, $"perf_{i}", $"Category {i}", $"تصنيف {i}", null, i);
                db.LookupItems.Add(c);
                categories.Add(c.Id);
            }
            var types = new List<Guid>();
            for (var i = 0; i < 5; i++)
            {
                var ty = Domain.Entities.LookupItem.Create(Domain.Constants.LookupLists.TaskTypes, $"perf_task_{i}", $"Task type {i}", $"نوع {i}", null, i);
                db.LookupItems.Add(ty);
                types.Add(ty.Id);
            }
            await db.SaveChangesAsync();
            await using var conn = new NpgsqlConnection(factory.ConnectionString);
            await conn.OpenAsync();
            await using (var items = new NpgsqlCommand(WorkItemLoadTests.SeedSql, conn) { CommandTimeout = 600 })
            {
                items.Parameters.AddWithValue("users", users.ToArray());
                items.Parameters.AddWithValue("cats", categories.ToArray());
                items.Parameters.AddWithValue("items", Items);
                await items.ExecuteNonQueryAsync();
            }
            await using var tasks = new NpgsqlCommand(TaskSeedSql, conn) { CommandTimeout = 600 };
            tasks.Parameters.AddWithValue("users", users.ToArray());
            tasks.Parameters.AddWithValue("types", types.ToArray());
            tasks.Parameters.AddWithValue("tasks", Tasks);
            tasks.Parameters.AddWithValue("events", Events);
            await tasks.ExecuteNonQueryAsync();
        });
    }

    /// <summary>
    /// Runs on the same connection as the item seed (uses its temp table <c>seed</c>). Three of four tasks are on an item;
    /// dates spread around today so "overdue", the board's recent done column and the calendar all have rows.
    /// </summary>
    internal const string TaskSeedSql = """
        CREATE INDEX ON seed (n);
        ANALYZE seed;

        CREATE TEMP TABLE tseed AS
        SELECT n,
               gen_random_uuid() AS id,
               2023 + n / 50000 AS y,
               n % 50000 + 1 AS num,
               CASE WHEN n % 4 = 0 THEN NULL ELSE (SELECT id FROM seed WHERE seed.n = t.n % 50000) END AS item,
               CASE WHEN n % 97 = 0 THEN 'scheduled'
                    ELSE (ARRAY['todo','in_progress','in_review','on_hold','done','done','done','cancelled'])[1 + n % 8] END AS status,
               @users[1 + n % 30] AS assignee,
               @users[1 + (n + 5) % 30] AS creator,
               current_date - 900 + n / 150 AS start_date
        FROM generate_series(0, @tasks - 1) AS t(n);

        INSERT INTO lawms.tasks (id, reference, reference_year, reference_number, work_item_id, title, description, type_id, priority,
            complexity, status, release_at_utc, assignee_id, assigned_by_id, requires_review, rework_count, start_date, due_date,
            original_due_date, completed_at_utc, created_by_id, created_at_utc)
        SELECT id, 'TSK-' || y || '-' || lpad(num::text, 5, '0'), y, num, item,
               (ARRAY['Draft the reply','Review the contract','Collect documents','Call the supplier','Prepare the hearing file'])[1 + n % 5] || ' ' || n,
               'Seeded for the performance test.', @types[1 + n % 5], (ARRAY['low','medium','high','urgent'])[1 + n % 4],
               (ARRAY['simple','moderate','complex'])[1 + n % 3], status,
               CASE WHEN status = 'scheduled' THEN (current_date + 30 + n % 60) + time '05:00' END,
               assignee, creator, n % 3 = 0, 0,
               CASE WHEN status = 'scheduled' THEN current_date + 30 + n % 60 ELSE start_date END,
               CASE WHEN n % 5 = 0 THEN NULL WHEN status = 'scheduled' THEN current_date + 45 + n % 60 ELSE start_date + 14 END,
               NULL,
               CASE WHEN status = 'done' THEN start_date + 10 + time '12:00' END,
               creator, start_date + time '09:00'
        FROM tseed;

        INSERT INTO lawms.task_participants (task_id, user_id, added_by_id, added_at_utc)
        SELECT id, @users[1 + (n + 13) % 30], creator, start_date + time '09:00' FROM tseed WHERE n % 6 = 0 AND (n + 13) % 30 <> n % 30;

        INSERT INTO lawms.task_checklist_items (id, task_id, position, text, is_done, done_by_id, done_at_utc)
        SELECT gen_random_uuid(), id, k, 'Step ' || k, k = 1, CASE WHEN k = 1 THEN assignee END, CASE WHEN k = 1 THEN start_date + time '10:00' END
        FROM tseed CROSS JOIN generate_series(1, 3) AS k WHERE n % 2 = 0;

        INSERT INTO lawms.task_counters (year, last_value)
        SELECT y, max(num) FROM tseed GROUP BY y
        ON CONFLICT (year) DO UPDATE SET last_value = GREATEST(lawms.task_counters.last_value, EXCLUDED.last_value);

        INSERT INTO lawms.calendar_events (id, work_item_id, type, title, event_date, start_time, end_time, frequency, day_value, status,
            created_by_id, created_at_utc)
        SELECT gen_random_uuid(), CASE WHEN n % 2 = 0 THEN (SELECT id FROM seed WHERE seed.n = e.n * 7 % 50000) END,
               (ARRAY['meeting','follow_up'])[1 + n % 2], 'Event ' || n, current_date - 365 + n % 730,
               CASE WHEN n % 3 = 0 THEN time '10:00' END, CASE WHEN n % 3 = 0 THEN time '11:00' END,
               CASE WHEN n % 50 = 0 THEN 'weekly' END, CASE WHEN n % 50 = 0 THEN n % 7 END, 'scheduled',
               @users[1 + n % 30], now()
        FROM generate_series(0, @events - 1) AS e(n);

        INSERT INTO lawms.calendar_event_people (event_id, user_id, added_at_utc)
        SELECT id, @users[1 + (abs(hashtext(id::text)) % 30)], now() FROM lawms.calendar_events;

        ANALYZE lawms.tasks; ANALYZE lawms.task_participants; ANALYZE lawms.task_checklist_items; ANALYZE lawms.calendar_events;
        ANALYZE lawms.calendar_event_people;
        """;
}

/// <summary>
/// The load tests run one after the other: each seeds its own database and measures p95, and running them at the same time on
/// a CI runner made them measure each other (CI failure 2026-12-15).
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LoadTestCollection
{
    public const string Name = "load-tests";
}
