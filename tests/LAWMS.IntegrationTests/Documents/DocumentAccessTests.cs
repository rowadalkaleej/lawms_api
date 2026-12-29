using System.Net;
using System.Text.Json;
using Application.Abstractions.Pagination;
using Application.DTOs.Documents;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Enums;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Documents;

/// <summary>
/// Feature 11 phase 3: who can open a document (03-design §4, 09 §2–§5) on every read path, who may name people and change the level,
/// and what is recorded.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DocumentAccessTests(LawmsApiFactory factory) : DocumentTestBase(factory)
{
    private const string SectionOf = "section";

    private static string Section(string kind, Guid id) => kind switch
    {
        "work_item" => $"/api/work-items/{id}/documents", "task" => $"/api/tasks/{id}/documents", "report" => $"/api/reports/{id}/documents",
        _ => $"/api/correspondence/{id}/documents",
    };

    /// <summary>Asks every read path. <paramref name="expected"/>: 200, 404 (hidden) or 403 (no permission and not assigned, or denied).</summary>
    private async Task CheckAsync(string label, Person who, Doc doc, HttpStatusCode expected, bool holdsRead, (string Kind, Guid Id)? record)
    {
        foreach (var url in new[] { $"/api/documents/{doc.Reference}", DocUrl(doc.Id, "activity"), DocUrl(doc.Id, "versions/1/content"), DocUrl(doc.Id, "versions/1/content?disposition=inline") })
            (await StatusAsync(url, who)).Should().Be(expected, $"{label}: {url}");
        if (!holdsRead)
        {
            foreach (var url in new[] { "/api/documents", $"/api/documents?q={doc.Reference}", "/api/documents/counts", "/api/documents/meta" })
                (await StatusAsync(url, who)).Should().Be(HttpStatusCode.Forbidden, $"{label}: {url}");
        }
        else
        {
            var seen = expected == HttpStatusCode.OK ? 1 : 0;
            var search = await DocsAsync(who, $"q={doc.Reference}");
            (search.Items.Count, search.TotalCount).Should().Be((seen, seen), $"{label}: search");
            (await DocsAsync(who, "pageSize=100&sort=reference")).Items.Count(d => d.Id == doc.Id).Should().Be(seen, $"{label}: list");
        }
        if (record is not { } r) return;
        var section = await SendAsync(HttpMethod.Get, Section(r.Kind, r.Id), who);
        var text = await section.Content.ReadAsStringAsync();
        if (section.IsSuccessStatusCode) text.Contains(doc.Reference).Should().Be(expected == HttpStatusCode.OK, $"{label}: {SectionOf}");
        else text.Should().NotContain(doc.Reference, $"{label}: {SectionOf}");
    }

    // ── the table of 03 §4 ──

    // columns: internal · internal on a record that became restricted · restricted for the record's people · restricted for named people only
    private static readonly Dictionary<string, string> Table = new()
    {
        ["on the record"] = "yes yes yes 404",
        ["named"] = "yes yes yes yes",
        ["role only"] = "yes 404 404 404",
        ["every permission except full access"] = "yes 404 404 404",
        ["department manager"] = "yes yes yes yes",
        ["on the record, without the permission"] = "yes yes yes 403",
        ["named, without the permission"] = "yes yes yes yes",
        ["neither, without the permission"] = "403 403 403 403",
        ["on the record and named, denied"] = "403 403 403 403",
        ["department manager, denied"] = "403 403 403 403",
        ["documents.read without the record's module"] = "404 404 404 404",
    };

    [Theory]
    [InlineData("work_item")]
    [InlineData("task")]
    [InlineData("report")]
    [InlineData("correspondence")]
    public async Task Who_opens_a_document_on_a_record(string kind)
    {
        var owner = await PersonAsync(Leader);
        var module = DocumentPolicyPermission(kind);
        var actors = new Dictionary<string, Person>
        {
            ["on the record"] = await PersonAsync(Everyone),
            ["named"] = await PersonAsync(Everyone),
            ["role only"] = await PersonAsync(Everyone),
            ["every permission except full access"] = await PersonAsync(AllButFullAccess),
            ["department manager"] = await DepartmentManagerAsync(),
            ["on the record, without the permission"] = await PersonAsync(P.Inbox.Read),
            ["named, without the permission"] = await PersonAsync(P.Inbox.Read),
            ["neither, without the permission"] = await PersonAsync(P.Inbox.Read, module),
            ["on the record and named, denied"] = await PersonAsync(Everyone),
            ["department manager, denied"] = await DepartmentManagerAsync(),
            ["documents.read without the record's module"] = await PersonAsync([.. Everyone.Where(p => p != module)]),
        };
        Guid[] onRecord = [.. actors.Where(a => a.Key.StartsWith("on the record", StringComparison.Ordinal)).Select(a => a.Value.Id)];
        Guid[] named = [.. actors.Where(a => a.Key.StartsWith("named", StringComparison.Ordinal) || a.Key.Contains("and named")).Select(a => a.Value.Id)];

        var record = await RecordAsync(kind, owner, onRecord, actors);
        var raised = kind == "correspondence" ? ((string, Guid)?)null : await RecordAsync(kind, owner, onRecord, actors);
        var category = await CategoryAsync();
        var docs = new Doc?[4];
        if (raised is { } r)   // a document on a letter is always restricted
        {
            docs[0] = await AddAsync(owner, Draft(category, link: record, people: named));
            docs[1] = await AddAsync(owner, Draft(category, link: r, people: named));
            await RaiseAsync(kind, r.Item2);
        }
        docs[2] = await AddAsync(owner, Draft(category, level: Restricted, audience: ForRecord, link: record, people: named));
        docs[3] = await AddAsync(owner, Draft(category, level: Restricted, audience: ForNamed, link: record, people: named));
        foreach (var label in actors.Keys.Where(k => k.EndsWith("denied", StringComparison.Ordinal)).ToList())
            actors[label] = await DenyAsync(actors[label], P.Documents.Read);

        foreach (var (label, cells) in Table)
        {
            var who = actors[label];
            var holdsRead = !label.Contains("without the permission") && !label.EndsWith("denied", StringComparison.Ordinal);
            var expected = cells.Split(' ');
            for (var i = 0; i < docs.Length; i++)
                if (docs[i] is { } doc)
                    await CheckAsync($"{kind} {i}: {label}", who, doc, expected[i] switch { "yes" => HttpStatusCode.OK, "404" => HttpStatusCode.NotFound, _ => HttpStatusCode.Forbidden },
                        holdsRead, i == 1 ? raised : record);
        }
    }

    private static string DocumentPolicyPermission(string kind) => global::Domain.Services.DocumentPolicy.ReadPermission(kind);

    private async Task<(string Kind, Guid Id)> RecordAsync(string kind, Person owner, Guid[] people, Dictionary<string, Person> actors)
    {
        if (kind == "correspondence")
        {
            var letter = await RegisterAsync(owner, Incoming(await TodayAsync(owner)));
            foreach (var id in people) await ForwardAsync(owner, letter.Id, actors.Values.Single(a => a.Id == id), RoutingPurposes.Information);
            return (kind, letter.Id);
        }
        // An internal record takes only people who may read its module; someone can lose that permission later, so the rows are written directly.
        if (kind == "report")
        {
            var report = await ReportAsync(owner);
            await PutOnReportAsync(report.Id, owner, people);
            return (kind, report.Id);
        }
        var item = await WorkItemAsync(owner);
        await PutOnItemAsync(item.Id, owner, people);
        return kind == "task" ? (kind, (await TaskAsync(owner, item.Id)).Id) : (kind, item.Id);
    }

    private Task PutOnItemAsync(Guid item, Person by, params Guid[] people) => Data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
        $"INSERT INTO lawms.work_item_people (work_item_id, user_id, role, added_by_id, added_at_utc) SELECT {item}, u, 'viewer', {by.Id}, now() FROM unnest({people}) u"));

    private Task PutOnReportAsync(Guid report, Person by, params Guid[] people) => Data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
        $"INSERT INTO lawms.report_people (report_id, user_id, role, added_by_id, added_at_utc) SELECT {report}, u, 'reader', {by.Id}, now() FROM unnest({people}) u"));

    /// <summary>The record becomes restricted after the document was added (A2: its level is asked live).</summary>
    private Task RaiseAsync(string kind, Guid id) => Data.ExecuteAsync(db => kind switch
    {
        "report" => db.Database.ExecuteSqlAsync($"UPDATE lawms.reports SET level = 'restricted', effective_level = 'restricted' WHERE id = {id}"),
        "task" => db.Database.ExecuteSqlAsync($"UPDATE lawms.work_items SET confidentiality = 'restricted' WHERE id = (SELECT work_item_id FROM lawms.tasks WHERE id = {id})"),
        _ => db.Database.ExecuteSqlAsync($"UPDATE lawms.work_items SET confidentiality = 'restricted' WHERE id = {id}"),
    });

    [Fact]
    public async Task Who_opens_a_document_without_a_record()
    {
        var owner = await PersonAsync(Employee);
        var named = await PersonAsync(P.Inbox.Read);
        var category = await CategoryAsync();
        var open = await AddAsync(owner, Draft(category));
        var closed = await AddAsync(owner, Draft(category, level: Restricted, audience: ForNamed, people: [named.Id]));
        var alone = await AddAsync(owner, Draft(category, level: Restricted, audience: ForNamed, onlyMe: true));
        var (manager, supervisor, reader, nobody) = (await DepartmentManagerAsync(), await PersonAsync(AllButFullAccess), await PersonAsync(P.Documents.Read), await PersonAsync(P.Inbox.Read));
        const HttpStatusCode ok = HttpStatusCode.OK, hidden = HttpStatusCode.NotFound, no = HttpStatusCode.Forbidden;
        foreach (var (label, who, holds, cells) in new (string, Person, bool, HttpStatusCode[])[]
                 {
                     ("owner", owner, true, [ok, ok, ok]), ("named", named, false, [no, ok, no]), ("manager", manager, true, [ok, ok, ok]),
                     ("supervisor", supervisor, true, [ok, hidden, hidden]), ("reader", reader, true, [ok, hidden, hidden]), ("nobody", nobody, false, [no, no, no]),
                 })
            foreach (var (doc, expected) in new[] { open, closed, alone }.Zip(cells))
                await CheckAsync(label, who, doc, expected, holds, null);
    }

    [Fact]
    public async Task A_report_stricter_than_its_work_item_hides_its_documents_on_the_item_too()
    {
        var owner = await PersonAsync(Employee);
        var reader = await PersonAsync(Everyone);
        var onReport = await PersonAsync(Everyone);
        var item = await WorkItemAsync(owner);
        var report = await ReportAsync(owner, Restricted, item.Id, [onReport.Id]);
        var doc = await AddAsync(owner, Draft(await CategoryAsync(), level: Restricted, audience: ForRecord, link: ("report", report.Id)));
        (await OkAsync<List<DocumentListItem>>(HttpMethod.Get, Section("work_item", item.Id), reader)).Should().BeEmpty();
        (await OkAsync<List<DocumentListItem>>(HttpMethod.Get, Section("work_item", item.Id), onReport)).Should().ContainSingle(d => d.Id == doc.Id);
        (await StatusAsync(Section("report", report.Id), reader)).Should().Be(HttpStatusCode.NotFound);
        var before = await OkAsync<DocumentCounts>(HttpMethod.Get, "/api/documents/counts", reader);
        await AddAsync(owner, Draft(await CategoryAsync(), level: Restricted, audience: ForRecord, link: ("report", report.Id)));
        (await OkAsync<DocumentCounts>(HttpMethod.Get, "/api/documents/counts", reader)).Should().Be(before, "not even a count");
    }

    // ── the gate of 09 §5 ──

    [Fact]
    public async Task An_assigned_person_without_the_permission_opens_that_one_document_and_changes_nothing()
    {
        var owner = await PersonAsync(Leader);
        var guest = await PersonAsync(P.Inbox.Read);
        var item = await WorkItemAsync(owner, Restricted);
        var doc = await AddAsync(owner, Draft(await CategoryAsync(), level: Restricted, audience: ForNamed, link: ("work_item", item.Id), people: [guest.Id]));
        var other = await AddAsync(owner, Draft(await CategoryAsync(), level: Restricted, audience: ForNamed, onlyMe: true));

        var d = await DocAsync(doc, guest);
        d.AllowedActions.Should().BeSubsetOf([DocumentActions.Send], "reading, and sending for information");
        d.Versions.Should().OnlyContain(v => v.CanDownload && !v.CanApprove && !v.CanWithdraw);
        d.Link!.Hidden.Should().BeTrue();
        foreach (var missing in new[] { other.Reference, "DOC-1999-0001" })
        {
            var response = await SendAsync(HttpMethod.Get, $"/api/documents/{missing}", guest);
            (response.StatusCode, await response.ErrorCodeAsync()).Should().Be((HttpStatusCode.Forbidden, "Permission.Missing"));
        }
        foreach (var id in new[] { other.Id, Guid.NewGuid() })
            foreach (var action in new[] { "activity", "versions/1/content" })
                (await StatusAsync(DocUrl(id, action), guest)).Should().Be(HttpStatusCode.Forbidden);

        foreach (var (method, action, body) in Writes(await CategoryAsync(), item.Id, d.Version))
            (await SendAsync(method, DocUrl(doc.Id, action), guest, body)).StatusCode.Should().Be(HttpStatusCode.Forbidden, action);
        (await PostVersionAsync(guest, doc.Id, 1)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await StatusAsync("/api/documents/people", guest)).Should().Be(HttpStatusCode.Forbidden);

        // hidden and missing give the same answer to someone who holds the permission (DR7), also on writes
        var outsider = await PersonAsync(AllButFullAccess);
        foreach (var (method, action, body) in Writes(await CategoryAsync(), item.Id, d.Version))
        {
            var hidden = await SendAsync(method, DocUrl(doc.Id, action), outsider, body);
            var missing = await SendAsync(method, DocUrl(Guid.NewGuid(), action), outsider, body);
            (hidden.StatusCode, await hidden.ErrorCodeAsync()).Should().Be((HttpStatusCode.NotFound, "Document.NotFound"), action);
            (missing.StatusCode, await missing.ErrorCodeAsync()).Should().Be((HttpStatusCode.NotFound, "Document.NotFound"), action);
        }
        await ShouldFailAsync(await PostVersionAsync(outsider, doc.Id, 1), "Document.NotFound", HttpStatusCode.NotFound);
    }

    private static IEnumerable<(HttpMethod, string, object)> Writes(Guid category, Guid item, uint v) =>
    [
        (HttpMethod.Put, "", new UpdateDocumentRequest("Another title", category, null, v)), (HttpMethod.Post, "link", new LinkDocumentRequest("work_item", item, v)),
        (HttpMethod.Put, "people", new SetDocumentPeopleRequest(ForNamed, [], null, v)), (HttpMethod.Put, "confidentiality", new ChangeDocumentLevelRequest(Internal, v, Reason: "No secret")),
        (HttpMethod.Post, "versions/1/approve", new DocumentVersionBody(v)), (HttpMethod.Post, "versions/1/unapprove", new DocumentReasonRequest("Mistake", v)),
        (HttpMethod.Post, "versions/1/withdraw", new DocumentReasonRequest("Wrong file", v)),
    ];

    [Fact]
    public async Task Every_opening_of_a_restricted_document_is_recorded_and_full_access_is_marked()
    {
        var owner = await PersonAsync(Employee);
        var manager = await DepartmentManagerAsync();
        var category = await CategoryAsync();
        var item = await WorkItemAsync(owner, Restricted);
        var doc = await AddAsync(owner, Draft(category, "Very private title", Restricted, ForRecord, ("work_item", item.Id)), "very private.pdf");
        var open = await AddAsync(owner, Draft(category));

        foreach (var who in new[] { owner, manager })
        {
            await DocAsync(doc, who);
            await DocAsync(doc, who);
            (await StatusAsync(DocUrl(doc.Id, "versions/1/content"), who)).Should().Be(HttpStatusCode.OK);
            await DocAsync(open, who);
            (await StatusAsync(DocUrl(open.Id, "versions/1/content"), who)).Should().Be(HttpStatusCode.OK);
        }
        foreach (var (action, times) in new[] { (AuditAction.DocumentViewed, 2), (AuditAction.DocumentFileOpened, 1) })
        {
            var logs = await AuditsAsync(doc.Id, action);
            logs.Where(a => a.UserId == owner.Id).Should().HaveCount(times).And.OnlyContain(a => !a.Description!.Contains("full access") && a.NewValues!.Contains("\"fullAccess\": false"));
            logs.Where(a => a.UserId == manager.Id).Should().HaveCount(times).And.OnlyContain(a => a.Description!.Contains("with full access") && a.NewValues!.Contains("\"fullAccess\": true"));
            (await AuditsAsync(open.Id, action)).Should().BeEmpty();
        }
        (await AuditsAsync(doc.Id)).Should().OnlyContain(a => !(a.Description + a.NewValues + a.OldValues).Contains("rivate"), "the reference, never the title or the file name");

        // the manager who is assigned opens it like everyone else
        await DoAsync(doc, "people", owner, v => new SetDocumentPeopleRequest(ForRecord, [owner.Id, manager.Id], null, v), HttpMethod.Put);
        await DocAsync(doc, manager);
        (await AuditsAsync(doc.Id, AuditAction.DocumentViewed)).Last(a => a.UserId == manager.Id).Description.Should().NotContain("full access");
    }

    // ── people (03-design §4) ──

    [Fact]
    public async Task People_are_named_and_removed_and_told_with_the_reference_only()
    {
        var owner = await PersonAsync(Employee);
        var (first, second) = (await PersonAsync(P.Inbox.Read), await PersonAsync(Everyone));
        var doc = await AddAsync(owner, Draft(await CategoryAsync(), "Very private title", Restricted, ForNamed, people: [first.Id]));
        (await StatusAsync($"/api/documents/{doc.Reference}", first)).Should().Be(HttpStatusCode.OK);
        (await StatusAsync($"/api/documents/{doc.Reference}", second)).Should().Be(HttpStatusCode.NotFound);

        var version = await DocVersionAsync(doc.Id);
        var saved = await DoAsync(doc, "people", owner, v => new SetDocumentPeopleRequest(ForNamed, [owner.Id, second.Id], null, v), HttpMethod.Put);
        saved.Version.Should().NotBe(version, "only people changed, and the row version still moves (OD19)");
        await FailAsync("Document.Concurrency", HttpMethod.Put, DocUrl(doc.Id, "people"), owner, new SetDocumentPeopleRequest(ForNamed, [owner.Id], null, version), HttpStatusCode.Conflict);
        (await StatusAsync($"/api/documents/{doc.Reference}", first)).Should().Be(HttpStatusCode.Forbidden, "access ends at once");
        (await DocAsync(doc, second)).People.Select(p => p.Id).Should().BeEquivalentTo([owner.Id, second.Id]);

        var notices = await NoticesAsync(doc.Id, NotificationTypes.DocumentPersonAdded);
        notices.Select(n => n.RecipientUserId).Should().NotContain(owner.Id).And.Contain(second.Id);
        notices.Should().OnlyContain(n => n.Title.Contains(doc.Reference) && !(n.Title + n.Body).Contains("private title"));
        (await Data.QueryAsync(db => db.NotificationEvents.AsNoTracking().Select(e => e.Payload).ToListAsync())).Where(p => p.Contains(doc.Id.ToString()))
            .Should().NotBeEmpty().And.OnlyContain(p => !p.Contains("private title"));
        var log = (await AuditsAsync(doc.Id, AuditAction.DocumentPeopleChanged)).Should().ContainSingle().Subject;
        log.NewValues.Should().Contain(first.Id.ToString()).And.Contain(second.Id.ToString());
        (await DocActivityAsync(doc.Id)).Should().Equal(DocumentActivityKinds.Added, DocumentActivityKinds.PeopleChanged);

        // a named person changes nothing, a leader who can't see it finds nothing, a leader who is named may
        await RefusedAsync("Document.NotAllowed", doc, "people", second, v => new SetDocumentPeopleRequest(ForNamed, [second.Id], null, v), HttpStatusCode.Forbidden, HttpMethod.Put);
        var leader = await PersonAsync(Leader);
        await RefusedAsync("Document.NotFound", doc, "people", leader, v => new SetDocumentPeopleRequest(ForNamed, [leader.Id], null, v), HttpStatusCode.NotFound, HttpMethod.Put);
        await DoAsync(doc, "people", owner, v => new SetDocumentPeopleRequest(ForNamed, [owner.Id, leader.Id], null, v), HttpMethod.Put);
        await DoAsync(doc, "people", leader, v => new SetDocumentPeopleRequest(ForNamed, [owner.Id, leader.Id, first.Id], null, v), HttpMethod.Put);

        // the person who added it: only the department manager, with a reason; and never nobody
        await RefusedAsync("Document.NotAllowed", doc, "people", leader, v => new SetDocumentPeopleRequest(ForNamed, [leader.Id], "They moved", v), HttpStatusCode.Forbidden, HttpMethod.Put);
        await RefusedAsync("Document.NotAllowed", doc, "people", owner, v => new SetDocumentPeopleRequest(ForNamed, [], null, v), HttpStatusCode.Forbidden, HttpMethod.Put);
        var manager = await DepartmentManagerAsync();
        await RefusedAsync("Document.ReasonRequired", doc, "people", manager, v => new SetDocumentPeopleRequest(ForNamed, [leader.Id], null, v), HttpStatusCode.BadRequest, HttpMethod.Put);
        await RefusedAsync("Document.LastPerson", doc, "people", manager, v => new SetDocumentPeopleRequest(ForNamed, [], "They moved", v), HttpStatusCode.Conflict, HttpMethod.Put);
        await DoAsync(doc, "people", manager, v => new SetDocumentPeopleRequest(ForNamed, [leader.Id], "They moved", v), HttpMethod.Put);
        (await StatusAsync($"/api/documents/{doc.Reference}", owner)).Should().Be(HttpStatusCode.NotFound);
        await Data.ExecuteAsync(db => db.Users.Where(u => u.Id == second.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
        await RefusedAsync("Document.PersonNotAllowed", doc, "people", leader, v => new SetDocumentPeopleRequest(ForNamed, [leader.Id, second.Id], null, v), HttpStatusCode.BadRequest, HttpMethod.Put);
        await RefusedAsync("Document.PeopleRequired", doc, "people", leader, v => new SetDocumentPeopleRequest(ForRecord, [leader.Id], null, v), HttpStatusCode.BadRequest, HttpMethod.Put);
    }

    /// <summary>Whoever added a document changes its people without <c>documents.create</c>, so the picker opens for that document only.</summary>
    [Fact]
    public async Task The_picker_opens_for_a_document_whose_people_the_person_may_change()
    {
        var owner = await PersonAsync(Employee);
        var category = await CategoryAsync();
        var item = await WorkItemAsync(owner);
        var mine = await AddAsync(owner, Draft(category, level: Restricted, audience: ForNamed, onlyMe: true));
        var archived = await AddAsync(owner, Draft(category, link: ("work_item", item.Id)));
        await ArchiveRecordAsync("work_item", item.Id, owner.Id);
        var colleague = await PersonAsync(Employee);
        var readable = await AddAsync(colleague);   // the owner sees it and may not change it
        var hidden = await AddAsync(colleague, Draft(category, level: Restricted, audience: ForNamed, onlyMe: true));
        owner = await DenyAsync(owner, P.Documents.Create);

        Task<HttpResponseMessage> Pick(Person who, string query) => SendAsync(HttpMethod.Get, "/api/documents/people" + query, who);
        var options = await OkAsync<DocumentPeopleOptions>(HttpMethod.Get, $"/api/documents/people?documentId={mine.Id}", owner);
        options.People.Should().NotBeEmpty();
        await DoAsync(mine, "people", owner, v => new SetDocumentPeopleRequest(ForNamed, [owner.Id, colleague.Id], null, v), HttpMethod.Put);

        var answers = new List<string>();
        foreach (var query in new[] { "", $"?documentId={readable.Id}", $"?documentId={hidden.Id}", $"?documentId={archived.Id}", $"?documentId={Guid.NewGuid()}", "?documentId=x" })
        {
            var response = await Pick(owner, query);
            (response.StatusCode, await response.ErrorCodeAsync()).Should().Be((HttpStatusCode.Forbidden, "Permission.Missing"), query);
            var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            answers.Add(string.Join('|', body.EnumerateObject().Where(p => p.Name != "traceId").Select(p => $"{p.Name}={p.Value}")));
        }
        answers.Distinct().Should().ContainSingle("the answer doesn't say whether the document exists");

        // being named on it is not enough, and a denial of documents wins
        (await Pick(await PersonAsync(Everyone), $"?documentId={mine.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var named = await DenyAsync(colleague, P.Documents.Create);
        (await StatusAsync($"/api/documents/{mine.Reference}", named)).Should().Be(HttpStatusCode.OK);
        (await Pick(named, $"?documentId={mine.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Pick(await DenyAsync(owner, P.Documents.Read), $"?documentId={mine.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // with the permission nothing changes, whatever the document
        (await Pick(await PersonAsync(Employee), $"?documentId={hidden.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_denied_person_can_not_be_named_and_the_picker_only_says_that()
    {
        var owner = await PersonAsync(Employee);
        var onRecord = await PersonAsync(P.Inbox.Read);
        var denied = await DenyAsync(await PersonAsync(Everyone), P.Documents.Read);
        var item = await WorkItemAsync(owner, Restricted, viewers: [onRecord.Id, denied.Id]);
        var tag = "Pick" + string.Concat(Guid.NewGuid().ToString("N")[..8].Select(c => (char)('a' + c % 26)));
        await Data.ExecuteAsync(db => db.Users.Where(u => u.Id == owner.Id || u.Id == onRecord.Id || u.Id == denied.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.LastNameEn, tag)));

        var response = await SendAsync(HttpMethod.Get, $"/api/documents/people?q={tag}&linkKind=work_item&linkId={item.Id}", owner);
        var raw = await response.Content.ReadAsStringAsync();
        var options = JsonSerializer.Deserialize<DocumentPeopleOptions>(raw, AuthApi.Json)!;
        options.People.Select(p => (p.User.Id, p.CanBeNamed, p.OnRecord)).Should()
            .BeEquivalentTo([(owner.Id, true, true), (onRecord.Id, true, true), (denied.Id, false, false)]);
        options.RecordPeople.Should().Be(2);
        raw.Should().NotContainAny("denied", "denial", "reason");
        (await OkAsync<DocumentPeopleOptions>(HttpMethod.Get, $"/api/documents/people?q={tag}", owner)).RecordPeople.Should().BeNull();
        await FailAsync("Document.LinkInvalid", HttpMethod.Get, $"/api/documents/people?linkKind=work_item&linkId={item.Id}", await PersonAsync(Employee), status: HttpStatusCode.BadRequest);

        await ShouldFailAsync(await PostDocumentAsync(owner, Draft(await CategoryAsync(), level: Restricted, audience: ForNamed, people: [denied.Id])), "Document.PersonNotAllowed", HttpStatusCode.BadRequest);
        var doc = await AddAsync(owner, Draft(await CategoryAsync(), level: Restricted, audience: ForRecord, link: ("work_item", item.Id)));
        await RefusedAsync("Document.PersonNotAllowed", doc, "people", owner, v => new SetDocumentPeopleRequest(ForRecord, [owner.Id, denied.Id], null, v), HttpStatusCode.BadRequest, HttpMethod.Put);
        (await StatusAsync($"/api/documents/{doc.Reference}", denied)).Should().Be(HttpStatusCode.Forbidden);
        (await StatusAsync($"/api/documents/{doc.Reference}", onRecord)).Should().Be(HttpStatusCode.OK);
    }

    // ── level ──

    [Fact]
    public async Task Raising_asks_for_the_people_and_lowering_needs_a_reason_and_an_internal_record()
    {
        var owner = await PersonAsync(Employee);
        var member = await PersonAsync(Everyone);
        var reader = await PersonAsync(Everyone);
        var item = await WorkItemAsync(owner, members: [member.Id]);
        var doc = await AddAsync(owner, ("work_item", item.Id));
        var url = "confidentiality";
        await RefusedAsync("Document.NotAllowed", doc, url, member, v => new ChangeDocumentLevelRequest(Restricted, v, ForRecord), HttpStatusCode.Forbidden, HttpMethod.Put);
        await RefusedAsync("Document.LevelRequired", doc, url, owner, v => new ChangeDocumentLevelRequest(null, v), HttpStatusCode.BadRequest, HttpMethod.Put);
        await RefusedAsync("Document.PeopleRequired", doc, url, owner, v => new ChangeDocumentLevelRequest(Restricted, v), HttpStatusCode.BadRequest, HttpMethod.Put);
        await RefusedAsync("Document.PeopleRequired", doc, url, owner, v => new ChangeDocumentLevelRequest(Restricted, v, ForNamed), HttpStatusCode.BadRequest, HttpMethod.Put);
        await RefusedAsync("Document.LevelRequired", doc, "people", owner, v => new SetDocumentPeopleRequest(ForNamed, [owner.Id], null, v), HttpStatusCode.BadRequest, HttpMethod.Put);

        await DoAsync(doc, url, owner, v => new ChangeDocumentLevelRequest(Restricted, v, ForRecord), HttpMethod.Put);
        (await StatusAsync($"/api/documents/{doc.Reference}", reader)).Should().Be(HttpStatusCode.NotFound);
        (await StatusAsync($"/api/documents/{doc.Reference}", member)).Should().Be(HttpStatusCode.OK);
        await DoAsync(doc, "people", owner, v => new SetDocumentPeopleRequest(ForNamed, [owner.Id, reader.Id], null, v), HttpMethod.Put);
        (await StatusAsync($"/api/documents/{doc.Reference}", member)).Should().Be(HttpStatusCode.NotFound);
        (await StatusAsync($"/api/documents/{doc.Reference}", reader)).Should().Be(HttpStatusCode.OK);

        await RefusedAsync("Document.ReasonRequired", doc, url, owner, v => new ChangeDocumentLevelRequest(Internal, v), HttpStatusCode.BadRequest, HttpMethod.Put);
        await DoAsync(doc, url, owner, v => new ChangeDocumentLevelRequest(Internal, v, Reason: "Published"), HttpMethod.Put);
        var d = await DocAsync(doc, member);
        (d.Confidentiality, d.Audience).Should().Be((Internal, ForRecord));
        (await AuditsAsync(doc.Id, AuditAction.DocumentLevelLowered)).Should().ContainSingle();
        (await AuditsAsync(doc.Id, AuditAction.DocumentLevelRaised)).Should().ContainSingle();
        (await DocActivityAsync(doc.Id)).Where(k => k == DocumentActivityKinds.LevelChanged).Should().HaveCount(2);

        // never less strict than the record; and lowering the record leaves a restricted document restricted
        await DoAsync(doc, url, owner, v => new ChangeDocumentLevelRequest(Restricted, v, ForNamed, OnlyMe: true, People: [owner.Id]), HttpMethod.Put);
        (await DocAsync(doc, owner)).AllowedActions.Should().Contain(DocumentActions.ChangeLevel);
        await RaiseAsync("work_item", item.Id);
        (await DocAsync(doc, owner)).AllowedActions.Should().NotContain(DocumentActions.ChangeLevel).And.Contain(DocumentActions.ChangePeople);   // no level left to go to
        await RefusedAsync("Document.LevelBelowRecord", doc, url, owner, v => new ChangeDocumentLevelRequest(Internal, v, Reason: "Published"), HttpStatusCode.BadRequest, HttpMethod.Put);
        await ShouldFailAsync(await PostDocumentAsync(owner, Draft(await CategoryAsync(), link: ("work_item", item.Id))), "Document.LevelBelowRecord", HttpStatusCode.BadRequest);
        await Data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.work_items SET confidentiality = 'internal' WHERE id = {item.Id}"));
        (await StatusAsync($"/api/documents/{doc.Reference}", member)).Should().Be(HttpStatusCode.NotFound);
        (await DocAsync(doc, owner)).AllowedActions.Should().Contain(DocumentActions.ChangeLevel);
        await DoAsync(doc, url, owner, v => new ChangeDocumentLevelRequest(Internal, v, Reason: "Published"), HttpMethod.Put);
        (await StatusAsync($"/api/documents/{doc.Reference}", member)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_page_of_an_internal_record_says_nothing_about_a_restricted_document()
    {
        var owner = await PersonAsync(Employee);
        var reader = await PersonAsync(Everyone);
        var item = await WorkItemAsync(owner);
        var closed = await AddAsync(owner, Draft(await CategoryAsync(), level: Restricted, audience: ForRecord, link: ("work_item", item.Id)));
        var open = await AddAsync(owner, ("work_item", item.Id));
        var history = await (await SendAsync(HttpMethod.Get, $"/api/work-items/{item.Id}/activity", reader)).Content.ReadAsStringAsync();
        history.Should().Contain(open.Reference).And.NotContain(closed.Reference);
    }

    [Fact]
    public async Task A_notice_reaches_only_people_who_can_still_open_the_document()
    {
        var owner = await PersonAsync(Leader);
        var member = await PersonAsync(Employee);
        var item = await WorkItemAsync(owner, members: [member.Id]);
        var doc = await AddAsync(member, ("work_item", item.Id));
        await DenyAsync(member, P.Documents.Read);
        await AddVersionAsync(owner, doc.Id, 1);
        (await NoticesAsync(doc.Id, NotificationTypes.DocumentVersionAdded)).Should().BeEmpty();
    }

    /// <summary>The query filter and <c>WhoCanSeeAsync</c> are the same rule, once for the viewer and once for others.</summary>
    [Fact]
    public async Task Who_can_see_answers_like_the_query()
    {
        var owner = await PersonAsync(Leader);
        var (on, named, reader, guest) = (await PersonAsync(P.Inbox.Read), await PersonAsync(P.Inbox.Read), await PersonAsync(Everyone), await PersonAsync(P.Inbox.Read));
        var manager = await DepartmentManagerAsync();
        var denied = await PersonAsync(Everyone);
        var item = await WorkItemAsync(owner);
        await PutOnItemAsync(item.Id, owner, on.Id, denied.Id);
        var strict = await WorkItemAsync(owner, Restricted, viewers: [on.Id, denied.Id]);
        denied = await DenyAsync(denied, P.Documents.Read);
        var task = await TaskAsync(owner, strict.Id);
        var report = await ReportAsync(owner, Restricted, item.Id, [on.Id]);
        var letter = await RegisterAsync(owner, Incoming(await TodayAsync(owner), workItem: item.Id));
        await ForwardAsync(owner, letter.Id, on, RoutingPurposes.Information);
        var category = await CategoryAsync();
        Guid[] people = [named.Id];
        foreach (var draft in new[]
                 {
                     Draft(category, people: people), Draft(category, link: ("work_item", item.Id), people: people), Draft(category, level: Restricted, audience: ForNamed, people: people),
                     Draft(category, level: Restricted, audience: ForRecord, link: ("work_item", item.Id), people: people),
                     Draft(category, level: Restricted, audience: ForNamed, link: ("work_item", item.Id), people: people),
                     Draft(category, level: Restricted, audience: ForRecord, link: ("work_item", strict.Id), people: people),
                     Draft(category, level: Restricted, audience: ForRecord, link: ("task", task.Id), people: people),
                     Draft(category, level: Restricted, audience: ForRecord, link: ("report", report.Id), people: people),
                     Draft(category, level: Restricted, audience: ForRecord, link: ("correspondence", letter.Id), people: people),
                 })
        {
            var doc = await AddAsync(owner, draft);
            Person[] all = [owner, on, named, reader, guest, manager, denied];
            await using var scope = Factory.Services.CreateAsyncScope();
            var access = (Application.Interfaces.IDocumentAccess)scope.ServiceProvider.GetService(typeof(Application.Interfaces.IDocumentAccess))!;
            var seers = await access.WhoCanSeeAsync(doc.Id, all.Select(p => p.Id));
            foreach (var (who, n) in all.Select((p, n) => (p, n)))
                ((await StatusAsync($"/api/documents/{doc.Reference}", who)) == HttpStatusCode.OK).Should().Be(seers.Contains(who.Id), $"{draft.LinkKind} {draft.Confidentiality} {draft.Audience}, person {n}");
        }
    }

    // ── one active person remains, and "only me" includes me ──

    [Fact]
    public async Task One_active_person_remains_also_when_only_the_audience_or_the_level_changes()
    {
        var leaver = await PersonAsync(Employee);
        var leader = await PersonAsync(Leader);
        var item = await WorkItemAsync(leader, members: [leaver.Id]);
        var category = await CategoryAsync();
        var forRecord = await AddAsync(leaver, Draft(category, level: Restricted, audience: ForRecord, link: ("work_item", item.Id)));
        var open = await AddAsync(leaver, Draft(category, link: ("work_item", item.Id)));
        var alone = await AddAsync(leaver);
        await Data.ExecuteAsync(db => db.Users.Where(u => u.Id == leaver.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));

        await RefusedAsync("Document.LastPerson", forRecord, "people", leader, v => new SetDocumentPeopleRequest(ForNamed, [leaver.Id], null, v), HttpStatusCode.Conflict, HttpMethod.Put);
        (await DocAsync(forRecord, leader)).Audience.Should().Be(ForRecord);
        await RefusedAsync("Document.LastPerson", open, "confidentiality", leader, v => new ChangeDocumentLevelRequest(Restricted, v, ForNamed), HttpStatusCode.Conflict, HttpMethod.Put);
        var strict = await WorkItemAsync(leader, Restricted);
        await RefusedAsync("Document.LastPerson", alone, "link", leader, v => new LinkDocumentRequest("work_item", strict.Id, v, ForNamed), HttpStatusCode.Conflict);

        // the record's people count when the document is for them
        await DoAsync(open, "confidentiality", leader, v => new ChangeDocumentLevelRequest(Restricted, v, ForRecord), HttpMethod.Put);
        await DoAsync(forRecord, "people", leader, v => new SetDocumentPeopleRequest(ForNamed, [leaver.Id, leader.Id], null, v), HttpMethod.Put);
    }

    [Fact]
    public async Task A_document_nobody_active_is_on_can_be_made_internal_with_a_reason_alone()
    {
        // Owner's decision 2026-12-29: once internal, the people no longer decide who opens it, so nobody has to be named first.
        var leaver = await PersonAsync(Employee);
        var manager = await DepartmentManagerAsync();
        var doc = await AddAsync(leaver, Draft(await CategoryAsync(), level: Restricted, audience: ForNamed, onlyMe: true));
        await Data.ExecuteAsync(db => db.Users.Where(u => u.Id == leaver.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));

        await RefusedAsync("Document.ReasonRequired", doc, "confidentiality", manager, v => new ChangeDocumentLevelRequest(Internal, v), HttpStatusCode.BadRequest, HttpMethod.Put);
        await DoAsync(doc, "confidentiality", manager, v => new ChangeDocumentLevelRequest(Internal, v, Reason: "No longer sensitive"), HttpMethod.Put);

        var after = await DocAsync(doc, manager);
        after.OwnConfidentiality.Should().Be(Internal);
        after.People.Select(p => p.Id).Should().Equal(leaver.Id);
        (await AuditsAsync(doc.Id, AuditAction.DocumentLevelLowered)).Should().ContainSingle();
        // any reader opens it now
        (await DocAsync(doc, await PersonAsync(Employee))).Reference.Should().Be(after.Reference);
    }

    [Fact]
    public async Task Only_me_names_the_person_who_raises_the_document()
    {
        var owner = await PersonAsync(Employee);
        var leader = await PersonAsync(Leader);
        var doc = await AddAsync(owner);
        await DoAsync(doc, "confidentiality", leader, v => new ChangeDocumentLevelRequest(Restricted, v, ForNamed, OnlyMe: true), HttpMethod.Put);
        (await DocAsync(doc, leader)).People.Select(p => p.Id).Should().BeEquivalentTo([owner.Id, leader.Id]);

        // a link to a restricted record raises it too
        var strict = await WorkItemAsync(leader, Restricted);
        doc = await AddAsync(owner);
        await DoAsync(doc, "link", leader, v => new LinkDocumentRequest("work_item", strict.Id, v, ForNamed, OnlyMe: true));
        (await DocAsync(doc, leader)).People.Select(p => p.Id).Should().BeEquivalentTo([owner.Id, leader.Id]);
    }

    // ── "document added" on the page of a record ──

    private static string HistoryOf(string kind, Guid id) => Section(kind, id).Replace("/documents", "/activity");

    /// <summary>The page says the document was added, or nothing: not in a row and not in the count.</summary>
    private async Task PageSaysAsync(string kind, Guid record, Doc doc, Person who, bool shown, string label)
    {
        var url = HistoryOf(kind, record);
        var page = await OkAsync<PagedResult<ActivityItem>>(HttpMethod.Get, url + "?pageSize=100", who);
        page.Items.Count(a => a.Kind == "document_added" && a.Data.GetProperty("reference").GetString() == doc.Reference).Should().Be(shown ? 1 : 0, $"{kind}: {label}");
        page.TotalCount.Should().Be(page.Items.Count, $"{kind}: {label}, the total tells nothing more");
        var one = await OkAsync<PagedResult<ActivityItem>>(HttpMethod.Get, url + "?pageSize=1", who);
        (one.Items.Count, one.TotalCount).Should().Be((1, page.TotalCount), $"{kind}: {label}");
    }

    /// <summary>A record with one more person on it who is not its owner.</summary>
    private async Task<Guid> SharedRecordAsync(string kind, Person owner, Person other, string level)
    {
        switch (kind)
        {
            case "work_item": return (await WorkItemAsync(owner, level, viewers: [other.Id])).Id;
            case "task": return (await TaskAsync(owner, (await WorkItemAsync(owner, level, viewers: [other.Id])).Id)).Id;
            case "report": return (await ReportAsync(owner, level, readers: [other.Id])).Id;
            default:
                var letter = await RegisterAsync(owner, Incoming(await TodayAsync(owner)));
                await ForwardAsync(owner, letter.Id, other, RoutingPurposes.Information);
                return letter.Id;
        }
    }

    [Theory]
    [InlineData("work_item")]
    [InlineData("task")]
    [InlineData("report")]
    [InlineData("correspondence")]
    public async Task The_page_of_a_record_mentions_a_document_only_to_people_who_can_open_it_now(string kind)
    {
        var owner = await PersonAsync(Leader);
        var (other, reader) = (await PersonAsync(Everyone), await PersonAsync(Everyone));
        var category = await CategoryAsync();

        if (kind != "correspondence")
        {
            // (a) an internal document that was raised
            var open = await SharedRecordAsync(kind, owner, other, Internal);
            var raised = await AddAsync(owner, Draft(category, link: (kind, open)));
            await PageSaysAsync(kind, open, raised, reader, true, "internal");
            await DoAsync(raised, "confidentiality", owner, v => new ChangeDocumentLevelRequest(Restricted, v, ForNamed, OnlyMe: true), HttpMethod.Put);
            await PageSaysAsync(kind, open, raised, reader, false, "raised");
            await PageSaysAsync(kind, open, raised, other, false, "raised, on the record");
            await PageSaysAsync(kind, open, raised, owner, true, "raised, named");
        }

        // (c) no longer for the record's people
        var closed = await SharedRecordAsync(kind, owner, other, Restricted);
        var narrowed = await AddAsync(owner, Draft(category, level: Restricted, audience: ForRecord, link: (kind, closed)));
        await PageSaysAsync(kind, closed, narrowed, other, true, "for the record's people");
        await DoAsync(narrowed, "people", owner, v => new SetDocumentPeopleRequest(ForNamed, [owner.Id], null, v), HttpMethod.Put);
        await PageSaysAsync(kind, closed, narrowed, other, false, "for named people");
        await PageSaysAsync(kind, closed, narrowed, owner, true, "named");

        // (d) denied documents, but on the record
        var denied = await PersonAsync(Everyone);
        var shared = await SharedRecordAsync(kind, owner, denied, kind == "correspondence" ? Restricted : Internal);
        var doc = await AddAsync(owner, kind == "correspondence" ? Draft(category, level: Restricted, audience: ForRecord, link: (kind, shared)) : Draft(category, link: (kind, shared)));
        await PageSaysAsync(kind, shared, doc, denied, true, "before the denial");
        denied = await DenyAsync(denied, P.Documents.Read);
        await PageSaysAsync(kind, shared, doc, denied, false, "denied");
    }

    [Fact]
    public async Task A_lowered_work_item_does_not_reveal_its_restricted_documents()
    {
        var owner = await PersonAsync(Leader);
        var (member, reader) = (await PersonAsync(Everyone), await PersonAsync(Everyone));
        var item = await WorkItemAsync(owner, Restricted, members: [member.Id]);
        var doc = await AddAsync(owner, Draft(await CategoryAsync(), level: Restricted, audience: ForRecord, link: ("work_item", item.Id)));
        await OkAsync<VersionResponse>(HttpMethod.Put, $"/api/work-items/{item.Id}/confidentiality", owner, new ChangeConfidentialityRequest(Internal, "Published",
            await Data.QueryAsync(db => db.WorkItems.Where(w => w.Id == item.Id).Select(w => w.Version).SingleAsync())));
        await PageSaysAsync("work_item", item.Id, doc, reader, false, "a reader of the lowered item");
        await PageSaysAsync("work_item", item.Id, doc, member, true, "on the item");
    }
}
