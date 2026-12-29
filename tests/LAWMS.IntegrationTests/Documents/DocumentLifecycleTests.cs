using System.Net;
using System.Text.Json;
using Application.Abstractions.Pagination;
using Application.DTOs.Documents;
using Application.DTOs.Reports;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Documents;

/// <summary>
/// Feature 11 phase 4: legal hold with its three layers, archive, delete with tombstones, and what happens when the record of a document is
/// deleted (03-design §8, §9, C1–C4, C9).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DocumentLifecycleTests(LawmsApiFactory factory) : DocumentTestBase(factory)
{
    private static readonly string[] HoldOfficer = [.. Everyone, P.Documents.LegalHold];
    private static readonly string[] Deleter = [.. Everyone, P.Documents.Delete];

    private static DocumentReasonRequest Why(uint v) => new("Claim expected", v);

    private Task ArchiveDocAsync(Guid id, Guid by, int daysAgo = 31) => Data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
        $"UPDATE lawms.documents SET archived_at_utc = now() - make_interval(days => {daysAgo}), archived_by_id = {by}, archive_reason = 'Old version' WHERE id = {id}"));

    private Task HoldDirectlyAsync(Guid id, Guid by) => Data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
        $"UPDATE lawms.documents SET legal_hold_at_utc = now(), legal_hold_by_id = {by}, legal_hold_reason = 'Claim expected' WHERE id = {id}"));

    private Task<HttpResponseMessage> DeleteDocAsync(Person who, Doc doc, string? reference = null, string password = TestDataBuilder.Password, string? reason = "Duplicate") =>
        SendAsync(HttpMethod.Delete, DocUrl(doc.Id), who, new DeleteDocumentRequest(reference ?? doc.Reference, password, reason));

    private Task<HttpResponseMessage> DeleteRecordAsync(Person who, string kind, Guid id, string reference, string reason = "Duplicate registration") => kind switch
    {
        "work_item" => SendAsync(HttpMethod.Delete, $"/api/work-items/{id}", who, new DeleteWorkItemRequest(reason, reference, TestDataBuilder.Password)),
        "task" => SendAsync(HttpMethod.Post, $"/api/tasks/{id}/delete", who, new DeleteTaskRequest(reason, reference, TestDataBuilder.Password)),
        _ => SendAsync(HttpMethod.Post, $"/api/reports/{id}/delete", who, new DeleteReportRequest(reason, reference, TestDataBuilder.Password)),
    };

    private Task<bool> ExistsAsync(Guid id) => Data.QueryAsync(db => db.Documents.AnyAsync(d => d.Id == id));

    private Task<List<DeletedRecord>> TombstonesAsync(Guid id) => Data.QueryAsync(db => db.DeletedRecords.AsNoTracking().Where(r => r.RecordId == id).ToListAsync());

    private sealed record RecordRow(string Kind, Guid Id, string Reference, Guid DocumentRecordId, string DocumentKind);

    /// <summary>
    /// A record that can be deleted, and where its document hangs: on a work item also a document of its task, on "parent_task" the document of
    /// a subtask.
    /// </summary>
    private async Task<RecordRow> RecordAsync(string kind, Person owner)
    {
        switch (kind)
        {
            case "work_item":
                var item = await WorkItemAsync(owner);
                return new RecordRow("work_item", item.Id, item.Reference, item.Id, "work_item");
            case "work_item_task":
                var parentItem = await WorkItemAsync(owner);
                return new RecordRow("work_item", parentItem.Id, parentItem.Reference, (await TaskAsync(owner, parentItem.Id)).Id, "task");
            case "task":
                var task = await TaskAsync(owner);
                return new RecordRow("task", task.Id, task.Reference, task.Id, "task");
            case "parent_task":
                var parent = await TaskAsync(owner);
                return new RecordRow("task", parent.Id, parent.Reference, (await TaskAsync(owner, parent: parent.Id)).Id, "task");
            default:
                var report = await ReportAsync(owner);
                return new RecordRow("report", report.Id, report.Reference, report.Id, "report");
        }
    }

    /// <summary>One row in the audit log says that the record could not go because of its documents; never a title.</summary>
    private async Task RefusalIsAuditedAsync(RecordRow record, Person by, string reason, params string[] held)
    {
        var row = (await AuditsAsync(record.Id, AuditAction.DocumentDeleteRejected)).Should().ContainSingle("the refusal is written after the rollback").Subject;
        var entity = record.Kind switch { "work_item" => "WorkItem", "task" => "Task", _ => "Report" };
        (row.EntityName, row.Module, row.Outcome, row.FailureReason, row.UserId).Should().Be((entity, AuditModules.Documents, AuditOutcome.Failure, reason, by.Id));
        row.Description.Should().Contain(record.Reference).And.NotContain("DOC-");
        var values = JsonDocument.Parse(row.NewValues!).RootElement;
        values.GetProperty("reference").GetString().Should().Be(record.Reference);
        if (held.Length > 0) values.GetProperty("held").EnumerateArray().Select(h => h.GetString()).Should().Equal(held);
        else values.EnumerateObject().Select(p => p.Name).Should().Equal("reference");
        (row.Description + row.NewValues).Should().NotContainAny("rivate title", "Lease agreement");
    }

    // ── every action, for each actor, in each state (03 §3) ──

    private static readonly string[] Steps = ["edit", "version", "withdraw", "approve", "unapprove", "people", "level", "hold", "release", "archive", "unarchive", "delete"];

    [Theory]
    [InlineData("active", "edit version withdraw people level", "edit version", "edit version withdraw people level archive", "approve unapprove", "hold", "",
        "edit version withdraw approve unapprove people level hold archive")]
    [InlineData("held", "edit version withdraw people level", "edit version", "edit version withdraw people level archive", "approve unapprove", "release", "",
        "edit version withdraw approve unapprove people level release archive")]
    [InlineData("archived", "", "", "unarchive", "", "hold", "delete", "hold unarchive delete")]
    [InlineData("archived and held", "", "", "unarchive", "", "release", "", "release unarchive")]
    [InlineData("on an archived record", "", "", "", "", "hold", "", "hold")]
    [InlineData("archived, on an archived record", "", "", "unarchive", "", "hold", "delete", "hold unarchive delete")]
    public async Task Each_action_for_each_actor(string state, string uploader, string member, string leader, string approver, string officer, string deleter, string manager)
    {
        foreach (var (role, permissions, cells) in new (string, string[], string)[]
                 {
                     ("uploader", Employee, uploader), ("member", Employee, member), ("viewer", Employee, ""), ("leader", Leader, leader), ("approver", DocumentApprover, approver),
                     ("officer", HoldOfficer, officer), ("deleter", Deleter, deleter), ("manager", [.. PermissionCatalog.ByKey.Keys], manager), ("reader", Everyone, ""), ("named", [P.Inbox.Read], ""),
                 })
        {
            var actor = await PersonAsync(permissions);
            var owner = role == "uploader" ? actor : await PersonAsync(Employee);   // a new one each time: uploads are limited per person
            var marker = await PersonAsync(DocumentApprover);
            var item = await WorkItemAsync(owner, members: role == "member" ? [actor.Id] : null, viewers: role == "viewer" ? [actor.Id] : null);
            var docs = new Queue<Doc>();
            var allowed = cells.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < allowed.Length + 1; i++)
            {
                var doc = await AddAsync(owner, Draft(await CategoryAsync(), link: ("work_item", item.Id), people: role == "named" ? [actor.Id] : null));
                await AddVersionAsync(owner, doc.Id, 1);
                await DoAsync(doc, "versions/1/approve", marker, v => new DocumentVersionBody(v));
                if (state.StartsWith("archived", StringComparison.Ordinal)) await ArchiveDocAsync(doc.Id, owner.Id);
                if (state.Contains("held")) await HoldDirectlyAsync(doc.Id, owner.Id);
                docs.Enqueue(doc);
            }
            if (state.Contains("archived record")) await ArchiveRecordAsync("work_item", item.Id, owner.Id);

            var refused = docs.Dequeue();
            var flags = await DocAsync(refused, actor);
            foreach (var step in Steps)
            {
                var may = allowed.Contains(step);
                var response = await TryAsync(step, may ? docs.Dequeue() : refused, actor);
                response.IsSuccessStatusCode.Should().Be(may, $"{state}, {role}: {step} answered {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                if (!may) ((int)response.StatusCode).Should().BeOneOf([403, 409], $"{state}, {role}: {step}");
                Shown(flags, step).Should().Be(may || (step == "delete" && role is "deleter" or "manager" && state == "archived and held"),
                    $"{state}, {role}: the flag of {step}");
            }
            (await ExistsAsync(refused.Id)).Should().BeTrue();
        }
    }

    private static bool Shown(DocumentDetail d, string step) => step switch
    {
        "edit" => d.AllowedActions.Contains(DocumentActions.Edit), "version" => d.AllowedActions.Contains(DocumentActions.AddVersion),
        "withdraw" => d.Versions[0].CanWithdraw, "approve" => d.Versions[0].CanApprove, "unapprove" => d.Versions[1].CanUnapprove,
        "people" => d.AllowedActions.Contains(DocumentActions.ChangePeople), "level" => d.AllowedActions.Contains(DocumentActions.ChangeLevel),
        "hold" => d.AllowedActions.Contains(DocumentActions.PlaceHold), "release" => d.AllowedActions.Contains(DocumentActions.ReleaseHold),
        "archive" => d.AllowedActions.Contains(DocumentActions.Archive), "unarchive" => d.AllowedActions.Contains(DocumentActions.Unarchive),
        _ => d.AllowedActions.Contains(DocumentActions.Delete),
    };

    private async Task<HttpResponseMessage> TryAsync(string step, Doc doc, Person who)
    {
        var v = await DocVersionAsync(doc.Id);
        var category = await CategoryAsync();
        var people = await Data.QueryAsync(db => db.DocumentPeople.Where(p => p.DocumentId == doc.Id).Select(p => p.UserId).ToListAsync());
        return step switch
        {
            "edit" => await SendAsync(HttpMethod.Put, DocUrl(doc.Id), who, new UpdateDocumentRequest("Another title", category, null, v)),
            "version" => await PostVersionAsync(who, doc.Id, 2),
            "withdraw" => await SendAsync(HttpMethod.Post, DocUrl(doc.Id, "versions/2/withdraw"), who, Why(v)),
            "approve" => await SendAsync(HttpMethod.Post, DocUrl(doc.Id, "versions/2/approve"), who, new DocumentVersionBody(v)),
            "unapprove" => await SendAsync(HttpMethod.Post, DocUrl(doc.Id, "versions/1/unapprove"), who, Why(v)),
            "people" => await SendAsync(HttpMethod.Put, DocUrl(doc.Id, "people"), who, new SetDocumentPeopleRequest(ForRecord, people, null, v)),
            "level" => await SendAsync(HttpMethod.Put, DocUrl(doc.Id, "confidentiality"), who, new ChangeDocumentLevelRequest(Restricted, v, ForRecord)),
            "delete" => await DeleteDocAsync(who, doc),
            _ => await SendAsync(HttpMethod.Post, DocUrl(doc.Id, step), who, Why(v)),
        };
    }

    // ── legal hold ──

    [Fact]
    public async Task A_hold_is_placed_and_released_with_a_reason_and_recorded()
    {
        var owner = await PersonAsync(Employee);
        var officer = await PersonAsync(HoldOfficer);
        var doc = await AddAsync(owner);
        await RefusedAsync("Permission.Missing", doc, "hold", owner, v => Why(v), HttpStatusCode.Forbidden);
        await RefusedAsync("Document.ReasonRequired", doc, "hold", officer, v => new DocumentReasonRequest("x", v), HttpStatusCode.BadRequest);
        await FailAsync("Document.Concurrency", HttpMethod.Post, DocUrl(doc.Id, "hold"), officer, Why(1), HttpStatusCode.Conflict);
        await WaitForScanAsync(doc.Id, 1);
        await RefusedAsync("Document.ScanPending", doc, "hold", officer, v => Why(v), HttpStatusCode.Conflict);   // LH7
        await Data.ExecuteAsync(db => db.DocumentVersions.Where(v => v.DocumentId == doc.Id).ExecuteUpdateAsync(s => s.SetProperty(v => v.ScanStatus, "clean")));
        await RefusedAsync("Document.NotOnHold", doc, "release", officer, v => Why(v), HttpStatusCode.Conflict);

        await DoAsync(doc, "hold", officer, v => Why(v));
        var held = (await DocAsync(doc, owner)).LegalHold!;
        (held.By!.Id, held.Reason).Should().Be((officer.Id, "Claim expected"));
        (await DocsAsync(owner, $"q={doc.Reference}&onHold=true")).Items.Should().ContainSingle(d => d.OnHold);
        await RefusedAsync("Document.OnHold", doc, "hold", officer, v => Why(v), HttpStatusCode.Conflict);
        await AddVersionAsync(owner, doc.Id, 1);   // LH5
        await RefusedAsync("Document.ReasonRequired", doc, "release", officer, v => new DocumentReasonRequest(null, v), HttpStatusCode.BadRequest);
        await DoAsync(doc, "release", officer, v => new DocumentReasonRequest("Case closed", v));
        (await DocAsync(doc, owner)).LegalHold.Should().BeNull();

        (await DocActivityAsync(doc.Id)).Should().Equal(DocumentActivityKinds.Added, DocumentActivityKinds.HoldPlaced, DocumentActivityKinds.VersionAdded, DocumentActivityKinds.HoldReleased);
        (await AuditsAsync(doc.Id, AuditAction.DocumentHoldPlaced)).Should().ContainSingle();
        (await AuditsAsync(doc.Id, AuditAction.DocumentHoldReleased)).Should().ContainSingle().Which.NewValues.Should().Contain("Case closed");
        (await NoticesAsync(doc.Id)).Where(n => n.RecipientUserId == owner.Id).Select(n => n.Type)
            .Should().BeEquivalentTo([NotificationTypes.DocumentHoldPlaced, NotificationTypes.DocumentHoldReleased]);
    }

    [Fact]
    public async Task A_hold_by_reference_works_without_seeing_the_document_and_tells_nothing()
    {
        var owner = await PersonAsync(Employee);
        var officer = await PersonAsync(P.Documents.LegalHold);
        var doc = await AddAsync(owner, Draft(await CategoryAsync(), "Very private title", Restricted, ForNamed, onlyMe: true));
        const string hold = "/api/documents/hold-by-reference", release = "/api/documents/release-by-reference";
        (await StatusAsync($"/api/documents/{doc.Reference}", officer)).Should().Be(HttpStatusCode.Forbidden);

        var response = await SendAsync(HttpMethod.Post, hold, officer, new HoldByReferenceRequest($" {doc.Reference.ToLowerInvariant()} ", "Claim expected"));
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.EnumerateObject().Select(p => (p.Name, p.Value.ToString()))
            .Should().BeEquivalentTo([("reference", doc.Reference), ("onHold", "True")]);
        (await DocAsync(doc, owner)).LegalHold!.By!.Id.Should().Be(officer.Id);
        await FailAsync("Document.OnHold", HttpMethod.Post, hold, officer, new HoldByReferenceRequest(doc.Reference, "Claim expected"), HttpStatusCode.Conflict);
        await FailAsync("Document.NotFound", HttpMethod.Post, hold, officer, new HoldByReferenceRequest("DOC-1999-0001", "Claim expected"), HttpStatusCode.NotFound);
        await FailAsync("Document.ReasonRequired", HttpMethod.Post, hold, officer, new HoldByReferenceRequest(doc.Reference, ""), HttpStatusCode.BadRequest);
        await FailAsync("Permission.Missing", HttpMethod.Post, hold, owner, new HoldByReferenceRequest(doc.Reference, "Claim expected"), HttpStatusCode.Forbidden);
        (await OkAsync<HoldByReferenceResponse>(HttpMethod.Post, release, officer, new HoldByReferenceRequest(doc.Reference, "Case closed"))).OnHold.Should().BeFalse();
        await FailAsync("Document.NotOnHold", HttpMethod.Post, release, officer, new HoldByReferenceRequest(doc.Reference, "Case closed"), HttpStatusCode.Conflict);
        (await AuditsAsync(doc.Id)).Should().OnlyContain(a => !(a.Description + a.NewValues + a.OldValues).Contains("private title"));
        (await NoticesAsync(doc.Id)).Should().HaveCount(2).And.OnlyContain(n => n.Title.Contains(doc.Reference) && !(n.Title + n.Body).Contains("private title"));
    }

    // ── archive ──

    [Fact]
    public async Task An_archived_document_leaves_the_list_and_comes_back()
    {
        var owner = await PersonAsync(Employee);
        var leader = await PersonAsync(Leader);
        var item = await WorkItemAsync(owner);
        var doc = await AddAsync(owner, ("work_item", item.Id));
        await RefusedAsync("Document.NotArchived", doc, "unarchive", leader, v => Why(v), HttpStatusCode.Conflict);
        await RefusedAsync("Document.ReasonRequired", doc, "archive", leader, v => new DocumentReasonRequest(null, v), HttpStatusCode.BadRequest);
        await DoAsync(doc, "archive", leader, v => new DocumentReasonRequest("Replaced", v));
        var d = await DocAsync(doc, owner);
        (d.Archived!.By!.Id, d.Archived.Reason, d.Link!.Reference).Should().Be((leader.Id, "Replaced", item.Reference));
        (await DocsAsync(owner, $"q={doc.Reference}")).Items.Should().BeEmpty();
        (await DocsAsync(owner, $"q={doc.Reference}&archived=true")).Items.Should().ContainSingle(x => x.Archived);
        await RefusedAsync("Document.Archived", doc, "archive", leader, v => Why(v), HttpStatusCode.Conflict);
        await ShouldFailAsync(await PostVersionAsync(owner, doc.Id, 1), "Document.Archived", HttpStatusCode.Conflict);
        await DoAsync(doc, "unarchive", leader, v => new DocumentReasonRequest("Needed again", v));
        (await DocAsync(doc, owner)).Archived.Should().BeNull();
        (await DocActivityAsync(doc.Id)).Should().Equal(DocumentActivityKinds.Added, DocumentActivityKinds.Archived, DocumentActivityKinds.Unarchived);
        (await AuditsAsync(doc.Id)).Select(a => a.Action).Should().Contain([AuditAction.DocumentArchived, AuditAction.DocumentUnarchived]);
        await ArchiveRecordAsync("work_item", item.Id, owner.Id);
        await RefusedAsync("Document.RecordArchived", doc, "archive", leader, v => Why(v), HttpStatusCode.Conflict);
    }

    // ── delete on its own ──

    [Fact]
    public async Task Delete_checks_everything_before_anything_goes()
    {
        var owner = await PersonAsync(Employee);
        var deleter = await PersonAsync([.. Deleter, P.Documents.Manage]);
        var doc = await AddAsync(owner);
        await ShouldFailAsync(await DeleteDocAsync(owner, doc), "Permission.Missing", HttpStatusCode.Forbidden);
        await ShouldFailAsync(await DeleteDocAsync(deleter, doc), "Document.NotArchived", HttpStatusCode.Conflict);
        await FailAsync("Document.NotArchived", HttpMethod.Get, DocUrl(doc.Id, "delete-preview"), deleter, status: HttpStatusCode.Conflict);
        await DoAsync(doc, "archive", deleter, v => Why(v));
        var early = await DeleteDocAsync(deleter, doc);
        (await early.Content.ReadAsStringAsync()).Should().Contain("Document.DeleteTooEarly").And.Contain($"{DateTime.UtcNow.AddDays(30):yyyy-MM-dd}");
        await ArchiveDocAsync(doc.Id, owner.Id);
        await ShouldFailAsync(await DeleteDocAsync(deleter, doc, reason: " "), "Document.ReasonRequired", HttpStatusCode.BadRequest);
        await ShouldFailAsync(await DeleteDocAsync(deleter, doc, "DOC-1999-0001"), "Document.ConfirmMismatch", HttpStatusCode.BadRequest);
        await ShouldFailAsync(await DeleteDocAsync(deleter, doc, password: "Not-the-password-1"), "Document.PasswordIncorrect", HttpStatusCode.BadRequest);

        var preview = await OkAsync<DocumentDeletePreview>(HttpMethod.Get, DocUrl(doc.Id, "delete-preview"), deleter);
        (preview.Versions, preview.LegalHold, preview.DeleteAvailableFrom).Should().Be((1, null, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1))));
        await HoldDirectlyAsync(doc.Id, owner.Id);
        (await OkAsync<DocumentDeletePreview>(HttpMethod.Get, DocUrl(doc.Id, "delete-preview"), deleter)).LegalHold!.By!.Id.Should().Be(owner.Id);
        await ShouldFailAsync(await DeleteDocAsync(deleter, doc), "Document.OnHold", HttpStatusCode.Conflict);
        await ShouldFailAsync(await DeleteDocAsync(await DepartmentManagerAsync(), doc), "Document.OnHold", HttpStatusCode.Conflict);   // LH3
        (await AuditsAsync(doc.Id, AuditAction.DocumentDeleteRejected)).Select(a => a.FailureReason).Should().Equal("not_archived", "too_early", "reference_mismatch", "wrong_password", "on_hold", "on_hold");

        var hidden = await AddAsync(owner, Draft(await CategoryAsync(), level: Restricted, audience: ForNamed, onlyMe: true));
        await ArchiveDocAsync(hidden.Id, owner.Id);
        await ShouldFailAsync(await DeleteDocAsync(deleter, hidden), "Document.NotFound", HttpStatusCode.NotFound);
        await FailAsync("Document.NotFound", HttpMethod.Get, DocUrl(hidden.Id, "delete-preview"), deleter, status: HttpStatusCode.NotFound);
        (await TombstonesAsync(doc.Id)).Should().BeEmpty();
        (await KeysAsync(doc.Id)).Should().ContainSingle().Which.Should().Match(k => File.Exists(PathOf(k)));
    }

    [Theory]
    [InlineData(Confidentiality.Internal)]
    [InlineData(Confidentiality.Restricted)]
    public async Task A_deleted_document_leaves_a_tombstone_with_its_storage_keys_and_no_file(string level)
    {
        var owner = await PersonAsync(Employee);
        var manager = await DepartmentManagerAsync();
        var category = await CategoryAsync();
        var doc = await AddAsync(owner, Draft(category, "Very private title", level, level == Restricted ? ForNamed : null, people: [manager.Id]), "very private.pdf");
        await AddVersionAsync(owner, doc.Id, 1);
        await DoAsync(doc, "versions/2/withdraw", owner, v => Why(v));
        await NoticesAsync(doc.Id);
        await RouteDirectlyAsync(doc.Id, owner.Id, manager.Id);
        var versions = await Data.QueryAsync(db => db.DocumentVersions.AsNoTracking().Where(v => v.DocumentId == doc.Id).OrderBy(v => v.Number).ToListAsync());
        await ArchiveDocAsync(doc.Id, owner.Id);
        (await DeleteDocAsync(manager, doc, doc.Reference.ToLowerInvariant())).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await StatusAsync($"/api/documents/{doc.Reference}", manager)).Should().Be(HttpStatusCode.NotFound);
        versions.Should().HaveCount(2).And.OnlyContain(v => !File.Exists(PathOf(v.StorageKey)));
        (await Data.QueryAsync(async db => new[]
        {
            await db.DocumentVersions.CountAsync(x => x.DocumentId == doc.Id), await db.DocumentPeople.CountAsync(x => x.DocumentId == doc.Id),
            await db.DocumentActivities.CountAsync(x => x.DocumentId == doc.Id), await db.Notifications.CountAsync(x => x.SubjectId == doc.Id.ToString()),
            await db.Routings.CountAsync(x => x.SubjectId == doc.Id), await db.RoutingSends.CountAsync(x => x.SubjectId == doc.Id),
        })).Should().AllBeEquivalentTo(0);

        var stone = (await TombstonesAsync(doc.Id)).Should().ContainSingle().Subject;
        (stone.RecordKind, stone.Reference, stone.Confidentiality, stone.DeletedById, stone.DeleteReason, stone.ArchivedById, stone.ArchiveReason)
            .Should().Be(("document", doc.Reference, level, manager.Id, "Duplicate", owner.Id, "Old version"));
        stone.Title.Should().Be(level == Internal ? "Very private title" : null);
        stone.CategoryCode.Should().Be(await Data.QueryAsync(db => db.LookupItems.Where(l => l.Id == category).Select(l => l.Code).SingleAsync()));
        stone.FilesPurgedAtUtc.Should().NotBeNull();
        stone.Summary.Should().NotContain("rivate");
        JsonDocument.Parse(stone.Summary).RootElement.GetProperty("files").EnumerateArray()
            .Select(f => (f.GetProperty("number").GetInt32(), f.GetProperty("sha256").GetString(), f.GetProperty("size").GetInt64(), f.GetProperty("key").GetString()))
            .Should().Equal(versions.Select(v => (v.Number, (string?)v.Sha256, v.SizeBytes, (string?)v.StorageKey)));
        var log = (await AuditsAsync(doc.Id, AuditAction.DocumentDeleted)).Should().ContainSingle().Subject;
        (log.Description + log.NewValues).Should().Contain(doc.Reference).And.NotContain("rivate");

        // the Deleted records page
        var page = await OkAsync<PagedResult<DeletedRecordItem>>(HttpMethod.Get, $"/api/admin/deleted-records?kind=document&q={doc.Reference}", manager);
        var row = page.Items.Should().ContainSingle().Subject;
        var raw = await (await SendAsync(HttpMethod.Get, $"/api/admin/deleted-records/{row.Id}", manager)).Content.ReadAsStringAsync();
        raw.Should().NotContain(versions[0].StorageKey);
        var detail = JsonSerializer.Deserialize<DeletedRecordDetail>(raw, AuthApi.Json)!;
        (detail.Summary.Attachments, detail.Summary.Files.Count, detail.Summary.DeletedWith).Should().Be((2, 2, null));

        // a file that could not be deleted at once is finished by the hourly job, from the keys in the tombstone
        await File.WriteAllTextAsync(PathOf(versions[1].StorageKey), "left behind");
        await Data.ExecuteAsync(db => db.DeletedRecords.Where(r => r.Id == stone.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.FilesPurgedAtUtc, (DateTime?)null)));
        await using (var scope = Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<global::Infrastructure.WorkItems.AttachmentMaintenance>().PurgeDeletedRecordFilesAsync(CancellationToken.None);
        File.Exists(PathOf(versions[1].StorageKey)).Should().BeFalse();
        (await TombstonesAsync(doc.Id)).Single().FilesPurgedAtUtc.Should().NotBeNull();
        var next = await AddAsync(owner, Draft(category));
        next.Reference.Should().NotBe(doc.Reference, "a reference is never used again (DR1)");
    }

    /// <summary>A send about a document as phase 5 will write it.</summary>
    private Task RouteDirectlyAsync(Guid document, Guid from, Guid to) => Data.ExecuteAsync(async db =>
    {
        var send = RoutingSend.Create(RoutingSubjectKinds.Document, document, null, RoutingPurposes.Information, from, 1, DateTime.UtcNow);
        db.RoutingSends.Add(send);
        db.Routings.Add(Routing.Create(2900, Random.Shared.Next(10_000, 99_999), new RoutingDraft(send.Id, RoutingSubjectKinds.Document, document, null,
            RoutingPurposes.Information, from, to, null, Priorities.Medium, null, false, null, 0, null), DateTime.UtcNow));
        await db.SaveChangesAsync();
    });

    [Fact]
    public async Task A_hold_that_arrives_after_the_checks_stops_the_documents_own_delete()
    {
        var owner = await PersonAsync(Employee);
        var manager = await DepartmentManagerAsync();
        var doc = await AddAsync(owner);
        await ArchiveDocAsync(doc.Id, owner.Id);

        // The hold is written but not committed, so the first check still sees none; the delete then waits for the row lock.
        await using var other = new NpgsqlConnection(Factory.ConnectionString);
        await other.OpenAsync();
        await using var tx = await other.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand($"UPDATE lawms.documents SET legal_hold_at_utc = now(), legal_hold_by_id = '{owner.Id}', legal_hold_reason = 'Claim expected' WHERE id = '{doc.Id}'", other, tx))
            await hold.ExecuteNonQueryAsync();
        var delete = DeleteDocAsync(manager, doc);
        await WaitUntilBlockedAsync(delete);
        await tx.CommitAsync();
        await ShouldFailAsync(await delete, "Document.OnHold", HttpStatusCode.Conflict);
        (await ExistsAsync(doc.Id)).Should().BeTrue();
        (await KeysAsync(doc.Id)).Should().ContainSingle().Which.Should().Match(k => File.Exists(PathOf(k)));
        (await TombstonesAsync(doc.Id)).Should().BeEmpty();
        (await AuditsAsync(doc.Id, AuditAction.DocumentDeleteRejected)).Should().ContainSingle("the refusal is written after the rollback").Which.FailureReason.Should().Be("on_hold");
    }

    // ── with its record ──

    [Theory]
    [InlineData("work_item")]
    [InlineData("work_item_task")]
    [InlineData("task")]
    [InlineData("parent_task")]
    [InlineData("report")]
    public async Task A_held_document_stops_the_delete_of_its_record_and_goes_with_it_after_the_release(string kind)
    {
        var owner = await PersonAsync(Leader);
        var manager = await DepartmentManagerAsync();
        var record = await RecordAsync(kind, owner);
        var doc = await AddAsync(owner, Draft(await CategoryAsync(), "Very private title", Restricted, ForNamed, (record.DocumentKind, record.DocumentRecordId), onlyMe: true));
        var other = await AddAsync(owner, (record.DocumentKind, record.DocumentRecordId));
        await DoAsync(other, "archive", owner, v => new DocumentReasonRequest("Replaced", v));
        await HoldDirectlyAsync(doc.Id, manager.Id);
        // the record has files of its own, as in the delete tests of features 05, 06 and 09
        var path = record.Kind switch { "work_item" => "work-items", "task" => "tasks", _ => "reports" };
        (await PostFormAsync($"/api/{path}/{record.Id}/attachments", owner, [], ("notes.pdf", NewPdf()))).StatusCode.Should().Be(HttpStatusCode.OK);
        var ownFile = await Data.QueryAsync(async db => await db.WorkItemAttachments.Where(a => a.WorkItemId == record.Id).Select(a => a.StorageKey)
            .Concat(db.TaskAttachments.Where(a => a.TaskId == record.Id).Select(a => a.StorageKey))
            .Concat(db.ReportAttachments.Where(a => a.ReportId == record.Id).Select(a => a.StorageKey)).SingleAsync());
        await ArchiveRecordAsync(record.Kind, record.Id, owner.Id, daysAgo: 31);

        var refused = await DeleteRecordAsync(manager, record.Kind, record.Id, record.Reference);
        var text = await refused.Content.ReadAsStringAsync();
        (refused.StatusCode, await refused.ErrorCodeAsync()).Should().Be((HttpStatusCode.Conflict, BlockedCode(record.Kind)));
        JsonDocument.Parse(text).RootElement.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()).Should().Equal(doc.Reference);
        text.Should().NotContain("private title");
        await RefusalIsAuditedAsync(record, manager, "on_hold", doc.Reference);
        (await ExistsAsync(doc.Id), await ExistsAsync(other.Id)).Should().Be((true, true));

        // the dialogs say how many go
        (await CountShownAsync(record, manager)).Should().Be(2);
        var keys = (await KeysAsync(doc.Id)).Concat(await KeysAsync(other.Id)).ToList();
        await DoAsync(doc, "release", manager, v => new DocumentReasonRequest("Case closed", v));
        var deleted = await DeleteRecordAsync(manager, record.Kind, record.Id, record.Reference);
        deleted.IsSuccessStatusCode.Should().BeTrue(await deleted.Content.ReadAsStringAsync());
        (await ExistsAsync(doc.Id), await ExistsAsync(other.Id)).Should().Be((false, false));
        keys.Should().HaveCount(2).And.OnlyContain(k => !File.Exists(PathOf(k)));
        File.Exists(PathOf(ownFile)).Should().BeFalse();

        var stone = (await TombstonesAsync(doc.Id)).Should().ContainSingle().Subject;
        (stone.Title, stone.Confidentiality, stone.DeleteReason, stone.ArchivedById, stone.ArchiveReason).Should()
            .Be((null, Restricted, "Duplicate registration", owner.Id, "Record filed"), "it takes the archive data of the record (RV1)");
        stone.ArchivedAtUtc.Should().BeCloseTo(DateTime.UtcNow.AddDays(-31), TimeSpan.FromMinutes(5));
        var summary = JsonDocument.Parse(stone.Summary).RootElement;
        summary.GetProperty("deletedWith").GetString().Should().Be(record.Reference);
        summary.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("key").GetString()).Should().Equal(keys[0]);
        (await TombstonesAsync(other.Id)).Should().ContainSingle(t => t.Title == "Lease agreement" && t.ArchiveReason == "Replaced", "one that was archived keeps its own");
        var ofRecord = (await TombstonesAsync(record.Id)).Should().ContainSingle().Subject;
        ofRecord.Summary.Should().Contain(ownFile).And.NotContain(keys[0], "each document has its own");
        new[] { stone.FilesPurgedAtUtc, ofRecord.FilesPurgedAtUtc }.Should().NotContainNulls();
        (await AuditsAsync(doc.Id, AuditAction.DocumentDeleted)).Should().ContainSingle().Which.Description.Should().Contain(record.Reference);
        var shown = (await OkAsync<PagedResult<DeletedRecordItem>>(HttpMethod.Get, $"/api/admin/deleted-records?q={doc.Reference}", manager)).Items.Single();
        (await OkAsync<DeletedRecordDetail>(HttpMethod.Get, $"/api/admin/deleted-records/{shown.Id}", manager)).Summary.DeletedWith.Should().Be(record.Reference);
    }

    private static string BlockedCode(string kind) => kind switch { "work_item" => "WorkItem.DeleteBlocked", "task" => "Task.DeleteBlocked", _ => "Report.DeleteBlocked" };

    private async Task<int> CountShownAsync(RecordRow r, Person who) => r.Kind switch
    {
        "work_item" => (await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{r.Reference}", who)).Archive!.Documents,
        "task" => (await OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{r.Reference}", who)).Archive!.Documents,
        _ => (await OkAsync<ReportDeletePreview>(HttpMethod.Get, $"/api/reports/{r.Id}/delete-preview", who)).Documents,
    };

    /// <summary>
    /// The hold arrives after the guard has passed (07 §1). With <paramref name="trigger"/> off only the delete statement and the foreign key
    /// protect the document (layer 2); with it on, a statement that forgets the condition is refused too (layer 3).
    /// </summary>
    [Theory]
    [InlineData("work_item", false)]
    [InlineData("work_item_task", false)]
    [InlineData("task", false)]
    [InlineData("parent_task", false)]
    [InlineData("report", false)]
    [InlineData("work_item", true)]
    [InlineData("work_item_task", true)]
    [InlineData("task", true)]
    [InlineData("parent_task", true)]
    [InlineData("report", true)]
    public async Task A_hold_that_arrives_after_the_guard_still_stops_the_delete(string kind, bool trigger)
    {
        var owner = await PersonAsync(Leader);
        var manager = await DepartmentManagerAsync();
        var record = await RecordAsync(kind, owner);
        var doc = await AddAsync(owner, (record.DocumentKind, record.DocumentRecordId));
        var free = await AddAsync(owner, (record.DocumentKind, record.DocumentRecordId));
        await ArchiveRecordAsync(record.Kind, record.Id, owner.Id, daysAgo: 31);
        var keys = (await KeysAsync(doc.Id)).Concat(await KeysAsync(free.Id)).ToList();
        if (!trigger) await TriggersAsync("DISABLE");
        var held = 0;
        Factory.AfterDeleteGuards = async id =>
        {
            if (id != record.Id) return;
            (await Data.QueryAsync(db => db.Documents.CountAsync(d => d.Id == doc.Id && d.LegalHoldAtUtc != null))).Should().Be(0, "the guard has just passed");
            await HoldDirectlyAsync(doc.Id, manager.Id);
            held++;
        };
        try
        {
            var refused = await DeleteRecordAsync(manager, record.Kind, record.Id, record.Reference);
            var text = await refused.Content.ReadAsStringAsync();
            (refused.StatusCode, await refused.ErrorCodeAsync()).Should().Be((HttpStatusCode.Conflict, BlockedCode(record.Kind)), text);
            JsonDocument.Parse(text).RootElement.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()).Should().Equal(doc.Reference);
        }
        finally
        {
            Factory.AfterDeleteGuards = null;
            if (!trigger) await TriggersAsync("ENABLE");
        }

        held.Should().Be(1);
        (await ExistsAsync(doc.Id), await ExistsAsync(free.Id)).Should().Be((true, true), "everything rolls back");
        keys.Should().HaveCount(2).And.OnlyContain(k => File.Exists(PathOf(k)));
        foreach (var id in new[] { doc.Id, free.Id, record.Id }) (await TombstonesAsync(id)).Should().BeEmpty();
        (await AuditsAsync(free.Id, AuditAction.DocumentDeleted)).Should().BeEmpty();
        await RefusalIsAuditedAsync(record, manager, "on_hold", doc.Reference);
        if (!trigger) return;
        var raw = async () => await Data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"DELETE FROM lawms.documents WHERE id = {doc.Id}"));
        (await raw.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Be("document is under legal hold");
    }

    private Task TriggersAsync(string verb) => Data.ExecuteAsync(async db =>
    {
#pragma warning disable EF1002 // DISABLE or ENABLE, from the test itself
        await db.Database.ExecuteSqlRawAsync($"ALTER TABLE lawms.documents {verb} TRIGGER trg_documents_hold; ALTER TABLE lawms.document_versions {verb} TRIGGER trg_document_versions_hold;");
#pragma warning restore EF1002
    });

    [Theory]
    [InlineData("work_item")]
    [InlineData("task")]
    [InlineData("report")]
    public async Task A_record_with_documents_the_person_can_not_open_is_not_deleted(string kind)
    {
        var owner = await PersonAsync(Leader);
        var supervisor = await PersonAsync(AllButFullAccess);
        var record = await RecordAsync(kind, owner);
        var hidden = await AddAsync(owner, Draft(await CategoryAsync(), level: Restricted, audience: ForNamed, link: (record.DocumentKind, record.DocumentRecordId), onlyMe: true));
        await ArchiveRecordAsync(record.Kind, record.Id, owner.Id, daysAgo: 31);
        (await CountShownAsync(record, supervisor)).Should().Be(0);
        var refused = await DeleteRecordAsync(supervisor, record.Kind, record.Id, record.Reference);
        await ShouldFailAsync(refused, "Document.HasHiddenDocuments", HttpStatusCode.Conflict);
        (await refused.Content.ReadAsStringAsync()).Should().NotContain(hidden.Reference);
        await RefusalIsAuditedAsync(record, supervisor, "hidden_documents");

        // the department manager can open it, so for them the record goes
        var deleted = await DeleteRecordAsync(await DepartmentManagerAsync(), record.Kind, record.Id, record.Reference);
        deleted.IsSuccessStatusCode.Should().BeTrue(await deleted.Content.ReadAsStringAsync());
        (await TombstonesAsync(hidden.Id)).Should().ContainSingle(t => t.Title == null);
    }

    [Fact]
    public async Task A_document_added_while_its_record_is_deleted_stops_the_delete()
    {
        var owner = await PersonAsync(Leader);
        var manager = await DepartmentManagerAsync();
        var item = await WorkItemAsync(owner);
        await ArchiveRecordAsync("work_item", item.Id, owner.Id, daysAgo: 31);
        var (category, id, reference) = (await CategoryAsync(), Guid.NewGuid(), "DOC-2900-" + Random.Shared.Next(10_000, 99_999));

        // Not committed yet: no check can see it, and the delete of the item waits for this row's foreign key lock.
        await using var other = new NpgsqlConnection(Factory.ConnectionString);
        await other.OpenAsync();
        await using var tx = await other.BeginTransactionAsync();
        await using (var insert = new NpgsqlCommand($"""
            INSERT INTO lawms.documents (id, reference, reference_year, reference_number, title, category_id, confidentiality, audience, work_item_id, created_by_id, created_at_utc, updated_at_utc)
            VALUES ('{id}', '{reference}', 2900, {reference[9..]}, 'Added just now', '{category}', 'internal', 'record', '{item.Id}', '{owner.Id}', now(), now())
            """, other, tx))
            await insert.ExecuteNonQueryAsync();
        var delete = DeleteRecordAsync(manager, "work_item", item.Id, item.Reference);
        await WaitUntilBlockedAsync(delete, "%DELETE FROM lawms.work_items%");
        await tx.CommitAsync();

        var refused = await delete;
        var text = await refused.Content.ReadAsStringAsync();
        (refused.StatusCode, await refused.ErrorCodeAsync()).Should().Be((HttpStatusCode.Conflict, "WorkItem.DeleteBlocked"), text);
        JsonDocument.Parse(text).RootElement.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()).Should().Equal("has_documents");
        (await ExistsAsync(id)).Should().BeTrue();
        (await TombstonesAsync(item.Id)).Should().BeEmpty();
        await RefusalIsAuditedAsync(new RecordRow("work_item", item.Id, item.Reference, item.Id, "work_item"), manager, "has_documents");
        await Data.ExecuteAsync(db => db.Documents.Where(d => d.Id == id).ExecuteDeleteAsync());
    }
}
