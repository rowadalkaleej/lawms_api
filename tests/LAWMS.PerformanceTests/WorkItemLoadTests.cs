using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AwesomeAssertions;
using Infrastructure.Persistence;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using P = Domain.Constants.Permissions;

namespace LAWMS.PerformanceTests;

/// <summary>
/// Test host that can record the query plan of every work item read (10 P11) while <see cref="PlanRecorder.Enabled"/>.
/// </summary>
public sealed class PerformanceApiFactory : LawmsApiFactory
{
    public PlanRecorder Plans { get; } = new();

    protected override void ConfigureTestServices(IServiceCollection services) =>
        services.ConfigureDbContext<ApplicationDbContext>(o => o.AddInterceptors(Plans));

    /// <summary>
    /// No information-level log line per request: the load tests send thousands of requests and the console sink (the CI
    /// log) then becomes part of what is measured. Warnings and errors still show.
    /// </summary>
    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Serilog:MinimumLevel:Default", "Warning");
        builder.UseSetting("Serilog:MinimumLevel:Override:Microsoft", "Warning");
        builder.UseSetting("Serilog:MinimumLevel:Override:Microsoft.AspNetCore", "Warning");
        builder.UseSetting("Serilog:MinimumLevel:Override:Serilog.AspNetCore.RequestLoggingMiddleware", "Warning");
        builder.UseSetting("Kpi:CacheEnabled", "true");   // KpiLoadTests measures cold calls by dropping the cache itself
        builder.UseSetting("RateLimits:AttachmentUploadsPerUserPer10Minutes", "10000");   // DocumentLoadTests uploads as one person
    }
}

/// <summary>Runs EXPLAIN (ANALYZE, BUFFERS) for SELECTs on work items and documents, with the same parameters, on the same connection.</summary>
public sealed class PlanRecorder : DbCommandInterceptor
{
    public volatile string? Label;
    public ConcurrentDictionary<string, string> Recorded { get; } = new();

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (Label is { } label && command is NpgsqlCommand npgsql && npgsql.CommandText.TrimStart().StartsWith("SELECT", StringComparison.Ordinal)
            && (npgsql.CommandText.Contains("work_items", StringComparison.Ordinal) || npgsql.CommandText.Contains("lawms.document", StringComparison.Ordinal)))
        {
            await using var explain = npgsql.Connection!.CreateCommand();
            explain.Transaction = npgsql.Transaction;
            explain.CommandText = "EXPLAIN (ANALYZE, BUFFERS) " + npgsql.CommandText;
            foreach (NpgsqlParameter p in npgsql.Parameters)
                explain.Parameters.Add(p.Clone());
            var plan = new StringBuilder().AppendLine("-- " + label).AppendLine(npgsql.CommandText).AppendLine();
            await using (var reader = await explain.ExecuteReaderAsync(cancellationToken))
                while (await reader.ReadAsync(cancellationToken))
                    plan.AppendLine(reader.GetString(0));
            Recorded.AddOrUpdate(label, plan.ToString(), (_, old) => old + "\n" + plan);
        }
        return result;
    }
}

/// <summary>
/// 10-performance §1 budgets on 50,000 work items, 30 people, 500,000 activity rows and 20,000 attachments.
/// p95 of in-process request time (includes routing, auth, JSON) must stay under the server budget.
/// Plans are written to <c>TestResults/work-item-plans.txt</c> (or LAWMS_PLANS_PATH) for the PR.
/// </summary>
[Collection(LoadTestCollection.Name)]
public sealed class WorkItemLoadTests(PerformanceApiFactory factory) : IClassFixture<PerformanceApiFactory>
{
    private const int Items = 50_000;
    private const int Runs = 200;
    private readonly HttpClient _client = factory.CreateApiClient();

    [Fact]
    public async Task List_counts_search_and_detail_stay_within_budget_on_50k_items()
    {
        var data = factory.Data;
        var employee = await data.CreateUserWithPermissionsAsync(P.WorkItems.Read, P.WorkItems.Create);
        var manager = await data.CreateUserWithPermissionsAsync(P.WorkItems.Read, P.WorkItems.Create, P.WorkItems.Manage);
        var users = new List<Guid> { employee.Id, manager.Id };
        for (var i = 0; i < 28; i++)
            users.Add((await data.CreateUserWithPermissionsAsync(P.WorkItems.Read)).Id);

        var seed = Stopwatch.StartNew();
        await SeedAsync(users);
        var seedTime = seed.Elapsed;

        var asEmployee = (await _client.LoginAsync(employee.Email!)).AccessToken;
        var asManager = (await _client.LoginAsync(manager.Email!)).AccessToken;
        var references = await data.QueryAsync(db => db.WorkItems.AsNoTracking()
            .Where(w => w.Confidentiality == "internal").OrderBy(w => w.Id).Select(w => w.Reference).Take(Runs).ToListAsync());

        var results = new List<(string Name, double P95, double Budget)>();
        async Task MeasureAsync(string name, double budgetMs, string token, Func<int, string> url)
        {
            for (var i = 0; i < 5; i++)                                 // warm-up (JIT, pool, plan cache)
                await SendAsync(token, url(i));
            factory.Plans.Label = name;                                  // plan of the first measured call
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

        string[] tabs = ["active", "mine", "all", "closed", "archived"];
        await MeasureAsync("list (employee, tabs, page 1-8)", 150, asEmployee, i => $"/api/work-items?tab={tabs[i % 5]}&page={1 + i % 8}&pageSize=25");
        await MeasureAsync("list (manager, filters + sort)", 150, asManager,
            i => $"/api/work-items?tab=all&priority=high&priority=urgent&status=open&sort=due&page={1 + i % 4}&pageSize=25");
        await MeasureAsync("counts (employee)", 100, asEmployee, _ => "/api/work-items/counts");
        await MeasureAsync("counts (manager)", 100, asManager, _ => "/api/work-items/counts");
        await MeasureAsync("search title (manager)", 200, asManager, i => $"/api/work-items?tab=all&q=lease%20{i * 37}&pageSize=25");
        await MeasureAsync("search reference prefix (employee)", 200, asEmployee, i => $"/api/work-items?tab=all&q=WI-{2017 + i % 10}-0{i % 10}&pageSize=25");
        await MeasureAsync("detail (manager)", 100, asManager, i => $"/api/work-items/{references[i % references.Count]}");

        var report = new StringBuilder()
            .AppendLine($"Seeded {Items:N0} items in {seedTime.TotalSeconds:N1} s; {Runs} runs each; p95 in ms (budget)")
            .AppendLine(string.Join(Environment.NewLine, results.Select(r => $"{r.Name,-40} {r.P95,8:N1}  ({r.Budget})")))
            .AppendLine()
            .AppendLine(string.Join(Environment.NewLine, factory.Plans.Recorded.OrderBy(p => p.Key).Select(p => p.Value)));
        var path = Environment.GetEnvironmentVariable("LAWMS_PLANS_PATH") ?? Path.Combine(AppContext.BaseDirectory, "TestResults", "work-item-plans.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, report.ToString());
        TestContext.Current.SendDiagnosticMessage(report.ToString()[..Math.Min(report.Length, 2000)]);

        // Shared CI runners are slower and noisier than a developer machine or the server, so CI may allow a margin
        // (LAWMS_PERF_TOLERANCE, e.g. 1.3 = 30% more). Budgets stay strict everywhere else.
        var tolerance = double.TryParse(Environment.GetEnvironmentVariable("LAWMS_PERF_TOLERANCE"), System.Globalization.NumberStyles.Float,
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

    /// <summary>One SQL batch: items over 10 years, people (owner, creator, members, viewers), activity and attachment rows.</summary>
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
            await db.SaveChangesAsync();
            await using var conn = new NpgsqlConnection(factory.ConnectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(SeedSql, conn) { CommandTimeout = 600 };
            cmd.Parameters.AddWithValue("users", users.ToArray());
            cmd.Parameters.AddWithValue("cats", categories.ToArray());
            cmd.Parameters.AddWithValue("items", Items);
            await cmd.ExecuteNonQueryAsync();
        });
    }

    internal const string SeedSql = """
        CREATE TEMP TABLE seed AS
        SELECT n,
               gen_random_uuid() AS id,
               2017 + n / 5000 AS y,
               n % 5000 + 1 AS num,
               (ARRAY['open','in_progress','in_review','on_hold','closed','cancelled'])[1 + n % 6] AS status,
               CASE WHEN n % 10 = 0 THEN 'restricted' WHEN n % 25 = 0 THEN 'restricted' ELSE 'internal' END AS conf,
               @users[1 + n % 30] AS owner,
               @users[1 + (n + 7) % 30] AS creator,
               @users[1 + (n + 3) % 30] AS member,
               @users[1 + (n + 11) % 30] AS viewer,
               date '2017-01-01' + n / 14 AS start_date
        FROM generate_series(0, @items - 1) AS n;

        INSERT INTO lawms.work_items (id, reference, reference_year, reference_number, title, description, category_id, priority,
            confidentiality, status, owner_id, created_by_id, start_date, due_date, closed_at_utc, closed_by_id, outcome,
            created_at_utc, updated_at_utc, archived_at_utc, archived_by_id, archive_reason)
        SELECT id, 'WI-' || y || '-' || lpad(num::text, 4, '0'), y, num,
               (ARRAY['Lease renewal','Supplier claim','Employment contract review','Trademark filing','Tender documents',
                      'Insurance claim','Board resolution','Court notice'])[1 + n % 8] || ' ' || n,
               'Seeded for the performance test.', @cats[1 + n % 10], (ARRAY['low','medium','high','urgent'])[1 + n % 4],
               conf, status, owner, creator, start_date, start_date + 30,
               CASE WHEN status = 'closed' THEN start_date + time '12:00' END,
               CASE WHEN status = 'closed' THEN owner END,
               CASE WHEN status = 'closed' THEN 'Completed' END,
               start_date + time '09:00', start_date + time '10:00',
               CASE WHEN status IN ('closed','cancelled') AND n % 12 IN (4, 5) THEN start_date + 40 + time '08:00' END,
               CASE WHEN status IN ('closed','cancelled') AND n % 12 IN (4, 5) THEN owner END,
               CASE WHEN status IN ('closed','cancelled') AND n % 12 IN (4, 5) THEN 'Filed' END
        FROM seed;

        INSERT INTO lawms.work_item_people (work_item_id, user_id, role, added_by_id, added_at_utc)
        SELECT id, owner, 'owner', creator, start_date + time '09:00' FROM seed
        UNION ALL SELECT id, creator, 'creator', creator, start_date + time '09:00' FROM seed
        UNION ALL SELECT id, member, 'member', creator, start_date + time '09:00' FROM seed WHERE n % 3 = 0
        UNION ALL SELECT id, viewer, 'viewer', creator, start_date + time '09:00' FROM seed WHERE conf = 'restricted';

        INSERT INTO lawms.work_item_activities (id, work_item_id, kind, actor_id, occurred_at_utc, data)
        SELECT gen_random_uuid(), s.id, 'comment_added', s.owner, s.start_date + make_interval(hours => k), '{}'::jsonb
        FROM seed s CROSS JOIN generate_series(1, 10) AS k;

        INSERT INTO lawms.work_item_attachments (id, work_item_id, original_name, extension, kind, content_type, size_bytes, sha256,
            storage_key, scan_status, uploaded_by_id, uploaded_at_utc)
        SELECT gen_random_uuid(), id, 'document-' || n || '.pdf', '.pdf', 'pdf', 'application/pdf', 100000 + n,
               encode(sha256(n::text::bytea), 'hex'), '2026/01/' || replace(gen_random_uuid()::text, '-', '') || '.bin', 'clean',
               owner, start_date + time '11:00'
        FROM seed WHERE n % 5 < 2;

        INSERT INTO lawms.work_item_counters (year, last_value)
        SELECT y, max(num) FROM seed GROUP BY y
        ON CONFLICT (year) DO UPDATE SET last_value = GREATEST(lawms.work_item_counters.last_value, EXCLUDED.last_value);

        ANALYZE lawms.work_items; ANALYZE lawms.work_item_people; ANALYZE lawms.work_item_activities; ANALYZE lawms.work_item_attachments;
        """;
}
