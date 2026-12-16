using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AwesomeAssertions;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using P = Domain.Constants.Permissions;

namespace LAWMS.PerformanceTests;

/// <summary>
/// Feature 08 performance gate (03-design §14, 07-implementation-plan phase 5): the F05 / F06 perf data (50,000 work items,
/// 200,000 tasks) plus 1,000,000 KPI facts over the tasks' 900 past days for 60 people. p95 budgets: workload 300 ms, team performance
/// (180 days) 400 ms, person + trend 250 ms, dashboard 500 ms. Plans go to <c>TestResults/kpi-plans.txt</c> (or LAWMS_KPI_PLANS_PATH).
/// </summary>
[Collection(LoadTestCollection.Name)]
public sealed class KpiLoadTests(PerformanceApiFactory factory) : IClassFixture<PerformanceApiFactory>
{
    private const int Items = 50_000;
    private const int Tasks = 200_000;
    private const int Facts = 1_000_000;
    private const int People = 60;
    private const int Runs = 100;
    private readonly HttpClient _client = factory.CreateApiClient();

    [Fact]
    public async Task Workload_performance_and_dashboard_stay_within_budget_on_1M_facts()
    {
        var data = factory.Data;
        string[] staff = [P.WorkItems.Read, P.WorkItems.Create, P.Tasks.Read, P.Tasks.Create];
        // A lead who sees confidential records and one who doesn't (rule V then hides ~14% of items).
        var manager = await data.CreateUserWithPermissionsAsync([.. staff, P.Workload.View, P.Performance.ViewTeam, P.Dashboard.View,
            P.Records.ViewConfidential, P.Tasks.ReadAll, P.WorkItems.Manage]);
        var lead = await data.CreateUserWithPermissionsAsync([.. staff, P.Workload.View, P.Performance.ViewTeam, P.Dashboard.View]);
        var users = new List<Guid> { manager.Id, lead.Id };
        while (users.Count < People)
            users.Add((await data.CreateUserWithPermissionsAsync(staff)).Id);

        var seed = Stopwatch.StartNew();
        await SeedAsync(users);
        var seedTime = seed.Elapsed;

        var asManager = (await _client.LoginAsync(manager.Email!)).AccessToken;
        var asLead = (await _client.LoginAsync(lead.Email!)).AccessToken;

        // A8 cache: "cold" runs drop every cached number first, so they measure the queries; the person page is measured the
        // way it is used (other people, same period): the team benchmarks then come from the cache after the first call.
        var cache = factory.Services.GetRequiredService<Infrastructure.Kpis.KpiCache>();
        var results = new List<(string Name, double P95, double Budget)>();
        async Task MeasureAsync(string name, double budgetMs, string token, Func<int, string[]> urls, bool cold = true, int runs = Runs)
        {
            for (var i = 0; i < 3; i++)                                 // warm-up (JIT, pool, plan cache)
            {
                cache.ForgetAll();
                foreach (var u in urls(i)) await SendAsync(token, u);
            }
            cache.ForgetAll();
            factory.Plans.Label = name;
            foreach (var u in urls(0)) await SendAsync(token, u);
            factory.Plans.Label = null;
            cache.ForgetAll();
            var times = new double[runs];
            for (var i = 0; i < runs; i++)
            {
                if (cold) cache.ForgetAll();
                var sw = Stopwatch.StartNew();
                foreach (var u in urls(i)) await SendAsync(token, u);
                times[i] = sw.Elapsed.TotalMilliseconds;
            }
            Array.Sort(times);
            results.Add((name, times[(int)Math.Ceiling(runs * 0.95) - 1], budgetMs));
        }

        await MeasureAsync("workload (manager)", 300, asManager, _ => ["/api/workload"]);
        await MeasureAsync("workload (lead, rule V)", 300, asLead, _ => ["/api/workload"]);
        await MeasureAsync("performance team 180 days (manager)", 400, asManager, _ => ["/api/performance/team?preset=last_180"]);
        await MeasureAsync("performance team 180 days (lead, rule V)", 400, asLead, _ => ["/api/performance/team?preset=last_180"]);
        string[] Person(int i) =>
        [
            $"/api/performance/{users[2 + i % (People - 2)]}?preset=last_90",
            $"/api/performance/{users[2 + i % (People - 2)]}/trend?months=6",
        ];
        await MeasureAsync("person + trend (lead, next people)", 250, asLead, Person, cold: false, runs: People - 2);
        await MeasureAsync("person + trend (lead, all cold: info)", double.MaxValue, asLead, Person);
        await MeasureAsync("dashboard 90 days (manager)", 500, asManager, _ => ["/api/dashboard?preset=last_90"]);
        await MeasureAsync("dashboard 90 days (lead, rule V)", 500, asLead, _ => ["/api/dashboard?preset=last_90"]);

        var report = new StringBuilder()
            .AppendLine($"Seeded {Items:N0} items, {Tasks:N0} tasks and {Facts:N0} KPI facts for {People} people in {seedTime.TotalSeconds:N1} s; {Runs} runs each; p95 in ms (budget)")
            .AppendLine(string.Join(Environment.NewLine, results.Select(r => $"{r.Name,-44} {r.P95,8:N1}  ({(r.Budget == double.MaxValue ? "no budget" : r.Budget)})")))
            .AppendLine()
            .AppendLine(string.Join(Environment.NewLine, factory.Plans.Recorded.OrderBy(p => p.Key).Select(p => p.Value)));
        var path = Environment.GetEnvironmentVariable("LAWMS_KPI_PLANS_PATH") ?? Path.Combine(AppContext.BaseDirectory, "TestResults", "kpi-plans.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, report.ToString());
        TestContext.Current.SendDiagnosticMessage(report.ToString()[..Math.Min(report.Length, 2000)]);

        var tolerance = double.TryParse(Environment.GetEnvironmentVariable("LAWMS_KPI_PERF_TOLERANCE")
                                        ?? Environment.GetEnvironmentVariable("LAWMS_PERF_TOLERANCE"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var t) && t >= 1 ? t : 1;
        results.Where(r => r.Budget < double.MaxValue).Should().AllSatisfy(r => r.P95.Should().BeLessThanOrEqualTo(r.Budget * tolerance, $"{r.Name} p95 (see {path}, tolerance {tolerance})"));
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
            var first30 = users.Take(30).ToArray();   // the F05 / F06 seeds spread work over 30 people
            await using var conn = new NpgsqlConnection(factory.ConnectionString);
            await conn.OpenAsync();
            await using (var items = new NpgsqlCommand(WorkItemLoadTests.SeedSql, conn) { CommandTimeout = 600 })
            {
                items.Parameters.AddWithValue("users", first30);
                items.Parameters.AddWithValue("cats", categories.ToArray());
                items.Parameters.AddWithValue("items", Items);
                await items.ExecuteNonQueryAsync();
            }
            await using (var tasks = new NpgsqlCommand(TaskLoadTests.TaskSeedSql, conn) { CommandTimeout = 600 })
            {
                tasks.Parameters.AddWithValue("users", first30);
                tasks.Parameters.AddWithValue("types", types.ToArray());
                tasks.Parameters.AddWithValue("tasks", Tasks);
                tasks.Parameters.AddWithValue("events", 1_000);
                await tasks.ExecuteNonQueryAsync();
            }
            await using var facts = new NpgsqlCommand(FactSeedSql, conn) { CommandTimeout = 900 };
            facts.Parameters.AddWithValue("people", users.ToArray());
            facts.Parameters.AddWithValue("cats", categories.ToArray());
            facts.Parameters.AddWithValue("types", types.ToArray());
            facts.Parameters.AddWithValue("facts", Facts);
            await facts.ExecuteNonQueryAsync();
            // What autovacuum does after a bulk load: the visibility map lets the covering indexes skip the table.
            await using var vacuum = new NpgsqlCommand("VACUUM (ANALYZE) lawms.kpi_facts", conn) { CommandTimeout = 600 };
            await vacuum.ExecuteNonQueryAsync();
        });
    }

    /// <summary>
    /// Runs on the item seed's connection (temp table <c>seed</c>: n, id, conf). Mix: 40% assigned, 35% finished, 10% reviews,
    /// 10% routings, 2.5% items finished, 2.5% evaluations; three of four facts on an item; dates over the same 900 past days as
    /// the F06 task seed (its start dates begin at today − 900 days).
    /// </summary>
    private const string FactSeedSql = """
        CREATE TEMP TABLE fseed AS
        SELECT n,
               CASE WHEN n % 20 < 8 THEN 'task_assigned' WHEN n % 20 < 15 THEN 'task_finished' WHEN n % 20 < 17 THEN 'review_decided'
                    WHEN n % 20 < 19 THEN 'routing_finished' WHEN n % 40 = 19 THEN 'work_item_finished' ELSE 'task_evaluated' END AS kind,
               current_date - (n % 900) AS d,
               CASE WHEN n % 4 = 0 THEN NULL ELSE n * 7 % 50000 END AS item_n
        FROM generate_series(0, @facts - 1) AS f(n);

        INSERT INTO lawms.kpi_facts (id, kind, user_id, occurred_at_utc, occurred_on, subject_kind, subject_id, record_id, work_item_id, level,
            category_id, task_type_id, outcome, priority, complexity, due_date, on_time, extended, excused, working_minutes, acknowledge_minutes,
            reviewed, rework_count, estimated_hours, actual_hours, score, purpose, source)
        SELECT gen_random_uuid(), f.kind, @people[1 + f.n % 60], f.d + time '10:00', f.d,
               CASE f.kind WHEN 'routing_finished' THEN 'routing' WHEN 'work_item_finished' THEN 'work_item' ELSE 'task' END,
               gen_random_uuid(), gen_random_uuid(), s.id,
               COALESCE(s.conf, CASE WHEN f.n % 9 = 0 THEN 'confidential' ELSE 'internal' END),
               @cats[1 + f.n % 10], CASE WHEN f.kind IN ('task_assigned','task_finished','review_decided','task_evaluated') THEN @types[1 + f.n % 5] END,
               CASE f.kind WHEN 'task_finished' THEN CASE WHEN f.n % 10 = 0 THEN 'cancelled' ELSE 'done' END
                           WHEN 'review_decided' THEN CASE WHEN f.n % 3 = 0 THEN 'changes_requested' ELSE 'approved' END
                           WHEN 'routing_finished' THEN CASE WHEN f.n % 8 = 0 THEN 'returned' ELSE 'completed' END
                           WHEN 'work_item_finished' THEN 'closed' END,
               (ARRAY['low','medium','high','urgent'])[1 + f.n % 4], (ARRAY['simple','moderate','complex'])[1 + f.n % 3],
               CASE WHEN f.kind <> 'task_evaluated' AND f.n % 5 <> 0 THEN f.d - 3 + f.n % 7 END,
               CASE WHEN f.kind <> 'task_evaluated' AND f.n % 5 <> 0 THEN f.n % 7 >= 3 END,
               CASE WHEN f.kind = 'task_finished' THEN f.n % 11 = 0 END,
               CASE WHEN f.kind = 'task_finished' THEN f.n % 50 = 0 END,
               CASE WHEN f.kind <> 'task_assigned' THEN 30 + f.n % 5000 END,
               CASE WHEN f.kind = 'routing_finished' THEN f.n % 600 END,
               CASE WHEN f.kind = 'task_finished' THEN f.n % 3 = 0 END,
               CASE WHEN f.kind = 'task_finished' THEN (f.n % 3)::smallint END,
               CASE WHEN f.kind = 'task_finished' THEN 1 + f.n % 16 END,
               CASE WHEN f.kind = 'task_finished' THEN 1 + f.n % 20 END,
               CASE WHEN f.kind = 'task_evaluated' THEN round((1 + (f.n % 400) / 100.0)::numeric, 2) END,
               CASE WHEN f.kind = 'routing_finished' THEN 'action' END,
               'live'
        FROM fseed f LEFT JOIN seed s ON s.n = f.item_n;
        """;
}
