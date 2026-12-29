using System.Net;
using System.Text.Json;
using Application.Abstractions.Pagination;
using Application.DTOs.Documents;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Documents;

/// <summary>Feature 11 phase 3: adding, finding, editing and linking documents (05-api, 03-design §2, §7, §11).</summary>
[Collection(ApiCollection.Name)]
public sealed class DocumentTests(LawmsApiFactory factory) : DocumentTestBase(factory)
{
    // ── add ──

    [Fact]
    public async Task A_document_is_added_with_its_file_and_read_back()
    {
        var who = await PersonAsync(Employee);
        var category = await CategoryAsync();
        var pdf = NewPdf();
        var response = await PostDocumentAsync(who, new CreateDocumentRequest("  Lease agreement, branch 2 ", category, " Signed copy ", Note: "First draft", Confidentiality: Internal), "lease.pdf", pdf);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var made = JsonSerializer.Deserialize<CreateDocumentResponse>(await response.Content.ReadAsStringAsync(), AuthApi.Json)!;
        made.Reference.Should().MatchRegex(@"^DOC-\d{4}-\d{4,}$");
        response.Headers.Location!.ToString().Should().Be($"/api/documents/{made.Reference}");

        var d = await DocAsync(new Doc(made.Id, made.Reference), who);
        (d.Title, d.Description, d.Category!.Id, d.Confidentiality, d.OwnConfidentiality, d.Audience, d.CurrentNumber, d.ApprovedNumber, d.LastNumber)
            .Should().Be(("Lease agreement, branch 2", "Signed copy", category, Internal, Internal, ForRecord, 1, (int?)null, 1));
        d.People.Should().ContainSingle(p => p.Id == who.Id);
        (d.Link, d.LegalHold, d.Archived, d.RecordArchived, d.Version).Should().Be((null, null, null, false, made.Version));
        d.AllowedActions.Should().Contain([DocumentActions.Edit, DocumentActions.AddVersion, DocumentActions.ChangePeople, DocumentActions.ChangeLevel, DocumentActions.Link]);
        var v = d.Versions.Should().ContainSingle().Subject;
        (v.Number, v.Name, v.Kind, v.SizeBytes, v.Note, v.ScanStatus).Should().Be((1, "lease.pdf", "pdf", pdf.Length, "First draft", "clean"));
        (v.CanPreview, v.CanDownload, v.CanApprove, v.CanUnapprove, v.CanWithdraw).Should().Be((true, true, false, false, true));
        v.UploadedBy!.Id.Should().Be(who.Id);

        (await DocActivityAsync(made.Id)).Should().Equal(DocumentActivityKinds.Added);
        var log = (await AuditsAsync(made.Id)).Should().ContainSingle(a => a.Action == AuditAction.DocumentAdded).Subject;
        log.NewValues.Should().Contain(made.Reference).And.NotContain("Lease").And.NotContain("lease.pdf");
        (await NoticesAsync(made.Id)).Should().BeEmpty("nobody is told about their own action");
        File.Exists(PathOf((await KeysAsync(made.Id)).Single())).Should().BeTrue();
    }

    [Fact]
    public async Task Bad_input_is_refused_and_leaves_no_file_and_no_used_number()
    {
        var who = await PersonAsync(Employee);
        var category = await CategoryAsync();
        var other = await PersonAsync(Everyone);
        var gone = await Data.CreateUserAsync(isActive: false);
        var inactiveCategory = await CategoryAsync();
        await Data.ExecuteAsync(db => db.LookupItems.Where(l => l.Id == inactiveCategory).ExecuteUpdateAsync(s => s.SetProperty(l => l.IsActive, false)));
        var good = Draft(category);
        await AddAsync(who, good);
        var counter = await CounterAsync();
        var files = StoredFiles();

        foreach (var (code, data) in new (string, CreateDocumentRequest)[]
                 {
                     ("Validation.General", good with { Title = "ab" }), ("Validation.General", good with { Title = null }),
                     ("Validation.General", good with { Title = new string('x', 201) }), ("Validation.General", good with { Description = new string('x', 2001) }),
                     ("Validation.General", good with { Note = new string('x', 501) }),
                     ("Validation.General", good with { People = [.. Enumerable.Range(0, 51).Select(_ => Guid.NewGuid())] }),
                     ("Document.CategoryInvalid", good with { CategoryId = Guid.NewGuid() }), ("Document.CategoryInvalid", good with { CategoryId = inactiveCategory }),
                     ("Document.LevelRequired", good with { Confidentiality = null }), ("Document.LevelRequired", good with { Confidentiality = "secret" }),
                     ("Document.PeopleRequired", good with { Confidentiality = Restricted }), ("Document.PeopleRequired", good with { Confidentiality = Restricted, Audience = ForNamed }),
                     ("Document.PeopleRequired", good with { Confidentiality = Restricted, Audience = ForRecord, People = [other.Id] }),
                     ("Document.PersonNotAllowed", good with { Confidentiality = Restricted, Audience = ForNamed, People = [gone.Id] }),
                     ("Document.PersonNotAllowed", good with { Confidentiality = Restricted, Audience = ForNamed, People = [Guid.NewGuid()] }),
                     ("Document.LinkInvalid", good with { LinkKind = "work_item", LinkId = Guid.NewGuid() }), ("Document.LinkInvalid", good with { LinkKind = "work_item" }),
                     ("Document.LinkInvalid", good with { LinkKind = "folder", LinkId = Guid.NewGuid() }), ("Document.LinkInvalid", good with { LinkId = Guid.NewGuid() }),
                 })
            await ShouldFailAsync(await PostDocumentAsync(who, data), code, HttpStatusCode.BadRequest);

        (string, string) json = ("data", JsonSerializer.Serialize(good, AuthApi.Json));
        await ShouldFailAsync(await PostFormAsync("/api/documents", who, [json]), "Document.FileRequired", HttpStatusCode.BadRequest);
        await ShouldFailAsync(await PostFormAsync("/api/documents", who, [json], ("a.pdf", NewPdf()), ("b.pdf", NewPdf())), "Document.FileRequired", HttpStatusCode.BadRequest);
        await ShouldFailAsync(await PostFormAsync("/api/documents", who, [], ("a.pdf", NewPdf())), "Validation.General", HttpStatusCode.BadRequest);
        await ShouldFailAsync(await PostFormAsync("/api/documents", who, [("data", "{ not json")], ("a.pdf", NewPdf())), "Validation.General", HttpStatusCode.BadRequest);
        (await SendAsync(HttpMethod.Post, "/api/documents", who, good)).StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType, "a document without a file can't exist");
        await ShouldFailAsync(await PostDocumentAsync(who, good, "invoice.pdf", TestFiles.Exe), "Attachment.TypeNotAllowed", HttpStatusCode.BadRequest);
        await ShouldFailAsync(await PostDocumentAsync(who, good, "sheet.docx", TestFiles.Text("not a zip")), "Attachment.TypeMismatch", HttpStatusCode.BadRequest);
        await ShouldFailAsync(await PostDocumentAsync(who, good, "note.txt", TestFiles.Text(FakeVirusScanner.Eicar)), "Attachment.Infected", HttpStatusCode.BadRequest);
        (await Data.QueryAsync(db => db.AuditLogs.CountAsync(a => a.UserId == who.Id && a.Action == AuditAction.AttachmentRejectedInfected))).Should().Be(1);
        Factory.Scanner.Down = true;
        try { await ShouldFailAsync(await PostDocumentAsync(who, good), "Attachment.ScannerUnavailable", HttpStatusCode.ServiceUnavailable); }
        finally { Factory.Scanner.Down = false; }
        // The failure after the number was taken and the file moved: the database refuses the row.
        await Data.ExecuteAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE lawms.document_versions ADD CONSTRAINT ck_test_refuse CHECK (note IS DISTINCT FROM 'refuse me')"));
        try { (await PostDocumentAsync(who, good with { Note = "refuse me" })).StatusCode.Should().Be(HttpStatusCode.InternalServerError); }
        finally { await Data.ExecuteAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE lawms.document_versions DROP CONSTRAINT ck_test_refuse")); }

        StoredFiles().Should().BeEquivalentTo(files, "a refused upload leaves nothing behind");
        (await CounterAsync()).Should().Be(counter);
        var next = await AddAsync(who, good);
        int.Parse(next.Reference[(next.Reference.LastIndexOf('-') + 1)..]).Should().Be(counter + 1, "no gap");
    }

    private Task<int> CounterAsync() => Data.QueryAsync(async db => (await db.Database.SqlQuery<int>($"SELECT max(last_value) AS \"Value\" FROM lawms.document_counters").ToListAsync()).Single());

    [Fact]
    public async Task Documents_added_at_once_never_share_a_number()
    {
        var who = await PersonAsync(Employee);
        var category = await CategoryAsync();
        var made = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => AddAsync(who, Draft(category))));
        made.Select(d => d.Reference).Should().OnlyHaveUniqueItems();
        var numbers = made.Select(d => int.Parse(d.Reference[(d.Reference.LastIndexOf('-') + 1)..])).Order().ToList();
        (numbers[^1] - numbers[0]).Should().Be(7, "and leave no gap");
    }

    [Fact]
    public async Task Adding_needs_its_own_permission_and_no_denial()
    {
        var category = await CategoryAsync();
        await ShouldFailAsync(await PostDocumentAsync(await PersonAsync(Everyone), Draft(category)), "Permission.Missing", HttpStatusCode.Forbidden);
        var denied = await DenyAsync(await PersonAsync(P.Documents.Create), P.Documents.Read);
        await ShouldFailAsync(await PostDocumentAsync(denied, Draft(category)), "Document.NotAllowed", HttpStatusCode.Forbidden);
        var withoutRead = await PersonAsync(P.Documents.Create);
        var own = await AddAsync(withoutRead, Draft(category));
        (await DocAsync(own, withoutRead)).AllowedActions.Should().Contain(DocumentActions.Edit, "being assigned opens it, and the create permission edits it");
        (await StatusAsync("/api/documents", withoutRead)).Should().Be(HttpStatusCode.Forbidden);
    }

    // ── links (LK1–LK8) ──

    [Fact]
    public async Task A_document_keeps_its_record_and_the_work_item_of_that_record()
    {
        var who = await PersonAsync(Employee);
        var item = await WorkItemAsync(who);
        var onItem = await TaskAsync(who, item.Id);
        var alone = await TaskAsync(who);
        var report = await ReportAsync(who, workItem: item.Id);
        var aloneReport = await ReportAsync(who);
        var letter = await RegisterAsync(who, Incoming(await TodayAsync(who), workItem: item.Id));
        var aloneLetter = await RegisterAsync(who, Incoming(await TodayAsync(who)));

        foreach (var (kind, id, reference, workItem) in new (string, Guid, string, Guid?)[]
                 {
                     ("work_item", item.Id, item.Reference, item.Id), ("task", onItem.Id, onItem.Reference, item.Id), ("task", alone.Id, alone.Reference, null),
                     ("report", report.Id, report.Reference, item.Id), ("report", aloneReport.Id, aloneReport.Reference, null),
                     ("correspondence", letter.Id, letter.Reference, item.Id), ("correspondence", aloneLetter.Id, aloneLetter.Reference, null),
                 })
        {
            var restricted = kind == "correspondence";   // every letter is restricted
            var doc = await AddAsync(who, Draft(await CategoryAsync(), level: restricted ? Restricted : Internal, audience: restricted ? ForRecord : null, link: (kind, id)));
            var d = await DocAsync(doc, who);
            (d.Link!.Kind, d.Link.Id, d.Link.Reference, d.Link.Hidden).Should().Be((kind, id, reference, false));
            var row = await Data.QueryAsync(db => db.Documents.AsNoTracking().SingleAsync(x => x.Id == doc.Id));
            row.WorkItemId.Should().Be(workItem, kind);
            (row.TaskId, row.ReportId, row.CorrespondenceId).Should().Be((kind == "task" ? id : null, kind == "report" ? id : null, kind == "correspondence" ? id : (Guid?)null));
            var section = kind switch { "work_item" => $"/api/work-items/{id}/documents", "task" => $"/api/tasks/{id}/documents", "report" => $"/api/reports/{id}/documents", _ => $"/api/correspondence/{id}/documents" };
            (await OkAsync<List<DocumentListItem>>(HttpMethod.Get, section, who)).Should().Contain(x => x.Id == doc.Id);
        }
        (await OkAsync<List<DocumentListItem>>(HttpMethod.Get, $"/api/work-items/{item.Id}/documents", who)).Should().HaveCount(4, "the item, its task, its report and its letter");
        (await RowsWithAnotherWorkItemAsync()).Should().Be(0);

        // "document added" on each page
        (await Data.QueryAsync(db => db.WorkItemActivities.CountAsync(a => a.WorkItemId == item.Id && a.Kind == WorkItemActivityKinds.DocumentAdded))).Should().Be(1);
        (await Data.QueryAsync(db => db.TaskActivities.CountAsync(a => a.TaskId == onItem.Id && a.Kind == TaskActivityKinds.DocumentAdded))).Should().Be(1);
        (await Data.QueryAsync(db => db.ReportActivities.CountAsync(a => a.ReportId == report.Id && a.Kind == ReportActivityKinds.DocumentAdded))).Should().Be(1);
        (await ActivityAsync(letter.Id)).Should().Contain(CorrespondenceActivityKinds.DocumentAdded);
    }

    /// <summary>LK1 over every row of the database.</summary>
    private Task<int> RowsWithAnotherWorkItemAsync() => Data.QueryAsync(async db => (await db.Database.SqlQuery<int>($"""
        SELECT count(*)::int AS "Value" FROM lawms.documents d
        LEFT JOIN lawms.tasks t ON t.id = d.task_id LEFT JOIN lawms.reports r ON r.id = d.report_id LEFT JOIN lawms.correspondence c ON c.id = d.correspondence_id
        WHERE num_nonnulls(d.task_id, d.report_id, d.correspondence_id) > 0 AND d.work_item_id IS DISTINCT FROM coalesce(t.work_item_id, r.work_item_id, c.work_item_id)
        """).ToListAsync()).Single());

    [Fact]
    public async Task New_documents_and_links_need_an_open_record_the_person_sees()
    {
        var who = await PersonAsync(Employee);
        var other = await PersonAsync(Employee);
        var loose = await AddAsync(who);
        var hidden = await WorkItemAsync(other, Restricted);
        var closed = await WorkItemAsync(who);
        await ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.work_items SET status = 'cancelled' WHERE id = {closed.Id}"));
        var archivedItem = await WorkItemAsync(who);
        var taskOnArchived = await TaskAsync(who, archivedItem.Id);
        var reportOnArchived = await ReportAsync(who, workItem: archivedItem.Id);
        await ArchiveRecordAsync("work_item", archivedItem.Id, who.Id);
        var done = await TaskAsync(who);
        await ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.tasks SET status = 'cancelled' WHERE id = {done.Id}"));
        var later = await TaskAsync(who, start: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(20)), hidden: true);
        var cancelled = await ReportAsync(who);
        await ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.reports SET status = 'cancelled' WHERE id = {cancelled.Id}"));
        var letter = await RegisterAsync(who, Incoming(await TodayAsync(who)));
        await ArchiveRecordAsync("correspondence", letter.Id, who.Id);

        foreach (var (code, kind, id) in new[]
                 {
                     ("Document.LinkInvalid", "work_item", hidden.Id), ("Document.RecordNotOpen", "work_item", closed.Id), ("Document.RecordNotOpen", "work_item", archivedItem.Id),
                     ("Document.RecordNotOpen", "task", taskOnArchived.Id), ("Document.RecordNotOpen", "task", done.Id), ("Document.RecordNotOpen", "task", later.Id),
                     ("Document.RecordNotOpen", "report", cancelled.Id), ("Document.RecordNotOpen", "report", reportOnArchived.Id), ("Document.RecordNotOpen", "correspondence", letter.Id),
                 })
        {
            await ShouldFailAsync(await PostDocumentAsync(who, Draft(await CategoryAsync(), level: Restricted, audience: ForNamed, onlyMe: true, link: (kind, id))), code);
            await RefusedAsync(code, loose, "link", who, v => new LinkDocumentRequest(kind, id, v));
        }
        // seeing an internal record needs the permission of its module (OD1)
        var withoutTasks = await PersonAsync([.. Employee.Where(p => p != P.Tasks.Read)]);
        var open = await TaskAsync(who);
        await ShouldFailAsync(await PostDocumentAsync(withoutTasks, Draft(await CategoryAsync(), link: ("task", open.Id))), "Document.LinkInvalid");
    }

    private Task ExecuteAsync(Func<global::Infrastructure.Persistence.ApplicationDbContext, Task> action) => Data.ExecuteAsync(action);

    [Fact]
    public async Task A_link_is_made_once_and_a_restricted_record_makes_the_document_restricted()
    {
        var who = await PersonAsync(Employee);
        var colleague = await PersonAsync(Everyone);
        var reader = await PersonAsync(Everyone);
        var item = await WorkItemAsync(who, Restricted, members: [colleague.Id]);
        var doc = await AddAsync(who);
        (await StatusAsync($"/api/documents/{doc.Reference}", reader)).Should().Be(HttpStatusCode.OK);
        await RefusedAsync("Document.NotAllowed", doc, "link", await PersonAsync(Employee), v => new LinkDocumentRequest("work_item", item.Id, v), HttpStatusCode.Forbidden);
        await RefusedAsync("Document.PeopleRequired", doc, "link", who, v => new LinkDocumentRequest("work_item", item.Id, v), HttpStatusCode.BadRequest);
        await FailAsync("Document.Concurrency", HttpMethod.Post, DocUrl(doc.Id, "link"), who, new LinkDocumentRequest("work_item", item.Id, 1, ForRecord), HttpStatusCode.Conflict);

        await DoAsync(doc, "link", who, v => new LinkDocumentRequest("work_item", item.Id, v, ForRecord));
        var d = await DocAsync(doc, colleague);
        (d.Confidentiality, d.OwnConfidentiality, d.Audience, d.Link!.Reference).Should().Be((Restricted, Restricted, ForRecord, item.Reference));
        d.AllowedActions.Should().NotContain(DocumentActions.Link);
        (await StatusAsync($"/api/documents/{doc.Reference}", reader)).Should().Be(HttpStatusCode.NotFound, "LK5: hidden from people who are not assigned");
        await RefusedAsync("Document.AlreadyLinked", doc, "link", who, v => new LinkDocumentRequest("work_item", item.Id, v, ForRecord), HttpStatusCode.Conflict);
        (await DocActivityAsync(doc.Id)).Should().Equal(DocumentActivityKinds.Added, DocumentActivityKinds.Linked, DocumentActivityKinds.LevelChanged);
        (await AuditsAsync(doc.Id, AuditAction.DocumentLinked)).Should().ContainSingle();
        (await AuditsAsync(doc.Id, AuditAction.DocumentLevelRaised)).Should().ContainSingle("the link made it restricted").Which.NewValues.Should().Contain(doc.Reference);

        // a document for named people stays theirs, and the page of the record says nothing about it
        var named = await AddAsync(who, Draft(await CategoryAsync(), level: Restricted, audience: ForNamed, people: [reader.Id]));
        await DoAsync(named, "link", who, v => new LinkDocumentRequest("work_item", item.Id, v));
        (await DocAsync(named, who)).Audience.Should().Be(ForNamed);
        (await AuditsAsync(named.Id, AuditAction.DocumentLevelRaised)).Should().BeEmpty("it was restricted already");
        (await StatusAsync($"/api/documents/{named.Reference}", colleague)).Should().Be(HttpStatusCode.NotFound);
        (await OkAsync<List<DocumentListItem>>(HttpMethod.Get, $"/api/work-items/{item.Id}/documents", colleague)).Should().ContainSingle(x => x.Id == doc.Id);
        (await Data.QueryAsync(db => db.WorkItemActivities.CountAsync(a => a.WorkItemId == item.Id && a.Kind == WorkItemActivityKinds.DocumentAdded))).Should().Be(1);

        // LK8: the named reader sees the document, not the record; also not in the history
        var raw = await (await SendAsync(HttpMethod.Get, $"/api/documents/{named.Reference}", reader)).Content.ReadAsStringAsync();
        JsonDocument.Parse(raw).RootElement.GetProperty("link").GetRawText().Should().Be("{\"hidden\":true}");
        raw.Should().NotContain(item.Reference).And.NotContain("Supplier claim");
        (await (await SendAsync(HttpMethod.Get, DocUrl(named.Id, "activity"), reader)).Content.ReadAsStringAsync()).Should().NotContain(item.Reference);
        (await DocsAsync(reader, $"q={named.Reference}")).Items.Single().Link!.Hidden.Should().BeTrue();
        (await DocsAsync(reader, $"workItemId={item.Id}")).Items.Should().BeEmpty("the filter would tell which record it is");
    }

    // ── edit ──

    [Fact]
    public async Task Details_are_changed_by_editors_with_the_right_row_version()
    {
        var who = await PersonAsync(Employee);
        var member = await PersonAsync(Employee);
        var viewer = await PersonAsync(Employee);
        var item = await WorkItemAsync(who, members: [member.Id], viewers: [viewer.Id]);
        var doc = await AddAsync(who, ("work_item", item.Id));
        var category = await CategoryAsync();
        UpdateDocumentRequest Edit(uint v, string title = "New title") => new(title, category, "Text", v);

        var saved = await DoAsync(doc, "", member, v => Edit(v), HttpMethod.Put);
        var d = await DocAsync(doc, who);
        (d.Title, d.Category!.Id, d.Description, d.Version).Should().Be(("New title", category, "Text", saved.Version));
        await FailAsync("Document.Concurrency", HttpMethod.Put, DocUrl(doc.Id), who, Edit(saved.Version - 1), HttpStatusCode.Conflict);
        await RefusedAsync("Document.NotAllowed", doc, "", viewer, v => Edit(v), HttpStatusCode.Forbidden, HttpMethod.Put);
        await RefusedAsync("Validation.General", doc, "", who, v => Edit(v, "x"), HttpStatusCode.BadRequest, HttpMethod.Put);
        await RefusedAsync("Document.CategoryInvalid", doc, "", who, v => Edit(v) with { CategoryId = item.Id }, HttpStatusCode.BadRequest, HttpMethod.Put);
        await DoAsync(doc, "", await PersonAsync(Leader), v => Edit(v, "By the leader"), HttpMethod.Put);

        // the category it already has may have been switched off since
        await Data.ExecuteAsync(db => db.LookupItems.Where(l => l.Id == category).ExecuteUpdateAsync(s => s.SetProperty(l => l.IsActive, false)));
        await DoAsync(doc, "", who, v => Edit(v, "Third title"), HttpMethod.Put);
        (await AuditsAsync(doc.Id, AuditAction.DocumentDetailsChanged)).Should().HaveCount(3).And.OnlyContain(a => !(a.NewValues + a.Description).Contains("title\":"));
        await ArchiveRecordAsync("work_item", item.Id, who.Id);
        await RefusedAsync("Document.RecordArchived", doc, "", who, v => Edit(v), HttpStatusCode.Conflict, HttpMethod.Put);
    }

    // ── list (§11) ──

    [Fact]
    public async Task The_list_filters_searches_sorts_and_counts()
    {
        var who = await PersonAsync(Employee);
        var other = await PersonAsync(Employee);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var (first, second) = (await CategoryAsync(), await CategoryAsync());
        var item = await WorkItemAsync(who);
        var task = await TaskAsync(who, item.Id);
        var before = await OkAsync<DocumentCounts>(HttpMethod.Get, "/api/documents/counts", who);
        var a = await AddAsync(who, Draft(first, $"Alpha {tag}"), $"plain-{tag}.pdf");
        var b = await AddAsync(who, Draft(second, $"Beta {tag}", link: ("work_item", item.Id)), "scan_100.pdf");
        var c = await AddAsync(other, Draft(second, $"Gamma {tag}", link: ("task", task.Id)));
        await Data.ExecuteAsync(db => db.Documents.Where(d => d.Id == c.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.Description, $"Words {tag} here")));
        var approver = await PersonAsync(DocumentApprover);
        await DoAsync(b, "versions/1/approve", approver, v => new DocumentVersionBody(v));

        async Task<string[]> Found(string query) => [.. (await DocsAsync(who, query)).Items.Select(x => x.Reference)];
        (await Found($"q={tag}")).Should().Equal(c.Reference, b.Reference, a.Reference);
        (await Found($"q=plain-{tag}")).Should().Equal(a.Reference);
        (await Found($"q=words {tag}")).Should().Equal(c.Reference);
        (await Found($"q={b.Reference}")).Should().Equal(b.Reference);
        (await Found($"q=scan_1&categoryId={second}")).Should().Equal(b.Reference);
        (await Found($"q=scan%25100")).Should().BeEmpty("% and _ are plain characters");
        (await Found($"q={tag}&tab=mine&sort=title")).Should().Equal(a.Reference, b.Reference);
        (await Found($"q={tag}&sort=title")).Should().Equal(a.Reference, b.Reference, c.Reference);
        (await Found($"q={tag}&sort=reference")).Should().Equal(c.Reference, b.Reference, a.Reference);
        (await Found($"q={tag}&categoryId={first}")).Should().Equal(a.Reference);
        (await Found($"q={tag}&linkedTo=none")).Should().Equal(a.Reference);
        (await Found($"q={tag}&linkedTo=work_item")).Should().Equal(b.Reference);
        (await Found($"q={tag}&linkedTo=task")).Should().Equal(c.Reference);
        (await Found($"q={tag}&linkedTo=report")).Should().BeEmpty();
        (await Found($"q={tag}&linkedTo=correspondence")).Should().BeEmpty();
        (await Found($"workItemId={item.Id}")).Should().Equal(c.Reference, b.Reference);
        (await Found($"q={tag}&approved=true")).Should().Equal(b.Reference);
        (await Found($"q={tag}&approved=false")).Should().Equal(c.Reference, a.Reference);
        (await Found($"q={tag}&onHold=true")).Should().BeEmpty();
        (await Found($"q={tag}&onHold=false&pageSize=2&page=2")).Should().Equal(a.Reference);
        (await Found($"q={tag}&archived=true")).Should().BeEmpty();
        await Data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.documents SET archived_at_utc = now(), archived_by_id = {who.Id}, archive_reason = 'Old' WHERE id = {a.Id}"));
        (await Found($"q={tag}&archived=true")).Should().Equal(a.Reference);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(WorkingTime.DefaultTimeZone)));
        (await Found($"q={tag}&from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}")).Should().Equal(c.Reference, b.Reference);
        (await Found($"q={tag}&from={today.AddDays(1):yyyy-MM-dd}")).Should().BeEmpty();
        (await Found($"q={tag}&to={today.AddDays(-1):yyyy-MM-dd}")).Should().BeEmpty();

        var row = (await DocsAsync(who, $"q={b.Reference}")).Items.Single();
        (row.Title, row.Category!.Id, row.Confidentiality, row.CurrentNumber, row.ApprovedNumber, row.Kind, row.OnHold, row.Archived)
            .Should().Be(($"Beta {tag}", second, Internal, 1, 1, "pdf", false, false));
        (row.Link!.Kind, row.Link.Reference, row.UpdatedBy!.Id).Should().Be(("work_item", item.Reference, who.Id));
        var after = await OkAsync<DocumentCounts>(HttpMethod.Get, "/api/documents/counts", who);
        (after.All - before.All, after.Mine - before.Mine).Should().Be((2, 1), "the archived one is not counted");
        foreach (var bad in new[] { "tab=secret", "linkedTo=folder", "sort=size", "page=0", "pageSize=101" })
            (await StatusAsync("/api/documents?" + bad, who)).Should().Be(HttpStatusCode.BadRequest, bad);

        // the archived document stays on the page of its record
        await Data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.documents SET archived_at_utc = now(), archived_by_id = {who.Id}, archive_reason = 'Old' WHERE id = {b.Id}"));
        (await OkAsync<List<DocumentListItem>>(HttpMethod.Get, $"/api/work-items/{item.Id}/documents", who)).Select(x => (x.Reference, x.Archived))
            .Should().Equal((c.Reference, false), (b.Reference, true));
    }

    [Fact]
    public async Task Meta_tells_the_categories_limits_and_what_the_caller_may_do()
    {
        var category = await CategoryAsync();
        var meta = await OkAsync<DocumentMeta>(HttpMethod.Get, "/api/documents/meta", await PersonAsync(Employee));
        meta.Categories.Should().Contain(c => c.Id == category);
        (meta.CanCreate, meta.CanManage, meta.CanHold, meta.Limits.MaxVersions, meta.Limits.MaxPeople, meta.Limits.UploadsEnabled).Should().Be((true, false, false, 50, 50, true));
        meta.Limits.AllowedExtensions.Should().Contain([".pdf", ".docx", ".md", ".png"]).And.NotContain(".exe");
        meta.Limits.MaxFileBytes.Should().Be(25L * 1024 * 1024);
        var manager = await OkAsync<DocumentMeta>(HttpMethod.Get, "/api/documents/meta", await DepartmentManagerAsync());
        (manager.CanCreate, manager.CanManage, manager.CanHold).Should().Be((true, true, true));
    }

    // ── save an attachment as a document (S6) ──

    [Fact]
    public async Task An_attachment_is_copied_under_a_new_key_and_only_onto_its_own_record()
    {
        var who = await PersonAsync(Employee);
        var letter = await RegisterAsync(who, Incoming(await TodayAsync(who)));
        var file = await FileAsync(who, letter.Id, "signed letter.pdf");
        var source = await Data.QueryAsync(db => db.LetterAttachments.AsNoTracking().SingleAsync(a => a.Id == file.Id));
        var category = await CategoryAsync();
        var request = new CreateDocumentFromAttachmentRequest("correspondence", file.Id, "Signed letter", category, Confidentiality: Restricted, Audience: ForRecord);
        const string url = "/api/documents/from-attachment";

        var made = await OkAsync<CreateDocumentResponse>(HttpMethod.Post, url, who, request);
        var d = await DocAsync(new Doc(made.Id, made.Reference), who);
        (d.Link!.Id, d.Confidentiality, d.Versions.Single().Name).Should().Be((letter.Id, Restricted, "signed letter.pdf"));
        var key = (await KeysAsync(made.Id)).Single();
        key.Should().NotBe(source.StorageKey);
        File.ReadAllBytes(PathOf(key)).Should().Equal(File.ReadAllBytes(PathOf(source.StorageKey)));

        // never away from its record, and never less strict than it
        var item = await WorkItemAsync(who);
        await FailAsync("Document.LinkInvalid", HttpMethod.Post, url, who, request with { LinkKind = "work_item", LinkId = item.Id }, HttpStatusCode.BadRequest);
        await FailAsync("Document.LevelBelowRecord", HttpMethod.Post, url, who, request with { Confidentiality = Internal, Audience = null }, HttpStatusCode.BadRequest);
        await FailAsync("Attachment.NotFound", HttpMethod.Post, url, await PersonAsync(Employee), request, HttpStatusCode.NotFound);
        await FailAsync("Attachment.NotFound", HttpMethod.Post, url, who, request with { AttachmentId = Guid.NewGuid() }, HttpStatusCode.NotFound);
        await FailAsync("Validation.General", HttpMethod.Post, url, who, request with { AttachmentKind = "folder" }, HttpStatusCode.BadRequest);
        await FailAsync("Permission.Missing", HttpMethod.Post, url, await PersonAsync(Everyone), request, HttpStatusCode.Forbidden);
        await Data.ExecuteAsync(db => db.LetterAttachments.Where(a => a.Id == file.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.ScanStatus, WorkItemAttachment.ScanPending)));
        await FailAsync("Attachment.ScanPending", HttpMethod.Post, url, who, request, HttpStatusCode.Conflict);

        // the attachment is removed and purged; the document keeps its copy
        await Data.ExecuteAsync(db => db.LetterAttachments.Where(a => a.Id == file.Id).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.RemovedAtUtc, DateTime.UtcNow.AddDays(-60)).SetProperty(a => a.RemovedById, who.Id).SetProperty(a => a.RemovalReason, "Not needed")));
        await Factory.RunAttachmentPurgeAsync();
        File.Exists(PathOf(source.StorageKey)).Should().BeFalse();
        (await StatusAsync(DocUrl(made.Id, "versions/1/content"), who)).Should().Be(HttpStatusCode.OK);
        await FailAsync("Attachment.NotFound", HttpMethod.Post, url, who, request, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Files_of_work_items_tasks_and_reports_can_be_saved_as_documents_too()
    {
        var who = await PersonAsync(Employee);
        var item = await WorkItemAsync(who);
        var task = await TaskAsync(who, item.Id);
        var report = await ReportAsync(who, workItem: item.Id);
        var category = await CategoryAsync();
        foreach (var (kind, id, path) in new[] { ("work_item", item.Id, "work-items"), ("task", task.Id, "tasks"), ("report", report.Id, "reports") })
        {
            var form = await PostFormAsync($"/api/{path}/{id}/attachments", who, [], ("notes.pdf", NewPdf()));
            var file = JsonSerializer.Deserialize<UploadResult>(await form.Content.ReadAsStringAsync(), AuthApi.Json)!.Accepted.Single();
            var made = await OkAsync<CreateDocumentResponse>(HttpMethod.Post, "/api/documents/from-attachment", who,
                new CreateDocumentFromAttachmentRequest(kind, file.Id, "Saved notes", category, Confidentiality: Internal));
            (await DocAsync(new Doc(made.Id, made.Reference), who)).Link!.Id.Should().Be(id, kind);
        }
        (await RowsWithAnotherWorkItemAsync()).Should().Be(0);
    }

    [Fact]
    public async Task A_record_section_says_how_many_documents_there_are_beyond_the_first_hundred()
    {
        var who = await PersonAsync(Employee);
        var reader = await PersonAsync(Everyone);
        var item = await WorkItemAsync(who);
        var category = await CategoryAsync();
        await Data.ExecuteAsync(async db =>   // straight into the table: uploads are limited per minute
        {
            for (var n = 1; n <= 101; n++)
                db.Documents.Add(Document.Create(2020, n, new DocumentDraft("Lease agreement", category, null, Internal, ForRecord,
                    new DocumentLink(DocumentLinkKinds.WorkItem, item.Id, item.Id), [who.Id]), who.Id, DateTime.UtcNow));
            await db.SaveChangesAsync();
        });
        await AddAsync(who, Draft(category, level: Restricted, audience: ForNamed, onlyMe: true, link: ("work_item", item.Id)));

        foreach (var (person, total) in new[] { (who, "102"), (reader, "101") })
        {
            var response = await SendAsync(HttpMethod.Get, $"/api/work-items/{item.Id}/documents", person);
            JsonSerializer.Deserialize<List<DocumentListItem>>(await response.Content.ReadAsStringAsync(), AuthApi.Json).Should().HaveCount(100);
            response.Headers.GetValues("X-Total-Count").Should().Equal([total], "only documents the person can open are counted");
        }
    }
}
