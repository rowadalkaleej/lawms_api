using System.Net;
using System.Net.Http.Json;
using Application.Abstractions.Pagination;
using Application.DTOs.Routings;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Routings;

/// <summary>
/// Feature 07 phase 3–4 gate: send / preview / recipient actions, access rules on confidential items, transfer and delegation
/// through the modules, forward chains, record hooks (V5), person removal, history text hiding, overdue job, settings.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class RoutingTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    private static readonly string[] Employee = [P.Inbox.Read, P.WorkItems.Read, P.WorkItems.Create, P.Tasks.Read, P.Tasks.Create];
    private static readonly string[] Lead =
        [P.Inbox.Read, P.WorkItems.Read, P.WorkItems.Create, P.WorkItems.Manage, P.WorkItems.Transfer, P.Tasks.Read, P.Tasks.Create, P.Tasks.Assign,
         P.Reviews.Perform, P.Records.ViewConfidential];

    private sealed record Person(ApplicationUser User, string Token)
    {
        public Guid Id => User.Id;
    }

    private async Task<Person> PersonAsync(params string[] permissions)
    {
        var user = await _data.CreateUserWithPermissionsAsync(permissions);
        return new Person(user, (await _client.LoginAsync(user.Email!)).AccessToken);
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, Person who, object? body = null) =>
        _client.SendAsBearerAsync(method, url, who.Token, body);

    private async Task<T> OkAsync<T>(HttpMethod method, string url, Person who, object? body = null)
    {
        var response = await SendAsync(method, url, who, body);
        response.IsSuccessStatusCode.Should().BeTrue($"{method} {url}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(AuthApi.Json))!;
    }

    private async Task<(HttpStatusCode Status, string? Code, string Body)> FailAsync(HttpMethod method, string url, Person who, object? body = null)
    {
        var response = await SendAsync(method, url, who, body);
        var text = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeFalse($"{method} {url} should fail: {text}");
        return (response.StatusCode, await response.ErrorCodeAsync(), text);
    }

    private async Task<Guid> LookupAsync(string list)
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var item = LookupItem.Create(list, "r_" + suffix, "Routing " + suffix, "إحالة " + suffix, null, 1);
        await _data.ExecuteAsync(async db => { db.LookupItems.Add(item); await db.SaveChangesAsync(); });
        return item.Id;
    }

    private async Task<CreateWorkItemResponse> ItemAsync(Person owner, string confidentiality = Confidentiality.Internal, Guid[]? members = null,
        Guid[]? viewers = null) =>
        await OkAsync<CreateWorkItemResponse>(HttpMethod.Post, "/api/work-items", owner,
            new CreateWorkItemRequest("Lease renewal file", "Details", await LookupAsync(LookupLists.WorkItemCategories), owner.Id, members, viewers,
                Priorities.Medium, confidentiality, null, null));

    private async Task<CreateTaskResponse> TaskAsync(Person creator, Guid? workItemId = null, Guid? assigneeId = null, bool hidden = false,
        DateOnly? start = null) =>
        await OkAsync<CreateTaskResponse>(HttpMethod.Post, "/api/tasks", creator,
            new CreateTaskRequest("Draft the notice", "Details", await LookupAsync(LookupLists.TaskTypes), workItemId, null, assigneeId, false, null,
                null, Priorities.High, TaskComplexities.Moderate, start, null, null, [], null, hidden, false));

    private Task<SendRoutingResponse> RouteAsync(Person from, string kind, Guid subjectId, string purpose, Guid[] to, string? text = "Please handle this",
        DateOnly? due = null, bool add = false) =>
        OkAsync<SendRoutingResponse>(HttpMethod.Post, "/api/routings", from,
            new SendRoutingRequest(kind, subjectId, purpose, to, text, null, due, null, add));

    private Task<RoutingDetail> DetailAsync(string reference, Person who) => OkAsync<RoutingDetail>(HttpMethod.Get, $"/api/routings/{reference}", who);

    private Task<RoutingVersionResponse> ActAsync(Person who, Guid id, string action, uint version, string? response = null, string? reason = null) =>
        OkAsync<RoutingVersionResponse>(HttpMethod.Post, $"/api/routings/{id}/{action}", who, new { version, response, reason });

    private Task<Routing> RowAsync(Guid id) => _data.QueryAsync(db => db.Routings.AsNoTracking().FirstAsync(r => r.Id == id));

    private Task<List<PendingAction>> PendingAsync(Guid routingId) =>
        _data.QueryAsync(db => db.PendingActions.AsNoTracking().Where(p => p.SubjectId == routingId.ToString()).ToListAsync());

    private async Task<int> EventsAsync(string type, Guid subjectId) =>
        (await _data.QueryAsync(db => db.NotificationEvents.AsNoTracking().Where(e => e.Type == type).Select(e => e.Payload).ToListAsync()))
        .Count(p => p.Contains(subjectId.ToString()));

    private async Task<DateOnly> TodayAsync()
    {
        var anyone = await PersonAsync(Employee);
        return (await OkAsync<TaskMeta>(HttpMethod.Get, "/api/tasks/meta", anyone)).Today;
    }

    // ── send and recipient actions ──

    [Fact]
    public async Task Send_for_action_to_two_people_creates_one_routing_notice_and_pending_action_each()
    {
        var sender = await PersonAsync(Employee);
        var a = await PersonAsync(Employee);
        var b = await PersonAsync(Employee);
        var item = await ItemAsync(sender);

        var sent = await RouteAsync(sender, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Action, [a.Id, b.Id]);

        sent.Routings.Should().HaveCount(2);
        sent.Routings.Should().OnlyContain(r => r.Reference.StartsWith("RT-"));
        sent.Routings.Select(r => r.Reference).Should().OnlyHaveUniqueItems();
        foreach (var r in sent.Routings)
        {
            (await EventsAsync(NotificationTypes.InboxReceived, r.Id)).Should().Be(1);
            (await PendingAsync(r.Id)).Should().ContainSingle(p => p.Kind == RoutingPendingKinds.Act && p.ResolvedAtUtc == null);
        }

        var inbox = await OkAsync<PagedResult<InboxRow>>(HttpMethod.Get, "/api/inbox?tab=pending", a);
        inbox.Items.Should().ContainSingle(r => r.Subject.Id == item.Id && r.Direction == "in" && r.OtherParty!.Id == sender.Id);
        inbox.Items[0].AllowedActions.Should().Contain([RoutingActions.Acknowledge, RoutingActions.Start, RoutingActions.Complete]);
        (await OkAsync<InboxCounts>(HttpMethod.Get, "/api/inbox/counts", a)).Pending.Should().Be(1);
        var awaiting = await OkAsync<PagedResult<InboxRow>>(HttpMethod.Get, "/api/inbox?tab=awaiting", sender);
        awaiting.TotalCount.Should().Be(2);
        var sentTab = await OkAsync<PagedResult<SentRow>>(HttpMethod.Get, "/api/inbox/sent", sender);
        sentTab.Items.Should().ContainSingle().Which.Recipients.Should().HaveCount(2);

        // Not a party: 404
        var outsider = await PersonAsync(Employee);
        (await FailAsync(HttpMethod.Get, $"/api/routings/{sent.Routings[0].Reference}", outsider)).Status.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Recipient_acknowledges_starts_and_completes_then_sender_is_told()
    {
        var sender = await PersonAsync(Employee);
        var to = await PersonAsync(Employee);
        var item = await ItemAsync(sender);
        var r = (await RouteAsync(sender, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Response, [to.Id])).Routings[0];

        var d = await DetailAsync(r.Reference.ToLowerInvariant(), to);
        var v = (await ActAsync(to, r.Id, "acknowledge", d.Version)).Version;
        (await FailAsync(HttpMethod.Post, $"/api/routings/{r.Id}/start", to, new { version = d.Version })).Code.Should().Be("Routing.Concurrency");
        v = (await ActAsync(to, r.Id, "start", v)).Version;
        (await FailAsync(HttpMethod.Post, $"/api/routings/{r.Id}/complete", to, new { version = v })).Code.Should().Be("Routing.ResponseRequired");
        (await FailAsync(HttpMethod.Post, $"/api/routings/{r.Id}/complete", sender, new { version = v, response = "x" })).Status
            .Should().Be(HttpStatusCode.Forbidden);
        await ActAsync(to, r.Id, "complete", v, response: "The landlord agrees to the new terms.");

        var row = await RowAsync(r.Id);
        row.Status.Should().Be(RoutingStatuses.Completed);
        row.Response.Should().Be("The landlord agrees to the new terms.");
        (await PendingAsync(r.Id)).Should().OnlyContain(p => p.ResolvedAtUtc != null);
        (await EventsAsync(NotificationTypes.InboxCompleted, r.Id)).Should().Be(1);
        var payload = (await _data.QueryAsync(db => db.NotificationEvents.AsNoTracking()
            .Where(e => e.Type == NotificationTypes.InboxCompleted).Select(e => e.Payload).ToListAsync())).Single(p => p.Contains(r.Id.ToString()));
        payload.Should().NotContain("landlord", "responses never travel in notifications (R22)");
        (await FailAsync(HttpMethod.Post, $"/api/routings/{r.Id}/return", to, new { version = row.Version, reason = "Too late" })).Code
            .Should().Be("Routing.InvalidTransition");
    }

    [Fact]
    public async Task Information_is_marked_read_when_its_recipient_opens_it()
    {
        var sender = await PersonAsync(Employee);
        var to = await PersonAsync(Employee);
        var item = await ItemAsync(sender);
        var r = (await RouteAsync(sender, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Information, [to.Id], text: null)).Routings[0];
        (await PendingAsync(r.Id)).Should().BeEmpty();
        (await OkAsync<InboxCounts>(HttpMethod.Get, "/api/inbox/counts", to)).Information.Should().Be(1);

        (await DetailAsync(r.Reference, sender)).Status.Should().Be(RoutingStatuses.Received, "the sender opening it changes nothing");
        (await DetailAsync(r.Reference, to)).Status.Should().Be(RoutingStatuses.Completed);
    }

    [Fact]
    public async Task Validation_rules_for_send()
    {
        var sender = await PersonAsync(Employee);
        var to = await PersonAsync(Employee);
        var noInbox = await PersonAsync(P.WorkItems.Read);
        var item = await ItemAsync(sender);
        var today = await TodayAsync();
        Task<(HttpStatusCode, string?, string)> Bad(string purpose, Guid[] people, string? text = "Please handle", DateOnly? due = null) =>
            FailAsync(HttpMethod.Post, "/api/routings", sender, new SendRoutingRequest(RoutingSubjectKinds.WorkItem, item.Id, purpose, people, text, null, due, null, false));

        (await Bad(RoutingPurposes.Coordination, [to.Id], text: null)).Item2.Should().Be("Routing.InstructionsRequired");
        (await Bad(RoutingPurposes.Information, [to.Id], due: today.AddDays(3))).Item2.Should().Be("Routing.DueNotAllowed");
        (await Bad(RoutingPurposes.Action, [to.Id], due: today.AddDays(-1))).Item2.Should().Be("Routing.DueNotAllowed");
        (await Bad(RoutingPurposes.Action, [sender.Id])).Item2.Should().Be("Routing.RecipientInvalid");
        (await Bad(RoutingPurposes.Action, [noInbox.Id])).Item2.Should().Be("Routing.RecipientInvalid");
        (await Bad(RoutingPurposes.Action, [])).Item2.Should().Be("Routing.RecipientRequired");
        (await Bad("review", [to.Id])).Item2.Should().Be("Routing.PurposeInvalid");
    }

    [Fact]
    public async Task Item_viewers_send_information_only()
    {
        var owner = await PersonAsync(Employee);
        var viewer = await PersonAsync(Employee);
        var to = await PersonAsync(Employee);
        var item = await ItemAsync(owner, Confidentiality.Confidential, members: [to.Id], viewers: [viewer.Id]);
        (await FailAsync(HttpMethod.Post, "/api/routings", viewer,
            new SendRoutingRequest(RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Action, [to.Id], "Do it", null, null, null, false))).Status
            .Should().Be(HttpStatusCode.Forbidden);
        await RouteAsync(viewer, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Information, [to.Id]);
        var options = await OkAsync<RoutingOptions>(HttpMethod.Get, $"/api/routings/options?subjectKind=work_item&subjectId={item.Id}", viewer);
        options.Purposes.Should().Equal(RoutingPurposes.Information);
    }

    // ── access on confidential items ──

    [Fact]
    public async Task Confidential_item_recipient_must_be_added_by_someone_who_manages_its_people()
    {
        var owner = await PersonAsync(Employee);
        var member = await PersonAsync(Employee);
        var stranger = await PersonAsync(Employee);
        var item = await ItemAsync(owner, Confidentiality.Restricted, members: [member.Id]);

        var preview = await OkAsync<RoutingPreview>(HttpMethod.Post, "/api/routings/preview", member,
            new PreviewRoutingRequest(RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Action, [owner.Id, stranger.Id]));
        preview.Ok.Select(p => p.Id).Should().Equal(owner.Id);
        preview.Refused.Should().ContainSingle(r => r.UserId == stranger.Id && r.Reason == RecipientRefusals.CannotAdd);
        (await FailAsync(HttpMethod.Post, "/api/routings", member, new SendRoutingRequest(RoutingSubjectKinds.WorkItem, item.Id,
            RoutingPurposes.Action, [stranger.Id], "Check", null, null, null, true))).Code.Should().Be("Routing.RecipientNoAccess");

        var ownerPreview = await OkAsync<RoutingPreview>(HttpMethod.Post, "/api/routings/preview", owner,
            new PreviewRoutingRequest(RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Action, [stranger.Id]));
        ownerPreview.WillBeAdded.Select(p => p.Id).Should().Equal(stranger.Id);
        (await FailAsync(HttpMethod.Post, "/api/routings", owner, new SendRoutingRequest(RoutingSubjectKinds.WorkItem, item.Id,
            RoutingPurposes.Action, [stranger.Id], "Check", null, null, null, false))).Code.Should().Be("Routing.RecipientNoAccess");
        var sent = await RouteAsync(owner, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Action, [stranger.Id], add: true);
        sent.AddedToWorkItem.Select(p => p.Id).Should().Equal(stranger.Id);
        (await _data.QueryAsync(db => db.WorkItemPeople.AnyAsync(p => p.WorkItemId == item.Id && p.UserId == stranger.Id))).Should().BeTrue();
        (await DetailAsync(sent.Routings[0].Reference, stranger)).Subject.Title.Should().Be("Lease renewal file");

        // Notices never carry the title of a restricted item (Q27).
        var payloads = await _data.QueryAsync(db => db.NotificationEvents.AsNoTracking()
            .Where(e => e.Type == NotificationTypes.InboxReceived).Select(e => e.Payload).ToListAsync());
        payloads.Single(p => p.Contains(sent.Routings[0].Id.ToString())).Should().NotContain("Lease renewal file");
    }

    [Fact]
    public async Task Removing_a_person_from_a_confidential_item_cancels_their_routings()
    {
        var owner = await PersonAsync(Employee);
        var member = await PersonAsync(Employee);
        var item = await ItemAsync(owner, Confidentiality.Confidential, members: [member.Id]);
        var r = (await RouteAsync(owner, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Action, [member.Id])).Routings[0];
        var wi = await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{item.Reference}", owner);
        await OkAsync<VersionResponse>(HttpMethod.Put, $"/api/work-items/{item.Id}/people", owner, new SetPeopleRequest([], [], "Left the file", false, wi.Version));

        var row = await RowAsync(r.Id);
        row.Status.Should().Be(RoutingStatuses.Cancelled);
        row.CancelCause.Should().Be(RoutingCancelCauses.AccessRemoved);
        (await PendingAsync(r.Id)).Should().OnlyContain(p => p.ResolvedAtUtc != null);
        (await FailAsync(HttpMethod.Get, $"/api/routings/{r.Reference}", member)).Status.Should().Be(HttpStatusCode.NotFound);
    }

    // ── transfer and delegation ──

    [Fact]
    public async Task Transfer_of_a_work_item_through_the_inbox_uses_the_module_and_completes_on_acknowledgment()
    {
        var lead = await PersonAsync(Lead);
        var owner = await PersonAsync(Employee);
        var next = await PersonAsync(Employee);
        var item = await ItemAsync(owner);
        (await FailAsync(HttpMethod.Post, "/api/routings", owner, new SendRoutingRequest(RoutingSubjectKinds.WorkItem, item.Id,
            RoutingPurposes.Transfer, [next.Id], "Moving teams", null, null, null, false))).Status.Should().Be(HttpStatusCode.Forbidden);

        var sent = await RouteAsync(lead, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Transfer, [next.Id], text: "You now own this file");
        var detail = await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{item.Reference}", next);
        detail.Owner.Id.Should().Be(next.Id);
        var r = sent.Routings[0];
        (await EventsAsync(NotificationTypes.InboxReceived, r.Id)).Should().Be(0, "the module sends its own notice");
        (await PendingAsync(r.Id)).Should().BeEmpty();

        var d = await DetailAsync(r.Reference, next);
        d.AllowedActions.Should().BeEquivalentTo([RoutingActions.Acknowledge, RoutingActions.OpenRecord]);
        await ActAsync(next, r.Id, "acknowledge", d.Version);
        (await RowAsync(r.Id)).Status.Should().Be(RoutingStatuses.Completed);
    }

    [Fact]
    public async Task Transfer_of_a_task_reassigns_it()
    {
        var lead = await PersonAsync(Lead);
        var worker = await PersonAsync(Employee);
        var next = await PersonAsync(Employee);
        var task = await TaskAsync(lead, assigneeId: worker.Id);
        await RouteAsync(lead, RoutingSubjectKinds.Task, task.Id, RoutingPurposes.Transfer, [next.Id], text: "Please take this over");
        (await _data.QueryAsync(db => db.Tasks.AsNoTracking().Where(t => t.Id == task.Id).Select(t => t.AssigneeId).FirstAsync())).Should().Be(next.Id);
    }

    [Fact]
    public async Task Task_delegation_gives_assignee_actions_until_it_ends_and_one_at_a_time()
    {
        var lead = await PersonAsync(Lead);
        var worker = await PersonAsync(Employee);
        var helper = await PersonAsync(Employee);
        var other = await PersonAsync(Employee);
        var task = await TaskAsync(lead, assigneeId: worker.Id);

        var sent = await RouteAsync(worker, RoutingSubjectKinds.Task, task.Id, RoutingPurposes.Delegation, [helper.Id], text: "Cover while I am away");
        var r = sent.Routings[0];
        (await EventsAsync(NotificationTypes.TaskParticipantAdded, task.Id)).Should().Be(0, "V4: the delegate gets only inbox.received");
        (await EventsAsync(NotificationTypes.InboxReceived, r.Id)).Should().Be(1);

        var asDelegate = await OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{task.Reference}", helper);
        asDelegate.AllowedActions.Should().Contain(TaskActions.Start).And.NotContain([TaskActions.Reassign, TaskActions.Cancel]);
        var options = await OkAsync<RoutingOptions>(HttpMethod.Get, $"/api/routings/options?subjectKind=task&subjectId={task.Id}", worker);
        options.ActiveDelegation!.Delegate!.Id.Should().Be(helper.Id);
        options.Purposes.Should().NotContain(RoutingPurposes.Delegation);
        (await FailAsync(HttpMethod.Post, "/api/routings", worker, new SendRoutingRequest(RoutingSubjectKinds.Task, task.Id,
            RoutingPurposes.Delegation, [other.Id], "Another", null, null, null, false))).Code.Should().Be("Routing.DelegationActive");

        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/start", helper, new { version = asDelegate.Version });

        var d = await DetailAsync(r.Reference, helper);
        await ActAsync(helper, r.Id, "complete", d.Version);
        var after = await OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{task.Reference}", helper);
        after.AllowedActions.Should().NotContain([TaskActions.Complete, TaskActions.Hold], "rights end with the delegation");
    }

    private async Task<TaskDetail?> TaskDetailAsync(string reference, Person who)
    {
        var response = await SendAsync(HttpMethod.Get, $"/api/tasks/{reference}", who);
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<TaskDetail>(AuthApi.Json) : null;
    }

    [Fact]
    public async Task Reassigning_a_task_ends_its_delegation()
    {
        var lead = await PersonAsync(Lead);
        var worker = await PersonAsync(Employee);
        var helper = await PersonAsync(Employee);
        var next = await PersonAsync(Employee);
        var task = await TaskAsync(lead, assigneeId: worker.Id);
        var r = (await RouteAsync(worker, RoutingSubjectKinds.Task, task.Id, RoutingPurposes.Delegation, [helper.Id], text: "Cover me")).Routings[0];
        var t = await OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{task.Reference}", lead);
        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/assign", lead, new AssignTaskRequest(next.Id, "Rebalance", t.Version));
        var row = await RowAsync(r.Id);
        row.Status.Should().Be(RoutingStatuses.Cancelled);
        row.CancelCause.Should().Be(RoutingCancelCauses.RecordReassigned);
    }

    // ── record hooks (V5) ──

    [Fact]
    public async Task Closing_an_item_cancels_action_routings_and_keeps_response_routings_answerable()
    {
        var owner = await PersonAsync([.. Employee, P.WorkItems.CloseWithoutApproval]);
        var a = await PersonAsync(Employee);
        var item = await ItemAsync(owner);
        var action = (await RouteAsync(owner, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Action, [a.Id])).Routings[0];
        var response = (await RouteAsync(owner, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Response, [a.Id])).Routings[0];
        var wi = await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{item.Reference}", owner);
        await OkAsync<CloseWorkItemResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/close", owner, new CloseWorkItemRequest("Renewed", null, null, wi.Version));

        var cancelled = await RowAsync(action.Id);
        cancelled.Status.Should().Be(RoutingStatuses.Cancelled);
        cancelled.CancelCause.Should().Be(RoutingCancelCauses.RecordClosed);
        (await EventsAsync(NotificationTypes.InboxCancelled, action.Id)).Should().Be(1);

        var open = await DetailAsync(response.Reference, a);
        open.Status.Should().Be(RoutingStatuses.Received);
        open.AllowedActions.Should().Contain([RoutingActions.Complete, RoutingActions.Return]).And.NotContain([RoutingActions.Start, RoutingActions.Forward]);
        await ActAsync(a, response.Id, "complete", open.Version, response: "Noted, all signed.");
        (await FailAsync(HttpMethod.Post, "/api/routings", owner, new SendRoutingRequest(RoutingSubjectKinds.WorkItem, item.Id,
            RoutingPurposes.Action, [a.Id], "More", null, null, null, false))).Code.Should().Be("Routing.SubjectNotOpen");
    }

    [Fact]
    public async Task Archiving_a_closed_item_or_a_done_task_cancels_the_response_routings_left_open()
    {
        var owner = await PersonAsync([.. Employee, P.WorkItems.CloseWithoutApproval, P.WorkItems.Archive, P.Tasks.Archive]);
        var a = await PersonAsync(Employee);
        var item = await ItemAsync(owner);
        var response = (await RouteAsync(owner, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Response, [a.Id])).Routings[0];
        var wi = await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{item.Reference}", owner);
        await OkAsync<CloseWorkItemResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/close", owner, new CloseWorkItemRequest("Renewed", null, null, wi.Version));
        (await RowAsync(response.Id)).Status.Should().Be(RoutingStatuses.Received);

        wi = await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{item.Reference}", owner);
        await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/archive", owner, new ReasonRequest("Finished and filed", wi.Version));
        var row = await RowAsync(response.Id);
        row.Status.Should().Be(RoutingStatuses.Cancelled);
        row.CancelCause.Should().Be(RoutingCancelCauses.RecordArchived);
        (await PendingAsync(response.Id)).Should().OnlyContain(p => p.ResolvedAtUtc != null);
        (await EventsAsync(NotificationTypes.InboxCancelled, response.Id)).Should().Be(1);

        var task = await TaskAsync(owner, assigneeId: owner.Id);
        var onTask = (await RouteAsync(owner, RoutingSubjectKinds.Task, task.Id, RoutingPurposes.Response, [a.Id])).Routings[0];
        var t = await OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{task.Reference}", owner);
        foreach (var line in t.Checklist)
            await OkAsync<ChecklistItemDto>(HttpMethod.Put, $"/api/tasks/{task.Id}/checklist/{line.Id}", owner, new ChecklistUpdateRequest(null, true));
        t = await OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{task.Reference}", owner);
        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/complete", owner, new { version = t.Version });
        (await RowAsync(onTask.Id)).Status.Should().Be(RoutingStatuses.Received);
        t = await OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{task.Reference}", owner);
        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/archive", owner, new ReasonRequest("Filed", t.Version));
        (await RowAsync(onTask.Id)).CancelCause.Should().Be(RoutingCancelCauses.RecordArchived);
    }

    [Fact]
    public async Task Cancelling_an_item_cancels_all_open_routings_of_the_item_and_its_tasks()
    {
        var owner = await PersonAsync(Employee);
        var a = await PersonAsync(Employee);
        var item = await ItemAsync(owner);
        var task = await TaskAsync(owner, workItemId: item.Id, assigneeId: owner.Id);
        var onItem = (await RouteAsync(owner, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Information, [a.Id], text: null)).Routings[0];
        var onTask = (await RouteAsync(owner, RoutingSubjectKinds.Task, task.Id, RoutingPurposes.Response, [a.Id])).Routings[0];
        var wi = await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{item.Reference}", owner);
        await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/cancel", owner, new ReasonRequest("Client withdrew", wi.Version));
        (await RowAsync(onItem.Id)).CancelCause.Should().Be(RoutingCancelCauses.RecordCancelled);
        (await RowAsync(onTask.Id)).CancelCause.Should().Be(RoutingCancelCauses.RecordCancelled);
    }

    [Fact]
    public async Task Task_done_cancels_action_routings_and_scheduled_tasks_cannot_be_routed()
    {
        var owner = await PersonAsync(Employee);
        var a = await PersonAsync(Employee);
        var task = await TaskAsync(owner, assigneeId: owner.Id);
        var r = (await RouteAsync(owner, RoutingSubjectKinds.Task, task.Id, RoutingPurposes.Coordination, [a.Id])).Routings[0];
        var t = await OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{task.Reference}", owner);
        foreach (var line in t.Checklist)
            await OkAsync<ChecklistItemDto>(HttpMethod.Put, $"/api/tasks/{task.Id}/checklist/{line.Id}", owner, new ChecklistUpdateRequest(null, true));
        t = await OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{task.Reference}", owner);
        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/complete", owner, new { version = t.Version });
        (await RowAsync(r.Id)).CancelCause.Should().Be(RoutingCancelCauses.RecordClosed);

        var today = await TodayAsync();
        var hidden = await TaskAsync(owner, assigneeId: owner.Id, hidden: true, start: today.AddDays(5));
        (await FailAsync(HttpMethod.Post, "/api/routings", owner, new SendRoutingRequest(RoutingSubjectKinds.Task, hidden.Id,
            RoutingPurposes.Action, [a.Id], "Early", null, null, null, false))).Code.Should().Be("Routing.SubjectNotOpen");
    }

    // ── forward, cancel, resend ──

    [Fact]
    public async Task Forward_builds_a_chain_and_tells_the_original_sender()
    {
        var sender = await PersonAsync(Employee);
        var a = await PersonAsync(Employee);
        var b = await PersonAsync(Employee);
        var item = await ItemAsync(sender);
        var parent = (await RouteAsync(sender, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Action, [a.Id])).Routings[0];

        (await FailAsync(HttpMethod.Post, $"/api/routings/{parent.Id}/forward", a,
            new ForwardRoutingRequest(RoutingPurposes.Delegation, [b.Id], "Take over", null, null, null, false))).Code.Should().Be("Routing.ForwardPurposeInvalid");
        var child = (await OkAsync<SendRoutingResponse>(HttpMethod.Post, $"/api/routings/{parent.Id}/forward", a,
            new ForwardRoutingRequest(RoutingPurposes.Coordination, [b.Id], "Can you check the dates?", null, null, null, false))).Routings[0];

        (await RowAsync(child.Id)).ChainDepth.Should().Be(1);
        (await EventsAsync(NotificationTypes.InboxForwarded, child.Id)).Should().Be(1);
        var chain = await OkAsync<RoutingChain>(HttpMethod.Get, $"/api/routings/{parent.Id}/chain", a);
        chain.Children.Should().ContainSingle(c => c.Id == child.Id && c.To!.Id == b.Id);
        (await DetailAsync(child.Reference, b)).Parent!.Id.Should().Be(parent.Id);
        (await RowAsync(parent.Id)).Status.Should().Be(RoutingStatuses.Received, "forwarding does not finish the parent");
    }

    [Fact]
    public async Task Sender_cancels_then_resends_and_forwarding_can_be_turned_off()
    {
        var admin = await PersonAsync(P.Configuration.Manage, P.Inbox.Read);
        var sender = await PersonAsync(Employee);
        var a = await PersonAsync(Employee);
        var b = await PersonAsync(Employee);
        var item = await ItemAsync(sender);
        var r = (await RouteAsync(sender, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Action, [a.Id])).Routings[0];
        var d = await DetailAsync(r.Reference, sender);
        await ActAsync(sender, r.Id, "cancel", d.Version, reason: "Sent by mistake");
        (await EventsAsync(NotificationTypes.InboxCancelled, r.Id)).Should().Be(1);
        (await DetailAsync(r.Reference, sender)).AllowedActions.Should().Contain(RoutingActions.Resend);
        var again = await OkAsync<SendRoutingResponse>(HttpMethod.Post, "/api/routings", sender, new SendRoutingRequest(RoutingSubjectKinds.WorkItem,
            item.Id, RoutingPurposes.Action, [a.Id], "Now for real", null, null, null, false, r.Id));
        (await DetailAsync(again.Routings[0].Reference, a)).ResentFrom!.Id.Should().Be(r.Id);

        var settings = await OkAsync<InboxSettingsDto>(HttpMethod.Get, "/api/admin/inbox-settings", admin);
        settings.AllowForward.Should().BeTrue();
        (await FailAsync(HttpMethod.Get, "/api/admin/inbox-settings", sender)).Status.Should().Be(HttpStatusCode.Forbidden);
        (await FailAsync(HttpMethod.Put, "/api/admin/inbox-settings", admin, new UpdateInboxSettingsRequest(0, 99, true, 90))).Code
            .Should().Be("Routing.SettingsInvalid");
        await OkAsync<InboxSettingsDto>(HttpMethod.Put, "/api/admin/inbox-settings", admin, new UpdateInboxSettingsRequest(0, 20, false, 90));
        try
        {
            (await FailAsync(HttpMethod.Post, $"/api/routings/{again.Routings[0].Id}/forward", a,
                new ForwardRoutingRequest(RoutingPurposes.Information, [b.Id], null, null, null, null, false))).Code.Should().Be("Routing.ForwardDisabled");
        }
        finally
        {
            await OkAsync<InboxSettingsDto>(HttpMethod.Put, "/api/admin/inbox-settings", admin, new UpdateInboxSettingsRequest(0, 20, true, 90));
        }
    }

    // ── history, overdue, references, my-actions filter ──

    [Fact]
    public async Task History_hides_texts_from_people_who_are_not_parties_or_accountable()
    {
        var owner = await PersonAsync(Employee);
        var a = await PersonAsync(Employee);
        var b = await PersonAsync(Employee);
        var reader = await PersonAsync(Employee);
        var item = await ItemAsync(owner);
        await RouteAsync(a, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Action, [b.Id], text: "Private instructions");

        var asOwner = await OkAsync<PagedResult<RoutingHistoryRow>>(HttpMethod.Get, $"/api/work-items/{item.Id}/routings", owner);
        asOwner.Items.Single().Instructions.Should().Be("Private instructions");
        var asReader = await OkAsync<PagedResult<RoutingHistoryRow>>(HttpMethod.Get, $"/api/work-items/{item.Id}/routings", reader);
        asReader.Items.Single().Instructions.Should().BeNull();
        asReader.Items.Single().TextHidden.Should().BeTrue();
    }

    [Fact]
    public async Task Search_matches_the_record_title_and_item_history_shows_task_routings_only_with_task_read()
    {
        var owner = await PersonAsync(Employee);
        var to = await PersonAsync(Employee);
        var itemOnly = await PersonAsync(P.Inbox.Read, P.WorkItems.Read);
        var item = await ItemAsync(owner, members: [itemOnly.Id]);
        var task = await TaskAsync(owner, item.Id, owner.Id);
        await RouteAsync(owner, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Action, [to.Id]);
        await RouteAsync(owner, RoutingSubjectKinds.Task, task.Id, RoutingPurposes.Action, [to.Id]);

        (await OkAsync<PagedResult<InboxRow>>(HttpMethod.Get, "/api/inbox?tab=pending&q=lease%20renewal", to)).Items
            .Should().ContainSingle(x => x.Subject.Kind == RoutingSubjectKinds.WorkItem);
        (await OkAsync<PagedResult<InboxRow>>(HttpMethod.Get, "/api/inbox?tab=pending&q=draft%20the", to)).Items
            .Should().ContainSingle(x => x.Subject.Kind == RoutingSubjectKinds.Task);
        (await OkAsync<PagedResult<InboxRow>>(HttpMethod.Get, "/api/inbox?tab=pending&q=nothing-like-this", to)).Items.Should().BeEmpty();

        (await OkAsync<PagedResult<RoutingHistoryRow>>(HttpMethod.Get, $"/api/work-items/{item.Id}/routings?includeTasks=true", owner)).Items.Count
            .Should().Be(2);
        (await OkAsync<PagedResult<RoutingHistoryRow>>(HttpMethod.Get, $"/api/work-items/{item.Id}/routings?includeTasks=true", itemOnly)).Items
            .Should().ContainSingle().Which.SubjectKind.Should().BeNull();
    }

    [Fact]
    public async Task Overdue_notice_is_sent_once_per_deadline()
    {
        var sender = await PersonAsync(Employee);
        var to = await PersonAsync(Employee);
        var item = await ItemAsync(sender);
        var today = await TodayAsync();
        var r = (await RouteAsync(sender, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Action, [to.Id], due: today)).Routings[0];
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.routings SET due_date = {today.AddDays(-2)} WHERE id = {r.Id}"));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var jobs = scope.ServiceProvider.GetRequiredService<IRoutingJobRunner>();
            await jobs.OverdueAsync();
            await jobs.OverdueAsync();
        }
        (await EventsAsync(NotificationTypes.InboxOverdue, r.Id)).Should().Be(1);
        (await OkAsync<PagedResult<InboxRow>>(HttpMethod.Get, "/api/inbox?tab=pending&overdue=true", to)).Items.Should().ContainSingle(x => x.Overdue);
    }

    [Fact]
    public async Task Parallel_sends_get_unique_references()
    {
        var sender = await PersonAsync(Employee);
        var to = await PersonAsync(Employee);
        var item = await ItemAsync(sender);
        var all = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
            RouteAsync(sender, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Information, [to.Id], text: null)));
        all.SelectMany(x => x.Routings).Select(x => x.Reference).Should().OnlyHaveUniqueItems().And.HaveCount(20);
    }

    [Fact]
    public async Task My_actions_can_be_filtered_by_kind()
    {
        var sender = await PersonAsync(Employee);
        var to = await PersonAsync(Employee);
        var item = await ItemAsync(sender);
        await RouteAsync(sender, RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Action, [to.Id]);
        var all = await OkAsync<List<Application.DTOs.Notifications.PendingActionItem>>(HttpMethod.Get, "/api/notifications/actions", to);
        all.Should().Contain(x => x.Kind == RoutingPendingKinds.Act);
        var reviews = await OkAsync<List<Application.DTOs.Notifications.PendingActionItem>>(HttpMethod.Get,
            "/api/notifications/actions?kinds=task.review,work_item.closure_approval", to);
        reviews.Should().BeEmpty();
    }
}
