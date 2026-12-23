using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Application.DTOs.Correspondence;
using AwesomeAssertions;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using P = Domain.Constants.Permissions;

namespace LAWMS.PerformanceTests;

/// <summary>
/// Feature 10 performance gate (03-design §15): 20,000 work items + 20,000 letters, 60,000 activities. p95 budgets: list 150 ms,
/// counts 100 ms, detail 120 ms, submit / decide / mark as sent 200 ms. Plans go to <c>TestResults/correspondence-plans.txt</c>
/// (or LAWMS_CORRESPONDENCE_PLANS_PATH) for the PR.
/// </summary>
[Collection(LoadTestCollection.Name)]
public sealed class CorrespondenceLoadTests(PerformanceApiFactory factory) : IClassFixture<PerformanceApiFactory>
{
    private const int Items = 20_000;
    private const int Letters = 20_000;
    private const int Runs = 200;
    private const int WriteRuns = 60;
    private readonly HttpClient _client = factory.CreateApiClient();

    private sealed record Target(Guid Id, string Reference);

    [Fact]
    public async Task List_counts_detail_and_writes_stay_within_budget_on_20k_letters()
    {
        var data = factory.Data;
        string[] writer = [P.WorkItems.Read, P.Tasks.Read, P.Correspondence.Read, P.Correspondence.Create, P.Approvals.Perform];
        var employee = await data.CreateUserWithPermissionsAsync(writer);
        var leader = await data.CreateUserWithPermissionsAsync([.. writer, P.WorkItems.Manage, P.Records.ViewConfidential, P.Correspondence.Manage]);
        var users = new List<Guid> { employee.Id, leader.Id };
        for (var i = 0; i < 28; i++)
            users.Add((await data.CreateUserWithPermissionsAsync(writer)).Id);

        var seed = Stopwatch.StartNew();
        await SeedAsync(users);
        var seedTime = seed.Elapsed;

        var asEmployee = (await _client.LoginAsync(employee.Email!)).AccessToken;
        var asLeader = (await _client.LoginAsync(leader.Email!)).AccessToken;
        var me = employee.Id;
        // Letters everyone sees: without a work item, or on an internal one that is not archived.
        Task<List<Target>> TakeAsync(string status, bool approver, int count) => data.QueryAsync(db => db.Letters.AsNoTracking()
            .Where(l => l.Status == status && (approver ? l.ApproverId == me : l.ResponsibleId == me)
                && (l.WorkItemId == null || db.WorkItems.Any(w => w.Id == l.WorkItemId && w.Confidentiality == "internal" && w.ArchivedAtUtc == null)))
            .OrderBy(l => l.Id).Take(count).Select(l => new Target(l.Id, l.Reference)).ToListAsync());
        var drafts = await TakeAsync("draft", false, WriteRuns);
        var toDecide = await TakeAsync("in_approval", true, WriteRuns);
        var toSend = await TakeAsync("approved", false, WriteRuns);
        var readable = await TakeAsync("registered", false, Runs);
        foreach (var set in new[] { drafts, toDecide, toSend })
            set.Should().HaveCount(WriteRuns);
        readable.Count.Should().BeGreaterThan(50);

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

        // The version is read first (not measured), then the write is timed.
        async Task WriteAsync(string name, IReadOnlyList<Target> letters, string action, Func<uint, object> body)
        {
            var times = new double[letters.Count];
            for (var i = 0; i < letters.Count; i++)
            {
                var id = letters[i].Id;
                var version = await data.QueryAsync(db => db.Letters.Where(l => l.Id == id).Select(l => l.Version).SingleAsync());
                var sw = Stopwatch.StartNew();
                await SendAsync(asEmployee, HttpMethod.Post, $"/api/correspondence/{id}/{action}", body(version));
                times[i] = sw.Elapsed.TotalMilliseconds;
            }
            Add(name, 200, times);
        }

        foreach (var tab in new[] { "mine", "reply", "all" })
            await MeasureAsync($"list (employee, {tab}, page 1-4)", 150, asEmployee, i => $"/api/correspondence?tab={tab}&page={1 + i % 4}&pageSize=25");
        await MeasureAsync("list (leader, all + filters)", 150, asLeader,
            i => $"/api/correspondence?tab=all&status=draft,in_approval&type=outgoing&sort=updated&page={1 + i % 4}&pageSize=25");
        await MeasureAsync("list (leader, overdue)", 150, asLeader, i => $"/api/correspondence?tab=reply&overdue=true&page={1 + i % 4}&pageSize=25");
        await MeasureAsync("list search (leader)", 150, asLeader, i => $"/api/correspondence?tab=all&q=agreement%20{i * 37}&pageSize=25");
        await MeasureAsync("counts (employee)", 100, asEmployee, _ => "/api/correspondence/counts");
        await MeasureAsync("counts (leader)", 100, asLeader, _ => "/api/correspondence/counts");
        await MeasureAsync("detail (employee)", 120, asEmployee, i => $"/api/correspondence/{readable[i % readable.Count].Reference}");

        var approver = users[2];
        await WriteAsync("submit (employee)", drafts, "submit", v => new SubmitLetterRequest(approver, v));
        await WriteAsync("decide approve (employee)", toDecide, "decide", v => new LetterDecisionRequest("approve", null, v));
        await WriteAsync("mark as sent (employee)", toSend, "sent", v => new MarkSentRequest(null, true, v));

        var report = new StringBuilder()
            .AppendLine($"Seeded {Items:N0} items and {Letters:N0} letters in {seedTime.TotalSeconds:N1} s; {Runs} reads / {WriteRuns} writes; p95 in ms (budget)")
            .AppendLine(string.Join(Environment.NewLine, results.Select(r => $"{r.Name,-40} {r.P95,8:N1}  ({r.Budget})")))
            .AppendLine()
            .AppendLine(string.Join(Environment.NewLine, factory.Plans.Recorded.OrderBy(p => p.Key).Select(p => p.Value)));
        var path = Environment.GetEnvironmentVariable("LAWMS_CORRESPONDENCE_PLANS_PATH")
                   ?? Path.Combine(AppContext.BaseDirectory, "TestResults", "correspondence-plans.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, report.ToString());
        TestContext.Current.SendDiagnosticMessage(report.ToString()[..Math.Min(report.Length, 2000)]);

        var tolerance = double.TryParse(Environment.GetEnvironmentVariable("LAWMS_CORRESPONDENCE_PERF_TOLERANCE")
                                        ?? Environment.GetEnvironmentVariable("LAWMS_PERF_TOLERANCE"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var t) && t >= 1 ? t : 1;
        results.Should().AllSatisfy(r => r.P95.Should().BeLessThanOrEqualTo(r.Budget * tolerance, $"{r.Name} p95 (see {path}, tolerance {tolerance})"));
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
                var c = Domain.Entities.LookupItem.Create(Domain.Constants.LookupLists.WorkItemCategories, $"cperf_{i}", $"Category {i}", $"تصنيف {i}", null, i);
                db.LookupItems.Add(c);
                categories.Add(c.Id);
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
            await using var letters = new NpgsqlCommand(LetterSeedSql, conn) { CommandTimeout = 600 };
            letters.Parameters.AddWithValue("users", users.ToArray());
            letters.Parameters.AddWithValue("letters", Letters);
            letters.Parameters.AddWithValue("items", Items);
            await letters.ExecuteNonQueryAsync();
        });
    }

    /// <summary>
    /// Runs on the same connection as the item seed (temp table <c>seed</c>). Status by n % 10: 0 registered, 1-2 in progress,
    /// 3 answered, 4 closed (received); 5 draft, 6 in approval, 7 approved, 8 sent, 9 cancelled (sent). Two of three letters sit on
    /// an item. Responsible and approver use n / 10, so every person has every status; the measured employee handles and approves
    /// one letter in ten. Every fourth received letter needs a reply.
    /// </summary>
    private const string LetterSeedSql = """
        CREATE INDEX ON seed (n);
        ANALYZE seed;

        CREATE TEMP TABLE lseed AS
        SELECT n, gen_random_uuid() AS id, 2022 + n / 5000 AS y, n % 5000 + 1 AS num,
               CASE WHEN (n + n / 10) % 3 = 0 THEN NULL ELSE (SELECT s.id FROM seed s WHERE s.n = r.n % @items) END AS item,
               (ARRAY['registered','in_progress','in_progress','responded','closed','draft','in_approval','approved','sent','cancelled'])[1 + n % 10] AS status,
               n % 10 < 5 AS received,
               n % 10 < 5 AND (n / 10) % 4 = 0 AS reply,
               @users[CASE WHEN (n / 10) % 10 = 0 THEN 1 ELSE 1 + (n / 10) % 30 END] AS responsible,
               @users[CASE WHEN (n / 10) % 10 = 5 THEN 1 ELSE 1 + (n / 10 + 6) % 30 END] AS approver,
               current_date - 700 + n / 30 AS created
        FROM generate_series(0, @letters - 1) AS r(n);

        INSERT INTO lawms.correspondence (id, reference, reference_year, reference_number, type, direction, status, subject, party, party_reference,
            letter_date, summary, responsible_id, work_item_id, reply_required, reply_due_date, answered_at_utc, approver_id, submitted_by_id,
            submitted_at_utc, approved_at_utc, sent_on, status_reason, closed_at_utc, created_by_id, created_at_utc, updated_at_utc)
        SELECT id, 'COR-' || y || '-' || lpad(num::text, 4, '0'), y, num, CASE WHEN received THEN 'incoming' ELSE 'outgoing' END,
               CASE WHEN received THEN 'received' ELSE 'sent' END, status,
               (ARRAY['Request about the agreement','Claim about the delivery','Question about the contract','Notice about the lease'])[1 + n % 4] || ' ' || n,
               'Supplier ' || n % 200, CASE WHEN received THEN 'S/' || n END, created, 'Seeded summary of letter ' || n || '.', responsible, item,
               reply, CASE WHEN reply THEN created + 30 END, CASE WHEN reply AND status = 'responded' THEN created + time '12:00' END,
               CASE WHEN status IN ('in_approval','approved','sent') THEN approver END, CASE WHEN status IN ('in_approval','approved','sent') THEN responsible END,
               CASE WHEN status IN ('in_approval','approved','sent') THEN created + time '11:00' END,
               CASE WHEN status IN ('approved','sent') THEN created + time '12:00' END, CASE WHEN status = 'sent' THEN created + 1 END,
               CASE WHEN status = 'cancelled' THEN 'Not needed' END, CASE WHEN status = 'closed' THEN created + time '15:00' END,
               responsible, created + time '09:00', created + time '15:00'
        FROM lseed;

        INSERT INTO lawms.correspondence_activities (id, correspondence_id, kind, actor_id, data, occurred_at_utc)
        SELECT gen_random_uuid(), id, (ARRAY['registered','details_changed','attachment_added'])[k], responsible, '{}'::jsonb, created + time '09:00' + k * interval '1 minute'
        FROM lseed CROSS JOIN generate_series(1, 3) AS k;

        INSERT INTO lawms.correspondence_attachments (id, correspondence_id, original_name, extension, kind, content_type, size_bytes, sha256, storage_key,
            scan_status, uploaded_by_id, uploaded_at_utc)
        SELECT gen_random_uuid(), id, 'letter.pdf', '.pdf', 'pdf', 'application/pdf', 1000, md5('a' || n) || md5('b' || n), 'perf/' || id, 'clean', responsible,
               created + time '10:00' FROM lseed;

        INSERT INTO lawms.correspondence_counters (year, last_value)
        SELECT y, max(num) FROM lseed GROUP BY y
        ON CONFLICT (year) DO UPDATE SET last_value = GREATEST(lawms.correspondence_counters.last_value, EXCLUDED.last_value);

        ANALYZE lawms.correspondence; ANALYZE lawms.correspondence_activities; ANALYZE lawms.correspondence_attachments;
        """;
}
