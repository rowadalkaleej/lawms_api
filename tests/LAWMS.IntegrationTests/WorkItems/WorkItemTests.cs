using System.Net;
using System.Net.Http.Json;
using Application.Abstractions.Pagination;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using LAWMS.IntegrationTests.Infrastructure;
using Application.Abstractions.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.WorkItems;

/// <summary>Feature 05 phase 3–4 gate: work items API (05-api), visibility (03-design §4), lifecycle (§5), producers (§8–§11).</summary>
[Collection(ApiCollection.Name)]
public sealed class WorkItemTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    private static readonly string[] Employee = [P.WorkItems.Read, P.WorkItems.Create];
    private static readonly string[] Leader =
        [P.WorkItems.Read, P.WorkItems.Create, P.WorkItems.Transfer, P.WorkItems.Manage, P.Records.ViewConfidential];
    private static readonly string[] Approver = [P.WorkItems.Read, P.Approvals.Perform];

    private sealed record Person(ApplicationUser User, string Token)
    {
        public Guid Id => User.Id;
    }

    private async Task<Person> PersonAsync(params string[] permissions)
    {
        var user = await _data.CreateUserWithPermissionsAsync(permissions);
        return new Person(user, (await _client.LoginAsync(user.Email!)).AccessToken);
    }

    private async Task<Guid> CategoryAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var item = LookupItem.Create(LookupLists.WorkItemCategories, "c_" + suffix, "Contract review " + suffix, "مراجعة عقد " + suffix, null, 1);
        await _data.ExecuteAsync(async db => { db.LookupItems.Add(item); await db.SaveChangesAsync(); });
        return item.Id;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, Person who, object? body = null) =>
        await _client.SendAsBearerAsync(method, url, who.Token, body);

    private async Task<T> OkAsync<T>(HttpMethod method, string url, Person who, object? body = null)
    {
        var response = await SendAsync(method, url, who, body);
        response.IsSuccessStatusCode.Should().BeTrue($"{method} {url}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(AuthApi.Json))!;
    }

    private Task<WorkItemDetail> DetailAsync(string reference, Person who) => OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{reference}", who);

    private async Task<CreateWorkItemResponse> CreateAsync(Person creator, Guid owner, string confidentiality = Confidentiality.Internal,
        string priority = Priorities.Medium, Guid[]? members = null, Guid[]? viewers = null, string title = "Review the supplier agreement")
    {
        var category = await CategoryAsync();
        return await OkAsync<CreateWorkItemResponse>(HttpMethod.Post, "/api/work-items", creator,
            new CreateWorkItemRequest(title, "Details", category, owner, members, viewers, priority, confidentiality, null, null));
    }

    private async Task<List<Notification>> WaitForNotificationsAsync(Guid userId, string type, int count = 1, int timeoutMs = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (true)
        {
            var rows = await _data.QueryAsync(db => db.Notifications.AsNoTracking().Where(n => n.RecipientUserId == userId && n.Type == type).ToListAsync());
            if (rows.Count >= count || DateTime.UtcNow > until)
                return rows;
            await Task.Delay(50);
        }
    }

    private async Task WaitForEventsProcessedAsync(int timeoutMs = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (await _data.QueryAsync(db => db.NotificationEvents.AnyAsync(e => e.ProcessedAtUtc == null)) && DateTime.UtcNow < until)
            await Task.Delay(50);
    }

    private Task<List<PendingAction>> PendingAsync(Guid workItemId) =>
        _data.QueryAsync(db => db.PendingActions.AsNoTracking().Where(p => p.SubjectId == workItemId.ToString()).ToListAsync());

    [Fact]
    public async Task Create_gives_a_yearly_reference_people_activity_notification_and_start_action()
    {
        var creator = await PersonAsync(Employee);
        var owner = await PersonAsync(Employee);
        var member = await PersonAsync(Employee);

        var created = await CreateAsync(creator, owner.Id, priority: Priorities.High, members: [member.Id]);
        created.Reference.Should().MatchRegex(@"^WI-\d{4}-\d{4,}$");
        var next = await CreateAsync(creator, creator.Id);
        int.Parse(next.Reference[^4..]).Should().BeGreaterThan(int.Parse(created.Reference[^4..]));

        var detail = await DetailAsync(created.Reference.ToLowerInvariant(), owner);   // lookup ignores case
        detail.Status.Should().Be(WorkItemStatuses.Open);
        detail.Owner.Id.Should().Be(owner.Id);
        detail.People.Select(p => (p.User.Id, p.Role)).Should().BeEquivalentTo(new[]
        {
            (owner.Id, WorkItemRoles.Owner), (member.Id, WorkItemRoles.Member), (creator.Id, WorkItemRoles.Creator),
        });
        detail.MyRole.Should().Be(WorkItemRoles.Owner);
        detail.AllowedActions.Should().Contain([WorkItemActions.Edit, WorkItemActions.Start, WorkItemActions.Close, WorkItemActions.Comment]);
        detail.DueDate.Should().Be(detail.StartDate.AddDays(30));

        var activity = await OkAsync<PagedResult<ActivityItem>>(HttpMethod.Get, $"/api/work-items/{created.Id}/activity", member);
        activity.Items.Should().ContainSingle(a => a.Kind == WorkItemActivityKinds.Created);

        (await WaitForNotificationsAsync(owner.Id, NotificationTypes.WorkItemOwnerAssigned)).Should().ContainSingle()
            .Which.Title.Should().Contain(created.Reference).And.Contain("supplier agreement");
        (await WaitForNotificationsAsync(member.Id, NotificationTypes.WorkItemPeopleAdded)).Should().ContainSingle();
        (await PendingAsync(created.Id)).Should().ContainSingle(p => p.Kind == WorkItemPendingKinds.Start && p.AssigneeUserId == owner.Id);

        await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{created.Id}/start", owner, new VersionRequest(detail.Version));
        (await PendingAsync(created.Id)).Should().ContainSingle().Which.ResolvedAtUtc.Should().NotBeNull();

        var audit = await _data.QueryAsync(db => db.AuditLogs.AsNoTracking().Where(a => a.EntityId == created.Id.ToString()).Select(a => a.Action).ToListAsync());
        audit.Should().Contain([AuditAction.WorkItemCreated, AuditAction.WorkItemStatusChanged]);
    }

    [Fact]
    public async Task Visibility_follows_the_single_rule_for_lists_counts_and_detail()
    {
        var owner = await PersonAsync(Employee);
        var outsider = await PersonAsync(Employee);
        var leader = await PersonAsync(Leader);
        var viewer = await PersonAsync(Employee);

        var internalItem = await CreateAsync(owner, owner.Id, Confidentiality.Internal, title: "Internal subject");
        var confidential = await CreateAsync(owner, owner.Id, Confidentiality.Confidential, title: "Confidential subject");
        var restricted = await CreateAsync(owner, owner.Id, Confidentiality.Restricted, viewers: [viewer.Id], title: "Restricted subject");

        (await SendAsync(HttpMethod.Get, $"/api/work-items/{internalItem.Reference}", outsider)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Get, $"/api/work-items/{confidential.Reference}", outsider)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Get, $"/api/work-items/{restricted.Reference}", outsider)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Get, $"/api/work-items/{confidential.Reference}", leader)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Get, $"/api/work-items/{restricted.Reference}", leader)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Get, $"/api/work-items/{restricted.Reference}", viewer)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Get, $"/api/work-items/{restricted.Id}/activity", outsider)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Get, "/api/work-items/WI-1999-0001", outsider)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var refs = new[] { internalItem.Reference, confidential.Reference, restricted.Reference };
        async Task<string[]> SeenBy(Person p) =>
            [.. (await OkAsync<PagedResult<WorkItemListItem>>(HttpMethod.Get, "/api/work-items?tab=all&pageSize=100&q=subject", p))
                .Items.Select(i => i.Reference).Where(refs.Contains)];
        (await SeenBy(outsider)).Should().BeEquivalentTo([internalItem.Reference]);
        (await SeenBy(leader)).Should().BeEquivalentTo([internalItem.Reference, confidential.Reference]);
        (await SeenBy(viewer)).Should().BeEquivalentTo([internalItem.Reference, restricted.Reference]);
        (await SeenBy(owner)).Should().BeEquivalentTo(refs);

        var mine = await OkAsync<PagedResult<WorkItemListItem>>(HttpMethod.Get, "/api/work-items?tab=mine&pageSize=100", viewer);
        mine.Items.Should().NotContain(i => i.Reference == restricted.Reference, "viewers are not 'mine'");
        var counts = await OkAsync<WorkItemCounts>(HttpMethod.Get, "/api/work-items/counts?q=" + restricted.Reference, owner);
        counts.Active.Should().Be(1);
        counts.Mine.Should().Be(1);

        // Restricted views are audited once per window.
        await DetailAsync(restricted.Reference, viewer);
        var views = await _data.QueryAsync(db => db.AuditLogs.CountAsync(a => a.Action == AuditAction.WorkItemRestrictedViewed
                                                                              && a.EntityId == restricted.Id.ToString() && a.UserId == viewer.Id));
        views.Should().Be(1);
    }

    [Fact]
    public async Task Close_with_approval_goes_to_review_and_the_chosen_approver_decides()
    {
        var owner = await PersonAsync(Employee);
        var approver = await PersonAsync(Approver);
        var item = await CreateAsync(owner, owner.Id);
        var v = (await DetailAsync(item.Reference, owner)).Version;

        var noApprover = await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/close", owner, new CloseWorkItemRequest("Signed", null, null, v));
        (await noApprover.ErrorCodeAsync()).Should().Be("WorkItem.ApproverRequired");
        var self = await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/close", owner, new CloseWorkItemRequest("Signed", null, owner.Id, v));
        (await self.ErrorCodeAsync()).Should().Be("WorkItem.ApproverInvalid");

        var approvers = await OkAsync<List<PersonOption>>(HttpMethod.Get, $"/api/work-items/{item.Id}/closure-approvers", owner);
        approvers.Should().Contain(p => p.User.Id == approver.Id);

        var sent = await OkAsync<CloseWorkItemResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/close", owner,
            new CloseWorkItemRequest("Agreement signed", null, approver.Id, v));
        sent.Status.Should().Be(WorkItemStatuses.InReview);
        (await WaitForNotificationsAsync(approver.Id, NotificationTypes.WorkItemClosureRequested)).Should().ContainSingle();
        (await OkAsync<List<MyClosureRequestItem>>(HttpMethod.Get, "/api/work-items/closure-requests/mine", approver))
            .Should().ContainSingle(r => r.WorkItemId == item.Id);
        var asApprover = await DetailAsync(item.Reference, approver);
        asApprover.AllowedActions.Should().Contain([WorkItemActions.ApproveClosure, WorkItemActions.RejectClosure]);

        (await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/closure-request/approve", owner, new ClosureDecisionRequest(null)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var noNote = await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/closure-request/reject", approver, new ClosureDecisionRequest(null));
        noNote.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/closure-request/reject", approver, new ClosureDecisionRequest("Attach the signed copy")))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await DetailAsync(item.Reference, owner)).Status.Should().Be(WorkItemStatuses.InProgress);
        (await WaitForNotificationsAsync(owner.Id, NotificationTypes.WorkItemClosureDecided)).Should().ContainSingle();

        v = (await DetailAsync(item.Reference, owner)).Version;
        await OkAsync<CloseWorkItemResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/close", owner, new CloseWorkItemRequest("Signed copy attached", null, approver.Id, v));
        (await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/closure-request/approve", approver, new ClosureDecisionRequest("Fine")))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        var closed = await DetailAsync(item.Reference, owner);
        closed.Status.Should().Be(WorkItemStatuses.Closed);
        closed.Outcome.Should().Be("Signed copy attached");
        closed.ClosedBy!.Id.Should().Be(approver.Id);
        closed.AllowedActions.Should().Contain(WorkItemActions.Reopen).And.NotContain(WorkItemActions.Edit);
        (await PendingAsync(item.Id)).Should().OnlyContain(p => p.ResolvedAtUtc != null);

        var edit = await SendAsync(HttpMethod.Put, $"/api/work-items/{item.Id}", owner,
            new UpdateWorkItemRequest("New title", null, Guid.NewGuid(), Priorities.Low, closed.StartDate, closed.DueDate, closed.Version));
        (await edit.ErrorCodeAsync()).Should().Be("WorkItem.InvalidTransition");
        var noReason = await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/reopen", owner, new ReasonRequest(null, closed.Version));
        noReason.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var reopened = await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/reopen", owner, new ReasonRequest("Counterparty asked for a change", closed.Version));
        var after = await DetailAsync(item.Reference, owner);
        after.Status.Should().Be(WorkItemStatuses.InProgress);
        after.Outcome.Should().BeNull();
        after.Version.Should().Be(reopened.Version);
    }

    [Fact]
    public async Task Closure_approval_off_or_close_without_approval_closes_directly()
    {
        var manager = await PersonAsync([.. Leader, P.WorkItems.CloseWithoutApproval]);
        var item = await CreateAsync(manager, manager.Id);
        var v = (await DetailAsync(item.Reference, manager)).Version;
        var r = await OkAsync<CloseWorkItemResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/close", manager, new CloseWorkItemRequest("Done", null, null, v));
        r.Status.Should().Be(WorkItemStatuses.Closed);
    }

    [Fact]
    public async Task Stale_version_and_non_owner_are_refused()
    {
        var owner = await PersonAsync(Employee);
        var other = await PersonAsync(Employee);
        var item = await CreateAsync(owner, owner.Id);
        var d = await DetailAsync(item.Reference, owner);

        var hold = await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/hold", other, new ReasonRequest("Waiting", d.Version));
        hold.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await DetailAsync(item.Reference, other)).AllowedActions.Should().BeEquivalentTo([WorkItemActions.Comment]);

        await OkAsync<VersionResponse>(HttpMethod.Put, $"/api/work-items/{item.Id}", owner,
            new UpdateWorkItemRequest("Updated title", "New text", d.Category.Id, Priorities.Urgent, d.StartDate, d.DueDate.AddDays(5), d.Version));
        var stale = await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/hold", owner, new ReasonRequest("Waiting", d.Version));
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await stale.ErrorCodeAsync()).Should().Be("WorkItem.Concurrency");

        var activity = await OkAsync<PagedResult<ActivityItem>>(HttpMethod.Get, $"/api/work-items/{item.Id}/activity", owner);
        var change = activity.Items.Single(a => a.Kind == WorkItemActivityKinds.DetailsChanged);
        var fields = change.Data.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()).ToList();
        fields.Should().BeEquivalentTo(["title", "description", "priority", "dueDate"]);
        change.Data.ToString().Should().NotContain("New text", "the description itself is never copied into the history");
    }

    [Fact]
    public async Task Transfer_keeps_the_previous_owner_as_member_and_moves_open_actions()
    {
        var leader = await PersonAsync(Leader);
        var first = await PersonAsync(Employee);
        var second = await PersonAsync(Employee);
        var item = await CreateAsync(leader, first.Id, priority: Priorities.Urgent);
        var v = (await DetailAsync(item.Reference, leader)).Version;

        var noRead = await _data.CreateUserWithPermissionsAsync(P.Users.Read);
        var bad = await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/transfer", leader, new TransferWorkItemRequest(noRead.Id, "Workload", v));
        (await bad.ErrorCodeAsync()).Should().Be("WorkItem.OwnerInvalid");
        var byOwner = await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/transfer", first, new TransferWorkItemRequest(second.Id, "Workload", v));
        byOwner.StatusCode.Should().Be(HttpStatusCode.Forbidden, "transfer needs work_items.transfer");

        await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/transfer", leader, new TransferWorkItemRequest(second.Id, "Workload", v));
        var d = await DetailAsync(item.Reference, second);
        d.Owner.Id.Should().Be(second.Id);
        d.People.Should().Contain(p => p.User.Id == first.Id && p.Role == WorkItemRoles.Member);

        var actions = await PendingAsync(item.Id);
        actions.Should().ContainSingle(p => p.AssigneeUserId == first.Id && p.Outcome == PendingAction.OutcomeReassigned);
        actions.Should().ContainSingle(p => p.AssigneeUserId == second.Id && p.ResolvedAtUtc == null);
        (await WaitForNotificationsAsync(first.Id, NotificationTypes.WorkItemOwnershipRemoved)).Should().ContainSingle();
        (await WaitForNotificationsAsync(second.Id, NotificationTypes.WorkItemOwnerAssigned)).Should().ContainSingle();
    }

    [Fact]
    public async Task Transfer_to_a_member_swaps_the_two_roles_in_one_save()
    {
        var leader = await PersonAsync(Leader);
        var first = await PersonAsync(Employee);
        var second = await PersonAsync(Employee);
        var item = await CreateAsync(leader, first.Id, members: [second.Id]);

        // The member becomes owner and the owner becomes member: the one-owner rule is checked at commit (deferred).
        var v = (await DetailAsync(item.Reference, leader)).Version;
        v = (await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/transfer", leader, new TransferWorkItemRequest(second.Id, "Workload", v))).Version;
        var d = await DetailAsync(item.Reference, leader);
        d.Owner.Id.Should().Be(second.Id);
        d.People.Where(p => p.Role == WorkItemRoles.Owner).Should().ContainSingle();
        d.People.Should().Contain(p => p.User.Id == first.Id && p.Role == WorkItemRoles.Member);

        // And back again.
        await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/transfer", leader, new TransferWorkItemRequest(first.Id, "Back", v));
        d = await DetailAsync(item.Reference, leader);
        d.Owner.Id.Should().Be(first.Id);
        d.People.Where(p => p.Role == WorkItemRoles.Owner).Should().ContainSingle();
    }

    [Fact]
    public async Task Removed_people_lose_access_and_stop_getting_notifications()
    {
        var owner = await PersonAsync(Employee);
        var member = await PersonAsync(Employee);
        var item = await CreateAsync(owner, owner.Id, Confidentiality.Restricted, members: [member.Id], title: "Settlement talks");
        var d = await DetailAsync(item.Reference, member);
        d.AllowedActions.Should().Contain(WorkItemActions.PostUpdate).And.NotContain(WorkItemActions.Edit);
        (await WaitForNotificationsAsync(member.Id, NotificationTypes.WorkItemPeopleAdded)).Single().Title
            .Should().Contain(item.Reference).And.NotContain("Settlement", "titles of restricted items never travel in notifications");

        d = await DetailAsync(item.Reference, owner);
        await OkAsync<VersionResponse>(HttpMethod.Put, $"/api/work-items/{item.Id}/people", owner, new SetPeopleRequest([], [], "No longer needed", false, d.Version));
        (await SendAsync(HttpMethod.Get, $"/api/work-items/{item.Reference}", member)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // A notice about the item that names them anyway (e.g. queued before the removal) is dropped at dispatch (C2).
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var publisher = scope.ServiceProvider.GetRequiredService<INotificationPublisher>();
            var db = scope.ServiceProvider.GetRequiredService<global::Infrastructure.Persistence.ApplicationDbContext>();
            publisher.Publish(new NotificationRequest(NotificationTypes.WorkItemStatusChanged, RecipientSpec.Users([member.Id, owner.Id]), null,
                new NotificationSubject("work_item", item.Id.ToString(), item.Reference, $"/work-items/{item.Reference}"),
                new Dictionary<string, string> { ["ref"] = item.Reference, ["conf"] = Confidentiality.Restricted, ["status"] = WorkItemStatuses.OnHold }));
            await db.SaveChangesAsync();
        }
        (await WaitForNotificationsAsync(owner.Id, NotificationTypes.WorkItemStatusChanged)).Should().ContainSingle();
        await WaitForEventsProcessedAsync();
        (await _data.QueryAsync(db => db.Notifications.CountAsync(n => n.RecipientUserId == member.Id && n.Type == NotificationTypes.WorkItemStatusChanged)))
            .Should().Be(0);
        var activity = await OkAsync<PagedResult<ActivityItem>>(HttpMethod.Get, $"/api/work-items/{item.Id}/activity", owner);
        activity.Items.Should().Contain(a => a.Kind == WorkItemActivityKinds.PeopleRemoved);
    }

    [Fact]
    public async Task People_limits_and_creator_removal_rules()
    {
        var leader = await PersonAsync(Leader);
        var owner = await PersonAsync(Employee);
        var inactive = await _data.CreateUserAsync(isActive: false);
        var item = await CreateAsync(leader, owner.Id, Confidentiality.Internal);
        var d = await DetailAsync(item.Reference, owner);

        var bad = await SendAsync(HttpMethod.Put, $"/api/work-items/{item.Id}/people", owner, new SetPeopleRequest([inactive.Id], [], null, false, d.Version));
        (await bad.ErrorCodeAsync()).Should().Be("WorkItem.PersonInvalid");
        var notRestricted = await SendAsync(HttpMethod.Put, $"/api/work-items/{item.Id}/people", owner, new SetPeopleRequest([], [], "Private", true, d.Version));
        (await notRestricted.ErrorCodeAsync()).Should().Be("WorkItem.CreatorRemovalNotAllowed");

        var tooMany = Enumerable.Range(0, 50).Select(_ => Guid.NewGuid()).ToArray();
        var big = await SendAsync(HttpMethod.Put, $"/api/work-items/{item.Id}/people", owner, new SetPeopleRequest(tooMany, [], null, false, d.Version));
        (await big.ErrorCodeAsync()).Should().Be("WorkItem.TooManyPeople");

        await OkAsync<VersionResponse>(HttpMethod.Put, $"/api/work-items/{item.Id}/confidentiality", owner,
            new ChangeConfidentialityRequest(Confidentiality.Restricted, null, d.Version));
        d = await DetailAsync(item.Reference, owner);
        var noReason = await SendAsync(HttpMethod.Put, $"/api/work-items/{item.Id}/people", owner, new SetPeopleRequest([], [], null, true, d.Version));
        (await noReason.ErrorCodeAsync()).Should().Be("WorkItem.ReasonRequired");
        await OkAsync<VersionResponse>(HttpMethod.Put, $"/api/work-items/{item.Id}/people", owner, new SetPeopleRequest([], [], "Need to know only", true, d.Version));
        (await SendAsync(HttpMethod.Get, $"/api/work-items/{item.Reference}", leader)).StatusCode.Should().Be(HttpStatusCode.NotFound,
            "restricted: managers who are not on the item do not see it, even with records.view_confidential");
    }

    [Fact]
    public async Task Confidentiality_lowering_needs_a_reason_and_pending_titles_follow_the_level()
    {
        var leader = await PersonAsync(Leader);
        var owner = await PersonAsync(Employee);
        var item = await CreateAsync(leader, owner.Id, priority: Priorities.High, title: "Lease renewal");
        (await PendingAsync(item.Id)).Single().TitleEn.Should().Be("Lease renewal");

        var d = await DetailAsync(item.Reference, owner);
        await OkAsync<VersionResponse>(HttpMethod.Put, $"/api/work-items/{item.Id}/confidentiality", owner,
            new ChangeConfidentialityRequest(Confidentiality.Confidential, null, d.Version));
        (await PendingAsync(item.Id)).Single().TitleEn.Should().Be($"Confidential work item {item.Reference}");

        d = await DetailAsync(item.Reference, owner);
        var lower = await SendAsync(HttpMethod.Put, $"/api/work-items/{item.Id}/confidentiality", owner,
            new ChangeConfidentialityRequest(Confidentiality.Internal, null, d.Version));
        (await lower.ErrorCodeAsync()).Should().Be("WorkItem.ReasonRequired");
        await OkAsync<VersionResponse>(HttpMethod.Put, $"/api/work-items/{item.Id}/confidentiality", owner,
            new ChangeConfidentialityRequest(Confidentiality.Internal, "Shared with all app users", d.Version));
        (await PendingAsync(item.Id)).Single().TitleEn.Should().Be("Lease renewal");
        (await _data.QueryAsync(db => db.AuditLogs.CountAsync(a => a.Action == AuditAction.WorkItemConfidentialityChanged && a.EntityId == item.Id.ToString())))
            .Should().Be(2);
    }

    [Fact]
    public async Task Update_requests_are_answered_by_the_owners_update()
    {
        var leader = await PersonAsync(Leader);
        var owner = await PersonAsync(Employee);
        var item = await CreateAsync(leader, owner.Id);

        (await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/update-requests", owner, new RequestUpdateRequest(null)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/update-requests", leader, new RequestUpdateRequest("Where are we?")))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        var again = await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/update-requests", leader, new RequestUpdateRequest(null));
        (await again.ErrorCodeAsync()).Should().Be("WorkItem.UpdateRequestOpen");
        (await DetailAsync(item.Reference, leader)).AllowedActions.Should().NotContain(WorkItemActions.RequestUpdate);
        (await WaitForNotificationsAsync(owner.Id, NotificationTypes.WorkItemUpdateRequested)).Should().ContainSingle();
        (await PendingAsync(item.Id)).Should().ContainSingle(p => p.Kind == WorkItemPendingKinds.UpdateRequest && p.ResolvedAtUtc == null);

        var badKind = await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/updates", owner, new PostUpdateRequest("other", "Text here"));
        badKind.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var update = await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/updates", owner, new PostUpdateRequest(WorkItemUpdateKinds.Obstacle, "Waiting for the signed copy"));
        update.StatusCode.Should().Be(HttpStatusCode.Created);

        (await DetailAsync(item.Reference, owner)).OpenUpdateRequests.Should().BeEmpty();
        (await PendingAsync(item.Id)).Should().OnlyContain(p => p.Outcome == PendingAction.OutcomeActed);
        var updates = await OkAsync<PagedResult<UpdateItem>>(HttpMethod.Get, $"/api/work-items/{item.Id}/updates", leader);
        updates.Items.Should().ContainSingle(u => u.Kind == WorkItemUpdateKinds.Obstacle && u.Author!.Id == owner.Id);
    }

    [Fact]
    public async Task Comments_mention_only_people_who_can_see_the_item()
    {
        var owner = await PersonAsync(Employee);
        var member = await PersonAsync(Employee);
        var outsider = await PersonAsync(Employee);
        var item = await CreateAsync(owner, owner.Id, Confidentiality.Restricted, members: [member.Id]);

        var mentionable = await OkAsync<List<PersonOption>>(HttpMethod.Get, $"/api/work-items/{item.Id}/mentionable", owner);
        mentionable.Select(p => p.User.Id).Should().Contain(member.Id).And.NotContain([outsider.Id, owner.Id]);

        var leak = await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/comments", owner, new CommentRequest("Look", [outsider.Id]));
        (await leak.ErrorCodeAsync()).Should().Be("WorkItem.MentionInvalid");

        var comment = await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/comments", owner, new CommentRequest("Please check clause 4", [member.Id]));
        comment.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = (await comment.Content.ReadFromJsonAsync<CommentItem>(AuthApi.Json))!;
        (await WaitForNotificationsAsync(member.Id, NotificationTypes.WorkItemMentioned)).Should().ContainSingle();

        (await SendAsync(HttpMethod.Put, $"/api/work-items/{item.Id}/comments/{created.Id}", member, new CommentRequest("Changed", null)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Delete, $"/api/work-items/{item.Id}/comments/{created.Id}", owner)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var list = await OkAsync<PagedResult<CommentItem>>(HttpMethod.Get, $"/api/work-items/{item.Id}/comments", member);
        list.Items.Should().ContainSingle().Which.Should().Match<CommentItem>(c => c.IsDeleted && c.Body == null && !c.CanEdit);
        (await SendAsync(HttpMethod.Get, $"/api/work-items/{item.Id}/comments", outsider)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Create_validates_category_owner_and_dates()
    {
        var creator = await PersonAsync(Employee);
        var noRead = await _data.CreateUserWithPermissionsAsync(P.Users.Read);
        var category = await CategoryAsync();
        var today = (await OkAsync<WorkItemMeta>(HttpMethod.Get, "/api/work-items/meta", creator)).Today;

        async Task<string?> Code(CreateWorkItemRequest r) => await (await SendAsync(HttpMethod.Post, "/api/work-items", creator, r)).ErrorCodeAsync();
        (await Code(new("Valid title", null, Guid.NewGuid(), creator.Id, null, null, Priorities.Low, Confidentiality.Internal, null, null)))
            .Should().Be("WorkItem.CategoryInvalid");
        (await Code(new("Valid title", null, category, noRead.Id, null, null, Priorities.Low, Confidentiality.Internal, null, null)))
            .Should().Be("WorkItem.OwnerInvalid");
        (await SendAsync(HttpMethod.Post, "/api/work-items", creator,
            new CreateWorkItemRequest("ab", null, category, creator.Id, null, null, "huge", "secret", today, today.AddDays(-1))))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var noCreate = await PersonAsync(P.WorkItems.Read);
        (await SendAsync(HttpMethod.Post, "/api/work-items", noCreate,
            new CreateWorkItemRequest("Valid title", null, category, noCreate.Id, null, null, Priorities.Low, Confidentiality.Internal, null, null)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task People_picker_returns_active_holders_without_admin_data()
    {
        var me = await PersonAsync(P.WorkItems.Read);
        var holder = await _data.CreateUserWithPermissionsAsync(P.WorkItems.Read);
        var nonHolder = await _data.CreateUserWithPermissionsAsync(P.Users.Read);
        var inactive = await _data.CreateUserAsync(isActive: false);

        // A unique name: the shared test database holds many "Test User" accounts, more than one page of results.
        var name = "Picker" + Guid.NewGuid().ToString("N")[..8];
        foreach (var id in new[] { holder.Id, nonHolder.Id, inactive.Id })
            await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.users SET first_name_en = {name} WHERE id = {id}"));
        var all = await OkAsync<List<PersonOption>>(HttpMethod.Get, $"/api/people?take=50&permission=work_items.read&q={name}", me);
        all.Select(p => p.User.Id).Should().Contain(holder.Id).And.NotContain([nonHolder.Id, inactive.Id]);
        (await SendAsync(HttpMethod.Get, "/api/people?permission=nope.nothing", me)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var json = await (await SendAsync(HttpMethod.Get, "/api/people?take=5", me)).Content.ReadAsStringAsync();
        json.Should().NotContain("@lawms.test", "the picker does not show e-mail addresses");
    }

    [Fact]
    public async Task Settings_are_admin_only_validated_and_used()
    {
        var admin = await PersonAsync(P.Configuration.Manage, P.WorkItems.Read);
        var user = await PersonAsync(Employee);
        (await SendAsync(HttpMethod.Get, "/api/admin/work-item-settings", user)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var current = await OkAsync<WorkItemSettingsDto>(HttpMethod.Get, "/api/admin/work-item-settings", admin);
        try
        {
            var bad = await SendAsync(HttpMethod.Put, "/api/admin/work-item-settings", admin, new UpdateWorkItemSettingsRequest(
                "two_stage", 0, 10, true, 500, 10, 500, ["exe"], 30, 30));
            bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);

            // A missing row is created on save, and zero / false are kept (not swapped for the column defaults).
            await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"DELETE FROM lawms.work_item_settings"));
            var saved = await OkAsync<WorkItemSettingsDto>(HttpMethod.Put, "/api/admin/work-item-settings", admin, new UpdateWorkItemSettingsRequest(
                ClosureApprovalModes.None, 14, 0, false, 25, 10, 500, [AttachmentKinds.Image], 30, 0));
            saved.UpdatedBy!.Id.Should().Be(admin.Id);
            // Zero and false are real values, not "use the column default".
            saved.RestrictedViewAuditMinutes.Should().Be(0);
            saved.AttachmentsEnabled.Should().BeFalse();
            saved.DeleteAfterArchiveDays.Should().Be(0);
            saved.AttachmentDisabledKinds.Should().BeEquivalentTo([AttachmentKinds.Image]);

            var meta = await OkAsync<WorkItemMeta>(HttpMethod.Get, "/api/work-items/meta", user);
            meta.DefaultDueDays.Should().Be(14);
            meta.ClosureApproval.Should().Be(ClosureApprovalModes.None);
            var item = await CreateAsync(user, user.Id);
            var d = await DetailAsync(item.Reference, user);
            d.DueDate.Should().Be(d.StartDate.AddDays(14));
            (await OkAsync<CloseWorkItemResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/close", user, new CloseWorkItemRequest("Done", null, null, d.Version)))
                .Status.Should().Be(WorkItemStatuses.Closed);
        }
        finally
        {
            await OkAsync<WorkItemSettingsDto>(HttpMethod.Put, "/api/admin/work-item-settings", admin, new UpdateWorkItemSettingsRequest(
                current.ClosureApproval, current.DefaultDueDays, current.RestrictedViewAuditMinutes, current.AttachmentsEnabled,
                current.AttachmentMaxFileMb, current.AttachmentMaxFilesPerUpload, current.AttachmentItemQuotaMb, current.AttachmentDisabledKinds,
                current.AttachmentKeepRemovedDays, current.DeleteAfterArchiveDays));
        }
    }
}
