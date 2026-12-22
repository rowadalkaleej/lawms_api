using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Application.DTOs.Reports;
using AwesomeAssertions;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using P = Domain.Constants.Permissions;

namespace LAWMS.PerformanceTests;

/// <summary>
/// Feature 09 performance gate (07-implementation-plan phase 6): 20,000 work items + 20,000 reports (60,000 sections, 40,000
/// recommendations, 6,000 approved snapshots). p95 budgets: list 150 ms, counts 100 ms, detail 120 ms, section save 80 ms,
/// submit / decide 200 ms. Plans go to <c>TestResults/report-plans.txt</c> (or LAWMS_REPORT_PLANS_PATH) for the PR.
/// </summary>
[Collection(LoadTestCollection.Name)]
public sealed class ReportLoadTests(PerformanceApiFactory factory) : IClassFixture<PerformanceApiFactory>
{
    private const int Items = 20_000;
    private const int Reports = 20_000;
    private const int Runs = 200;
    private const int WriteRuns = 60;
    private readonly HttpClient _client = factory.CreateApiClient();

    [Fact]
    public async Task List_counts_detail_and_writes_stay_within_budget_on_20k_reports()
    {
        var data = factory.Data;
        string[] writer = [P.WorkItems.Read, P.Tasks.Read, P.Reports.Read, P.Reports.Create];
        var employee = await data.CreateUserWithPermissionsAsync(writer);
        var leader = await data.CreateUserWithPermissionsAsync(P.WorkItems.Read, P.WorkItems.Manage, P.Records.ViewConfidential, P.Tasks.Read,
            P.Reports.Read, P.Reports.Create, P.Reports.Manage, P.Reports.Issue);
        var users = new List<Guid> { employee.Id, leader.Id };
        for (var i = 0; i < 28; i++)
            users.Add((await data.CreateUserWithPermissionsAsync(writer)).Id);

        var seed = Stopwatch.StartNew();
        await SeedAsync(users);
        var seedTime = seed.Elapsed;

        var asEmployee = (await _client.LoginAsync(employee.Email!)).AccessToken;
        var asLeader = (await _client.LoginAsync(leader.Email!)).AccessToken;
        var me = employee.Id;
        var mine = await data.QueryAsync(db => db.Reports.AsNoTracking().Where(r => r.AuthorId == me && r.Status == "draft")
            .OrderBy(r => r.Id).Select(r => new { r.Id, r.Reference }).ToListAsync());
        var toDecide = await data.QueryAsync(db => db.Reports.AsNoTracking()
            .Where(r => r.Status == "in_approval" && db.ReportApprovalSteps.Any(s => s.ReportId == r.Id && s.ApproverId == me))
            .OrderBy(r => r.Id).Select(r => new { r.Id, r.Reference }).Take(WriteRuns).ToListAsync());
        var readable = await data.QueryAsync(db => db.Reports.AsNoTracking().Where(r => r.EffectiveLevel == "internal" && r.Status == "approved")
            .OrderBy(r => r.Id).Select(r => r.Reference).Take(Runs).ToListAsync());
        mine.Count.Should().BeGreaterThan(Runs + WriteRuns);
        toDecide.Should().HaveCount(WriteRuns);
        readable.Should().HaveCount(Runs);

        var results = new List<(string Name, double P95, double Budget)>();
        void Add(string name, double budget, double[] times)
        {
            Array.Sort(times);
            results.Add((name, times[(int)Math.Ceiling(times.Length * 0.95) - 1], budget));
        }
        async Task MeasureAsync(string name, double budgetMs, string token, Func<int, string> url)
        {
            for (var i = 0; i < 5; i++)
                await GetAsync(token, url(i));
            factory.Plans.Label = name;
            await GetAsync(token, url(0));
            factory.Plans.Label = null;
            var times = new double[Runs];
            for (var i = 0; i < Runs; i++)
            {
                var sw = Stopwatch.StartNew();
                await GetAsync(token, url(i));
                times[i] = sw.Elapsed.TotalMilliseconds;
            }
            Add(name, budgetMs, times);
        }

        foreach (var tab in new[] { "mine", "decide", "approved", "all" })
            await MeasureAsync($"list (employee, {tab}, page 1-4)", 150, asEmployee, i => $"/api/reports?tab={tab}&page={1 + i % 4}&pageSize=25");
        await MeasureAsync("list (leader, all + filters)", 150, asLeader,
            i => $"/api/reports?tab=all&status=draft,in_approval&sort=due&page={1 + i % 4}&pageSize=25");
        await MeasureAsync("list search (leader)", 150, asLeader, i => $"/api/reports?tab=all&q=opinion%20{i * 37}&pageSize=25");
        await MeasureAsync("counts (employee)", 100, asEmployee, _ => "/api/reports/counts");
        await MeasureAsync("counts (leader)", 100, asLeader, _ => "/api/reports/counts");
        await MeasureAsync("detail (employee, own draft)", 120, asEmployee, i => $"/api/reports/{mine[i % mine.Count].Reference}");
        await MeasureAsync("detail (employee, approved snapshot)", 120, asEmployee, i => $"/api/reports/{readable[i % readable.Count]}");

        // writes: the version is read first (not measured), then the write is timed
        var section = new double[Runs];
        for (var i = 0; i < Runs; i++)
        {
            var r = mine[i];
            var d = await DetailAsync(asEmployee, r.Reference);
            var v = d.Sections.Single(s => s.Key == "conclusion").Version;
            var sw = Stopwatch.StartNew();
            await SendAsync(asEmployee, HttpMethod.Put, $"/api/reports/{r.Id}/sections/conclusion", new SaveSectionRequest($"Updated text {i}.", v));
            section[i] = sw.Elapsed.TotalMilliseconds;
        }
        Add("section save (employee)", 80, section);

        var submit = new double[WriteRuns];
        for (var i = 0; i < WriteRuns; i++)
        {
            var r = mine[Runs + i];
            var d = await DetailAsync(asEmployee, r.Reference);
            var sw = Stopwatch.StartNew();
            await SendAsync(asEmployee, HttpMethod.Post, $"/api/reports/{r.Id}/submit", new SubmitReportRequest(null, d.Version));
            submit[i] = sw.Elapsed.TotalMilliseconds;
        }
        Add("submit (employee)", 200, submit);

        var decide = new double[WriteRuns];
        for (var i = 0; i < WriteRuns; i++)
        {
            var r = toDecide[i];
            var d = await DetailAsync(asEmployee, r.Reference);
            var sw = Stopwatch.StartNew();
            await SendAsync(asEmployee, HttpMethod.Post, $"/api/reports/{r.Id}/decide", new ReportDecisionRequest("approve", null, d.Version));
            decide[i] = sw.Elapsed.TotalMilliseconds;
        }
        Add("decide approve (employee)", 200, decide);

        var report = new StringBuilder()
            .AppendLine($"Seeded {Items:N0} items and {Reports:N0} reports in {seedTime.TotalSeconds:N1} s; {Runs} reads / {WriteRuns}-{Runs} writes; p95 in ms (budget)")
            .AppendLine(string.Join(Environment.NewLine, results.Select(r => $"{r.Name,-40} {r.P95,8:N1}  ({r.Budget})")))
            .AppendLine()
            .AppendLine(string.Join(Environment.NewLine, factory.Plans.Recorded.OrderBy(p => p.Key).Select(p => p.Value)));
        var path = Environment.GetEnvironmentVariable("LAWMS_REPORT_PLANS_PATH") ?? Path.Combine(AppContext.BaseDirectory, "TestResults", "report-plans.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, report.ToString());
        TestContext.Current.SendDiagnosticMessage(report.ToString()[..Math.Min(report.Length, 2000)]);

        var tolerance = double.TryParse(Environment.GetEnvironmentVariable("LAWMS_REPORT_PERF_TOLERANCE")
                                        ?? Environment.GetEnvironmentVariable("LAWMS_PERF_TOLERANCE"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var t) && t >= 1 ? t : 1;
        results.Should().AllSatisfy(r => r.P95.Should().BeLessThanOrEqualTo(r.Budget * tolerance, $"{r.Name} p95 (see {path}, tolerance {tolerance})"));
    }

    private async Task<ReportDetail> DetailAsync(string token, string reference)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/reports/{reference}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK, reference);
        return (await response.Content.ReadFromJsonAsync<ReportDetail>(AuthApi.Json))!;
    }

    private Task GetAsync(string token, string url) => SendAsync(token, HttpMethod.Get, url, null);

    private async Task SendAsync(string token, HttpMethod method, string url, object? body)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body, options: AuthApi.Json);
        using var response = await _client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"{method} {url}: {text}");
    }

    private async Task SeedAsync(IReadOnlyList<Guid> users)
    {
        await factory.Data.ExecuteAsync(async db =>
        {
            var categories = new List<Guid>();
            for (var i = 0; i < 10; i++)
            {
                var c = Domain.Entities.LookupItem.Create(Domain.Constants.LookupLists.WorkItemCategories, $"rperf_{i}", $"Category {i}", $"تصنيف {i}", null, i);
                db.LookupItems.Add(c);
                categories.Add(c.Id);
            }
            var type = Domain.Entities.LookupItem.Create(Domain.Constants.LookupLists.ReportTypes, "rperf_type", "Legal opinion", "رأي قانوني", null, 1);
            db.LookupItems.Add(type);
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
            await using var reports = new NpgsqlCommand(ReportSeedSql, conn) { CommandTimeout = 600 };
            reports.Parameters.AddWithValue("users", users.ToArray());
            reports.Parameters.AddWithValue("type", type.Id);
            reports.Parameters.AddWithValue("reports", Reports);
            reports.Parameters.AddWithValue("items", Items);
            await reports.ExecuteNonQueryAsync();
        });
    }

    /// <summary>
    /// Runs on the same connection as the item seed (temp table <c>seed</c>). Status by n % 10: 0-3 draft, 4 in approval, 5-7 approved,
    /// 8 issued, 9 cancelled. Two of three reports sit on an item; one in ten has its own level confidential. The approver of the
    /// single step is users[1 + (n + 6) % 30], so the first user (the measured employee) approves the standalone reports with n % 30 = 24.
    /// </summary>
    internal const string ReportSeedSql = """
        CREATE INDEX ON seed (n);
        ANALYZE seed;

        CREATE TEMP TABLE tpl AS SELECT gen_random_uuid() AS id;
        INSERT INTO lawms.report_templates (id, name_en, name_ar, description, report_type_id, is_active, template_version, created_by_id, created_at_utc)
        SELECT id, 'Performance opinion', 'رأي الأداء', NULL, @type, true, 1, @users[2], now() FROM tpl;
        INSERT INTO lawms.report_template_sections (id, template_id, position, key, title_en, title_ar, kind, is_required)
        SELECT gen_random_uuid(), tpl.id, p, k, te, ta, kd, req
        FROM tpl, (VALUES (1, 'findings', 'Findings', 'النتائج', 'text', true), (2, 'recommendations', 'Recommendations', 'التوصيات', 'recommendations', false),
                          (3, 'conclusion', 'Conclusion', 'الخلاصة', 'text', false)) AS s(p, k, te, ta, kd, req);
        INSERT INTO lawms.report_template_steps (id, template_id, position, name_en, name_ar, role_id, user_id)
        SELECT gen_random_uuid(), tpl.id, 1, 'Approval', 'اعتماد', NULL, @users[2] FROM tpl;

        CREATE TEMP TABLE rseed AS
        SELECT n,
               gen_random_uuid() AS id,
               2022 + n / 5000 AS y,
               n % 5000 + 1 AS num,
               CASE WHEN n % 3 = 0 THEN NULL ELSE (SELECT s.id FROM seed s WHERE s.n = r.n % @items) END AS item,
               CASE WHEN n % 3 = 0 THEN 'internal' ELSE (SELECT s.conf FROM seed s WHERE s.n = r.n % @items) END AS item_conf,
               CASE WHEN n % 10 = 1 THEN 'confidential' ELSE 'internal' END AS lvl,
               (ARRAY['draft','draft','draft','draft','in_approval','approved','approved','approved','issued','cancelled'])[1 + n % 10] AS status,
               @users[1 + n % 30] AS author,
               @users[1 + (n + 7) % 30] AS helper,
               @users[1 + (n + 6) % 30] AS approver,
               current_date - 700 + n / 30 AS created
        FROM generate_series(0, @reports - 1) AS r(n);

        INSERT INTO lawms.reports (id, reference, reference_year, reference_number, title, addressed_to, report_type_id, template_id, template_version,
            work_item_id, task_id, author_id, level, effective_level, status, version_number, round, returns_count, current_step, approved_version,
            due_date, issued_on, issued_by_id, status_reason, created_by_id, created_at_utc, updated_at_utc)
        SELECT id, 'RPT-' || y || '-' || lpad(num::text, 4, '0'), y, num,
               (ARRAY['Legal opinion on the lease','Opinion on the supplier claim','Review of the employment contract','Trademark opinion'])[1 + n % 4] || ' ' || n,
               'Chief Executive Officer', @type, (SELECT id FROM tpl), 1, item, NULL, author, lvl,
               CASE WHEN lvl = 'restricted' OR item_conf = 'restricted' THEN 'restricted'
                    WHEN lvl = 'confidential' OR item_conf = 'confidential' THEN 'confidential' ELSE 'internal' END,
               status, 1, CASE WHEN status = 'draft' THEN 0 ELSE 1 END, 0,
               CASE WHEN status = 'in_approval' THEN 1 END,
               CASE WHEN status IN ('approved','issued') THEN 1 END,
               CASE WHEN n % 4 = 0 THEN created + 30 END,
               CASE WHEN status = 'issued' THEN created + 20 END,
               CASE WHEN status = 'issued' THEN author END,
               CASE WHEN status = 'cancelled' THEN 'Not needed' END,
               author, created + time '09:00', created + time '10:00'
        FROM rseed;

        INSERT INTO lawms.report_people (report_id, user_id, role, added_by_id, added_at_utc)
        SELECT id, author, 'author', author, created + time '09:00' FROM rseed
        UNION ALL SELECT id, helper, 'contributor', author, created + time '09:00' FROM rseed WHERE n % 4 = 0 AND helper <> author;

        INSERT INTO lawms.report_sections (id, report_id, position, key, title_en, title_ar, kind, is_required, body, updated_by_id, updated_at_utc)
        SELECT gen_random_uuid(), r.id, s.p, s.k, s.te, s.ta, s.kd, s.req,
               CASE WHEN s.kd = 'text' THEN 'Seeded text for ' || s.k || ' of report ' || r.n || '.' END, r.author, r.created + time '10:00'
        FROM rseed r CROSS JOIN (VALUES (1, 'findings', 'Findings', 'النتائج', 'text', true), (2, 'recommendations', 'Recommendations', 'التوصيات', 'recommendations', false),
                                        (3, 'conclusion', 'Conclusion', 'الخلاصة', 'text', false)) AS s(p, k, te, ta, kd, req);

        INSERT INTO lawms.report_recommendations (id, report_id, position, text, first_version)
        SELECT gen_random_uuid(), id, k, 'Recommendation ' || k || ' of report ' || n, 1 FROM rseed CROSS JOIN generate_series(1, 2) AS k;

        INSERT INTO lawms.report_approval_steps (id, report_id, position, name_en, name_ar, role_id, user_id, approver_id)
        SELECT gen_random_uuid(), id, 1, 'Approval', 'اعتماد', NULL, approver, CASE WHEN status <> 'draft' THEN approver END FROM rseed;

        INSERT INTO lawms.report_versions (report_id, version_number, status, snapshot, rounds, returns, submitted_at_utc, submitted_by_id,
            approved_at_utc, approved_by_id, issued_on)
        SELECT r.id, 1, CASE WHEN r.status IN ('approved','issued') THEN 'approved' ELSE 'submitted' END,
               jsonb_build_object('title', rep.title, 'addressedTo', rep.addressed_to, 'reportTypeId', @type, 'typeNameEn', 'Legal opinion',
                   'typeNameAr', 'رأي قانوني', 'level', rep.level, 'effectiveLevel', rep.effective_level,
                   'sections', (SELECT jsonb_agg(jsonb_build_object('key', s.key, 'titleEn', s.title_en, 'titleAr', s.title_ar, 'kind', s.kind, 'body', s.body)
                                                 ORDER BY s.position) FROM lawms.report_sections s WHERE s.report_id = r.id),
                   'recommendations', (SELECT jsonb_agg(jsonb_build_object('id', x.id, 'number', x.position, 'text', x.text) ORDER BY x.position)
                                        FROM lawms.report_recommendations x WHERE x.report_id = r.id)),
               1, 0, r.created + time '11:00', r.author,
               CASE WHEN r.status IN ('approved','issued') THEN r.created + time '15:00' END,
               CASE WHEN r.status IN ('approved','issued') THEN r.approver END,
               CASE WHEN r.status = 'issued' THEN r.created + 20 END
        FROM rseed r JOIN lawms.reports rep ON rep.id = r.id
        WHERE r.status IN ('in_approval','approved','issued');

        INSERT INTO lawms.report_counters (year, last_value)
        SELECT y, max(num) FROM rseed GROUP BY y
        ON CONFLICT (year) DO UPDATE SET last_value = GREATEST(lawms.report_counters.last_value, EXCLUDED.last_value);

        ANALYZE lawms.reports; ANALYZE lawms.report_people; ANALYZE lawms.report_sections; ANALYZE lawms.report_recommendations;
        ANALYZE lawms.report_approval_steps; ANALYZE lawms.report_versions;
        """;
}
