using System.Net;
using System.Text.Json;
using Application.DTOs.Documents;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using global::Infrastructure.Files;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Documents;

/// <summary>Feature 11 phase 3: versions, the approved mark, withdrawing, downloads and the file jobs (03-design §5, §6, C6).</summary>
[Collection(ApiCollection.Name)]
public sealed class DocumentVersionTests(LawmsApiFactory factory) : DocumentTestBase(factory)
{
    private async Task<int> RunAsync(Func<global::Infrastructure.WorkItems.AttachmentMaintenance, Task<int>> job)
    {
        using var scope = Factory.Services.CreateScope();
        return await job(scope.ServiceProvider.GetRequiredService<global::Infrastructure.WorkItems.AttachmentMaintenance>());
    }

    // ── the file jobs (C6) ──

    [Fact]
    public async Task The_orphan_cleanup_keeps_every_version_and_removes_a_real_orphan()
    {
        var who = await PersonAsync(Employee);
        var doc = await AddAsync(who);
        await AddVersionAsync(who, doc.Id, 1);
        await DoAsync(doc, "versions/1/withdraw", who, v => new DocumentReasonRequest("Wrong file", v));
        var keys = await KeysAsync(doc.Id);
        var orphan = keys[0][..8] + Guid.NewGuid().ToString("N") + ".bin";
        await File.WriteAllBytesAsync(PathOf(orphan), NewPdf());
        foreach (var key in keys.Append(orphan)) MakeOld(key);

        await RunAsync(j => j.DeleteOrphansAsync(CancellationToken.None));
        await RunAsync(j => j.PurgeRemovedAsync(CancellationToken.None));
        keys.Should().HaveCount(2).And.OnlyContain(k => File.Exists(PathOf(k)), "withdrawn versions keep their file");
        File.Exists(PathOf(orphan)).Should().BeFalse();
    }

    private static void MakeOld(string key)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(PathOf(key), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.SetLastWriteTimeUtc(PathOf(key), DateTime.UtcNow.AddHours(-3));
    }

    [Fact]
    public async Task The_integrity_check_finds_a_changed_or_missing_version()
    {
        var who = await PersonAsync(Employee);
        var doc = await AddAsync(who);
        var row = await Data.QueryAsync(db => db.DocumentVersions.AsNoTracking().SingleAsync(v => v.DocumentId == doc.Id));
        MakeOld(row.StorageKey);
        await File.WriteAllTextAsync(PathOf(row.StorageKey), "changed on the disk");
        await RunAsync(j => j.CheckIntegrityAsync(100_000, CancellationToken.None));
        var log = (await AuditsAsync(row.Id, AuditAction.AttachmentIntegrityFailed)).Should().ContainSingle().Subject;
        (log.EntityName, log.FailureReason).Should().Be(("DocumentVersion", "hash_mismatch"));
    }

    [Fact]
    public async Task A_version_found_infected_later_is_gone_and_the_newest_one_left_becomes_current()
    {
        var who = await PersonAsync(Employee);
        var doc = await AddAsync(who, Draft(await CategoryAsync()), "one.txt", TestFiles.Text("First text " + Guid.NewGuid()));
        for (var based = 1; based <= 3; based++)
            await AddVersionAsync(who, doc.Id, based, TestFiles.Text("Other text " + Guid.NewGuid()), "more.txt");
        await DoAsync(doc, "versions/3/withdraw", who, v => new DocumentReasonRequest("Wrong file", v));
        await WaitForScanAsync(doc.Id, 2);
        await WaitForScanAsync(doc.Id, 4);
        var keys = await KeysAsync(doc.Id);
        MakeOld(keys[3]);
        await File.WriteAllTextAsync(PathOf(keys[3]), FakeVirusScanner.Eicar);

        await RunAsync(j => j.RescanPendingAsync(CancellationToken.None));

        var d = await DocAsync(doc, who);
        (d.CurrentNumber, d.LastNumber).Should().Be((2, 4), "3 is withdrawn, 4 is gone (OD18)");
        d.Versions.Select(v => (v.Number, v.ScanStatus, v.CanDownload)).Should().Equal((4, "infected", false), (3, "clean", false), (2, "clean", true), (1, "clean", true));
        File.Exists(PathOf(keys[3])).Should().BeFalse();
        (await StatusAsync(DocUrl(doc.Id, "versions/4/content"), who)).Should().Be(HttpStatusCode.NotFound);
        await RefusedAsync("Attachment.Infected", doc, "versions/4/approve", await PersonAsync(DocumentApprover), v => new DocumentVersionBody(v));
        (await AddVersionAsync(who, doc.Id, 4)).Should().Be(5, "a number is never used again");
    }

    /// <summary>What the job read at the start of its run is old by the time a scan is done.</summary>
    private async Task<int> RescanAsync(Func<Task> meanwhile)
    {
        Factory.Scanner.DuringScan = async () =>
        {
            Factory.Scanner.DuringScan = null;   // once, and not for uploads
            await meanwhile();
        };
        try { return await RunAsync(j => j.RescanPendingAsync(CancellationToken.None)); }
        finally { Factory.Scanner.DuringScan = null; }
    }

    private async Task<Doc> PendingAsync(Person who, int versions, params int[] infected)
    {
        await RunAsync(j => j.RescanPendingAsync(CancellationToken.None));   // nothing left over from other tests
        var doc = await AddAsync(who, Draft(await CategoryAsync()), "one.txt", TestFiles.Text("First text " + Guid.NewGuid()));
        for (var based = 1; based < versions; based++)
            await AddVersionAsync(who, doc.Id, based, TestFiles.Text("Other text " + Guid.NewGuid()), "more.txt");
        for (var n = 2; n <= versions; n++) await WaitForScanAsync(doc.Id, n);
        var keys = await KeysAsync(doc.Id);
        foreach (var n in infected)
        {
            MakeOld(keys[n - 1]);
            await File.WriteAllTextAsync(PathOf(keys[n - 1]), FakeVirusScanner.Eicar);
        }
        return doc;
    }

    [Fact]
    public async Task A_version_withdrawn_while_the_later_scan_runs_does_not_become_current_again()
    {
        var who = await PersonAsync(Employee);
        var doc = await PendingAsync(who, 3, infected: 2);
        await RescanAsync(() => DoAsync(doc, "versions/3/withdraw", who, v => new DocumentReasonRequest("Wrong file", v)));
        var d = await DocAsync(doc, who);
        (d.CurrentNumber, d.LastNumber).Should().Be((1, 3), "3 was withdrawn during the scan and 2 is infected");
        d.Versions.Select(v => (v.Number, v.ScanStatus)).Should().Equal((3, "clean"), (2, "infected"), (1, "clean"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_document_deleted_while_the_later_scan_runs_does_not_stop_the_other_files(bool infected)
    {
        var who = await PersonAsync(Employee);
        var gone = await PendingAsync(who, 2, infected ? [2] : []);
        var other = await PendingLaterAsync(who);
        await RescanAsync(() => Data.ExecuteAsync(db => db.Documents.Where(d => d.Id == gone.Id).ExecuteDeleteAsync()));
        (await DocAsync(other, who)).Versions.Select(v => v.ScanStatus).Should().Equal("clean", "clean");
        (await Data.QueryAsync(db => db.AuditLogs.Where(a => a.Action == AuditAction.AttachmentRejectedInfected).Select(a => a.NewValues!).ToListAsync()))
            .Should().NotContain(v => v.Contains(gone.Id.ToString()));
    }

    private async Task<Doc> PendingLaterAsync(Person who)
    {
        var doc = await AddAsync(who);
        await AddVersionAsync(who, doc.Id, 1);
        await WaitForScanAsync(doc.Id, 2);
        return doc;
    }

    // ── a commit whose answer is lost (DR3) ──

    [Fact]
    public async Task A_file_stays_when_the_commit_went_through_but_its_answer_was_lost()
    {
        var who = await PersonAsync(Employee);
        var item = await WorkItemAsync(who);
        var form = await PostFormAsync($"/api/work-items/{item.Id}/attachments", who, [], ("notes.pdf", NewPdf()));
        var file = JsonSerializer.Deserialize<Application.DTOs.WorkItems.UploadResult>(await form.Content.ReadAsStringAsync(), AuthApi.Json)!.Accepted.Single();
        var doc = await AddAsync(who);
        var category = await CategoryAsync();
        var title = "Lost answer " + Guid.NewGuid().ToString("N");
        Factory.LoseVersionCommitAnswer = true;
        try
        {
            foreach (var upload in new Func<Task<HttpResponseMessage>>[]
                     {
                         () => PostDocumentAsync(who, Draft(category, title)),
                         () => PostVersionAsync(who, doc.Id, 1),
                         () => SendAsync(HttpMethod.Post, "/api/documents/from-attachment", who, new CreateDocumentFromAttachmentRequest("work_item", file.Id, title, category, Confidentiality: Internal)),
                     })
            {
                Factory.VersionCommitCanBeCancelled = true;
                (await upload()).StatusCode.Should().Be(HttpStatusCode.InternalServerError);
                Factory.VersionCommitCanBeCancelled.Should().BeFalse("a request that is given up must not stop a commit half way");
            }
        }
        finally { Factory.LoseVersionCommitAnswer = false; }

        var saved = await Data.QueryAsync(db => db.Documents.Where(d => d.Title == title).Select(d => d.Id).ToListAsync());
        saved.Should().HaveCount(2);
        List<string> keys = [.. await KeysAsync(doc.Id)];
        keys.Should().HaveCount(2);
        foreach (var id in saved) keys.AddRange(await KeysAsync(id));
        keys.Should().OnlyContain(k => File.Exists(PathOf(k)), "a saved version always has its file");
    }

    // ── new versions ──

    [Fact]
    public async Task A_new_version_keeps_the_old_file_and_tells_who_added_the_document()
    {
        var who = await PersonAsync(Employee);
        var member = await PersonAsync(Employee);
        var item = await WorkItemAsync(who, members: [member.Id]);
        var (first, second) = (NewPdf(), TestFiles.Docx(new Dictionary<string, string> { ["word/extra.xml"] = Guid.NewGuid().ToString() }));
        var doc = await AddAsync(who, Draft(await CategoryAsync(), link: ("work_item", item.Id)), "draft.pdf", first);
        await DoAsync(doc, "versions/1/approve", await PersonAsync(DocumentApprover), v => new DocumentVersionBody(v));

        (await AddVersionAsync(member, doc.Id, 1, second, "signed copy.docx", "New rent clause")).Should().Be(2);
        var d = await DocAsync(doc, who);
        (d.CurrentNumber, d.ApprovedNumber).Should().Be((2, 1), "a new version starts without the mark, and the older mark stays (DR10)");
        var v2 = d.Versions[0];
        (v2.Number, v2.Name, v2.Kind, v2.Note, v2.UploadedBy!.Id, v2.Approved, v2.CanPreview, v2.CanDownload)
            .Should().Be((2, "signed copy.docx", "word", "New rent clause", member.Id, null, false, true));

        async Task<byte[]> Get(int n) => await (await SendAsync(HttpMethod.Get, DocUrl(doc.Id, $"versions/{n}/content"), who)).Content.ReadAsByteArrayAsync();
        (await Get(1)).Should().Equal(first);
        (await Get(2)).Should().Equal(second);
        (await KeysAsync(doc.Id)).Should().OnlyHaveUniqueItems();
        (await DocActivityAsync(doc.Id)).Should().Equal(DocumentActivityKinds.Added, DocumentActivityKinds.Approved, DocumentActivityKinds.VersionAdded);
        var activity = await (await SendAsync(HttpMethod.Get, DocUrl(doc.Id, "activity"), who)).Content.ReadAsStringAsync();
        activity.Should().NotContain("signed copy").And.NotContain("rent clause", "the version may be withdrawn later");
        (await AuditsAsync(doc.Id, AuditAction.DocumentVersionAdded)).Should().ContainSingle().Which.NewValues.Should().NotContain("signed copy").And.NotContain("rent");
        (await NoticesAsync(doc.Id, NotificationTypes.DocumentVersionAdded)).Should().ContainSingle(n => n.RecipientUserId == who.Id).Which.Title.Should().Contain("Version 2");

        // readers and viewers of the item don't add versions
        await ShouldFailAsync(await PostVersionAsync(await PersonAsync(Employee), doc.Id, 2), "Document.NotAllowed", HttpStatusCode.Forbidden);
        await ShouldFailAsync(await PostVersionAsync(await PersonAsync(Everyone), doc.Id, 2), "Permission.Missing", HttpStatusCode.Forbidden);
        (await AddVersionAsync(await PersonAsync(Leader), doc.Id, 2)).Should().Be(3);
    }

    [Fact]
    public async Task An_outdated_or_identical_upload_is_refused_and_leaves_nothing_behind()
    {
        var who = await PersonAsync(Employee);
        var member = await PersonAsync(Employee);
        var item = await WorkItemAsync(who, members: [member.Id]);
        var pdf = NewPdf();
        var doc = await AddAsync(who, Draft(await CategoryAsync(), link: ("work_item", item.Id)), content: pdf);
        await ShouldFailAsync(await PostVersionAsync(who, doc.Id, 1, pdf, "other-name.pdf"), "Document.SameFile", HttpStatusCode.Conflict);
        var second = NewPdf();
        await AddVersionAsync(who, doc.Id, 1, second);
        var files = StoredFiles();

        var late = await PostVersionAsync(member, doc.Id, 1);
        var problem = JsonDocument.Parse(await late.Content.ReadAsStringAsync()).RootElement;
        (late.StatusCode, problem.GetProperty("code").GetString(), problem.GetProperty("number").GetInt32(), problem.GetProperty("name").GetString())
            .Should().Be((HttpStatusCode.Conflict, "Document.VersionOutdated", 2, "Test User"));
        await ShouldFailAsync(await PostVersionAsync(who, doc.Id, 3), "Document.VersionOutdated", HttpStatusCode.Conflict);
        await ShouldFailAsync(await PostVersionAsync(who, doc.Id, 2, second), "Document.SameFile", HttpStatusCode.Conflict);
        await ShouldFailAsync(await PostFormAsync(DocUrl(doc.Id, "versions"), who, [], ("a.pdf", NewPdf())), "Validation.General", HttpStatusCode.BadRequest);
        await ShouldFailAsync(await PostFormAsync(DocUrl(doc.Id, "versions"), who, [("basedOn", "2")]), "Document.FileRequired", HttpStatusCode.BadRequest);
        await ShouldFailAsync(await PostVersionAsync(who, doc.Id, 2, note: new string('x', 501)), "Validation.General", HttpStatusCode.BadRequest);
        await ShouldFailAsync(await PostVersionAsync(who, doc.Id, 2, TestFiles.Exe), "Attachment.TypeNotAllowed", HttpStatusCode.BadRequest);

        // after withdrawing the newest one, "based on" still means the newest number (03-design §5)
        await DoAsync(doc, "versions/2/withdraw", who, v => new DocumentReasonRequest("Wrong file", v));
        await ShouldFailAsync(await PostVersionAsync(who, doc.Id, 1), "Document.VersionOutdated", HttpStatusCode.Conflict);
        await ShouldFailAsync(await PostVersionAsync(who, doc.Id, 2, pdf), "Document.SameFile", HttpStatusCode.Conflict);

        await Data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.documents SET last_version = 50 WHERE id = {doc.Id}"));
        await ShouldFailAsync(await PostVersionAsync(who, doc.Id, 50), "Document.VersionLimit", HttpStatusCode.Conflict);
        await Data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.documents SET last_version = 2 WHERE id = {doc.Id}"));

        // the failure after the file moved
        await Data.ExecuteAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE lawms.document_versions ADD CONSTRAINT ck_test_refuse CHECK (note IS DISTINCT FROM 'refuse me')"));
        try { (await PostVersionAsync(who, doc.Id, 2, note: "refuse me")).StatusCode.Should().Be(HttpStatusCode.InternalServerError); }
        finally { await Data.ExecuteAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE lawms.document_versions DROP CONSTRAINT ck_test_refuse")); }
        await ArchiveRecordAsync("work_item", item.Id, who.Id);
        await ShouldFailAsync(await PostVersionAsync(who, doc.Id, 2), "Document.RecordArchived", HttpStatusCode.Conflict);

        StoredFiles().Should().BeEquivalentTo(files);
        (await Data.QueryAsync(db => db.Documents.Where(d => d.Id == doc.Id).Select(d => d.LastVersion).SingleAsync())).Should().Be(2);
    }

    [Fact]
    public async Task Two_uploads_at_once_give_one_version_and_one_conflict_and_no_stray_file()
    {
        var who = await PersonAsync(Employee);
        var member = await PersonAsync(Employee);
        var item = await WorkItemAsync(who, members: [member.Id]);
        for (var round = 0; round < 5; round++)
        {
            var doc = await AddAsync(who, ("work_item", item.Id));
            var files = StoredFiles();
            var answers = await Task.WhenAll(PostVersionAsync(who, doc.Id, 1), PostVersionAsync(member, doc.Id, 1));
            answers.Select(a => a.StatusCode).Should().BeEquivalentTo([HttpStatusCode.Created, HttpStatusCode.Conflict]);
            await ShouldFailAsync(answers.Single(a => a.StatusCode == HttpStatusCode.Conflict), "Document.VersionOutdated");
            var keys = await KeysAsync(doc.Id);
            keys.Should().HaveCount(2);
            StoredFiles().Except(files).Should().Equal(PathOf(keys[1]));
        }
    }

    /// <summary>LH7: with the scanner down in "keep and scan later" mode a file could be found infected later and be deleted, although the document is held.</summary>
    [Fact]
    public async Task A_file_that_waits_for_the_scan_is_refused_on_a_held_document_and_leaves_nothing_behind()
    {
        var who = await PersonAsync(Employee);
        var officer = await PersonAsync([.. Everyone, P.Documents.LegalHold]);
        var (held, free) = (await AddAsync(who), await AddAsync(who));
        await DoAsync(held, "hold", officer, v => new DocumentReasonRequest("Claim expected", v));
        (await AddVersionAsync(who, held.Id, 1)).Should().Be(2, "a file that was scanned at once is still welcome (LH5)");
        var files = StoredFiles();
        var activity = await DocActivityAsync(held.Id);

        var antivirus = Factory.Services.GetRequiredService<IOptions<AntivirusOptions>>().Value;
        var mode = antivirus.Mode;
        antivirus.Mode = AntivirusOptions.ModeOptional;
        Factory.Scanner.Down = true;
        try
        {
            await ShouldFailAsync(await PostVersionAsync(who, held.Id, 2), "Document.ScanPending", HttpStatusCode.Conflict);
            StoredFiles().Should().BeEquivalentTo(files);
            (await KeysAsync(held.Id)).Should().HaveCount(2);
            (await DocActivityAsync(held.Id)).Should().Equal(activity);
            (await AuditsAsync(held.Id, AuditAction.DocumentVersionAdded)).Should().ContainSingle();

            (await AddVersionAsync(who, free.Id, 1)).Should().Be(2, "without a hold the file is kept and scanned later");
            var late = await AddAsync(who);   // a new document has no hold

            // the hold is placed while the file is on its way
            await Data.ExecuteAsync(db => db.DocumentVersions.Where(v => v.DocumentId == late.Id).ExecuteUpdateAsync(s => s.SetProperty(v => v.ScanStatus, WorkItemAttachment.ScanClean)));
            files = StoredFiles();
            Factory.Scanner.DuringScan = () => DoAsync(late, "hold", officer, v => new DocumentReasonRequest("Claim expected", v));
            await ShouldFailAsync(await PostVersionAsync(who, late.Id, 1), "Document.ScanPending", HttpStatusCode.Conflict);
            StoredFiles().Should().BeEquivalentTo(files);
        }
        finally
        {
            Factory.Scanner.DuringScan = null;
            Factory.Scanner.Down = false;
            antivirus.Mode = mode;
        }
        (await Data.QueryAsync(db => db.DocumentVersions.Where(v => v.DocumentId == free.Id && v.Number == 2).Select(v => v.ScanStatus).SingleAsync()))
            .Should().Be(WorkItemAttachment.ScanPending);
        (await AddVersionAsync(who, held.Id, 2)).Should().Be(3, "the refused upload used no number");
    }

    // ── the approved mark (03-design §6) ──

    [Fact]
    public async Task Someone_else_approves_a_version_and_the_mark_can_be_removed_with_a_reason()
    {
        var who = await PersonAsync([.. Employee, P.Approvals.Perform]);
        var approver = await PersonAsync(DocumentApprover);
        var doc = await AddAsync(who);
        (await DocAsync(doc, who)).Versions[0].CanApprove.Should().BeFalse();
        await RefusedAsync("Document.OwnVersion", doc, "versions/1/approve", who, v => new DocumentVersionBody(v), HttpStatusCode.Forbidden);
        await RefusedAsync("Permission.Missing", doc, "versions/1/approve", await PersonAsync(Leader), v => new DocumentVersionBody(v), HttpStatusCode.Forbidden);
        await RefusedAsync("Attachment.NotFound", doc, "versions/9/approve", approver, v => new DocumentVersionBody(v), HttpStatusCode.NotFound);
        await FailAsync("Document.Concurrency", HttpMethod.Post, DocUrl(doc.Id, "versions/1/approve"), approver, new DocumentVersionBody(1), HttpStatusCode.Conflict);
        await WaitForScanAsync(doc.Id, 1);
        await RefusedAsync("Document.ScanPending", doc, "versions/1/approve", approver, v => new DocumentVersionBody(v), HttpStatusCode.Conflict);
        await Data.ExecuteAsync(db => db.DocumentVersions.Where(v => v.DocumentId == doc.Id).ExecuteUpdateAsync(s => s.SetProperty(v => v.ScanStatus, "clean")));

        (await DocAsync(doc, approver)).Versions[0].CanApprove.Should().BeTrue();
        await DoAsync(doc, "versions/1/approve", approver, v => new DocumentVersionBody(v));
        var approved = (await DocAsync(doc, who)).Versions[0];
        (approved.Approved!.By!.Id, approved.Approved.ByDefault, approved.CanWithdraw).Should().Be((approver.Id, false, false));
        await RefusedAsync("Document.VersionApproved", doc, "versions/1/approve", approver, v => new DocumentVersionBody(v), HttpStatusCode.Conflict);
        await RefusedAsync("Document.VersionApproved", doc, "versions/1/withdraw", who, v => new DocumentReasonRequest("Wrong file", v), HttpStatusCode.Conflict);
        (await NoticesAsync(doc.Id, NotificationTypes.DocumentApproved)).Should().ContainSingle(n => n.RecipientUserId == who.Id);

        await RefusedAsync("Document.ReasonRequired", doc, "versions/1/unapprove", approver, v => new DocumentReasonRequest(" ", v), HttpStatusCode.BadRequest);
        await RefusedAsync("Document.OwnVersion", doc, "versions/1/unapprove", who, v => new DocumentReasonRequest("Mistake", v), HttpStatusCode.Forbidden);
        await DoAsync(doc, "versions/1/unapprove", approver, v => new DocumentReasonRequest("Mistake", v));
        (await DocAsync(doc, who)).ApprovedNumber.Should().BeNull();
        await RefusedAsync("Document.Concurrency", doc, "versions/1/unapprove", approver, v => new DocumentReasonRequest("Mistake", v), HttpStatusCode.Conflict);
        (await DocActivityAsync(doc.Id)).Should().Equal(DocumentActivityKinds.Added, DocumentActivityKinds.Approved, DocumentActivityKinds.ApprovalRemoved);
        (await AuditsAsync(doc.Id)).Select(a => a.Action).Should().Contain([AuditAction.DocumentVersionApproved, AuditAction.DocumentApprovalRemoved]);
    }

    [Fact]
    public async Task What_the_department_manager_uploads_is_approved_at_once_and_nobody_elses()
    {
        var manager = await DepartmentManagerAsync();
        var supervisor = await PersonAsync(AllButFullAccess);
        var doc = await AddAsync(manager);
        var v1 = (await DocAsync(doc, manager)).Versions[0];
        (v1.Approved!.By!.Id, v1.Approved.ByDefault, v1.CanUnapprove).Should().Be((manager.Id, true, true));
        (await DocActivityAsync(doc.Id)).Should().Equal(DocumentActivityKinds.Added, DocumentActivityKinds.Approved);
        (await AuditsAsync(doc.Id, AuditAction.DocumentVersionApproved)).Should().ContainSingle().Which.Description.Should().Contain("by default");

        await AddVersionAsync(supervisor, doc.Id, 1);
        (await DocAsync(doc, manager)).Versions[0].Approved.Should().BeNull("a supervisor is not the department manager");
        await RefusedAsync("Document.OwnVersion", doc, "versions/2/approve", supervisor, v => new DocumentVersionBody(v), HttpStatusCode.Forbidden);
        await AddVersionAsync(manager, doc.Id, 2);
        var d = await DocAsync(doc, manager);
        (d.CurrentNumber, d.ApprovedNumber, d.Versions[0].Approved!.ByDefault).Should().Be((3, 3, true));

        // to withdraw it they remove the mark first, and they can set it again
        await RefusedAsync("Document.VersionApproved", doc, "versions/3/withdraw", manager, v => new DocumentReasonRequest("Wrong file", v), HttpStatusCode.Conflict);
        await DoAsync(doc, "versions/3/unapprove", manager, v => new DocumentReasonRequest("Not final", v));
        await DoAsync(doc, "versions/3/approve", manager, v => new DocumentVersionBody(v));
        (await DocAsync(doc, manager)).Versions[0].Approved!.ByDefault.Should().BeTrue();
        await DoAsync(doc, "versions/3/unapprove", manager, v => new DocumentReasonRequest("Not final", v));
        await DoAsync(doc, "versions/3/withdraw", manager, v => new DocumentReasonRequest("Wrong file", v));
        await DoAsync(doc, "versions/2/approve", manager, v => new DocumentVersionBody(v));
        (await DocAsync(doc, manager)).Versions[1].Approved!.ByDefault.Should().BeFalse("someone else uploaded version 2");
        (await NoticesAsync(doc.Id, NotificationTypes.DocumentApproved)).Should().ContainSingle(n => n.RecipientUserId == supervisor.Id);
    }

    // ── withdraw ──

    [Fact]
    public async Task A_withdrawn_version_shows_who_and_when_but_not_its_file_name_or_note()
    {
        var who = await PersonAsync(Employee);
        var reader = await PersonAsync(DocumentApprover);
        var leader = await PersonAsync(Leader);
        var doc = await AddAsync(who);
        await AddVersionAsync(who, doc.Id, 1, name: "salary list.pdf", note: "Wrong attachment");
        await RefusedAsync("Document.NotAllowed", doc, "versions/2/withdraw", reader, v => new DocumentReasonRequest("Wrong file", v), HttpStatusCode.Forbidden);
        await RefusedAsync("Document.ReasonRequired", doc, "versions/2/withdraw", who, v => new DocumentReasonRequest("x", v), HttpStatusCode.BadRequest);
        await DoAsync(doc, "versions/2/withdraw", who, v => new DocumentReasonRequest("Wrong file", v));

        foreach (var person in new[] { reader, who })
        {
            var response = await SendAsync(HttpMethod.Get, $"/api/documents/{doc.Reference}", person);
            (await response.Content.ReadAsStringAsync()).Should().NotContain("salary").And.NotContain("Wrong attachment");
            var d = await DocAsync(doc, person);
            d.CurrentNumber.Should().Be(1);
            var v2 = d.Versions[0];
            (v2.Number, v2.Name, v2.Kind, v2.SizeBytes, v2.Note, v2.CanDownload, v2.CanPreview).Should().Be((2, null, null, null, null, false, false));
            (v2.Withdrawn!.By!.Id, v2.Withdrawn.Reason).Should().Be((who.Id, "Wrong file"));
            await FailAsync("Document.VersionWithdrawn", HttpMethod.Get, DocUrl(doc.Id, "versions/2/content"), person, status: HttpStatusCode.Conflict);
        }
        (await DocsAsync(reader, "q=salary")).Items.Should().NotContain(x => x.Id == doc.Id, "only the current file name is searched");
        var kept = (await DocAsync(doc, leader)).Versions[0];
        (kept.Name, kept.CanDownload).Should().Be(("salary list.pdf", true));
        (await StatusAsync(DocUrl(doc.Id, "versions/2/content"), leader)).Should().Be(HttpStatusCode.OK, "the file is kept");
        await RefusedAsync("Document.VersionWithdrawn", doc, "versions/2/withdraw", who, v => new DocumentReasonRequest("Wrong file", v), HttpStatusCode.Conflict);
        await RefusedAsync("Document.VersionWithdrawn", doc, "versions/2/approve", reader, v => new DocumentVersionBody(v), HttpStatusCode.Conflict);

        await DoAsync(doc, "versions/1/withdraw", leader, v => new DocumentReasonRequest("Wrong file", v));
        (await DocAsync(doc, reader)).CurrentNumber.Should().BeNull("no current file");
        var row = (await DocsAsync(reader, $"q={doc.Reference}")).Items.Single();
        (row.CurrentNumber, row.Kind).Should().Be((null, null));
        (await AddVersionAsync(who, doc.Id, 2)).Should().Be(3);
        (await DocAsync(doc, reader)).CurrentNumber.Should().Be(3);
    }

    // ── download ──

    [Fact]
    public async Task A_file_is_downloaded_with_its_reference_and_previewed_only_when_it_is_a_pdf_or_image()
    {
        var who = await PersonAsync(Employee);
        var reader = await PersonAsync(Everyone);
        var doc = await AddAsync(who, Draft(await CategoryAsync()), "original name.pdf");
        await AddVersionAsync(who, doc.Id, 1, TestFiles.Text("Notes " + Guid.NewGuid()), "ملاحظات.txt");
        await AddVersionAsync(who, doc.Id, 2, TestFiles.Png(9, 9), "photo.png");

        async Task<HttpResponseMessage> Get(int n, string query = "") => await SendAsync(HttpMethod.Get, DocUrl(doc.Id, $"versions/{n}/content{query}"), reader);
        var download = await Get(1);
        download.StatusCode.Should().Be(HttpStatusCode.OK);
        (download.Content.Headers.ContentDisposition!.DispositionType, download.Content.Headers.ContentDisposition.FileNameStar)
            .Should().Be(("attachment", $"{doc.Reference} v1 - original name.pdf"));
        download.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        (await Get(1, "?disposition=inline")).Content.Headers.ContentDisposition!.DispositionType.Should().Be("inline");
        (await Get(3, "?disposition=inline")).Content.Headers.ContentDisposition!.DispositionType.Should().Be("inline");
        var text = await Get(2, "?disposition=inline");
        (text.Content.Headers.ContentDisposition!.DispositionType, text.Content.Headers.ContentDisposition.FileNameStar).Should().Be(("attachment", $"{doc.Reference} v2 - ملاحظات.txt"));
        (await Get(4)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await AuditsAsync(doc.Id, AuditAction.DocumentFileOpened)).Should().BeEmpty("only restricted documents are recorded (Q15)");

        await WaitForScanAsync(doc.Id, 3);
        await ShouldFailAsync(await Get(3), "Attachment.ScanPending", HttpStatusCode.Conflict);
        (await StatusAsync(DocUrl(doc.Id, "versions/3/content"), who)).Should().Be(HttpStatusCode.OK, "its uploader can open it");
    }
}
