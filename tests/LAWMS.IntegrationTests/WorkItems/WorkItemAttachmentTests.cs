using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using Domain.Errors;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.WorkItems;

/// <summary>Feature 05 phase 3b gate: attachments API (09-attachments §5–§8): upload checks, quota, antivirus, download headers, remove/restore/purge.</summary>
[Collection(ApiCollection.Name)]
public sealed class WorkItemAttachmentTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static readonly string[] Employee = [P.WorkItems.Read, P.WorkItems.Create];

    private sealed record Person(ApplicationUser User, string Token)
    {
        public Guid Id => User.Id;
    }

    private async Task<Person> PersonAsync(params string[] permissions)
    {
        var user = await _data.CreateUserWithPermissionsAsync(permissions);
        return new Person(user, (await _client.LoginAsync(user.Email!)).AccessToken);
    }

    private async Task<CreateWorkItemResponse> CreateAsync(Person owner, string confidentiality = Confidentiality.Internal, Guid[]? viewers = null, Guid[]? members = null)
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var category = LookupItem.Create(LookupLists.WorkItemCategories, "a_" + suffix, "Files " + suffix, "ملفات " + suffix, null, 1);
        await _data.ExecuteAsync(async db => { db.LookupItems.Add(category); await db.SaveChangesAsync(); });
        var response = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/work-items", owner.Token,
            new CreateWorkItemRequest("Supplier agreement files", "Details", category.Id, owner.Id, members, viewers, Priorities.Medium,
                confidentiality, null, null, OnlyMe: true));
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CreateWorkItemResponse>(AuthApi.Json))!;
    }

    private async Task<HttpResponseMessage> UploadAsync(Person who, Guid itemId, params (string Name, byte[] Content, string? Description)[] files)
    {
        var form = new MultipartFormDataContent();
        foreach (var (name, content, _) in files)
        {
            var part = new ByteArrayContent(content);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(part, "files", name);
        }
        foreach (var (_, _, description) in files)
            form.Add(new StringContent(description ?? ""), "descriptions");
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/work-items/{itemId}/attachments") { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
        return await _client.SendAsync(request, Ct);
    }

    private async Task<UploadResult> UploadOkAsync(Person who, Guid itemId, params (string Name, byte[] Content, string? Description)[] files)
    {
        var response = await UploadAsync(who, itemId, files);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<UploadResult>(AuthApi.Json, Ct))!;
    }

    private async Task<HttpResponseMessage> GetAsync(Person who, string url, string? ifNoneMatch = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
        if (ifNoneMatch is not null)
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        return await _client.SendAsync(request, Ct);
    }

    private static (string, byte[], string?) F(string name, byte[] content, string? description = null) => (name, content, description);

    [Fact]
    public async Task Upload_accepts_good_files_and_refuses_each_bad_one_on_its_own()
    {
        var owner = await PersonAsync(Employee);
        var item = await CreateAsync(owner);

        var result = await UploadOkAsync(owner, item.Id,
            F("agreement.pdf", TestFiles.Pdf(), "Signed copy"),
            F("notes.md", TestFiles.Text("# Notes\n\nCall the supplier.\n")),
            F("invoice.pdf", TestFiles.Exe),
            F("macro.docx", TestFiles.Docx(new Dictionary<string, string> { ["word/vbaProject.bin"] = "x" })),
            F("page.html", TestFiles.Text("<b>x</b>")));

        result.Accepted.Select(a => (a.Name, a.Kind, a.Description)).Should().BeEquivalentTo(new[]
        {
            ("agreement.pdf", AttachmentKinds.Pdf, (string?)"Signed copy"), ("notes.md", AttachmentKinds.Markdown, (string?)null),
        });
        result.Accepted.Should().OnlyContain(a => a.ScanStatus == "clean" && a.CanDownload && a.UploadedBy!.Id == owner.Id);
        result.Rejected.Select(r => (r.FileName, r.Code)).Should().BeEquivalentTo(new[]
        {
            ("invoice.pdf", AttachmentErrors.TypeNotAllowed.Code), ("macro.docx", AttachmentErrors.UnsafeOffice.Code),
            ("page.html", AttachmentErrors.TypeNotAllowed.Code),
        });

        var list = (await (await GetAsync(owner, $"/api/work-items/{item.Id}/attachments")).Content.ReadFromJsonAsync<AttachmentList>(AuthApi.Json, Ct))!;
        list.Items.Should().HaveCount(2);
        list.CanAttach.Should().BeTrue();
        list.Limits.ActiveFiles.Should().Be(2);
        list.Limits.AllowedExtensions.Should().Contain(".pdf").And.NotContain(".html");

        // Stored on disk under a server name, never the user's name.
        var keys = await _data.QueryAsync(db => db.WorkItemAttachments.Where(a => a.WorkItemId == item.Id).Select(a => a.StorageKey).ToListAsync());
        keys.Should().OnlyContain(k => System.Text.RegularExpressions.Regex.IsMatch(k, @"^\d{4}/\d{2}/[0-9a-f]{32}\.bin$"));
        keys.Should().OnlyContain(k => File.Exists(Path.Combine(LawmsApiFactory.AttachmentsPath, k)));

        var activity = await _data.QueryAsync(db => db.WorkItemActivities.CountAsync(a => a.WorkItemId == item.Id && a.Kind == WorkItemActivityKinds.AttachmentAdded));
        activity.Should().Be(1, "one activity entry per upload, not per file");
        (await _data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.EntityId == item.Id.ToString() && a.Action == AuditAction.WorkItemAttachmentAdded)))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Same_content_twice_is_refused_as_a_duplicate()
    {
        var owner = await PersonAsync(Employee);
        var item = await CreateAsync(owner);
        var pdf = TestFiles.Pdf();

        var first = await UploadOkAsync(owner, item.Id, F("a.pdf", pdf), F("copy.pdf", pdf));
        first.Accepted.Should().ContainSingle().Which.Name.Should().Be("a.pdf");
        first.Rejected.Should().ContainSingle(r => r.FileName == "copy.pdf" && r.Code == AttachmentErrors.Duplicate.Code)
            .Which.Message.Should().Contain("a.pdf");

        var again = await UploadOkAsync(owner, item.Id, F("other-name.pdf", pdf));
        again.Accepted.Should().BeEmpty();
        again.Rejected.Should().ContainSingle(r => r.Code == AttachmentErrors.Duplicate.Code);
    }

    [Fact]
    public async Task Infected_file_is_refused_and_audited_and_a_down_scanner_refuses_the_upload()
    {
        var owner = await PersonAsync(Employee);
        var item = await CreateAsync(owner);

        var result = await UploadOkAsync(owner, item.Id, F("eicar.txt", TestFiles.Text(FakeVirusScanner.Eicar)), F("ok.txt", TestFiles.Text("fine")));
        result.Rejected.Should().ContainSingle(r => r.FileName == "eicar.txt" && r.Code == AttachmentErrors.Infected.Code);
        result.Accepted.Should().ContainSingle(a => a.Name == "ok.txt");
        var audit = await _data.QueryAsync(db => db.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.EntityId == item.Id.ToString() && a.Action == AuditAction.AttachmentRejectedInfected));
        audit.Outcome.Should().Be(AuditOutcome.Failure);

        factory.Scanner.Down = true;
        try
        {
            var response = await UploadAsync(owner, item.Id, F("later.txt", TestFiles.Text("later")));
            response.StatusCode.Should().Be(HttpStatusCode.OK, "each file is refused on its own");
            var body = (await response.Content.ReadFromJsonAsync<UploadResult>(AuthApi.Json, Ct))!;
            body.Rejected.Should().ContainSingle(r => r.Code == AttachmentErrors.ScannerUnavailable.Code);
            body.Accepted.Should().BeEmpty();
        }
        finally
        {
            factory.Scanner.Down = false;
        }
        Directory.EnumerateFiles(Path.Combine(LawmsApiFactory.AttachmentsPath, "_incoming")).Should().BeEmpty("refused files never stay on disk");
    }

    [Fact]
    public async Task People_not_on_the_item_get_not_found_and_viewers_can_read_but_not_upload()
    {
        var owner = await PersonAsync(Employee);
        var viewer = await PersonAsync(Employee);
        var outsider = await PersonAsync(Employee);
        var item = await CreateAsync(owner, Confidentiality.Restricted, viewers: [viewer.Id]);
        var file = (await UploadOkAsync(owner, item.Id, F("secret.pdf", TestFiles.Pdf()))).Accepted.Single();

        foreach (var url in new[] { $"/api/work-items/{item.Id}/attachments", $"/api/work-items/{item.Id}/attachments/{file.Id}/content" })
        {
            var response = await GetAsync(outsider, url);
            response.StatusCode.Should().Be(HttpStatusCode.NotFound, url);
            (await response.ErrorCodeAsync()).Should().Be(WorkItemErrors.NotFound.Code);
        }
        (await UploadAsync(outsider, item.Id, F("x.txt", TestFiles.Text("x")))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var list = (await (await GetAsync(viewer, $"/api/work-items/{item.Id}/attachments")).Content.ReadFromJsonAsync<AttachmentList>(AuthApi.Json, Ct))!;
        list.CanAttach.Should().BeFalse();
        list.Items.Should().ContainSingle().Which.CanRemove.Should().BeFalse();
        (await UploadAsync(viewer, item.Id, F("x.txt", TestFiles.Text("x")))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Restricted content: never cached, and the download is audited.
        var download = await GetAsync(viewer, $"/api/work-items/{item.Id}/attachments/{file.Id}/content");
        download.StatusCode.Should().Be(HttpStatusCode.OK);
        download.Headers.CacheControl!.NoStore.Should().BeTrue();
        download.Headers.ETag.Should().BeNull();
        (await _data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.EntityId == file.Id.ToString() && a.Action == AuditAction.WorkItemAttachmentDownloaded)))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Download_sends_strict_headers_and_supports_etag_and_ranges()
    {
        var owner = await PersonAsync(Employee);
        var item = await CreateAsync(owner);
        var content = TestFiles.Pdf();
        var file = (await UploadOkAsync(owner, item.Id, F("عقد المورد.pdf", content))).Accepted.Single();
        var url = $"/api/work-items/{item.Id}/attachments/{file.Id}/content";

        var response = await GetAsync(owner, url);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(content);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        response.Content.Headers.ContentDisposition.FileNameStar.Should().Be("عقد المورد.pdf");
        response.Headers.GetValues("X-Content-Type-Options").Should().ContainSingle("nosniff");
        response.Headers.GetValues("Content-Security-Policy").Single().Should().StartWith("sandbox");
        response.Headers.GetValues("X-Frame-Options").Single().Should().Be("DENY");
        response.Headers.ETag!.Tag.Should().Be($"\"{file.Sha256}\"");

        (await GetAsync(owner, url, response.Headers.ETag.Tag)).StatusCode.Should().Be(HttpStatusCode.NotModified);

        var inline = await GetAsync(owner, url + "?disposition=inline");
        inline.Content.Headers.ContentDisposition!.DispositionType.Should().Be("inline");
        inline.Headers.GetValues("X-Frame-Options").Single().Should().Be("SAMEORIGIN", "previews show in the app's own frame");

        var range = new HttpRequestMessage(HttpMethod.Get, url);
        range.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        range.Headers.Range = new RangeHeaderValue(0, 3);
        var partial = await _client.SendAsync(range, Ct);
        partial.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        (await partial.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(content[..4]);
    }

    [Fact]
    public async Task Rename_keeps_the_extension_and_remove_restore_purge_follow_the_rules()
    {
        var owner = await PersonAsync(Employee);
        var item = await CreateAsync(owner);
        var file = (await UploadOkAsync(owner, item.Id, F("draft.pdf", TestFiles.Pdf()))).Accepted.Single();
        var baseUrl = $"/api/work-items/{item.Id}/attachments/{file.Id}";

        var renamed = await _client.SendAsBearerAsync(HttpMethod.Patch, baseUrl, owner.Token, new RenameAttachmentRequest("final version", "Final"));
        renamed.StatusCode.Should().Be(HttpStatusCode.OK, await renamed.Content.ReadAsStringAsync(Ct));
        var after = (await renamed.Content.ReadFromJsonAsync<AttachmentItem>(AuthApi.Json, Ct))!;
        after.Name.Should().Be("final version.pdf");
        after.Description.Should().Be("Final");
        (await (await _client.SendAsBearerAsync(HttpMethod.Patch, baseUrl, owner.Token, new RenameAttachmentRequest("../x", null))).ErrorCodeAsync())
            .Should().Be(AttachmentErrors.InvalidName.Code);

        (await (await _client.SendAsBearerAsync(HttpMethod.Delete, baseUrl, owner.Token, new RemoveAttachmentRequest(""))).ErrorCodeAsync())
            .Should().Be(WorkItemErrors.ReasonRequired.Code);
        (await _client.SendAsBearerAsync(HttpMethod.Delete, baseUrl, owner.Token, new RemoveAttachmentRequest("Uploaded the wrong copy")))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var visible = (await (await GetAsync(owner, $"/api/work-items/{item.Id}/attachments")).Content.ReadFromJsonAsync<AttachmentList>(AuthApi.Json, Ct))!;
        visible.Items.Should().BeEmpty();
        var withRemoved = (await (await GetAsync(owner, $"/api/work-items/{item.Id}/attachments?includeRemoved=true"))
            .Content.ReadFromJsonAsync<AttachmentList>(AuthApi.Json, Ct))!;
        withRemoved.Items.Should().ContainSingle().Which.Should().Match<AttachmentItem>(a => a.CanRestore && a.RemovalReason == "Uploaded the wrong copy");
        (await GetAsync(owner, baseUrl + "/content")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var restored = await _client.SendAsBearerAsync(HttpMethod.Post, baseUrl + "/restore", owner.Token);
        restored.StatusCode.Should().Be(HttpStatusCode.OK, await restored.Content.ReadAsStringAsync(Ct));
        (await GetAsync(owner, baseUrl + "/content")).StatusCode.Should().Be(HttpStatusCode.OK);

        // Removed longer than the keep period: the purge job deletes the file and keeps a tombstone row.
        (await _client.SendAsBearerAsync(HttpMethod.Delete, baseUrl, owner.Token, new RemoveAttachmentRequest("Not needed anymore")))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE lawms.work_item_attachments SET removed_at_utc = now() - interval '400 days' WHERE id = {file.Id}"));
        var key = await _data.QueryAsync(db => db.WorkItemAttachments.Where(a => a.Id == file.Id).Select(a => a.StorageKey).SingleAsync());
        (await factory.RunAttachmentPurgeAsync()).Should().BeGreaterThanOrEqualTo(1);
        File.Exists(Path.Combine(LawmsApiFactory.AttachmentsPath, key)).Should().BeFalse();
        (await _data.QueryAsync(db => db.WorkItemAttachments.SingleAsync(a => a.Id == file.Id))).PurgedAtUtc.Should().NotBeNull();
        (await (await _client.SendAsBearerAsync(HttpMethod.Post, baseUrl + "/restore", owner.Token)).ErrorCodeAsync())
            .Should().Be(AttachmentErrors.NotFound.Code);
    }

    [Fact]
    public async Task Only_the_owner_or_uploader_changes_a_file_and_storage_is_for_configuration_managers()
    {
        var owner = await PersonAsync(Employee);
        var member = await PersonAsync(Employee);
        var item = await CreateAsync(owner, members: [member.Id]);

        var ownerFile = (await UploadOkAsync(owner, item.Id, F("owner.txt", TestFiles.Text("owner")))).Accepted.Single();
        var memberFile = (await UploadOkAsync(member, item.Id, F("member.txt", TestFiles.Text("member")))).Accepted.Single();

        var url = $"/api/work-items/{item.Id}/attachments";
        (await (await _client.SendAsBearerAsync(HttpMethod.Patch, $"{url}/{ownerFile.Id}", member.Token, new RenameAttachmentRequest("mine", null)))
            .ErrorCodeAsync()).Should().Be(AttachmentErrors.NotRenamable.Code);
        (await _client.SendAsBearerAsync(HttpMethod.Patch, $"{url}/{memberFile.Id}", member.Token, new RenameAttachmentRequest("mine", null)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.SendAsBearerAsync(HttpMethod.Delete, $"{url}/{memberFile.Id}", owner.Token, new RemoveAttachmentRequest("Owner tidies up")))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await GetAsync(owner, "/api/admin/attachments/storage")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var admin = await PersonAsync(P.Configuration.Manage);
        var storage = await GetAsync(admin, "/api/admin/attachments/storage");
        storage.StatusCode.Should().Be(HttpStatusCode.OK);
        var info = (await storage.Content.ReadFromJsonAsync<AttachmentStorageInfo>(AuthApi.Json, Ct))!;
        info.ScannerMode.Should().Be("Required");
        info.ScannerReachable.Should().BeTrue();
        info.ActiveFiles.Should().BeGreaterThanOrEqualTo(1);
    }
}
