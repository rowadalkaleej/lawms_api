using System.Net;
using System.Net.Http.Json;
using Application.Abstractions.Notifications;
using Application.Abstractions.Pagination;
using Application.DTOs.Correspondence;
using Application.DTOs.Routings;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using Domain.Constants;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Correspondence;

/// <summary>Feature 10 phases 3 and 4 gate: register, list, handle, files, replies, approval, sending and reply dates.</summary>
[Collection(ApiCollection.Name)]
public sealed class CorrespondenceTests(LawmsApiFactory factory) : CorrespondenceTestBase(factory)
{
    // ── register, read, rights ──

    [Fact]
    public async Task Register_validates_the_letter_and_needs_the_create_right()
    {
        var worker = await PersonAsync(Worker);
        var reader = await PersonAsync(Reader);
        var nobody = await PersonAsync(P.WorkItems.Read);
        var today = await TodayAsync(worker);
        const string url = "/api/correspondence";

        (await SendAsync(HttpMethod.Get, url, nobody)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Post, url, reader, Incoming(today))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await FailAsync("Correspondence.DateInvalid", HttpMethod.Post, url, worker, Incoming(today.AddDays(1)));
        await FailAsync("Correspondence.DateInvalid", HttpMethod.Post, url, worker, Incoming(today, reply: true, due: today.AddDays(-1)));
        await FailAsync("Correspondence.DateInvalid", HttpMethod.Post, url, worker, Outgoing(today) with { ReplyRequired = true });
        await FailAsync("Validation.General", HttpMethod.Post, url, worker,
            Incoming(today) with { Type = CorrespondenceTypes.Internal, Direction = null });
        await FailAsync("Correspondence.LinkInvalid", HttpMethod.Post, url, worker, Incoming(today, workItem: Guid.NewGuid()));
        await FailAsync("Correspondence.ResponsibleInvalid", HttpMethod.Post, url, worker, Incoming(today, responsible: reader.Id));

        var letter = await RegisterAsync(worker, Incoming(today, reply: true));
        letter.Reference.Should().MatchRegex(@"^COR-\d{4}-\d{4,}$");
        // assigned only: the read permission alone shows nothing; a forward does, and it gives no right to act on the letter
        (await SendAsync(HttpMethod.Get, $"{url}/{letter.Reference}", reader)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await ForwardAsync(worker, letter.Id, reader, RoutingPurposes.Information);
        var detail = await DetailAsync(letter.Reference, reader);
        detail.Status.Should().Be(CorrespondenceStatuses.Registered);
        detail.Confidentiality.Should().Be(Confidentiality.Confidential, "every letter is at least confidential");
        detail.Responsible!.Id.Should().Be(worker.Id);
        detail.Reply.Required.Should().BeTrue();
        detail.Reply.DueDate.Should().BeAfter(today, "the default is five working days");
        detail.AllowedActions.Should().BeEmpty("read only reads");
        (await PendingAsync(letter.Id)).Should().BeEmpty("nothing is reminded before the reply date");
    }

    [Fact]
    public async Task Letters_registered_at_the_same_moment_get_different_numbers()
    {
        var worker = await PersonAsync(Worker);
        var today = await TodayAsync(worker);
        var letters = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => RegisterAsync(worker, Incoming(today))));
        letters.Select(l => l.Reference).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Handling_a_received_letter_follows_its_states_and_rights()
    {
        var worker = await PersonAsync(Worker);
        var other = await PersonAsync(Worker);
        var manager = await PersonAsync(Manager);
        var today = await TodayAsync(worker);
        var letter = await RegisterAsync(manager, Incoming(today, responsible: worker.Id, reply: true));

        await RefusedAsync("Correspondence.NotFound", letter, "start", other, v => new { Version = v }, HttpStatusCode.NotFound);
        await RefusedAsync("Correspondence.NotFound", letter, "start", await PersonAsync(Manager), v => new { Version = v }, HttpStatusCode.NotFound);
        await FailAsync("Correspondence.Concurrency", HttpMethod.Post, Url(letter.Id, "start"), worker, new { Version = 1u }, HttpStatusCode.Conflict);
        (await DoAsync(letter, "start", worker, v => new { Version = v })).Status.Should().Be(CorrespondenceStatuses.InProgress);
        await RefusedAsync("Correspondence.InvalidState", letter, "start", worker, v => new { Version = v }, HttpStatusCode.Conflict);

        var edited = await DoAsync(letter, "", worker, v => new UpdateLetterRequest("A clearer subject", "Supplier 2", null, today, null, v), HttpMethod.Put);
        edited.Subject.Should().Be("A clearer subject");
        await RefusedAsync("Correspondence.ReasonRequired", letter, "reply-deadline", worker,
            v => new ReplyDeadlineRequest(true, today.AddDays(20), null, v), method: HttpMethod.Put);
        (await DoAsync(letter, "reply-deadline", worker, v => new ReplyDeadlineRequest(true, today.AddDays(20), "They gave more time", v), HttpMethod.Put))
            .Reply.DueDate.Should().Be(today.AddDays(20));

        // CR6: closing without the reply needs a reason
        await RefusedAsync("Correspondence.ReasonRequired", letter, "close", worker, v => new ReasonRequest(null, v));
        var closed = await DoAsync(letter, "close", worker, v => new ReasonRequest("Answered by phone", v));
        closed.Status.Should().Be(CorrespondenceStatuses.Closed);
        await RefusedAsync("Correspondence.InvalidState", letter, "", worker, v => new UpdateLetterRequest("Too late now", "Supplier 2", null, today, null, v),
            method: HttpMethod.Put);
        await RefusedAsync("Correspondence.InvalidState", letter, "reopen", worker, v => new ReopenLetterRequest("More work came", null, true, v));
        await RefusedAsync("Correspondence.ReopenNeedsReplyChoice", letter, "reopen", manager, v => new ReopenLetterRequest("More work came", null, false, v));
        (await DoAsync(letter, "reopen", manager, v => new ReopenLetterRequest("More work came", today.AddDays(9), false, v))).Status.Should().Be(CorrespondenceStatuses.InProgress);

        // responsible person: managers only
        await RefusedAsync("Correspondence.InvalidState", letter, "responsible", worker, v => new ChangeResponsibleRequest(other.Id, "On leave", v),
            method: HttpMethod.Put);
        (await DoAsync(letter, "responsible", manager, v => new ChangeResponsibleRequest(other.Id, "On leave", v), HttpMethod.Put))
            .Responsible!.Id.Should().Be(other.Id);
        (await EventsAsync(NotificationTypes.CorrespondenceUnassigned, letter.Id)).Should().Be(1);
        (await SendAsync(HttpMethod.Get, $"/api/correspondence/{letter.Reference}", worker)).StatusCode.Should().Be(HttpStatusCode.NotFound, "the access moved too");

        // cancel and archive
        await RefusedAsync("Correspondence.ArchiveNotAllowed", letter, "archive", manager, v => new ReasonRequest("Clean up", v));
        (await DoAsync(letter, "cancel", other, v => new ReasonRequest("Registered twice", v))).Status.Should().Be(CorrespondenceStatuses.Cancelled);
        var archived = await DoAsync(letter, "archive", manager, v => new ReasonRequest("Clean up", v));
        archived.AllowedActions.Should().Equal(CorrespondenceActions.Unarchive);
        (await ListAsync(manager, $"q={letter.Reference}")).Items.Should().BeEmpty();
        (await ListAsync(manager, $"q={letter.Reference}&archived=true")).Items.Should().ContainSingle();
        (await DoAsync(letter, "unarchive", manager, v => new ReasonRequest("Needed again", v))).Archived.Should().BeNull();

        var history = await OkAsync<PagedResult<ActivityItem>>(HttpMethod.Get, Url(letter.Id, "activity"), manager);
        history.Items.Select(a => a.Kind).Should().Contain([CorrespondenceActivityKinds.Registered, CorrespondenceActivityKinds.DeadlineChanged,
            CorrespondenceActivityKinds.Closed, CorrespondenceActivityKinds.Reopened, CorrespondenceActivityKinds.Archived]);
    }

    [Fact]
    public async Task List_tabs_filters_and_counts_agree()
    {
        var worker = await PersonAsync(Worker);
        var today = await TodayAsync(worker);
        var tag = "Tag" + Guid.NewGuid().ToString("N")[..8];
        var waiting = await RegisterAsync(worker, Incoming(today, reply: true, subject: tag + " waiting"));
        var late = await RegisterAsync(worker, Incoming(today.AddDays(-9), reply: true, due: today.AddDays(-1), subject: tag + " late"));
        var manager = await PersonAsync(Manager);
        var draft = await RegisterAsync(manager, Outgoing(today, responsible: worker.Id, subject: tag + " draft"));

        (await ListAsync(worker, $"q={tag}&tab=all")).Items.Should().HaveCount(3);
        (await ListAsync(worker, $"q={tag}&tab=reply")).Items.Select(l => l.Id).Should().Equal(late.Id, waiting.Id);
        var overdue = (await ListAsync(worker, $"q={tag}&overdue=true")).Items.Should().ContainSingle().Subject;
        overdue.Id.Should().Be(late.Id);
        overdue.Overdue.Should().BeTrue();
        (await ListAsync(worker, $"q={tag}&type=outgoing&status=draft")).Items.Should().ContainSingle(l => l.Id == draft.Id);
        (await ListAsync(worker, $"q={tag}&from={today:yyyy-MM-dd}")).Items.Should().HaveCount(2);
        (await ListAsync(worker, "q=100%25_")).Items.Should().BeEmpty("wildcards in the search are plain text");
        (await OkAsync<LetterCounts>(HttpMethod.Get, "/api/correspondence/counts", worker)).Mine.Should().Be(3);
        (await SendAsync(HttpMethod.Get, "/api/correspondence?tab=unknown", worker)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // finished letters leave "mine", but asking for their status or for the archive still finds them there
        await DoAsync(draft, "cancel", worker, v => new ReasonRequest("Not needed", v));
        (await ListAsync(worker, $"q={tag}&tab=mine")).Items.Should().HaveCount(2);
        (await ListAsync(worker, $"q={tag}&tab=mine&status=cancelled")).Items.Should().ContainSingle(l => l.Id == draft.Id);
        await DoAsync(draft, "archive", manager, v => new ReasonRequest("Finished", v));
        (await ListAsync(worker, $"q={tag}&tab=mine&archived=true")).Items.Should().ContainSingle(l => l.Id == draft.Id);
        (await ListAsync(await PersonAsync(Manager), $"q={tag}&archived=true")).Items.Should().BeEmpty("another manager is not on it");
    }

    // ── files ──

    [Fact]
    public async Task Files_can_be_added_renamed_removed_and_restored_and_maintenance_keeps_them()
    {
        var worker = await PersonAsync(Worker);
        var reader = await PersonAsync(Reader);
        var letter = await RegisterAsync(worker, Incoming(await TodayAsync(worker)));
        var file = await FileAsync(worker, letter.Id);
        var url = Url(letter.Id, $"attachments/{file.Id}");

        (await SendAsync(HttpMethod.Get, url + "/content", reader)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await ForwardAsync(worker, letter.Id, reader, RoutingPurposes.Information);
        (await UploadAsync(reader, letter.Id, "x.pdf", TestFiles.Pdf())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Get, url + "/content", reader)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await OkAsync<AttachmentItem>(HttpMethod.Patch, url, worker, new RenameAttachmentRequest("signed", null))).Name.Should().StartWith("signed");
        (await SendAsync(HttpMethod.Delete, url, reader, new RemoveAttachmentRequest("Not mine"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Delete, url, worker, new RemoveAttachmentRequest("Wrong file"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SendAsync(HttpMethod.Get, url + "/content", worker)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await OkAsync<AttachmentItem>(HttpMethod.Post, url + "/restore", worker);

        // C10: the orphan cleanup knows letter files, the integrity check and the rescan reach them
        var key = await Data.QueryAsync(db => db.LetterAttachments.Where(a => a.Id == file.Id).Select(a => a.StorageKey).SingleAsync());
        var path = Path.Combine(LawmsApiFactory.AttachmentsPath, key);
        File.SetAttributes(path, FileAttributes.Normal);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-2));
        await Factory.RunAttachmentOrphanCleanupAsync();
        File.Exists(path).Should().BeTrue("the letter still uses the file");

        await Data.ExecuteAsync(db => db.LetterAttachments.Where(a => a.Id == file.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ScanStatus, "pending")));
        await using (var scope = Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<global::Infrastructure.WorkItems.AttachmentMaintenance>().RescanPendingAsync(default);
        (await Data.QueryAsync(db => db.LetterAttachments.Where(a => a.Id == file.Id).Select(a => a.ScanStatus).SingleAsync())).Should().Be("clean");

        await File.WriteAllTextAsync(path, "changed on disk");
        await using (var scope = Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<global::Infrastructure.WorkItems.AttachmentMaintenance>().CheckIntegrityAsync(100000, default);
        (await Data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.EntityName == "CorrespondenceAttachment" && a.EntityId == file.Id.ToString())))
            .Should().BeTrue("a changed letter file is reported");
        await Data.ExecuteAsync(db => db.LetterAttachments.Where(a => a.Id == file.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.PurgedAtUtc, DateTime.UtcNow).SetProperty(a => a.RemovedAtUtc, DateTime.UtcNow)
                .SetProperty(a => a.RemovedById, worker.Id)));
    }

    // ── BRD §8.5 ──

    [Fact]
    public async Task Incoming_letter_is_answered_by_an_approved_reply_that_was_sent()
    {
        var worker = await PersonAsync(Worker);
        var approver = await PersonAsync(Approver);
        var today = await TodayAsync(worker);

        // 1. received and overdue: one notice, one entry under "needs your action"
        var incoming = await RegisterAsync(worker, Incoming(today, reply: true));
        await FileAsync(worker, incoming.Id);
        await DoAsync(incoming, "start", worker, v => new { Version = v });
        await SetDatesAsync(incoming.Id, today.AddDays(-10), today.AddDays(-1));
        await RunJobAsync(j => j.OverdueAsync());
        (await PendingAsync(incoming.Id)).Should().ContainSingle(p => p.Kind == CorrespondencePendingKinds.Overdue && p.AssigneeUserId == worker.Id);

        // 2. the reply: approval by someone else
        var reply = await RegisterAsync(worker, Outgoing(today, replyTo: incoming.Id));
        await RefusedAsync("Correspondence.FileRequired", reply, "submit", worker, v => new SubmitLetterRequest(approver.Id, v));
        await FileAsync(worker, reply.Id);
        await RefusedAsync("Correspondence.ApprovalRequired", reply, "sent", worker, v => new MarkSentRequest(null, true, v));
        var submitted = await DoAsync(reply, "submit", worker, v => new SubmitLetterRequest(approver.Id, v));
        submitted.Status.Should().Be(CorrespondenceStatuses.InApproval);
        (await PendingAsync(reply.Id)).Should().ContainSingle(p => p.Kind == CorrespondencePendingKinds.Approval && p.AssigneeUserId == approver.Id);
        (await OkAsync<InboxCounts>(HttpMethod.Get, "/api/inbox/counts", approver)).ReviewsApprovals.Should().Be(1);

        // 3. returned with a note, corrected, approved
        await RefusedAsync("Correspondence.NoteRequired", reply, "decide", approver, v => new LetterDecisionRequest(CorrespondenceDecisions.Return, null, v));
        await DoAsync(reply, "decide", approver, v => new LetterDecisionRequest(CorrespondenceDecisions.Return, "Add the date", v), readBy: worker);
        var returned = await DetailAsync(reply.Reference, worker);
        returned.Status.Should().Be(CorrespondenceStatuses.Draft);
        returned.Approval.LastNote.Should().Be("Add the date");
        (await PendingAsync(reply.Id)).Should().ContainSingle(p => p.Kind == CorrespondencePendingKinds.Revise && p.AssigneeUserId == worker.Id);
        await DoAsync(reply, "submit", worker, v => new SubmitLetterRequest(approver.Id, v));
        await DoAsync(reply, "decide", approver, v => new LetterDecisionRequest(CorrespondenceDecisions.Approve, null, v));
        (await PendingAsync(reply.Id)).Should().BeEmpty();
        (await DetailAsync(incoming.Reference, worker)).Status.Should().Be(CorrespondenceStatuses.InProgress, "an approved reply has not gone out");

        // 4. sent: the original is answered and its reminder is done
        await RefusedAsync("Correspondence.DateInvalid", reply, "sent", worker, v => new MarkSentRequest(today.AddDays(1), true, v));
        await RefusedAsync("Correspondence.DateInvalid", reply, "sent", worker, v => new MarkSentRequest(today.AddDays(-1), true, v));
        (await DoAsync(reply, "sent", worker, v => new MarkSentRequest(null, true, v))).SentOn.Should().Be(today);
        var answered = await DetailAsync(incoming.Reference, worker);
        answered.Status.Should().Be(CorrespondenceStatuses.Responded);
        answered.Reply.AnsweredAtUtc.Should().NotBeNull();
        answered.Replies.Should().ContainSingle(r => r.Reference == reply.Reference);
        (await PendingAsync(incoming.Id)).Should().BeEmpty();

        // 5. closed without a reason, because the reply went out
        (await DoAsync(incoming, "close", worker, v => new ReasonRequest(null, v))).Status.Should().Be(CorrespondenceStatuses.Closed);
        (await ActivityAsync(incoming.Id)).Should().Equal(CorrespondenceActivityKinds.Registered, CorrespondenceActivityKinds.AttachmentAdded,
            CorrespondenceActivityKinds.Started, CorrespondenceActivityKinds.Replied, CorrespondenceActivityKinds.Answered, CorrespondenceActivityKinds.Closed);
    }

    [Fact]
    public async Task An_interim_reply_changes_nothing_on_the_original()
    {
        var worker = await PersonAsync(Worker);
        var approver = await PersonAsync(Approver);
        var today = await TodayAsync(worker);
        var incoming = await RegisterAsync(worker, Incoming(today, reply: true));
        var before = await LetterAsync(incoming.Id);
        var interim = await ApprovedAsync(worker, approver, Outgoing(today, replyTo: incoming.Id));
        await DoAsync(interim, "sent", worker, v => new MarkSentRequest(null, false, v));
        var after = await LetterAsync(incoming.Id);
        (after.Status, after.AnsweredAtUtc, after.Version).Should().Be((before.Status, null, before.Version));
        (await EventsAsync(NotificationTypes.CorrespondenceAnswered, incoming.Id)).Should().Be(0);

        // the final answer comes later, from a second reply
        var final = await ApprovedAsync(worker, approver, Outgoing(today, replyTo: incoming.Id));
        await DoAsync(final, "sent", worker, v => new MarkSentRequest(null, true, v));
        (await LetterAsync(incoming.Id)).Status.Should().Be(CorrespondenceStatuses.Responded);
    }

    [Fact]
    public async Task Replies_fit_their_original()
    {
        var worker = await PersonAsync(Worker);
        var other = await PersonAsync(Worker);
        var today = await TodayAsync(worker);
        var incoming = await RegisterAsync(worker, Incoming(today, reply: true));
        const string url = "/api/correspondence";
        await FailAsync("Correspondence.ReplyInvalid", HttpMethod.Post, url, worker, Incoming(today) with { ReplyToId = incoming.Id });
        await FailAsync("Correspondence.ReplyInvalid", HttpMethod.Post, url, other, Outgoing(today, replyTo: incoming.Id));
        await ForwardAsync(worker, incoming.Id, other, RoutingPurposes.Information);
        await FailAsync("Correspondence.NotAllowed", HttpMethod.Post, url, other, Outgoing(today, replyTo: incoming.Id), HttpStatusCode.Forbidden);
        var item = await ItemAsync(worker);
        await FailAsync("Correspondence.LinkInvalid", HttpMethod.Post, url, worker, Outgoing(today, workItem: item.Id, replyTo: incoming.Id));

        var linked = await RegisterAsync(worker, Incoming(today, workItem: item.Id));
        var reply = await RegisterAsync(worker, Outgoing(today, replyTo: linked.Id));
        (await DetailAsync(reply.Reference, worker)).WorkItem!.Id.Should().Be(item.Id, "a reply is on the work item of its original");

        await DoAsync(incoming, "cancel", worker, v => new ReasonRequest("Registered twice", v));
        await FailAsync("Correspondence.ReplyInvalid", HttpMethod.Post, url, worker, Outgoing(today, replyTo: incoming.Id));
    }

    [Fact]
    public async Task The_answer_to_a_letter_we_sent_is_registered_by_the_responsible_person_or_a_manager_on_it()
    {
        var worker = await PersonAsync(Worker);
        var other = await PersonAsync(Worker);
        var manager = await PersonAsync(Manager);
        var approver = await PersonAsync(Approver);
        var today = await TodayAsync(worker);
        var sent = await RegisterAsync(worker, new RegisterLetterRequest(CorrespondenceTypes.Internal, CorrespondenceDirections.Sent, "Question to finance",
            "Finance", null, today, null, null, null));
        await FileAsync(worker, sent.Id);
        (await DetailAsync(sent.Reference, worker)).AllowedActions.Should().NotContain(CorrespondenceActions.Reply, "it has not gone out");
        await DoAsync(sent, "submit", worker, v => new SubmitLetterRequest(approver.Id, v));
        await DoAsync(sent, "decide", approver, v => new LetterDecisionRequest(CorrespondenceDecisions.Approve, null, v));
        await DoAsync(sent, "sent", worker, v => new MarkSentRequest(null, null, v));
        await ForwardAsync(worker, sent.Id, other, RoutingPurposes.Information);
        await ForwardAsync(worker, sent.Id, manager, RoutingPurposes.Information);

        (await DetailAsync(sent.Reference, worker)).AllowedActions.Should().Contain(CorrespondenceActions.Reply);
        (await DetailAsync(sent.Reference, other)).AllowedActions.Should().NotContain(CorrespondenceActions.Reply, "seeing it is not enough");
        (await DetailAsync(sent.Reference, approver)).AllowedActions.Should().NotContain(CorrespondenceActions.Reply);
        var answer = await RegisterAsync(manager, new RegisterLetterRequest(CorrespondenceTypes.Internal, CorrespondenceDirections.Received, "Answer from finance",
            "Finance", null, today, null, worker.Id, null, ReplyToId: sent.Id));
        var after = await DetailAsync(sent.Reference, worker);
        after.Status.Should().Be(CorrespondenceStatuses.Sent);
        after.Replies.Should().ContainSingle(r => r.Id == answer.Id);
    }

    [Fact]
    public async Task A_reopened_letter_waits_for_a_reply_again_when_it_gets_a_new_date()
    {
        var manager = await PersonAsync(Manager);
        var approver = await PersonAsync(Approver);
        var today = await TodayAsync(manager);
        var letter = await RegisterAsync(manager, new RegisterLetterRequest(CorrespondenceTypes.Internal, CorrespondenceDirections.Received,
            "Second question", "Finance", null, today, null, null, null, ReplyRequired: true, ReplyDueDate: today.AddDays(3)));
        var reply = await RegisterAsync(manager, new RegisterLetterRequest(CorrespondenceTypes.Internal, CorrespondenceDirections.Sent, "First answer", "Finance",
            null, today, null, null, null, ReplyToId: letter.Id));
        await FileAsync(manager, reply.Id);
        await DoAsync(reply, "submit", manager, v => new SubmitLetterRequest(approver.Id, v));
        await DoAsync(reply, "decide", approver, v => new LetterDecisionRequest(CorrespondenceDecisions.Approve, null, v));
        await DoAsync(reply, "sent", manager, v => new MarkSentRequest(null, true, v));
        await DoAsync(letter, "close", manager, v => new ReasonRequest(null, v));
        var reopened = await DoAsync(letter, "reopen", manager, v => new ReopenLetterRequest("They called about it", null, true, v));
        reopened.Reply.Required.Should().BeFalse();
        (await ListAsync(manager, "tab=reply&q=" + letter.Reference)).Items.Should().BeEmpty();

        await DoAsync(letter, "close", manager, v => new ReasonRequest(null, v));
        var again = await DoAsync(letter, "reopen", manager, v => new ReopenLetterRequest("They asked again", today.AddDays(6), false, v));
        again.Reply.Required.Should().BeTrue();
        again.Reply.AnsweredAtUtc.Should().BeNull();
        (await ListAsync(manager, "tab=reply&q=" + letter.Reference)).Items.Should().ContainSingle();
        await RefusedAsync("Correspondence.ReasonRequired", letter, "close", manager, v => new ReasonRequest(null, v));
    }

    [Fact]
    public async Task The_return_note_shows_only_until_the_letter_is_submitted_again()
    {
        var worker = await PersonAsync(Worker);
        var approver = await PersonAsync(Approver);
        var letter = await RegisterAsync(worker, Outgoing(await TodayAsync(worker)));
        await FileAsync(worker, letter.Id);
        await DoAsync(letter, "submit", worker, v => new SubmitLetterRequest(approver.Id, v));
        await DoAsync(letter, "decide", approver, v => new LetterDecisionRequest(CorrespondenceDecisions.Return, "Add the date", v), readBy: worker);
        (await DetailAsync(letter.Reference, worker)).Approval.LastNote.Should().Be("Add the date");
        await DoAsync(letter, "submit", worker, v => new SubmitLetterRequest(approver.Id, v));
        (await DoAsync(letter, "recall", worker, v => new { Version = v })).Approval.LastNote.Should().BeNull("the letter was taken back, not returned");
    }

    // ── approval ──

    [Fact]
    public async Task Nobody_approves_their_own_letter()
    {
        var creator = await PersonAsync([.. Worker, P.Approvals.Perform]);
        var responsible = await PersonAsync([.. Worker, P.Approvals.Perform]);
        var manager = await PersonAsync(Manager);
        var reader = await PersonAsync(Reader);
        var approver = await PersonAsync(Approver);
        var today = await TodayAsync(creator);
        var letter = await RegisterAsync(creator, Outgoing(today, responsible: responsible.Id));
        await FileAsync(responsible, letter.Id);
        await ForwardAsync(responsible, letter.Id, manager, RoutingPurposes.Information);

        foreach (var self in new[] { creator, responsible, manager })
            await RefusedAsync("Correspondence.SelfDecision", letter, "submit", manager, v => new SubmitLetterRequest(self.Id, v));
        await RefusedAsync("Correspondence.ApproverInvalid", letter, "submit", responsible, v => new SubmitLetterRequest(reader.Id, v));
        var options = await OkAsync<List<PersonOption>>(HttpMethod.Get, Url(letter.Id, "approvers"), responsible);
        options.Select(o => o.User.Id).Should().Contain(approver.Id).And.NotContain([creator.Id, responsible.Id, reader.Id]);

        await DoAsync(letter, "submit", responsible, v => new SubmitLetterRequest(approver.Id, v));
        await RefusedAsync("Correspondence.SelfDecision", letter, "decide", creator, v => new LetterDecisionRequest(CorrespondenceDecisions.Approve, null, v));
        await RefusedAsync("Correspondence.NotAllowed", letter, "decide", manager, v => new LetterDecisionRequest(CorrespondenceDecisions.Approve, null, v));
        // the letter can't be given to the person who is approving it
        await RefusedAsync("Correspondence.ResponsibleInvalid", letter, "responsible", manager,
            v => new ChangeResponsibleRequest(approver.Id, "On leave", v), method: HttpMethod.Put);
    }

    [Fact]
    public async Task Submitting_locks_the_letter_and_its_files_until_it_is_taken_back()
    {
        var worker = await PersonAsync(Worker);
        var approver = await PersonAsync(Approver);
        var today = await TodayAsync(worker);
        var letter = await RegisterAsync(worker, Outgoing(today));
        var file = await FileAsync(worker, letter.Id);
        var fileUrl = Url(letter.Id, $"attachments/{file.Id}");
        await DoAsync(letter, "submit", worker, v => new SubmitLetterRequest(approver.Id, v));

        async Task LockedAsync()
        {
            await RefusedAsync("Correspondence.InvalidState", letter, "", worker,
                v => new UpdateLetterRequest("Changed text", "Supplier 1", null, today, null, v), method: HttpMethod.Put);
            (await UploadAsync(worker, letter.Id, "late.pdf", TestFiles.Pdf())).IsSuccessStatusCode.Should().BeFalse();
            (await SendAsync(HttpMethod.Delete, fileUrl, worker, new RemoveAttachmentRequest("Swap it"))).IsSuccessStatusCode.Should().BeFalse();
            (await SendAsync(HttpMethod.Patch, fileUrl, worker, new RenameAttachmentRequest("other", null))).IsSuccessStatusCode.Should().BeFalse();
        }

        await LockedAsync();
        await DoAsync(letter, "decide", approver, v => new LetterDecisionRequest(CorrespondenceDecisions.Approve, null, v));
        await LockedAsync();

        // taken back after the approval: the approval is gone
        var back = await DoAsync(letter, "recall", worker, v => new { Version = v });
        back.Status.Should().Be(CorrespondenceStatuses.Draft);
        back.Approval.ApprovedAtUtc.Should().BeNull();
        await RefusedAsync("Correspondence.ApprovalRequired", letter, "sent", worker, v => new MarkSentRequest(null, null, v));
        await DoAsync(letter, "submit", worker, v => new SubmitLetterRequest(approver.Id, v));
        await DoAsync(letter, "decide", approver, v => new LetterDecisionRequest(CorrespondenceDecisions.Approve, null, v));
        await DoAsync(letter, "sent", worker, v => new MarkSentRequest(null, null, v));

        // CR12: after sending, add only
        await UploadAsync(worker, letter.Id, "proof.pdf", [.. TestFiles.Pdf(), (byte)'\n']);
        (await OkAsync<AttachmentList>(HttpMethod.Get, Url(letter.Id, "attachments"), worker)).Items.Should().HaveCount(2);
        (await SendAsync(HttpMethod.Delete, fileUrl, worker, new RemoveAttachmentRequest("Swap it"))).IsSuccessStatusCode.Should().BeFalse();
    }

    /// <summary>An upload that races the submit either lands before it or is refused: never a file nobody approved.</summary>
    [Fact]
    public async Task No_file_slips_in_after_the_submit()
    {
        var worker = await PersonAsync(Worker);
        var approver = await PersonAsync(Approver);
        var today = await TodayAsync(worker);
        for (var round = 0; round < 5; round++)
        {
            var letter = await RegisterAsync(worker, Outgoing(today));
            await FileAsync(worker, letter.Id);
            var version = await VersionAsync(letter.Id);
            var uploads = Enumerable.Range(0, 4).Select(i => UploadAsync(worker, letter.Id, $"r{i}.pdf", [.. TestFiles.Pdf(), (byte)i])).ToList();
            var submit = SendAsync(HttpMethod.Post, Url(letter.Id, "submit"), worker, new SubmitLetterRequest(approver.Id, version));
            var responses = await Task.WhenAll(uploads);
            if (!(await submit).IsSuccessStatusCode) continue;
            var files = await Data.QueryAsync(db => db.LetterAttachments.Where(a => a.LetterId == letter.Id).Select(a => a.Id).ToListAsync());
            var accepted = 0;
            foreach (var u in responses.Where(u => u.IsSuccessStatusCode))
                accepted += (await u.Content.ReadFromJsonAsync<UploadResult>(AuthApi.Json))!.Accepted.Count;
            files.Should().HaveCount(1 + accepted, "refused uploads leave nothing behind");
            var kinds = await ActivityAsync(letter.Id);
            kinds.Skip(kinds.IndexOf(CorrespondenceActivityKinds.Submitted)).Should().NotContain(CorrespondenceActivityKinds.AttachmentAdded);
            (await UploadAsync(worker, letter.Id, "after.pdf", [.. TestFiles.Pdf(), 99])).IsSuccessStatusCode.Should().BeFalse();
        }
    }

    [Fact]
    public async Task Only_one_of_two_decisions_at_the_same_moment_counts()
    {
        var worker = await PersonAsync(Worker);
        var approver = await PersonAsync(Approver);
        var letter = await RegisterAsync(worker, Outgoing(await TodayAsync(worker)));
        await FileAsync(worker, letter.Id);
        await DoAsync(letter, "submit", worker, v => new SubmitLetterRequest(approver.Id, v));
        var version = await VersionAsync(letter.Id);
        var results = await Task.WhenAll(
            SendAsync(HttpMethod.Post, Url(letter.Id, "decide"), approver, new LetterDecisionRequest(CorrespondenceDecisions.Approve, null, version)),
            SendAsync(HttpMethod.Post, Url(letter.Id, "recall"), worker, new { Version = version }));
        results.Count(r => r.IsSuccessStatusCode).Should().Be(1);
        results.Single(r => !r.IsSuccessStatusCode).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Internal_letters_we_send_need_approval_too()
    {
        var worker = await PersonAsync(Worker);
        var approver = await PersonAsync(Approver);
        var today = await TodayAsync(worker);
        var memo = await RegisterAsync(worker, new RegisterLetterRequest(CorrespondenceTypes.Internal, CorrespondenceDirections.Sent, "Holiday schedule",
            "All employees", null, today, null));
        await FileAsync(worker, memo.Id);
        await RefusedAsync("Correspondence.ApprovalRequired", memo, "sent", worker, v => new MarkSentRequest(null, null, v));
        await DoAsync(memo, "submit", worker, v => new SubmitLetterRequest(approver.Id, v));
        await DoAsync(memo, "decide", approver, v => new LetterDecisionRequest(CorrespondenceDecisions.Approve, null, v));
        (await DoAsync(memo, "sent", worker, v => new MarkSentRequest(null, null, v))).Status.Should().Be(CorrespondenceStatuses.Sent);
    }

    // ── reply dates ──

    [Fact]
    public async Task Reply_date_notices_go_out_once_and_the_reminder_opens_only_when_late()
    {
        var worker = await PersonAsync(Worker);
        var manager = await PersonAsync(Manager);
        var today = await TodayAsync(worker);
        var letter = await RegisterAsync(manager, Incoming(today, responsible: worker.Id, reply: true, due: today));

        await RunJobAsync(j => j.DueSoonAsync());
        await RunJobAsync(j => j.DueSoonAsync());
        await RunJobAsync(j => j.OverdueAsync());
        (await EventsAsync(NotificationTypes.CorrespondenceDueSoon, letter.Id)).Should().Be(1);
        (await EventsAsync(NotificationTypes.CorrespondenceOverdue, letter.Id)).Should().Be(0);
        (await PendingAsync(letter.Id)).Should().BeEmpty("a letter due today is not late");

        await SetDatesAsync(letter.Id, today.AddDays(-8), today.AddDays(-2));
        await Task.WhenAll(RunJobAsync(j => j.OverdueAsync()), RunJobAsync(j => j.OverdueAsync()));
        (await EventsAsync(NotificationTypes.CorrespondenceOverdue, letter.Id)).Should().Be(1);
        (await PendingAsync(letter.Id)).Should().ContainSingle(p => p.Kind == CorrespondencePendingKinds.Overdue);

        // the reminder follows the responsible person, ends with a later date, and comes back when the old date does
        var next = await PersonAsync(Worker);
        await DoAsync(letter, "responsible", manager, v => new ChangeResponsibleRequest(next.Id, "On leave", v), HttpMethod.Put);
        (await PendingAsync(letter.Id)).Should().ContainSingle(p => p.AssigneeUserId == next.Id);
        await DoAsync(letter, "reply-deadline", next, v => new ReplyDeadlineRequest(true, today.AddDays(30), "More time", v), HttpMethod.Put);
        (await PendingAsync(letter.Id)).Should().BeEmpty();
        await DoAsync(letter, "reply-deadline", next, v => new ReplyDeadlineRequest(true, today.AddDays(-2), "Back again", v), HttpMethod.Put);
        await RunJobAsync(j => j.OverdueAsync());
        (await EventsAsync(NotificationTypes.CorrespondenceOverdue, letter.Id)).Should().Be(1, "this date was already announced");
        (await PendingAsync(letter.Id)).Should().ContainSingle();
        await DoAsync(letter, "close", next, v => new ReasonRequest("Answered by phone", v));
        (await PendingAsync(letter.Id)).Should().BeEmpty();
    }

    // ── the database refuses what the rules refuse ──

    [Theory]
    [InlineData("status = 'draft'", "ck_correspondence_status")]
    [InlineData("type = 'outgoing'", "ck_correspondence_type_direction")]
    [InlineData("reply_required = true", "ck_correspondence_reply")]
    [InlineData("reply_to_id = id", "ck_correspondence_self")]
    [InlineData("sent_on = letter_date", "ck_correspondence_sent")]
    [InlineData("type = 'outgoing', direction = 'sent', status = 'approved'", "ck_correspondence_outgoing_approved")]
    [InlineData("type = 'outgoing', direction = 'sent', status = 'in_approval'", "ck_correspondence_approver")]
    [InlineData("type = 'outgoing', direction = 'sent', status = 'in_approval', submitted_by_id = responsible_id, approver_id = responsible_id",
        "ck_correspondence_not_self_approved")]
    public async Task Database_refuses_impossible_letters(string change, string constraint)
    {
        var worker = await PersonAsync(Worker);
        var letter = await RegisterAsync(worker, Incoming(await TodayAsync(worker)));
#pragma warning disable EF1002 // the changes are the constants above
        var act = () => Data.ExecuteAsync(db => db.Database.ExecuteSqlRawAsync($"UPDATE lawms.correspondence SET {change} WHERE id = '{letter.Id}'"));
#pragma warning restore EF1002
        (await act.Should().ThrowAsync<Npgsql.PostgresException>()).Which.ConstraintName.Should().Be(constraint);
    }
}
