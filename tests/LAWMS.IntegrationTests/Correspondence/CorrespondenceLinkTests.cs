using System.Net;
using System.Net.Http.Json;
using Application.Abstractions.Pagination;
using Application.DTOs.Correspondence;
using Application.DTOs.Routings;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Correspondence;

/// <summary>Feature 10 phase 5 gate: confidentiality, work item hooks, linking, forwarding, follow-up tasks, calendar.</summary>
[Collection(ApiCollection.Name)]
public sealed class CorrespondenceLinkTests(LawmsApiFactory factory) : CorrespondenceTestBase(factory)
{
    [Fact]
    public async Task A_letter_on_a_confidential_work_item_does_not_exist_for_others()
    {
        var owner = await PersonAsync(Worker);
        var member = await PersonAsync(Worker);
        var outsider = await PersonAsync([.. Manager, P.Tasks.ReadAll]);
        var today = await TodayAsync(owner);
        var item = await ItemAsync(owner, Confidentiality.Restricted, member.Id);
        var tag = "Tag" + Guid.NewGuid().ToString("N")[..8];
        var before = await OkAsync<LetterCounts>(HttpMethod.Get, "/api/correspondence/counts", outsider);
        var letter = await RegisterAsync(owner, Incoming(today, workItem: item.Id, reply: true, due: today.AddDays(3), subject: tag));
        await FileAsync(owner, letter.Id);

        (await DetailAsync(letter.Reference, member)).Confidentiality.Should().Be(Confidentiality.Restricted);
        var calendar = $"/api/calendar?from={today:yyyy-MM-dd}&to={today.AddDays(7):yyyy-MM-dd}&scope=everyone&kinds=correspondence";
        (await OkAsync<CalendarRange>(HttpMethod.Get, calendar.Replace("&scope=everyone", ""), owner)).Entries
            .Should().ContainSingle(e => e.Id == letter.Id && e.Link == $"/correspondence/{letter.Reference}");

        // reads
        foreach (var url in new[]
                 {
                     $"/api/correspondence/{letter.Reference}", Url(letter.Id, "activity"), Url(letter.Id, "routings"), Url(letter.Id, "attachments"),
                     Url(letter.Id, "approvers"), $"/api/work-items/{item.Id}/correspondence",
                 })
            (await SendAsync(HttpMethod.Get, url, outsider)).StatusCode.Should().Be(HttpStatusCode.NotFound, url);
        (await ListAsync(outsider, $"q={tag}")).Items.Should().BeEmpty();
        (await OkAsync<LetterCounts>(HttpMethod.Get, "/api/correspondence/counts", outsider)).Should().Be(before);
        (await OkAsync<CalendarRange>(HttpMethod.Get, calendar, outsider)).Entries.Should().NotContain(e => e.Id == letter.Id);

        // writes, also for a manager
        await RefusedAsync("Correspondence.NotFound", letter, "start", outsider, v => new { Version = v }, HttpStatusCode.NotFound);
        await RefusedAsync("Correspondence.NotFound", letter, "cancel", outsider, v => new ReasonRequest("Not mine", v), HttpStatusCode.NotFound);
        (await UploadAsync(outsider, letter.Id, "x.pdf", TestFiles.Pdf())).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await FailAsync("Correspondence.ReplyInvalid", HttpMethod.Post, "/api/correspondence", outsider, Outgoing(today, replyTo: letter.Id));

        // nobody joins the item silently
        await FailAsync("Correspondence.ResponsibleInvalid", HttpMethod.Post, "/api/correspondence", owner, Incoming(today, outsider.Id, item.Id));
        var audit = await Data.QueryAsync(db => db.AuditLogs.AsNoTracking().Where(a => a.EntityId == letter.Id.ToString()).ToListAsync());
        audit.Should().NotBeEmpty();
        audit.Should().OnlyContain(a => !(a.NewValues ?? "").Contains(tag) && !(a.Description ?? "").Contains(tag), "the audit log keeps only the reference");
    }

    [Fact]
    public async Task Linking_moves_the_whole_thread_with_its_forwards_and_facts()
    {
        var worker = await PersonAsync(Worker);
        var second = await PersonAsync(Worker);
        var keeps = await PersonAsync(Reader);
        var loses = await PersonAsync(Reader);
        var approver = await PersonAsync(Approver);
        var today = await TodayAsync(worker);
        var incoming = await RegisterAsync(worker, Incoming(today, reply: true));
        var reply = await RegisterAsync(worker, Outgoing(today, responsible: second.Id, replyTo: incoming.Id));

        var done = (await ForwardAsync(worker, incoming.Id, loses, RoutingPurposes.Response)).Routings.Single();
        await OkAsync<RoutingVersionResponse>(HttpMethod.Post, $"/api/routings/{done.Id}/complete", loses,
            new CompleteRoutingRequest("Looks fine to me", (await RoutingAsync(done.Id)).Version));
        var open = (await ForwardAsync(worker, incoming.Id, loses)).Routings.Single();
        var staying = (await ForwardAsync(worker, incoming.Id, keeps)).Routings.Single();
        var facts = await Data.QueryAsync(db => db.KpiFacts.AsNoTracking().Where(f => f.SubjectId == done.Id).ToListAsync());
        facts.Should().NotBeEmpty();

        var item = await ItemAsync(worker, Confidentiality.Restricted, keeps.Id);
        await RefusedAsync("Correspondence.PeopleNeedItem", incoming, "link", worker, v => new LinkLetterRequest(item.Id, null, false, v));
        var linked = await OkAsync<LetterVersionResponse>(HttpMethod.Post, Url(incoming.Id, "link"), worker,
            new LinkLetterRequest(item.Id, null, true, await VersionAsync(incoming.Id)));
        linked.AddedToWorkItem.Should().ContainSingle(u => u.Id == second.Id);

        (await LetterAsync(incoming.Id)).WorkItemId.Should().Be(item.Id);
        (await LetterAsync(reply.Id)).WorkItemId.Should().Be(item.Id, "the replies move with the letter");
        foreach (var id in new[] { done.Id, open.Id, staying.Id })
            (await RoutingAsync(id)).WorkItemId.Should().Be(item.Id);
        (await Data.QueryAsync(db => db.RoutingSends.AsNoTracking().Where(s => s.SubjectId == incoming.Id).Select(s => s.WorkItemId).ToListAsync()))
            .Should().OnlyContain(w => w == item.Id);
        (await Data.QueryAsync(db => db.KpiFacts.AsNoTracking().Where(f => f.SubjectId == done.Id).Select(f => f.WorkItemId).ToListAsync()))
            .Should().OnlyContain(w => w == item.Id);
        var ended = await RoutingAsync(open.Id);
        (ended.Status, ended.CancelCause).Should().Be((RoutingStatuses.Cancelled, RoutingCancelCauses.AccessRemoved));
        (await RoutingAsync(staying.Id)).Status.Should().Be(RoutingStatuses.Received);
        (await PendingAsync(staying.Id)).Should().ContainSingle().Which.TitleEn.Should().NotContain("signed agreement", "the item is confidential");

        // the person without access no longer sees the letter's subject, only their own row
        (await SendAsync(HttpMethod.Get, $"/api/correspondence/{incoming.Reference}", loses)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await RefusedAsync("Correspondence.AlreadyLinked", incoming, "link", worker, v => new LinkLetterRequest(item.Id, null, true, v), HttpStatusCode.Conflict);
        await FileAsync(second, reply.Id);
        await RefusedAsync("Correspondence.ApproverInvalid", reply, "submit", second, v => new SubmitLetterRequest(approver.Id, v));
    }

    [Fact]
    public async Task Forwarding_a_letter_changes_neither_its_status_nor_its_responsible_person()
    {
        var worker = await PersonAsync(Worker);
        var colleague = await PersonAsync(Reader);
        var noLetters = await PersonAsync(P.WorkItems.Read);   // no inbox: nothing can be sent to them
        var today = await TodayAsync(worker);
        var letter = await RegisterAsync(worker, Incoming(today));
        var options = await OkAsync<RoutingOptions>(HttpMethod.Get, $"/api/routings/options?subjectKind=correspondence&subjectId={letter.Id}", worker);
        options.Purposes.Should().BeEquivalentTo([RoutingPurposes.Action, RoutingPurposes.Response, RoutingPurposes.Information]);
        var preview = await OkAsync<RoutingPreview>(HttpMethod.Post, "/api/routings/preview", worker,
            new PreviewRoutingRequest(RoutingSubjectKinds.Correspondence, letter.Id, RoutingPurposes.Action, [colleague.Id, noLetters.Id]));
        preview.WillBeAdded.Should().ContainSingle(u => u.Id == colleague.Id, "the forward gives them access, so the sender confirms it");
        await FailAsync("Routing.RecipientNoAccess", HttpMethod.Post, "/api/routings", worker, new SendRoutingRequest(RoutingSubjectKinds.Correspondence,
            letter.Id, RoutingPurposes.Action, [colleague.Id], null, null, null, null, false));
        preview.Refused.Should().ContainSingle(r => r.UserId == noLetters.Id);

        var action = (await ForwardAsync(worker, letter.Id, colleague)).Routings.Single();
        var info = (await ForwardAsync(worker, letter.Id, colleague, RoutingPurposes.Information)).Routings.Single();
        var row = (await OkAsync<PagedResult<InboxRow>>(HttpMethod.Get, $"/api/inbox?tab=pending&q={letter.Reference}", colleague)).Items
            .Should().ContainSingle().Subject;
        row.Subject.Link.Should().Be($"/correspondence/{letter.Reference}");
        var after = await DetailAsync(letter.Reference, worker);
        (after.Status, after.Responsible!.Id).Should().Be((CorrespondenceStatuses.Registered, worker.Id));
        (await OkAsync<PagedResult<RoutingHistoryRow>>(HttpMethod.Get, Url(letter.Id, "routings"), worker)).Items.Should().HaveCount(2);
        (await ActivityAsync(letter.Id)).Should().Contain(RoutingActivityKinds.Sent);

        // closing the letter ends the action, not the information copy
        await DoAsync(letter, "close", worker, v => new ReasonRequest("Nothing to do", v));
        (await RoutingAsync(action.Id)).Status.Should().Be(RoutingStatuses.Cancelled);
        (await RoutingAsync(info.Id)).Status.Should().Be(RoutingStatuses.Received);
        await FailAsync("Routing.SubjectNotOpen", HttpMethod.Post, "/api/routings", worker, new SendRoutingRequest(RoutingSubjectKinds.Correspondence,
            letter.Id, RoutingPurposes.Information, [colleague.Id], null, null, null, null, false));
    }

    [Fact]
    public async Task A_finished_work_item_leaves_its_letters_and_their_forwards_open()
    {
        var manager = await PersonAsync(Manager);
        var colleague = await PersonAsync(Reader);
        var item = await ItemAsync(manager);
        var letter = await RegisterAsync(manager, Incoming(await TodayAsync(manager), workItem: item.Id));
        var routing = (await ForwardAsync(manager, letter.Id, colleague)).Routings.Single();

        // C5: the item's own forwarding history stays about the item
        (await OkAsync<PagedResult<RoutingHistoryRow>>(HttpMethod.Get, $"/api/work-items/{item.Id}/routings?includeTasks=true", manager)).Items
            .Should().BeEmpty();
        (await OkAsync<List<LetterListItem>>(HttpMethod.Get, $"/api/work-items/{item.Id}/correspondence", colleague)).Should().ContainSingle(l => l.Id == letter.Id);

        var detail = await ItemDetailAsync(item.Reference, manager);
        var blocked = await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/close", manager, new CloseWorkItemRequest("Signed", null, null, detail.Version));
        (await blocked.Content.ReadAsStringAsync()).Should().Contain(letter.Reference);
        var closed = await OkAsync<CloseWorkItemResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/close", manager,
            new CloseWorkItemRequest("Signed", "The letter is handled later.", null, detail.Version));

        (await RoutingAsync(routing.Id)).Status.Should().Be(RoutingStatuses.Received, "C3: a letter's forwards end with the letter");
        (await DoAsync(letter, "start", manager, v => new { Version = v })).Status.Should().Be(CorrespondenceStatuses.InProgress);
        await ForwardAsync(manager, letter.Id, colleague, RoutingPurposes.Information);
        await FailAsync("Correspondence.WorkItemNotOpen", HttpMethod.Post, "/api/correspondence", manager,
            Incoming(await TodayAsync(manager), workItem: item.Id));

        // archive waits for open letters, then makes them read-only
        await FailAsync("WorkItem.ArchiveBlocked", HttpMethod.Post, $"/api/work-items/{item.Id}/archive", manager, new ReasonRequest("Finished work.", closed.Version));
        await DoAsync(letter, "close", manager, v => new ReasonRequest("Handled", v));
        await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/archive", manager,
            new ReasonRequest("Finished work.", (await ItemDetailAsync(item.Reference, manager)).Version));
        (await DetailAsync(letter.Reference, manager)).AllowedActions.Should().BeEmpty();
        await RefusedAsync("Correspondence.Archived", letter, "reopen", manager, v => new ReopenLetterRequest("Not possible", null, true, v), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Raising_the_level_brings_the_letter_people_along_and_keeps_them()
    {
        var owner = await PersonAsync(Worker);
        var responsible = await PersonAsync(Worker);
        var approver = await PersonAsync(Approver);
        var item = await ItemAsync(owner);
        var letter = await RegisterAsync(owner, Outgoing(await TodayAsync(owner), responsible.Id, item.Id));
        await FileAsync(responsible, letter.Id);
        await DoAsync(letter, "submit", responsible, v => new SubmitLetterRequest(approver.Id, v));
        (await PendingAsync(letter.Id)).Single().TitleEn.Should().NotContain("Our answer", "reminders show the reference only");

        await OkAsync<VersionResponse>(HttpMethod.Put, $"/api/work-items/{item.Id}/confidentiality", owner,
            new ChangeConfidentialityRequest(Confidentiality.Restricted, null, (await ItemDetailAsync(item.Reference, owner)).Version));
        (await DetailAsync(letter.Reference, approver)).Confidentiality.Should().Be(Confidentiality.Restricted);
        (await PendingAsync(letter.Id)).Single().TitleEn.Should().NotContain("Our answer");

        var removed = await SendAsync(HttpMethod.Put, $"/api/work-items/{item.Id}/people", owner,
            new SetPeopleRequest([], [], "No longer needed on this item.", false, (await ItemDetailAsync(item.Reference, owner)).Version));
        removed.IsSuccessStatusCode.Should().BeFalse();
        (await removed.Content.ReadAsStringAsync()).Should().Contain(letter.Reference);
    }

    [Fact]
    public async Task Follow_up_tasks_are_never_less_confidential_than_the_letter()
    {
        var worker = await PersonAsync(Worker);
        var reader = await PersonAsync(Reader);
        var today = await TodayAsync(worker);
        var type = await LookupAsync(LookupLists.TaskTypes);
        var secret = await ItemAsync(worker, Confidentiality.Restricted);
        var plain = await ItemAsync(worker);
        var letter = await RegisterAsync(worker, Incoming(today, workItem: secret.Id));

        await FailAsync("Correspondence.FollowUpNeedsItem", HttpMethod.Post, Url(letter.Id, "follow-up"), worker, new LetterFollowUpRequest(TypeId: type, WorkItemId: plain.Id));
        var made = await OkAsync<LetterFollowUpResponse>(HttpMethod.Post, Url(letter.Id, "follow-up"), worker, new LetterFollowUpRequest(TypeId: type));
        var task = await OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{made.TaskReference}", worker);
        task.WorkItem!.Id.Should().Be(secret.Id);
        task.SourceCorrespondence!.Reference.Should().Be(letter.Reference);
        (await DetailAsync(letter.Reference, worker)).FollowUps.Should().ContainSingle(f => f.Id == made.TaskId);

        var open = await RegisterAsync(worker, Incoming(today));
        await FailAsync("Correspondence.NotFound", HttpMethod.Post, Url(open.Id, "follow-up"), reader, new LetterFollowUpRequest(TypeId: type));
        await FailAsync("Correspondence.FollowUpNeedsItem", HttpMethod.Post, Url(open.Id, "follow-up"), worker, new LetterFollowUpRequest(TypeId: type));
        await OkAsync<LetterFollowUpResponse>(HttpMethod.Post, Url(open.Id, "follow-up"), worker, new LetterFollowUpRequest(TypeId: type, WorkItemId: secret.Id));

        // a letter registered on a task belongs to the task's work item
        var onTask = await RegisterAsync(worker, Incoming(today) with { TaskId = made.TaskId });
        (await DetailAsync(onTask.Reference, worker)).WorkItem!.Id.Should().Be(secret.Id);
        (await OkAsync<List<LetterListItem>>(HttpMethod.Get, $"/api/tasks/{made.TaskId}/correspondence", worker)).Should().ContainSingle(l => l.Id == onTask.Id);
    }

    [Fact]
    public async Task A_work_item_with_letters_cannot_be_deleted()
    {
        var manager = await PersonAsync(Manager);
        var item = await ItemAsync(manager);
        var letter = await RegisterAsync(manager, Incoming(await TodayAsync(manager), workItem: item.Id));
        var file = await FileAsync(manager, letter.Id);
        var key = await Data.QueryAsync(db => db.LetterAttachments.Where(a => a.Id == file.Id).Select(a => a.StorageKey).SingleAsync());
        await DoAsync(letter, "close", manager, v => new ReasonRequest("Handled", v));
        await OkAsync<CloseWorkItemResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/close", manager,
            new CloseWorkItemRequest("Signed", null, null, (await ItemDetailAsync(item.Reference, manager)).Version));
        await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/archive", manager,
            new ReasonRequest("Finished work.", (await ItemDetailAsync(item.Reference, manager)).Version));
        await Data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"UPDATE lawms.work_items SET archived_at_utc = now() - interval '400 days' WHERE id = {item.Id}"));

        var response = await SendAsync(HttpMethod.Delete, $"/api/work-items/{item.Id}", manager,
            new DeleteWorkItemRequest("No longer needed at all.", item.Reference, TestDataBuilder.Password));
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain("has_letters");
        (await Data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.EntityId == item.Id.ToString() && a.Action == Domain.Enums.AuditAction.DocumentDeleteRejected)))
            .Should().BeFalse("no document stopped it");
        (await Data.QueryAsync(db => db.Letters.AnyAsync(l => l.Id == letter.Id))).Should().BeTrue();
        File.Exists(Path.Combine(LawmsApiFactory.AttachmentsPath, key)).Should().BeTrue();
    }
}
