using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Documents;
using Application.DTOs.Reports;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Correspondence;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Documents;

/// <summary>People, records, documents and shortcuts shared by the document tests (feature 11).</summary>
public abstract class DocumentTestBase(LawmsApiFactory factory) : CorrespondenceTestBase(factory)
{
    /// <summary>The permissions every default role has.</summary>
    protected static readonly string[] Everyone =
        [P.Documents.Read, P.WorkItems.Read, P.Tasks.Read, P.Reports.Read, P.Correspondence.Read, P.Inbox.Read];
    protected static readonly string[] Employee =
        [.. Everyone, P.Documents.Create, P.WorkItems.Create, P.Tasks.Create, P.Reports.Create, P.Correspondence.Create];
    protected static readonly string[] Leader = [.. Employee, P.Documents.Manage, P.WorkItems.Manage, P.WorkItems.Archive, P.Tasks.Assign, P.Reports.Manage];
    protected static readonly string[] DocumentApprover = [.. Everyone, P.Approvals.Perform];
    protected static readonly string[] AllButFullAccess = [.. PermissionCatalog.ByKey.Keys.Where(k => k != P.Records.FullAccess)];

    protected const string Internal = Confidentiality.Internal;
    protected const string Restricted = Confidentiality.Restricted;
    protected const string ForRecord = DocumentAudiences.Record;
    protected const string ForNamed = DocumentAudiences.Named;

    /// <summary>The department manager: every permission, <c>records.full_access</c> included.</summary>
    protected Task<Person> DepartmentManagerAsync() => PersonAsync([.. PermissionCatalog.ByKey.Keys]);

    // ── documents ──

    protected sealed record Doc(Guid Id, string Reference);

    protected static string DocUrl(Guid id, string action = "") => $"/api/documents/{id}" + (action.Length == 0 ? "" : "/" + action);

    /// <summary>A PDF nobody uploaded before: two files with other text have other hashes.</summary>
    protected static byte[] NewPdf() => TestFiles.Pdf(pageText: Guid.NewGuid().ToString("N"));

    protected static CreateDocumentRequest Draft(Guid category, string title = "Lease agreement", string? level = Internal, string? audience = null,
        (string Kind, Guid Id)? link = null, Guid[]? people = null, bool onlyMe = false, string? note = null) =>
        new(title, category, null, link?.Kind, link?.Id, note, level, audience, people, onlyMe);

    protected Task<Guid> CategoryAsync() => LookupAsync(LookupLists.DocumentCategories);

    protected async Task<HttpResponseMessage> PostFormAsync(string url, Person who, IEnumerable<(string Name, string Value)> fields, params (string Name, byte[] Content)[] files)
    {
        var form = new MultipartFormDataContent();
        foreach (var (name, value) in fields) form.Add(new StringContent(value), name);
        foreach (var (name, content) in files)
        {
            var part = new ByteArrayContent(content);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(part, "file", name);
        }
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
        return await Client.SendAsync(request);
    }

    protected Task<HttpResponseMessage> PostDocumentAsync(Person who, CreateDocumentRequest data, string name = "lease.pdf", byte[]? content = null) =>
        PostFormAsync("/api/documents", who, [("data", JsonSerializer.Serialize(data, AuthApi.Json))], (name, content ?? NewPdf()));

    protected async Task<Doc> AddAsync(Person who, CreateDocumentRequest data, string name = "lease.pdf", byte[]? content = null)
    {
        var response = await PostDocumentAsync(who, data, name, content);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var made = (await response.Content.ReadFromJsonAsync<CreateDocumentResponse>(AuthApi.Json))!;
        return new Doc(made.Id, made.Reference);
    }

    /// <summary>An internal document, on a record when one is given.</summary>
    protected async Task<Doc> AddAsync(Person who, (string Kind, Guid Id)? link = null) => await AddAsync(who, Draft(await CategoryAsync(), link: link));

    protected Task<HttpResponseMessage> PostVersionAsync(Person who, Guid id, int basedOn, byte[]? content = null, string name = "lease-new.pdf", string? note = null) =>
        PostFormAsync(DocUrl(id, "versions"), who, [("basedOn", basedOn.ToString()), .. note is null ? [] : new[] { ("note", note) }], (name, content ?? NewPdf()));

    protected async Task<int> AddVersionAsync(Person who, Guid id, int basedOn, byte[]? content = null, string name = "lease-new.pdf", string? note = null)
    {
        var response = await PostVersionAsync(who, id, basedOn, content, name, note);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<AddDocumentVersionResponse>(AuthApi.Json))!.Number;
    }

    protected Task<DocumentDetail> DocAsync(Doc d, Person who) => OkAsync<DocumentDetail>(HttpMethod.Get, $"/api/documents/{d.Reference}", who);

    protected Task<uint> DocVersionAsync(Guid id) => Data.QueryAsync(db => db.Documents.Where(d => d.Id == id).Select(d => d.Version).SingleAsync());

    /// <summary>A write with the document's current row version.</summary>
    protected async Task<DocumentSavedResponse> DoAsync(Doc d, string action, Person who, Func<uint, object> body, HttpMethod? method = null) =>
        await OkAsync<DocumentSavedResponse>(method ?? HttpMethod.Post, DocUrl(d.Id, action), who, body(await DocVersionAsync(d.Id)));

    protected async Task RefusedAsync(string code, Doc d, string action, Person who, Func<uint, object> body, HttpStatusCode? status = null, HttpMethod? method = null) =>
        await FailAsync(code, method ?? HttpMethod.Post, DocUrl(d.Id, action), who, body(await DocVersionAsync(d.Id)), status);

    protected static async Task ShouldFailAsync(HttpResponseMessage response, string code, HttpStatusCode? status = null)
    {
        (await response.ErrorCodeAsync()).Should().Be(code, await response.Content.ReadAsStringAsync());
        if (status is { } s) response.StatusCode.Should().Be(s);
    }

    protected async Task<HttpStatusCode> StatusAsync(string url, Person who) => (await SendAsync(HttpMethod.Get, url, who)).StatusCode;

    protected Task<PagedResult<DocumentListItem>> DocsAsync(Person who, string query = "pageSize=100") =>
        OkAsync<PagedResult<DocumentListItem>>(HttpMethod.Get, "/api/documents?" + query, who);

    /// <summary>Marks a row as if the scanner had been down during the upload ("keep and scan later").</summary>
    protected Task WaitForScanAsync(Guid id, int number) => Data.ExecuteAsync(db => db.DocumentVersions.Where(v => v.DocumentId == id && v.Number == number)
        .ExecuteUpdateAsync(s => s.SetProperty(v => v.ScanStatus, WorkItemAttachment.ScanPending)));

    // ── records ──

    /// <summary>A work item owned by <paramref name="owner"/>.</summary>
    protected async Task<CreateWorkItemResponse> WorkItemAsync(Person owner, string level = Internal, Guid[]? members = null, Guid[]? viewers = null) =>
        await OkAsync<CreateWorkItemResponse>(HttpMethod.Post, "/api/work-items", owner, new CreateWorkItemRequest("Supplier claim", "Details",
            await LookupAsync(LookupLists.WorkItemCategories), owner.Id, members, viewers, Priorities.Medium, level, null, null, OnlyMe: true));

    protected async Task<CreateTaskResponse> TaskAsync(Person owner, Guid? workItem = null, Guid? parent = null, DateOnly? start = null, bool hidden = false) =>
        await OkAsync<CreateTaskResponse>(HttpMethod.Post, "/api/tasks", owner, new CreateTaskRequest("Read the claim", null, await LookupAsync(LookupLists.TaskTypes),
            workItem, parent, owner.Id, false, null, null, Priorities.Medium, TaskComplexities.Simple, start, null, null, null, null, hidden, false));

    protected async Task<CreateReportResponse> ReportAsync(Person author, string level = Internal, Guid? workItem = null, Guid[]? readers = null)
    {
        var admin = await PersonAsync(P.Reports.Read, P.ReportTemplates.Manage);
        var name = "Opinion " + Guid.NewGuid().ToString("N")[..6];
        var template = await OkAsync<ReportTemplateDetail>(HttpMethod.Post, "/api/report-templates", admin, new SaveReportTemplateRequest(name, "رأي " + name[^6..], "Opinion",
            await LookupAsync(LookupLists.ReportTypes), [], [new ReportTemplateSectionDto("findings", "Findings", "النتائج", ReportSectionKinds.Text, true, null, null)], []));
        return await OkAsync<CreateReportResponse>(HttpMethod.Post, "/api/reports", author,
            new CreateReportRequest(template.Id, "Opinion on the claim", null, workItem, null, level, null, null, false, readers, OnlyMe: true));
    }

    /// <summary>Archives a row directly: these tests are about the document, not about closing the record first.</summary>
    protected Task ArchiveRecordAsync(string kind, Guid id, Guid by, int daysAgo = 0) => Data.ExecuteAsync(db => kind switch
    {
        DocumentLinkKinds.WorkItem => db.Database.ExecuteSqlAsync($"UPDATE lawms.work_items SET status = 'cancelled', archived_at_utc = now() - make_interval(days => {daysAgo}), archived_by_id = {by}, archive_reason = 'Record filed' WHERE id = {id}"),
        DocumentLinkKinds.Task => db.Database.ExecuteSqlAsync($"UPDATE lawms.tasks SET status = 'cancelled', archived_at_utc = now() - make_interval(days => {daysAgo}), archived_by_id = {by}, archive_reason = 'Record filed' WHERE id = {id}"),
        DocumentLinkKinds.Report => db.Database.ExecuteSqlAsync($"UPDATE lawms.reports SET status = 'cancelled', archived_at_utc = now() - make_interval(days => {daysAgo}), archived_by_id = {by}, archive_reason = 'Record filed' WHERE id = {id}"),
        _ => db.Database.ExecuteSqlAsync($"UPDATE lawms.correspondence SET status = 'cancelled', archived_at_utc = now() - make_interval(days => {daysAgo}), archived_by_id = {by}, archive_reason = 'Record filed' WHERE id = {id}"),
    });

    // ── denials ──

    /// <summary>An administrator denies a permission; the person signs in again.</summary>
    protected async Task<Person> DenyAsync(Person who, string permission)
    {
        var admin = await PersonAsync(P.PermissionsAdmin.Read, P.PermissionsAdmin.Grant, P.PermissionsAdmin.Deny);
        (await SendAsync(HttpMethod.Post, $"/api/users/{who.Id}/permissions/overrides", admin, new OverrideRequest(permission, false, "Not allowed", null)))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        return who with { Token = (await Client.LoginAsync(who.User.Email!)).AccessToken };
    }

    // ── effects ──

    protected Task<List<AuditLog>> AuditsAsync(Guid entity, AuditAction? action = null) => Data.QueryAsync(db => db.AuditLogs.AsNoTracking()
        .Where(a => a.EntityId == entity.ToString() && (action == null || a.Action == action)).OrderBy(a => a.Id).ToListAsync());

    protected Task<List<string>> DocActivityAsync(Guid id) => Data.QueryAsync(db => db.DocumentActivities.AsNoTracking()
        .Where(a => a.DocumentId == id).OrderBy(a => a.OccurredAtUtc).ThenBy(a => a.Id).Select(a => a.Kind).ToListAsync());

    /// <summary>Waits until the dispatcher has sent everything, then returns the notices about one record.</summary>
    protected async Task<List<Notification>> NoticesAsync(Guid subject, string? type = null)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (await Data.QueryAsync(db => db.NotificationEvents.AnyAsync(e => e.ProcessedAtUtc == null)) && DateTime.UtcNow < until)
            await Task.Delay(50);
        return await Data.QueryAsync(db => db.Notifications.AsNoTracking().Where(n => n.SubjectId == subject.ToString() && (type == null || n.Type == type)).ToListAsync());
    }

    protected static string PathOf(string storageKey) => Path.Combine(LawmsApiFactory.AttachmentsPath, storageKey);

    protected Task<List<string>> KeysAsync(Guid id) => Data.QueryAsync(db => db.DocumentVersions.AsNoTracking().Where(v => v.DocumentId == id)
        .OrderBy(v => v.Number).Select(v => v.StorageKey).ToListAsync());

    /// <summary>Every file of the store, quarantine included. The classes of this collection run one after the other.</summary>
    protected static HashSet<string> StoredFiles() => Directory.Exists(LawmsApiFactory.AttachmentsPath)
        ? [.. Directory.EnumerateFiles(LawmsApiFactory.AttachmentsPath, "*", SearchOption.AllDirectories)] : [];

    // ── two transactions at once ──

    /// <summary>Until this request waits for a row lock that another transaction holds.</summary>
    protected async Task WaitUntilBlockedAsync(Task request, string statement = "%lawms.documents%FOR UPDATE%")
    {
        for (var i = 0; i < 200; i++)
        {
            if (request.IsCompleted) break;
            var waiting = await Data.QueryAsync(async db => (await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND pid <> pg_backend_pid() AND query LIKE {statement}
                """).ToListAsync()).Single());
            if (waiting > 0) return;
            await Task.Delay(50);
        }
        request.IsCompleted.Should().BeFalse("the request must wait for the other transaction");
        throw new TimeoutException("The request never reached the lock.");
    }

    /// <summary>An open connection of its own with a transaction, for what "someone else" has done but not committed.</summary>
    protected async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> OtherTransactionAsync(params string[] statements)
    {
        var connection = new NpgsqlConnection(Factory.ConnectionString);
        await connection.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        foreach (var sql in statements)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync();
        }
        return (connection, transaction);
    }
}
