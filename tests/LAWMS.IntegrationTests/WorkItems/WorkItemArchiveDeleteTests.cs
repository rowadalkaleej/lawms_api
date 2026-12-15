using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Application.Abstractions.Pagination;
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

/// <summary>Feature 05 phase 3c gate: archive → delete (11-archive-and-delete): permissions, read-only, waiting period, step-up, tombstone.</summary>
[Collection(ApiCollection.Name)]
public sealed class WorkItemArchiveDeleteTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static readonly string[] Employee = [P.WorkItems.Read, P.WorkItems.Create];
    private static readonly string[] Leader = [P.WorkItems.Read, P.WorkItems.Create, P.WorkItems.Manage, P.WorkItems.Archive, P.Records.ViewConfidential];
    private static readonly string[] Manager =
        [P.WorkItems.Read, P.WorkItems.Create, P.WorkItems.Manage, P.WorkItems.Archive, P.WorkItems.Delete, P.Records.ViewConfidential];

    private sealed record Person(ApplicationUser User, string Token)
    {
        public Guid Id => User.Id;
    }

    private async Task<Person> PersonAsync(params string[] permissions)
    {
        var user = await _data.CreateUserWithPermissionsAsync(permissions);
        return new Person(user, (await _client.LoginAsync(user.Email!)).AccessToken);
    }

    private async Task<CreateWorkItemResponse> CreateAsync(Person creator, Guid owner, string confidentiality = Confidentiality.Internal,
        Guid[]? members = null)
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var category = LookupItem.Create(LookupLists.WorkItemCategories, "d_" + suffix, "Archive " + suffix, "أرشيف " + suffix, null, 1);
        await _data.ExecuteAsync(async db => { db.LookupItems.Add(category); await db.SaveChangesAsync(); });
        return await OkAsync<CreateWorkItemResponse>(HttpMethod.Post, "/api/work-items", creator,
            new CreateWorkItemRequest("Supplier claim settlement", "Details", category.Id, owner, members, null, Priorities.High, confidentiality,
                null, null));
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, Person who, object? body = null) =>
        _client.SendAsBearerAsync(method, url, who.Token, body);

    private async Task<T> OkAsync<T>(HttpMethod method, string url, Person who, object? body = null)
    {
        var response = await SendAsync(method, url, who, body);
        response.IsSuccessStatusCode.Should().BeTrue($"{method} {url}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<T>(AuthApi.Json, Ct))!;
    }

    private Task<WorkItemDetail> DetailAsync(string reference, Person who) => OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{reference}", who);

    private async Task<uint> CancelAsync(CreateWorkItemResponse item, Person who)
    {
        var version = (await DetailAsync(item.Reference, who)).Version;
        return (await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/cancel", who,
            new ReasonRequest("No longer needed", version))).Version;
    }

    private async Task<uint> ArchiveAsync(CreateWorkItemResponse item, Person who)
    {
        var version = (await DetailAsync(item.Reference, who)).Version;
        return (await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/archive", who,
            new ReasonRequest("Finished and filed", version))).Version;
    }

    private Task AgeArchiveAsync(Guid id, int days) =>
        _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE lawms.work_items SET archived_at_utc = now() - make_interval(days => {days}) WHERE id = {id}"));

    private Task<HttpResponseMessage> DeleteAsync(Guid id, Person who, string confirm, string password = TestDataBuilder.Password,
        string reason = "Duplicate registration") =>
        SendAsync(HttpMethod.Delete, $"/api/work-items/{id}", who, new DeleteWorkItemRequest(reason, confirm, password));

    private async Task WaitForEventsProcessedAsync()
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (await _data.QueryAsync(db => db.NotificationEvents.AnyAsync(e => e.ProcessedAtUtc == null)) && DateTime.UtcNow < until)
            await Task.Delay(50, Ct);
    }

    private async Task<List<Notification>> WaitForNotificationsAsync(Guid userId, string type)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            var rows = await _data.QueryAsync(db => db.Notifications.AsNoTracking().Where(n => n.RecipientUserId == userId && n.Type == type).ToListAsync());
            if (rows.Count > 0 || DateTime.UtcNow > until)
                return rows;
            await Task.Delay(50, Ct);
        }
    }

    [Fact]
    public async Task Archive_needs_the_permission_and_a_finished_item_then_the_item_is_read_only_until_restored()
    {
        var owner = await PersonAsync(Employee);
        var leader = await PersonAsync(Leader);
        var item = await CreateAsync(owner, owner.Id);

        var open = await DetailAsync(item.Reference, leader);
        (await (await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/archive", leader, new ReasonRequest("Filing it", open.Version)))
            .ErrorCodeAsync()).Should().Be(WorkItemErrors.ArchiveNotAllowed.Code);

        await CancelAsync(item, owner);
        var cancelled = await DetailAsync(item.Reference, owner);
        cancelled.AllowedActions.Should().NotContain(WorkItemActions.Archive, "owners need work_items.archive");
        (await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/archive", owner, new ReasonRequest("Filing it", cancelled.Version)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await DetailAsync(item.Reference, leader)).AllowedActions.Should().Contain(WorkItemActions.Archive);

        await ArchiveAsync(item, leader);
        var archived = await DetailAsync(item.Reference, owner);
        archived.Archive.Should().NotBeNull();
        archived.Archive!.Reason.Should().Be("Finished and filed");
        archived.Archive.ArchivedBy!.Id.Should().Be(leader.Id);
        archived.Status.Should().Be(WorkItemStatuses.Cancelled, "archived is a flag; the outcome stays");
        archived.AllowedActions.Should().NotContain([WorkItemActions.Comment, WorkItemActions.Edit, WorkItemActions.Reopen]);
        (await (await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/comments", owner, new CommentRequest("Still here?", null)))
            .ErrorCodeAsync()).Should().Be(WorkItemErrors.Archived.Code);
        (await (await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/reopen", owner, new ReasonRequest("Back again", archived.Version)))
            .ErrorCodeAsync()).Should().Be(WorkItemErrors.Archived.Code);

        var all = await OkAsync<PagedResult<WorkItemListItem>>(HttpMethod.Get, "/api/work-items?tab=all&pageSize=100", owner);
        all.Items.Should().NotContain(i => i.Id == item.Id);
        var tab = await OkAsync<PagedResult<WorkItemListItem>>(HttpMethod.Get, "/api/work-items?tab=archived&pageSize=100", owner);
        tab.Items.Should().ContainSingle(i => i.Id == item.Id).Which.IsArchived.Should().BeTrue();
        (await OkAsync<WorkItemCounts>(HttpMethod.Get, "/api/work-items/counts", owner)).Archived.Should().BeGreaterThanOrEqualTo(1);
        (await WaitForNotificationsAsync(owner.Id, NotificationTypes.WorkItemArchived)).Should().ContainSingle();

        var restored = await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/unarchive", leader,
            new ReasonRequest("Needed for a new claim", archived.Version));
        var back = await DetailAsync(item.Reference, owner);
        back.Archive.Should().BeNull();
        back.Version.Should().Be(restored.Version);
        back.Status.Should().Be(WorkItemStatuses.Cancelled);
        (await _data.QueryAsync(db => db.AuditLogs.CountAsync(a => a.EntityId == item.Id.ToString()
            && (a.Action == AuditAction.WorkItemArchived || a.Action == AuditAction.WorkItemUnarchived)))).Should().Be(2);
    }

    [Fact]
    public async Task Delete_checks_archive_waiting_period_reference_and_password_before_anything_goes()
    {
        var owner = await PersonAsync(Employee);
        var leader = await PersonAsync(Leader);
        var manager = await PersonAsync(Manager);
        var item = await CreateAsync(owner, owner.Id);

        (await (await DeleteAsync(item.Id, manager, item.Reference)).ErrorCodeAsync()).Should().Be(WorkItemErrors.NotArchived.Code);
        await CancelAsync(item, owner);
        await ArchiveAsync(item, manager);

        var early = await DeleteAsync(item.Id, manager, item.Reference);
        early.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var text = await early.Content.ReadAsStringAsync(Ct);
        text.Should().Contain(WorkItemErrors.DeleteTooEarly(default).Code).And.Contain("availableFrom");
        var detail = await DetailAsync(item.Reference, manager);
        detail.Archive!.DeleteAvailableFrom.Should().Be(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)));

        await AgeArchiveAsync(item.Id, 31);
        (await DeleteAsync(item.Id, leader, item.Reference)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "only work_items.delete");
        (await (await DeleteAsync(item.Id, manager, "WI-1999-0001")).ErrorCodeAsync()).Should().Be(WorkItemErrors.ConfirmMismatch.Code);

        var wrong = await DeleteAsync(item.Id, manager, item.Reference.ToLowerInvariant(), password: "Not-the-password-1");
        wrong.StatusCode.Should().Be(HttpStatusCode.BadRequest, "not 401: the web client would refresh and send the delete again");
        (await wrong.ErrorCodeAsync()).Should().Be(WorkItemErrors.PasswordIncorrect.Code);
        (await _data.QueryAsync(db => db.Users.Where(u => u.Id == manager.Id).Select(u => u.AccessFailedCount).SingleAsync()))
            .Should().Be(1, "step-up failures count toward the sign-in lockout");
        (await _data.QueryAsync(db => db.AuditLogs.CountAsync(a => a.EntityId == item.Id.ToString() && a.Action == AuditAction.WorkItemDeleteRejected)))
            .Should().Be(2);
        (await _data.QueryAsync(db => db.WorkItems.AnyAsync(w => w.Id == item.Id))).Should().BeTrue();
    }

    [Fact]
    public async Task Delete_removes_the_item_and_everything_on_it_and_keeps_a_tombstone_without_content()
    {
        var owner = await PersonAsync(Employee);
        var member = await PersonAsync(Employee);
        var manager = await PersonAsync(Manager);
        var item = await CreateAsync(manager, owner.Id, Confidentiality.Confidential, members: [member.Id]);

        await OkAsync<CommentItem>(HttpMethod.Post, $"/api/work-items/{item.Id}/comments", owner, new CommentRequest("Settled with the supplier", null));
        var form = new MultipartFormDataContent { { new ByteArrayContent(TestFiles.Pdf()), "files", "settlement.pdf" } };
        var upload = new HttpRequestMessage(HttpMethod.Post, $"/api/work-items/{item.Id}/attachments") { Content = form };
        upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        (await _client.SendAsync(upload, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var key = await _data.QueryAsync(db => db.WorkItemAttachments.Where(a => a.WorkItemId == item.Id).Select(a => a.StorageKey).SingleAsync());
        var path = Path.Combine(LawmsApiFactory.AttachmentsPath, key);
        File.Exists(path).Should().BeTrue();

        await CancelAsync(item, owner);
        await ArchiveAsync(item, manager);
        await AgeArchiveAsync(item.Id, 40);
        await WaitForEventsProcessedAsync();
        var subject = item.Id.ToString();
        (await _data.QueryAsync(db => db.Notifications.AnyAsync(n => n.SubjectId == subject))).Should().BeTrue();
        (await _data.QueryAsync(db => db.PendingActions.AnyAsync(p => p.SubjectId == subject))).Should().BeTrue("the high-priority start action");

        (await DeleteAsync(item.Id, manager, item.Reference)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await SendAsync(HttpMethod.Get, $"/api/work-items/{item.Reference}", manager)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _data.QueryAsync(async db => new[]
        {
            await db.WorkItemPeople.CountAsync(x => x.WorkItemId == item.Id),
            await db.WorkItemActivities.CountAsync(x => x.WorkItemId == item.Id),
            await db.WorkItemComments.CountAsync(x => x.WorkItemId == item.Id),
            await db.WorkItemAttachments.CountAsync(x => x.WorkItemId == item.Id),
            await db.PendingActions.CountAsync(x => x.SubjectId == subject),
            await db.Notifications.CountAsync(x => x.SubjectId == subject),
        })).Should().AllBeEquivalentTo(0);
        File.Exists(path).Should().BeFalse("files go right after commit");

        var tombstone = await _data.QueryAsync(db => db.DeletedRecords.AsNoTracking().SingleAsync(d => d.RecordId == item.Id));
        tombstone.Reference.Should().Be(item.Reference);
        tombstone.Title.Should().BeNull("no content is kept for confidential items");
        tombstone.FilesPurgedAtUtc.Should().NotBeNull();
        tombstone.Summary.Should().NotContain("Supplier claim").And.NotContain("Settled");

        var deleted = await WaitForNotificationsAsync(member.Id, NotificationTypes.WorkItemDeleted);
        deleted.Should().ContainSingle().Which.SubjectId.Should().BeNull();
        deleted[0].Title.Should().Contain(item.Reference).And.NotContain("Supplier claim");
        (await _data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.EntityId == subject && a.Action == AuditAction.WorkItemDeleted))).Should().BeTrue();

        // Tombstones: managers and auditors only; no storage keys leave the server.
        var list = await OkAsync<PagedResult<DeletedRecordItem>>(HttpMethod.Get, $"/api/admin/deleted-records?q={item.Reference}", manager);
        var row = list.Items.Should().ContainSingle().Subject;
        var detailResponse = await SendAsync(HttpMethod.Get, $"/api/admin/deleted-records/{row.Id}", manager);
        var raw = await detailResponse.Content.ReadAsStringAsync(Ct);
        raw.Should().NotContain(key);
        var detail = (await detailResponse.Content.ReadFromJsonAsync<DeletedRecordDetail>(AuthApi.Json, Ct))!;
        detail.Summary.Should().Match<DeletedRecordSummary>(s => s.Comments == 1 && s.Attachments == 1 && s.People == 3 && s.Files.Count == 1);
        detail.DeletedBy!.Id.Should().Be(manager.Id);
        (await SendAsync(HttpMethod.Get, "/api/admin/deleted-records", owner)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var auditor = await PersonAsync(P.Audit.Read);
        (await SendAsync(HttpMethod.Get, $"/api/admin/deleted-records/{row.Id}", auditor)).StatusCode.Should().Be(HttpStatusCode.OK);

        // The reference is never reused.
        var next = await CreateAsync(manager, manager.Id);
        int.Parse(next.Reference[^4..]).Should().BeGreaterThan(int.Parse(item.Reference[^4..]));
    }

    [Fact]
    public async Task Restricted_items_can_only_be_archived_or_deleted_by_holders_on_the_item()
    {
        var owner = await PersonAsync(Employee);
        var manager = await PersonAsync(Manager);
        var item = await CreateAsync(owner, owner.Id, Confidentiality.Restricted);
        await CancelAsync(item, owner);
        var version = (await DetailAsync(item.Reference, owner)).Version;

        (await (await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/archive", manager, new ReasonRequest("Filing it", version)))
            .ErrorCodeAsync()).Should().Be(WorkItemErrors.NotFound.Code);
        (await (await DeleteAsync(item.Id, manager, item.Reference)).ErrorCodeAsync()).Should().Be(WorkItemErrors.NotFound.Code);
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account_and_sign_it_out_everywhere()
    {
        var manager = await PersonAsync(Manager);
        var item = await CreateAsync(manager, manager.Id);
        await CancelAsync(item, manager);
        await ArchiveAsync(item, manager);
        await AgeArchiveAsync(item.Id, 31);

        for (var i = 0; i < 4; i++)
            (await (await DeleteAsync(item.Id, manager, item.Reference, password: "Wrong-password-" + i)).ErrorCodeAsync())
                .Should().Be(WorkItemErrors.PasswordIncorrect.Code);
        var locked = await DeleteAsync(item.Id, manager, item.Reference, password: "Wrong-password-5");
        (await locked.ErrorCodeAsync()).Should().Be("Auth.LockedOut");
        (await _data.QueryAsync(db => db.Users.Where(u => u.Id == manager.Id).Select(u => u.LockoutEnd).SingleAsync())).Should().NotBeNull();
        (await _data.QueryAsync(db => db.UserSessions.AnyAsync(s => s.UserId == manager.Id && s.RevokedAtUtc == null))).Should().BeFalse();
        (await _data.QueryAsync(db => db.WorkItems.AnyAsync(w => w.Id == item.Id))).Should().BeTrue();
    }
}
