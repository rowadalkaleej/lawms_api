using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Infrastructure.Routings;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using P = Domain.Constants.Permissions;

namespace LAWMS.PerformanceTests;

/// <summary>
/// Feature 11 performance gate (03-design §14): 20,000 documents, 40,000 versions, 60,000 activities on top of the data of the earlier
/// load tests (50,000 work items, 200,000 tasks, 20,000 reports, 20,000 letters). p95 budgets: list 150 ms, list with search 200 ms,
/// detail 120 ms, add a version of 1 MB 300 ms (the test scanner answers at once), measured as an employee who is on some records and as
/// the department manager. The inbox (200,000 routings) asks document visibility too: its list has the budget of feature 07 (04-schema §5),
/// 150 ms. Its counts are written down next to their 50 ms but not asserted: without the 30 s cache an employee, whose routings are
/// checked against five kinds of records, needs 95 to 135 ms (open point of phase 6). Plans go to <c>TestResults/document-plans.txt</c> (or LAWMS_DOCUMENT_PLANS_PATH) for the PR.
/// </summary>
[Collection(LoadTestCollection.Name)]
public sealed class DocumentLoadTests(PerformanceApiFactory factory) : IClassFixture<PerformanceApiFactory>
{
    private const int Items = 50_000;
    private const int Tasks = 200_000;
    private const int Events = 5_000;
    private const int Reports = 20_000;
    private const int Letters = 20_000;
    private const int Documents = 20_000;
    private const int Routings = 200_000;
    private const int Runs = 200;
    private const int WriteRuns = 60;
    private const int FileSize = 1024 * 1024;
    private readonly HttpClient _client = factory.CreateApiClient();

    private sealed record Target(Guid Id, int LastVersion);

    [Fact]
    public async Task List_search_detail_and_new_versions_stay_within_budget_on_20k_documents()
    {
        var data = factory.Data;
        string[] everyone = [P.WorkItems.Read, P.Tasks.Read, P.Reports.Read, P.Correspondence.Read, P.Documents.Read, P.Documents.Create, P.Inbox.Read];
        var employee = await data.CreateUserWithPermissionsAsync(everyone);
        var manager = await data.CreateUserWithPermissionsAsync([.. everyone, P.Records.FullAccess, P.Documents.Manage, P.Approvals.Perform]);
        var users = new List<Guid> { employee.Id, manager.Id };
        for (var i = 0; i < 28; i++)
            users.Add((await data.CreateUserWithPermissionsAsync(everyone)).Id);

        var seed = Stopwatch.StartNew();
        await SeedAsync(users);
        var seedTime = seed.Elapsed;
        (await data.QueryAsync(db => db.Documents.CountAsync())).Should().Be(Documents);
        (await data.QueryAsync(db => db.DocumentVersions.CountAsync())).Should().Be(40_000);
        (await data.QueryAsync(db => db.DocumentActivities.CountAsync())).Should().Be(60_000);

        var asEmployee = (await _client.LoginAsync(employee.Email!)).AccessToken;
        var asManager = (await _client.LoginAsync(manager.Email!)).AccessToken;
        var me = employee.Id;
        // Half of the opened documents are internal, half are restricted ones the employee was named on (every opening is audited).
        var opened = new List<string>();
        foreach (var level in new[] { Confidentiality.Internal, Confidentiality.Restricted })
            opened.AddRange(await data.QueryAsync(db => db.Documents.AsNoTracking()
                .Where(d => d.Confidentiality == level && db.DocumentPeople.Any(p => p.DocumentId == d.Id && p.UserId == me))
                .OrderBy(d => d.Id).Take(Runs / 2).Select(d => d.Reference).ToListAsync()));
        opened.Should().HaveCount(Runs);
        // The manager is not on these: the detail also finds out that they were opened with full access.
        var restricted = await data.QueryAsync(db => db.Documents.AsNoTracking()
            .Where(d => d.Confidentiality == Confidentiality.Restricted && !db.DocumentPeople.Any(p => p.DocumentId == d.Id && p.UserId == manager.Id))
            .OrderBy(d => d.Id).Take(Runs).Select(d => d.Reference).ToListAsync());
        restricted.Should().HaveCount(Runs);
        // Open documents on records that are not archived: the employee's own, and other people's for the manager.
        Task<List<Target>> TakeAsync(bool own) => data.QueryAsync(db => db.Documents.AsNoTracking()
            .Where(d => d.ArchivedAtUtc == null && d.CreatedById == me == own
                && (d.WorkItemId == null || db.WorkItems.Any(w => w.Id == d.WorkItemId && w.ArchivedAtUtc == null)))
            .OrderBy(d => d.Id).Take(WriteRuns + 1).Select(d => new Target(d.Id, d.LastVersion)).ToListAsync());
        var mine = await TakeAsync(true);
        var others = await TakeAsync(false);

        var results = new List<(string Name, double P95, double Budget, bool Asserted)>();
        void Add(string name, double budget, double[] times, bool asserted = true)
        {
            Array.Sort(times);
            results.Add((name, times[(int)Math.Ceiling(times.Length * 0.95) - 1], budget, asserted));
        }
        async Task MeasureAsync(string name, double budgetMs, string token, Func<int, string> url, Action? before = null, bool asserted = true)
        {
            for (var i = 0; i < 5; i++)
            {
                before?.Invoke();
                await GetAsync(token, url(i));
            }
            before?.Invoke();
            factory.Plans.Label = name;
            await GetAsync(token, url(0));
            factory.Plans.Label = null;
            var times = new double[Runs];
            for (var i = 0; i < Runs; i++)
            {
                before?.Invoke();
                var sw = Stopwatch.StartNew();
                await GetAsync(token, url(i));
                times[i] = sw.Elapsed.TotalMilliseconds;
            }
            Add(name, budgetMs, times, asserted);
        }

        // The request is built first (not measured); the first upload only warms up.
        async Task UploadAsync(string name, string token, IReadOnlyList<Target> documents)
        {
            documents.Should().HaveCount(WriteRuns + 1);
            var times = new double[WriteRuns];
            for (var i = 0; i <= WriteRuns; i++)
            {
                using var form = new MultipartFormDataContent { { new StringContent(documents[i].LastVersion.ToString()), "basedOn" } };
                form.Add(new ByteArrayContent(NewFile()), "file", "agreement-new.pdf");
                var sw = Stopwatch.StartNew();
                await SendAsync(token, HttpMethod.Post, $"/api/documents/{documents[i].Id}/versions", form, HttpStatusCode.Created);
                if (i > 0) times[i - 1] = sw.Elapsed.TotalMilliseconds;
            }
            Add(name, 300, times);
        }

        var counts = factory.Services.GetRequiredService<RoutingCountsCache>();
        foreach (var (who, id, token, references, targets) in new[]
                 { ("employee", employee.Id, asEmployee, opened, mine), ("manager", manager.Id, asManager, restricted, others) })
        {
            foreach (var (tab, query) in new[] { ("all", "tab=all"), ("mine", "tab=mine"), ("archived", "tab=all&archived=true") })
                await MeasureAsync($"list ({who}, {tab}, page 1-4)", 150, token, i => $"/api/documents?{query}&page={1 + i % 4}&pageSize=25");
            await MeasureAsync($"list ({who}, all, last page)", 150, token, _ => "/api/documents?tab=all&page=500&pageSize=25");
            await MeasureAsync($"list ({who}, linked + approved, by title)", 150, token,
                i => $"/api/documents?tab=all&linkedTo={DocumentLinkKinds.All[i % DocumentLinkKinds.All.Count]}&approved={(i % 2 == 0 ? "true" : "false")}&sort=title&pageSize=25");
            await MeasureAsync($"list ({who}, period)", 150, token, i => $"/api/documents?tab=all&from={Day(-400 + i)}&to={Day(-300 + i)}&pageSize=25");
            await MeasureAsync($"list search ({who}, one hit)", 200, token, i => $"/api/documents?tab=all&q=agreement%20{i * 37}&pageSize=25");
            await MeasureAsync($"list search ({who}, many hits)", 200, token, i => $"/api/documents?tab=all&q=lease&page={1 + i % 4}&pageSize=25");
            await MeasureAsync($"detail ({who})", 120, token, i => $"/api/documents/{references[i * 7 % Runs]}");
            await UploadAsync($"add version, 1 MB ({who})", token, targets);
            foreach (var tab in new[] { "pending", "information", "completed" })
                await MeasureAsync($"inbox list ({who}, {tab})", 150, token, i => $"/api/inbox?tab={tab}&page={1 + i % 4}&pageSize=25");
            await MeasureAsync($"inbox counts ({who}, no cache)", 50, token, _ => "/api/inbox/counts", () => counts.Invalidate([id]), asserted: false);
        }
        foreach (var file in Directory.EnumerateFiles(LawmsApiFactory.AttachmentsPath, "*", SearchOption.AllDirectories))
            File.Delete(file);

        var report = new StringBuilder()
            .AppendLine($"Seeded {Items:N0} items, {Tasks:N0} tasks, {Reports:N0} reports, {Letters:N0} letters, {Documents:N0} documents and {Routings:N0} routings in {seedTime.TotalSeconds:N1} s; {Runs} reads / {WriteRuns} writes; p95 in ms (budget)")
            .AppendLine(string.Join(Environment.NewLine, results.Select(r => $"{r.Name,-52} {r.P95,8:N1}  ({r.Budget}{(r.Asserted ? "" : ", not asserted")})")))
            .AppendLine()
            .AppendLine(string.Join(Environment.NewLine, factory.Plans.Recorded.OrderBy(p => p.Key).Select(p => p.Value)));
        var path = Environment.GetEnvironmentVariable("LAWMS_DOCUMENT_PLANS_PATH")
                   ?? Path.Combine(AppContext.BaseDirectory, "TestResults", "document-plans.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, report.ToString());
        TestContext.Current.SendDiagnosticMessage(report.ToString()[..Math.Min(report.Length, 2000)]);

        var tolerance = double.TryParse(Environment.GetEnvironmentVariable("LAWMS_DOCUMENT_PERF_TOLERANCE")
                                        ?? Environment.GetEnvironmentVariable("LAWMS_PERF_TOLERANCE"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var t) && t >= 1 ? t : 1;
        results.Where(r => r.Asserted).Should().AllSatisfy(r => r.P95.Should().BeLessThanOrEqualTo(r.Budget * tolerance, $"{r.Name} p95 (see {path}, tolerance {tolerance})"));
    }

    private static string Day(int offset) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(offset).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A PDF of 1 MB nobody uploaded before.</summary>
    private static byte[] NewFile() => TestFiles.Pdf(pageText: Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(FileSize / 2)));

    private Task GetAsync(string token, string url) => SendAsync(token, HttpMethod.Get, url, null, HttpStatusCode.OK);

    private async Task SendAsync(string token, HttpMethod method, string url, HttpContent? content, HttpStatusCode expected)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, $"{method} {url}: {text}");
    }

    private async Task SeedAsync(IReadOnlyList<Guid> users)
    {
        await factory.Data.ExecuteAsync(async db =>
        {
            Guid[] Lookups(string list, int count)
            {
                var added = Enumerable.Range(0, count).Select(i => LookupItem.Create(list, $"dperf_{i}", $"Value {i}", $"قيمة {i}", null, i)).ToList();
                db.LookupItems.AddRange(added);
                return [.. added.Select(l => l.Id)];
            }
            var categories = Lookups(LookupLists.WorkItemCategories, 10);
            var taskTypes = Lookups(LookupLists.TaskTypes, 5);
            var reportType = Lookups(LookupLists.ReportTypes, 1)[0];
            var documentCategories = Lookups(LookupLists.DocumentCategories, 5);
            await db.SaveChangesAsync();
            await using var conn = new NpgsqlConnection(factory.ConnectionString);
            await conn.OpenAsync();
            async Task RunAsync(string sql, params (string Name, object Value)[] parameters)
            {
                await using var command = new NpgsqlCommand(sql, conn) { CommandTimeout = 600 };
                command.Parameters.AddWithValue("users", users.ToArray());
                foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
                await command.ExecuteNonQueryAsync();
            }
            await RunAsync(WorkItemLoadTests.SeedSql, ("cats", categories), ("items", Items));
            await RunAsync(TaskLoadTests.TaskSeedSql, ("types", taskTypes), ("tasks", Tasks), ("events", Events));
            await RunAsync(ReportLoadTests.ReportSeedSql, ("type", reportType), ("reports", Reports), ("items", Items));
            await RunAsync(CorrespondenceLoadTests.LetterSeedSql, ("letters", Letters), ("items", Items));
            await RunAsync(DocumentSeedSql, ("cats", documentCategories), ("documents", Documents), ("items", Items), ("tasks", Tasks), ("reports", Reports),
                ("letters", Letters));
            await RunAsync(RoutingSeedSql, ("routings", Routings), ("documents", Documents), ("items", Items), ("tasks", Tasks), ("reports", Reports),
                ("letters", Letters));
        });
    }

    /// <summary>
    /// Runs on the same connection as the other seeds (temp tables <c>seed</c>, <c>tseed</c>, <c>rseed</c>, <c>lseed</c>). Link by n % 10:
    /// 0-2 work item, 3-4 task, 5-6 report, 7 letter, 8-9 none. One in five is restricted itself, half of those (and all without a link)
    /// for named people only; more are restricted because of their record. The measured employee added one document in ten and is named on
    /// others. One in twenty is archived, one in a hundred on hold; 1 to 3 versions, a third with an approved one, a few withdrawn.
    /// </summary>
    private const string DocumentSeedSql = """
        CREATE INDEX ON tseed (n); CREATE INDEX ON rseed (n); CREATE INDEX ON lseed (n);
        ANALYZE tseed; ANALYZE rseed; ANALYZE lseed;

        CREATE TEMP TABLE dseed AS
        SELECT r.n, gen_random_uuid() AS id, 2022 + r.n / 5000 AS y, r.n % 5000 + 1 AS num,
               CASE WHEN r.n % 10 < 3 THEN i.id WHEN r.n % 10 < 5 THEN t.item WHEN r.n % 10 < 7 THEN p.item WHEN r.n % 10 = 7 THEN l.item END AS item,
               CASE WHEN r.n % 10 IN (3, 4) THEN t.id END AS task, CASE WHEN r.n % 10 IN (5, 6) THEN p.id END AS report,
               CASE WHEN r.n % 10 = 7 THEN l.id END AS letter,
               (r.n / 10) % 5 = 0 AS strict,
               (r.n / 10) % 5 = 0 AND (r.n % 10 > 7 OR (r.n / 50) % 2 = 0) AS named,
               1 + (r.n % 4 + 1) / 2 AS versions,
               r.n % 28 = 3 AND (r.n / 10) % 3 <> 0 AS withdrawn,
               (r.n / 10) % 3 = 0 AS approved,
               @users[CASE WHEN (r.n / 100) % 10 = 0 THEN 1 ELSE 1 + (r.n / 100) % 30 END] AS creator,
               (r.n / 7) % 20 = 0 AS archived, r.n % 97 = 0 AS held,
               current_date - 700 + r.n / 30 + (r.n % 30) * interval '7 minutes' AS created
        FROM generate_series(0, @documents - 1) AS r(n)
        JOIN seed i ON i.n = (r.n * 7 + r.n / 10) % @items
        JOIN tseed t ON t.n = CASE WHEN ((r.n * 11 + r.n / 10) % @tasks) % 97 = 0 THEN 1 ELSE (r.n * 11 + r.n / 10) % @tasks END
        JOIN rseed p ON p.n = (r.n * 7 + r.n / 10) % @reports
        JOIN lseed l ON l.n = (r.n * 7 + r.n / 10) % @letters;

        INSERT INTO lawms.documents (id, reference, reference_year, reference_number, title, category_id, description, last_version, current_version,
            confidentiality, audience, work_item_id, task_id, report_id, correspondence_id, legal_hold_at_utc, legal_hold_by_id, legal_hold_reason,
            created_by_id, created_at_utc, updated_at_utc, archived_at_utc, archived_by_id, archive_reason)
        SELECT id, 'DOC-' || y || '-' || lpad(num::text, 4, '0'), y, num,
               (ARRAY['Lease agreement','Supply agreement','Power of attorney','Board minutes','Court ruling'])[1 + n % 5] || ' ' || n,
               @cats[1 + n % 5], CASE WHEN n % 2 = 0 THEN 'Seeded description of document ' || n || ' for the performance test.' END,
               versions, CASE WHEN withdrawn THEN versions - 1 ELSE versions END,
               CASE WHEN strict THEN 'restricted' ELSE 'internal' END, CASE WHEN named THEN 'named' ELSE 'record' END,
               item, task, report, letter,
               CASE WHEN held THEN created + interval '2 days' END, CASE WHEN held THEN @users[2] END, CASE WHEN held THEN 'Court case' END,
               creator, created, created + versions * interval '1 hour',
               CASE WHEN archived THEN created + interval '3 days' END, CASE WHEN archived THEN @users[2] END, CASE WHEN archived THEN 'Filed' END
        FROM dseed;

        INSERT INTO lawms.document_people (document_id, user_id, added_by_id, added_at_utc)
        SELECT id, creator, creator, created FROM dseed
        UNION ALL SELECT id, @users[1 + (n / 3) % 30], creator, created FROM dseed WHERE strict
        UNION ALL SELECT id, @users[1 + (n / 5) % 30], creator, created FROM dseed WHERE strict
        ON CONFLICT DO NOTHING;

        INSERT INTO lawms.document_versions (id, document_id, number, original_name, extension, kind, content_type, size_bytes, sha256, storage_key,
            scan_status, uploaded_by_id, uploaded_at_utc, approved_at_utc, approved_by_id, approved_by_default, withdrawn_at_utc, withdrawn_by_id, withdraw_reason)
        SELECT gen_random_uuid(), id, k, 'scan-' || n || '-' || k || '.pdf', '.pdf', 'pdf', 'application/pdf', 100000 + n, md5('a' || n || '-' || k) || md5('b' || n || '-' || k),
               'perf/' || id || '-' || k, 'clean', creator, created + k * interval '1 hour',
               CASE WHEN marked THEN created + k * interval '1 hour' END, CASE WHEN marked THEN @users[2] END, marked AND creator = @users[2],
               CASE WHEN withdrawn AND k = versions THEN created + interval '1 day' END, CASE WHEN withdrawn AND k = versions THEN creator END,
               CASE WHEN withdrawn AND k = versions THEN 'Wrong file' END
        FROM (SELECT d.*, k, approved AND k = versions AS marked FROM dseed d CROSS JOIN LATERAL generate_series(1, d.versions) AS k) AS v;

        INSERT INTO lawms.document_activities (id, document_id, kind, actor_id, data, occurred_at_utc)
        SELECT gen_random_uuid(), id, (ARRAY['added','details_changed','people_changed'])[k], creator, '{}'::jsonb, created + k * interval '1 minute'
        FROM dseed CROSS JOIN generate_series(1, 3) AS k;

        INSERT INTO lawms.document_counters (year, last_value)
        SELECT y, max(num) FROM dseed GROUP BY y
        ON CONFLICT (year) DO UPDATE SET last_value = GREATEST(lawms.document_counters.last_value, EXCLUDED.last_value);

        ANALYZE lawms.documents; ANALYZE lawms.document_people; ANALYZE lawms.document_versions; ANALYZE lawms.document_activities;
        """;

    /// <summary>
    /// Runs after the document seed. Subject by n % 10: 0-3 work item, 4-5 task, 6 report, 7 letter, 8-9 document (for information only).
    /// Everyone sends and receives one in thirty; three in twenty are still open.
    /// </summary>
    private const string RoutingSeedSql = """
        CREATE INDEX ON dseed (n);
        ANALYZE dseed;

        CREATE TEMP TABLE qseed AS
        SELECT r.n, gen_random_uuid() AS id, gen_random_uuid() AS send, 2023 + r.n / 50000 AS y, r.n % 50000 + 1 AS num,
               (ARRAY['work_item','work_item','work_item','work_item','task','task','report','correspondence','document','document'])[1 + r.n % 10] AS kind,
               CASE WHEN r.n % 10 < 4 THEN i.id WHEN r.n % 10 < 6 THEN t.id WHEN r.n % 10 = 6 THEN p.id WHEN r.n % 10 = 7 THEN l.id ELSE d.id END AS subject,
               CASE WHEN r.n % 10 < 4 THEN i.id WHEN r.n % 10 < 6 THEN t.item WHEN r.n % 10 = 6 THEN p.item WHEN r.n % 10 = 7 THEN l.item ELSE d.item END AS item,
               CASE WHEN r.n % 10 > 7 THEN 'information' ELSE (ARRAY['action','response','coordination','information'])[1 + (r.n / 3) % 4] END AS purpose,
               @users[1 + (r.n / 10) % 30] AS sender, @users[1 + (r.n / 10 + 1 + (r.n / 300) % 29) % 30] AS recipient,
               CASE WHEN (r.n / 7) % 20 < 2 THEN 'received' WHEN (r.n / 7) % 20 = 2 THEN 'in_action' WHEN (r.n / 7) % 20 < 17 THEN 'completed'
                    WHEN (r.n / 7) % 20 < 19 THEN 'returned' ELSE 'cancelled' END AS status,
               now() - r.n * interval '5 minutes' - interval '1 hour' AS created
        FROM generate_series(0, @routings - 1) AS r(n)
        JOIN seed i ON i.n = (r.n * 7 + r.n / 10) % @items
        JOIN tseed t ON t.n = (r.n * 11 + r.n / 10) % @tasks
        JOIN rseed p ON p.n = (r.n * 7 + r.n / 10) % @reports
        JOIN lseed l ON l.n = (r.n * 7 + r.n / 10) % @letters
        JOIN dseed d ON d.n = (r.n * 7 + r.n / 10) % @documents;

        INSERT INTO lawms.routing_sends (id, subject_kind, subject_id, work_item_id, purpose, from_user_id, recipient_count, created_at_utc)
        SELECT send, kind, subject, item, purpose, sender, 1, created FROM qseed;

        INSERT INTO lawms.routings (id, reference, reference_year, reference_number, send_id, subject_kind, subject_id, work_item_id, purpose, from_user_id,
            to_user_id, instructions, priority, due_date, requires_ack, status, return_reason, cancel_reason, cancel_cause, created_at_utc, finished_at_utc, finished_by_id)
        SELECT id, 'RT-' || y || '-' || lpad(num::text, 5, '0'), y, num, send, kind, subject, item, purpose, sender, recipient,
               'Seeded instructions ' || n, (ARRAY['low','medium','high','urgent'])[1 + n % 4],
               CASE WHEN purpose <> 'information' AND n % 3 > 0 THEN created::date + 10 END, purpose <> 'information', status,
               CASE WHEN status = 'returned' THEN 'Not for me' END, CASE WHEN status = 'cancelled' THEN 'Not needed' END, CASE WHEN status = 'cancelled' THEN 'sender' END,
               created, CASE WHEN status NOT IN ('received','in_action') THEN created + interval '30 minutes' END,
               CASE WHEN status NOT IN ('received','in_action') THEN recipient END
        FROM qseed;

        INSERT INTO lawms.routing_counters (year, last_value)
        SELECT y, max(num) FROM qseed GROUP BY y
        ON CONFLICT (year) DO UPDATE SET last_value = GREATEST(lawms.routing_counters.last_value, EXCLUDED.last_value);

        ANALYZE lawms.routings; ANALYZE lawms.routing_sends;
        """;
}
