using System.Net;
using Application.Abstractions.Pagination;
using Application.DTOs.Correspondence;
using Application.DTOs.Documents;
using Application.DTOs.Reports;
using Application.DTOs.Routings;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Documents;

/// <summary>
/// Feature 11 phase 5: sending documents (03-design §10, C7, C8), what ends a send (LK6, §9), documents that follow their letter (C5),
/// handovers (C12) and <c>add_document</c> on the records (C10).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DocumentRoutingTests(LawmsApiFactory factory) : DocumentTestBase(factory)
{
    private static SendRoutingRequest Send(Guid document, string purpose, bool add, params Person[] to) =>
        new(RoutingSubjectKinds.Document, document, purpose, [.. to.Select(p => p.Id)], "Please read this.", null, null, null, add);

    private Task<SendRoutingResponse> SendDocAsync(Person from, Doc doc, bool add, params Person[] to) =>
        OkAsync<SendRoutingResponse>(HttpMethod.Post, "/api/routings", from, Send(doc.Id, RoutingPurposes.Information, add, to));

    /// <summary>Sends to one person and returns the id of the routing.</summary>
    private async Task<Guid> SendOneAsync(Person from, Doc doc, Person to, bool add = false) =>
        (await SendDocAsync(from, doc, add, to)).Routings.Single().Id;

    private Task<PagedResult<InboxRow>> InboxAsync(Person who, string query = "tab=information") =>
        OkAsync<PagedResult<InboxRow>>(HttpMethod.Get, "/api/inbox?" + query, who);

    private Task<PagedResult<SentRow>> SentAsync(Person who, string query = "") => OkAsync<PagedResult<SentRow>>(HttpMethod.Get, "/api/inbox/sent?" + query, who);

    private Task<InboxCounts> CountsAsync(Person who) => OkAsync<InboxCounts>(HttpMethod.Get, "/api/inbox/counts", who);

    private async Task EndedAsync(Guid routing, string cause)
    {
        var r = await RoutingAsync(routing);
        (r.Status, r.CancelCause).Should().Be((RoutingStatuses.Cancelled, cause));
    }

    private async Task OpenAsync(Guid routing, string because = "") => (await RoutingAsync(routing)).Status.Should().Be(RoutingStatuses.Received, because);

    private Task<List<Guid>> NamedAsync(Guid document) =>
        Data.QueryAsync(db => db.DocumentPeople.Where(p => p.DocumentId == document).Select(p => p.UserId).ToListAsync());

    private Task<List<Guid>> OnItemAsync(Guid item) => Data.QueryAsync(db => db.WorkItemPeople.Where(p => p.WorkItemId == item).Select(p => p.UserId).ToListAsync());

    private Task<uint> ItemVersionAsync(Guid id) => Data.QueryAsync(db => db.WorkItems.Where(w => w.Id == id).Select(w => w.Version).SingleAsync());

    private Task<uint> ReportVersionAsync(Guid id) => Data.QueryAsync(db => db.Reports.Where(r => r.Id == id).Select(r => r.Version).SingleAsync());

    private async Task RaiseItemAsync(Guid id, Person owner) => await OkAsync<VersionResponse>(HttpMethod.Put, $"/api/work-items/{id}/confidentiality", owner,
        new ChangeConfidentialityRequest(Restricted, null, await ItemVersionAsync(id), OnlyMe: true));

    /// <summary>The titles and texts of every notice and email about these sends and documents.</summary>
    private async Task<string> TextsAsync(params Guid[] subjects)
    {
        foreach (var id in subjects) await NoticesAsync(id);
        var ids = subjects.Select(s => s.ToString()).ToList();
        return await Data.QueryAsync(async db =>
        {
            var events = (await db.NotificationEvents.AsNoTracking().Select(e => new { e.Id, e.Payload }).ToListAsync()).Where(e => ids.Any(e.Payload.Contains)).ToList();
            var eventIds = events.Select(e => (Guid?)e.Id).ToList();
            var notices = await db.Notifications.AsNoTracking().Where(n => ids.Contains(n.SubjectId!)).Select(n => n.Title + " " + n.Body).ToListAsync();
            var mails = await db.EmailDeliveries.AsNoTracking().Where(m => eventIds.Contains(m.EventId)).Select(m => m.Subject + " " + (m.HtmlBody ?? "")).ToListAsync();
            notices.Should().NotBeEmpty();
            mails.Should().NotBeEmpty();
            return string.Join("\n", [.. events.Select(e => e.Payload), .. notices, .. mails]);
        });
    }

    // ── sending (03-design §10) ──

    [Fact]
    public async Task An_internal_document_is_sent_for_information_and_marked_as_read()
    {
        var owner = await PersonAsync(Employee);
        var reader = await PersonAsync(Everyone);
        var item = await WorkItemAsync(owner);
        var doc = await AddAsync(owner, Draft(await CategoryAsync(), "Zqinternal lease", link: ("work_item", item.Id)));

        var options = await OkAsync<RoutingOptions>(HttpMethod.Get, $"/api/routings/options?subjectKind=document&subjectId={doc.Id}", owner);
        options.Purposes.Should().Equal(RoutingPurposes.Information);
        var preview = await OkAsync<RoutingPreview>(HttpMethod.Post, "/api/routings/preview", owner,
            new PreviewRoutingRequest(RoutingSubjectKinds.Document, doc.Id, RoutingPurposes.Information, [reader.Id]));
        preview.Ok.Should().ContainSingle(u => u.Id == reader.Id);
        var id = await SendOneAsync(owner, doc, reader);

        await AddVersionAsync(owner, doc.Id, 1);
        var row = (await InboxAsync(reader, "tab=information&kind=document&q=zqinternal")).Items.Should().ContainSingle().Subject;
        (row.Id, row.Subject.Kind, row.Subject.Title, row.Subject.Confidentiality).Should().Be((id, "document", "Zqinternal lease", Internal));
        row.Subject.Link.Should().Be($"/documents/{doc.Reference}", "the row opens the document, whatever its current version is by then");
        (await CountsAsync(reader)).Information.Should().Be(1);
        (await SentAsync(owner, $"kind=document&q={doc.Reference}")).Items.Should().ContainSingle(s => s.Subject.Id == doc.Id && s.OpenCount == 1);
        (await TextsAsync(id)).Should().Contain("Zqinternal lease");

        await OkAsync<RoutingVersionResponse>(HttpMethod.Post, $"/api/routings/{id}/mark-read", reader, new { version = (await RoutingAsync(id)).Version });
        (await SentAsync(owner, $"kind=document&q={doc.Reference}")).Items.Single().CompletedCount.Should().Be(1, "the sender sees who read it");
        var history = await OkAsync<PagedResult<RoutingHistoryRow>>(HttpMethod.Get, DocUrl(doc.Id, "routings"), reader);
        history.Items.Should().ContainSingle(r => r.Id == id && r.To!.Id == reader.Id && r.Status == RoutingStatuses.Completed);

        (await DocActivityAsync(doc.Id)).Should().Contain(DocumentActivityKinds.Sent);
        (await Data.QueryAsync(db => db.WorkItemActivities.AnyAsync(a => a.WorkItemId == item.Id && a.Kind.StartsWith("routing")))).Should().BeFalse();
        (await OnItemAsync(item.Id)).Should().Equal(owner.Id);
    }

    [Theory]
    [InlineData(RoutingPurposes.Action)]
    [InlineData(RoutingPurposes.Response)]
    [InlineData(RoutingPurposes.Coordination)]
    [InlineData(RoutingPurposes.Delegation)]
    [InlineData(RoutingPurposes.Transfer)]
    public async Task A_document_is_sent_for_information_only_also_when_it_is_passed_on(string purpose)
    {
        var manager = await DepartmentManagerAsync();
        var reader = await PersonAsync(Everyone);
        var third = await PersonAsync(Everyone);
        var item = await WorkItemAsync(manager);
        var doc = await AddAsync(manager, ("work_item", item.Id));

        await FailAsync("Routing.NotAllowed", HttpMethod.Post, "/api/routings", manager, Send(doc.Id, purpose, true, reader), HttpStatusCode.Forbidden);
        var id = await SendOneAsync(manager, doc, reader);
        ForwardRoutingRequest Forward(string p) => new(p, [third.Id], "See this too.", null, null, null, true);
        var refused = await SendAsync(HttpMethod.Post, $"/api/routings/{id}/forward", reader, Forward(purpose));
        refused.IsSuccessStatusCode.Should().BeFalse();
        (await Data.QueryAsync(db => db.Routings.CountAsync(r => r.SubjectId == doc.Id))).Should().Be(1);
        await OkAsync<SendRoutingResponse>(HttpMethod.Post, $"/api/routings/{id}/forward", reader, Forward(RoutingPurposes.Information));
        (await InboxAsync(third)).Items.Should().ContainSingle(r => r.Subject.Id == doc.Id && r.HasParent);
    }

    [Fact]
    public async Task Whoever_may_change_the_people_adds_the_recipient_to_the_document_and_to_nothing_else()
    {
        var owner = await PersonAsync(Employee);
        var member = await PersonAsync(Everyone);
        var recipient = await PersonAsync(P.Inbox.Read);   // no module permission at all: being named is enough
        var item = await WorkItemAsync(owner, Restricted, members: [member.Id]);
        var doc = await AddAsync(owner, Draft(await CategoryAsync(), "Zqsecret memo", Restricted, ForNamed, ("work_item", item.Id), onlyMe: true));
        var before = await DocVersionAsync(doc.Id);

        var preview = await OkAsync<RoutingPreview>(HttpMethod.Post, "/api/routings/preview", owner,
            new PreviewRoutingRequest(RoutingSubjectKinds.Document, doc.Id, RoutingPurposes.Information, [recipient.Id]));
        preview.WillBeAdded.Should().ContainSingle(u => u.Id == recipient.Id);
        await FailAsync("Routing.RecipientNoAccess", HttpMethod.Post, "/api/routings", owner, Send(doc.Id, RoutingPurposes.Information, false, recipient));
        (await NamedAsync(doc.Id)).Should().Equal(owner.Id);

        var sent = await SendDocAsync(owner, doc, add: true, recipient);
        sent.AddedToWorkItem.Should().BeEmpty();
        var id = sent.Routings.Single().Id;
        (await NamedAsync(doc.Id)).Should().BeEquivalentTo([owner.Id, recipient.Id]);
        (await OnItemAsync(item.Id)).Should().BeEquivalentTo([owner.Id, member.Id]);
        (await DocVersionAsync(doc.Id)).Should().NotBe(before, "a page that is open elsewhere has old people");
        (await DocActivityAsync(doc.Id)).Should().Contain([DocumentActivityKinds.PeopleChanged, DocumentActivityKinds.Sent]);
        (await AuditsAsync(doc.Id, AuditAction.DocumentPeopleChanged)).Should().ContainSingle(a => a.NewValues!.Contains(recipient.Id.ToString()));

        // the recipient: the row, the document, and nothing of the work item
        var row = (await InboxAsync(recipient, "tab=information&q=zqsecret")).Items.Should().ContainSingle().Subject;
        row.Subject.Reference.Should().Be(doc.Reference);
        (await CountsAsync(recipient)).Information.Should().Be(1);
        (await DocAsync(doc, recipient)).Link!.Hidden.Should().BeTrue();
        (await StatusAsync(DocUrl(doc.Id, "routings"), recipient)).Should().Be(HttpStatusCode.OK);
        (await StatusAsync($"/api/work-items/{item.Reference}", recipient)).Should().Be(HttpStatusCode.Forbidden);
        // the member of the item is not named: nothing, not even that something was sent
        (await StatusAsync(DocUrl(doc.Id, "routings"), member)).Should().Be(HttpStatusCode.NotFound);
        await FailAsync("Routing.SubjectNotFound", HttpMethod.Post, "/api/routings", member, Send(doc.Id, RoutingPurposes.Information, true, recipient), HttpStatusCode.NotFound);

        var texts = await TextsAsync(id, doc.Id);
        texts.Should().Contain(doc.Reference).And.NotContainEquivalentOf("zqsecret");
        var received = (await NoticesAsync(id, NotificationTypes.InboxReceived)).Should().ContainSingle().Subject;
        received.Title.Should().MatchRegex($@"(a restricted document|مستند مقيد) \({doc.Reference}\)");
    }

    [Fact]
    public async Task Anyone_else_is_refused_by_name_when_the_recipient_cannot_open_the_restricted_document()
    {
        var owner = await PersonAsync(Employee);
        var named = await PersonAsync(Employee);
        var leader = await PersonAsync(Leader);
        var outsider = await PersonAsync(Everyone);
        var denied = await DenyAsync(await PersonAsync(Everyone), P.Documents.Read);
        var doc = await AddAsync(owner, Draft(await CategoryAsync(), level: Restricted, audience: ForNamed, people: [named.Id, leader.Id]));

        async Task RefuseAsync(Person sender, Person to)
        {
            var response = await SendAsync(HttpMethod.Post, "/api/routings", sender, Send(doc.Id, RoutingPurposes.Information, true, to));
            await ShouldFailAsync(response, "Routing.RecipientNoAccess", HttpStatusCode.BadRequest);
            var text = await response.Content.ReadAsStringAsync();
            text.Should().Contain(to.Id.ToString()).And.Contain(RecipientRefusals.CannotAdd, "the same reason for everyone, a denial included");
        }
        await RefuseAsync(named, outsider);
        await RefuseAsync(owner, denied);
        (await NamedAsync(doc.Id)).Should().HaveCount(3);
        (await Data.QueryAsync(db => db.Routings.AnyAsync(r => r.SubjectId == doc.Id))).Should().BeFalse();

        await SendOneAsync(named, doc, leader);
        await SendOneAsync(leader, doc, outsider, add: true);   // documents.manage and sees it
        (await NamedAsync(doc.Id)).Should().Contain(outsider.Id);
    }

    [Fact]
    public async Task Nobody_gets_access_through_an_internal_document()
    {
        var owner = await PersonAsync(Leader);
        var noDocuments = await PersonAsync(P.Inbox.Read, P.WorkItems.Read);
        var noItems = await PersonAsync(P.Inbox.Read, P.Documents.Read);
        var item = await WorkItemAsync(owner);
        var doc = await AddAsync(owner, ("work_item", item.Id));
        foreach (var to in new[] { noDocuments, noItems })
        {
            var response = await SendAsync(HttpMethod.Post, "/api/routings", owner, Send(doc.Id, RoutingPurposes.Information, true, to));
            await ShouldFailAsync(response, "Routing.RecipientNoAccess");
            (await response.Content.ReadAsStringAsync()).Should().Contain(to.Id.ToString());
        }
        (await NamedAsync(doc.Id)).Should().Equal(owner.Id);
        (await OnItemAsync(item.Id)).Should().Equal(owner.Id);
    }

    [Fact]
    public async Task An_archived_document_or_record_is_not_sent()
    {
        var owner = await PersonAsync(Leader);
        var reader = await PersonAsync(Everyone);
        var alone = await AddAsync(owner);
        await DoAsync(alone, "archive", owner, v => new DocumentReasonRequest("Not needed any more", v));
        var report = await ReportAsync(owner);
        var onReport = await AddAsync(owner, ("report", report.Id));
        await ArchiveRecordAsync("report", report.Id, owner.Id);
        foreach (var doc in new[] { alone, onReport })
        {
            await FailAsync("Routing.SubjectNotOpen", HttpMethod.Post, "/api/routings", owner, Send(doc.Id, RoutingPurposes.Information, false, reader));
            (await OkAsync<RoutingOptions>(HttpMethod.Get, $"/api/routings/options?subjectKind=document&subjectId={doc.Id}", owner)).CanRoute.Should().BeFalse();
        }
    }

    // ── inbox, sent, counts and search follow the document (OD3) ──

    [Fact]
    public async Task The_inbox_shows_a_send_to_whoever_sees_the_document_not_to_whoever_sees_the_work_item()
    {
        var owner = await PersonAsync(Employee);
        var member = await PersonAsync(Everyone);
        var named = await PersonAsync(Everyone);
        var item = await WorkItemAsync(owner, Restricted, members: [member.Id]);
        var doc = await AddAsync(owner, Draft(await CategoryAsync(), "Zqvisible to some", Restricted, ForRecord, ("work_item", item.Id), [named.Id]));
        var toMember = await SendOneAsync(owner, doc, member);
        var toNamed = await SendOneAsync(member, doc, named);
        // Written directly, so the routings stay open: what is shown must not depend on ending them.
        await Data.ExecuteAsync(db => db.Documents.Where(d => d.Id == doc.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.Audience, ForNamed)));

        (await InboxAsync(named)).Items.Should().ContainSingle(r => r.Id == toNamed, "named, but not on the restricted work item (LK8)");
        (await InboxAsync(named, "tab=received&q=zqvisible")).TotalCount.Should().Be(1);
        (await CountsAsync(named)).Information.Should().Be(1);
        (await StatusAsync($"/api/routings/{(await RoutingAsync(toNamed)).Reference}", named)).Should().Be(HttpStatusCode.OK);

        await OpenAsync(toMember);
        foreach (var query in new[] { "tab=information", "tab=received", "tab=received&q=zqvisible", $"tab=received&q={doc.Reference}", "tab=awaiting", "tab=received&kind=document" })
        {
            var page = await InboxAsync(member, query);
            (page.Items.Count, page.TotalCount).Should().Be((0, 0), query);
        }
        (await SentAsync(member)).TotalCount.Should().Be(0);
        (await SentAsync(member, "q=zqvisible")).TotalCount.Should().Be(0);
        var counts = await CountsAsync(member);
        (counts.Information, counts.Awaiting, counts.Badge).Should().Be((0, 0, 0));
        (await StatusAsync($"/api/routings/{(await RoutingAsync(toMember)).Reference}", member)).Should().Be(HttpStatusCode.NotFound);
        (await StatusAsync($"/api/routings/{toMember}/chain", member)).Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_history_of_a_work_item_leaves_out_what_was_sent_about_its_documents()
    {
        var owner = await PersonAsync(Employee);
        var reader = await PersonAsync(Everyone);
        var item = await WorkItemAsync(owner);
        var doc = await AddAsync(owner, ("work_item", item.Id));
        var id = await SendOneAsync(owner, doc, reader);
        var own = (await OkAsync<SendRoutingResponse>(HttpMethod.Post, "/api/routings", owner, new SendRoutingRequest(RoutingSubjectKinds.WorkItem, item.Id,
            RoutingPurposes.Information, [reader.Id], null, null, null, null, false))).Routings.Single().Id;
        (await RoutingAsync(id)).WorkItemId.Should().Be(item.Id, "it belongs to the item, so only its kind keeps it out");
        foreach (var tasks in new[] { true, false })
        {
            var history = await OkAsync<PagedResult<RoutingHistoryRow>>(HttpMethod.Get, $"/api/work-items/{item.Id}/routings?includeTasks={tasks}", owner);
            (history.TotalCount, history.Items.Single().Id).Should().Be((1, own));
        }
    }

    [Fact]
    public async Task Only_the_two_people_of_a_send_read_its_message_in_the_history()
    {
        var owner = await PersonAsync(Leader);
        var sender = await PersonAsync(Everyone);
        var reader = await PersonAsync(Everyone);
        var item = await WorkItemAsync(owner);
        var doc = await AddAsync(owner, ("work_item", item.Id));
        await SendOneAsync(sender, doc, reader);
        (await OkAsync<PagedResult<RoutingHistoryRow>>(HttpMethod.Get, DocUrl(doc.Id, "routings"), sender)).Items.Single().Instructions.Should().NotBeNull();
        var other = (await OkAsync<PagedResult<RoutingHistoryRow>>(HttpMethod.Get, DocUrl(doc.Id, "routings"), owner)).Items.Single();
        (other.Instructions, other.TextHidden).Should().Be((null, true));
    }

    [Fact]
    public async Task Sending_and_forwarding_are_recorded_on_the_document_without_its_title()
    {
        var owner = await PersonAsync(Leader);
        var (reader, third) = (await PersonAsync(Everyone), await PersonAsync(Everyone));
        var category = await CategoryAsync();
        foreach (var draft in new[] { Draft(category, "Zqsent paper"), Draft(category, "Zqsent paper", Restricted, ForNamed, people: [reader.Id, third.Id]) })
        {
            var doc = await AddAsync(owner, draft);
            var id = await SendOneAsync(owner, doc, reader);
            await OkAsync<SendRoutingResponse>(HttpMethod.Post, $"/api/routings/{id}/forward", reader,
                new ForwardRoutingRequest(RoutingPurposes.Information, [third.Id], "See this too.", null, null, null, false));
            var logs = await AuditsAsync(doc.Id, AuditAction.DocumentSent);
            logs.Select(a => (a.UserId, a.Module, a.EntityName)).Should().Equal((owner.Id, AuditModules.Documents, "Document"), (reader.Id, AuditModules.Documents, "Document"));
            logs[0].NewValues.Should().Contain(doc.Reference).And.Contain(reader.Id.ToString());
            logs[1].NewValues.Should().Contain(doc.Reference).And.Contain(third.Id.ToString());
            logs.Should().OnlyContain(a => !(a.Description + a.NewValues).Contains("Zqsent"));
        }
    }

    // ── what ends a send (OD4) ──

    [Theory]
    [InlineData("cancel")]
    [InlineData("archive")]
    public async Task A_notice_that_a_send_ended_never_has_the_title(string how)
    {
        var owner = await PersonAsync(Leader);
        var recipient = await PersonAsync(Everyone);
        var doc = await AddAsync(owner, Draft(await CategoryAsync(), "Zqended paper"));
        var id = await SendOneAsync(owner, doc, recipient);
        await NoticesAsync(id);
        await DenyAsync(recipient, P.Documents.Read);
        if (how == "archive") await DoAsync(doc, "archive", owner, v => new DocumentReasonRequest("Not needed any more", v));
        else await OkAsync<RoutingVersionResponse>(HttpMethod.Post, $"/api/routings/{id}/cancel", owner, new CancelRoutingRequest("Sent by mistake", (await RoutingAsync(id)).Version));

        var notice = (await NoticesAsync(id, NotificationTypes.InboxCancelled)).Should().ContainSingle().Subject;
        (notice.Title + notice.Body).Should().Contain(doc.Reference).And.NotContain("Zqended");
        (await Data.QueryAsync(db => db.NotificationEvents.AsNoTracking().Where(e => e.Type == NotificationTypes.InboxCancelled).Select(e => e.Payload).ToListAsync()))
            .Where(p => p.Contains(doc.Reference)).Should().ContainSingle().Which.Should().NotContain("Zqended");
    }

    [Theory]
    [InlineData("responsible")]
    [InlineData("handover")]
    [InlineData("forward returned")]
    [InlineData("forward cancelled")]
    [InlineData("letter cancelled")]
    [InlineData("recalled from approval")]
    [InlineData("returned by the approver")]
    [InlineData("decided by the manager")]
    public async Task Sends_end_when_the_people_of_a_letter_change(string how)
    {
        var worker = await PersonAsync(Employee);
        var leaves = await PersonAsync([.. Employee, P.Approvals.Perform]);
        var named = await PersonAsync(Everyone);
        var manager = await DepartmentManagerAsync();
        var today = await TodayAsync(worker);
        var approval = how is "recalled from approval" or "returned by the approver" or "decided by the manager";
        var letter = await RegisterAsync(worker, approval ? Outgoing(today) : Incoming(today, responsible: how is "responsible" or "handover" ? leaves.Id : null));
        var forward = Guid.Empty;
        if (how is "forward returned" or "forward cancelled" or "letter cancelled")
            forward = (await ForwardAsync(worker, letter.Id, leaves)).Routings.Single().Id;
        if (approval)
        {
            await FileAsync(worker, letter.Id);
            await DoAsync(letter, "submit", worker, v => new SubmitLetterRequest(leaves.Id, v));
        }
        var doc = await AddAsync(worker, Draft(await CategoryAsync(), level: Restricted, audience: ForRecord, link: ("correspondence", letter.Id), people: [named.Id]));
        var (lost, kept) = (await SendOneAsync(worker, doc, leaves), await SendOneAsync(worker, doc, named));

        switch (how)
        {
            case "responsible":
                await DoAsync(letter, "responsible", manager, v => new ChangeResponsibleRequest(worker.Id, "On leave", v), HttpMethod.Put);
                break;
            case "handover":
                await DeactivateAsync(leaves);
                (await SendAsync(HttpMethod.Post, "/api/handovers", manager, new HandoverRequest(letter.Reference, worker.Id, "Left the company"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
                break;
            case "forward returned":
                await OkAsync<RoutingVersionResponse>(HttpMethod.Post, $"/api/routings/{forward}/return", leaves, new ReturnRoutingRequest("Not mine", (await RoutingAsync(forward)).Version));
                break;
            case "forward cancelled":
                await OkAsync<RoutingVersionResponse>(HttpMethod.Post, $"/api/routings/{forward}/cancel", worker, new CancelRoutingRequest("By mistake", (await RoutingAsync(forward)).Version));
                break;
            case "letter cancelled":
                await DoAsync(letter, "cancel", manager, v => new ReasonRequest("Not needed", v));
                break;
            case "recalled from approval":
                await DoAsync(letter, "recall", worker, v => new { Version = v });
                break;
            case "returned by the approver":
                await DoAsync(letter, "decide", leaves, v => new LetterDecisionRequest(CorrespondenceDecisions.Return, "Please correct it", v), readBy: worker);
                break;
            default:
                await DoAsync(letter, "decide", manager, v => new LetterDecisionRequest(CorrespondenceDecisions.Approve, null, v));
                break;
        }

        (await StatusAsync($"/api/documents/{doc.Reference}", leaves)).Should().NotBe(HttpStatusCode.OK);
        await EndedAsync(lost, RoutingCancelCauses.AccessRemoved);
        await OpenAsync(kept, "a named person still sees the document");
    }

    // ── a send and a change of the record at the same time ──

    private static string TableOf(string kind) => kind switch { "work_item" => "work_items", "task" => "tasks", "report" => "reports", _ => "correspondence" };

    private async Task<(Guid Id, Doc Doc)> LinkedAsync(string kind, Person owner, params Guid[] people)
    {
        var id = kind switch
        {
            "work_item" => (await WorkItemAsync(owner)).Id,
            "task" or "item of a task" => (await TaskAsync(owner, kind == "task" ? null : (await WorkItemAsync(owner)).Id)).Id,
            "report" => (await ReportAsync(owner)).Id,
            _ => (await RegisterAsync(owner, Incoming(await TodayAsync(owner)))).Id,
        };
        var link = kind == "item of a task" ? "task" : kind;
        var letter = kind == "correspondence";
        return (id, await AddAsync(owner, Draft(await CategoryAsync(), level: letter ? Restricted : Internal, audience: letter ? ForNamed : null, link: (link, id), people: people)));
    }

    /// <summary>The archive is written but not committed when the send starts: the send waits, and then sees it.</summary>
    [Theory]
    [InlineData("work_item")]
    [InlineData("task")]
    [InlineData("item of a task")]
    [InlineData("report")]
    [InlineData("correspondence")]
    public async Task A_send_waits_for_a_change_of_the_record(string kind)
    {
        var owner = await PersonAsync(Leader);
        var recipient = await PersonAsync(Everyone);
        var (id, doc) = await LinkedAsync(kind, owner, recipient.Id);
        var (table, row) = kind == "item of a task"
            ? ("work_items", await Data.QueryAsync(db => db.Tasks.Where(t => t.Id == id).Select(t => t.WorkItemId!.Value).SingleAsync())) : (TableOf(kind), id);
        var (connection, tx) = await OtherTransactionAsync(
            $"UPDATE lawms.{table} SET status = 'cancelled', archived_at_utc = now(), archived_by_id = '{owner.Id}', archive_reason = 'Filed' WHERE id = '{row}'");
        await using var _ = connection;
        var send = SendAsync(HttpMethod.Post, "/api/routings", owner, Send(doc.Id, RoutingPurposes.Information, false, recipient));
        await WaitUntilBlockedAsync(send, $"%lawms.{table}%FOR SHARE%");
        await tx.CommitAsync();
        await ShouldFailAsync(await send, "Routing.SubjectNotOpen", HttpStatusCode.Conflict);
        (await Data.QueryAsync(db => db.Routings.AnyAsync(r => r.SubjectId == doc.Id))).Should().BeFalse();
    }

    [Fact]
    public async Task A_send_that_waited_for_a_raise_is_refused()
    {
        var owner = await PersonAsync(Leader);
        var recipient = await PersonAsync(Everyone);
        var item = await WorkItemAsync(owner);
        var doc = await AddAsync(owner, ("work_item", item.Id));
        var (connection, tx) = await OtherTransactionAsync($"UPDATE lawms.work_items SET confidentiality = 'restricted' WHERE id = '{item.Id}'");
        await using var _ = connection;
        var send = SendAsync(HttpMethod.Post, "/api/routings", owner, Send(doc.Id, RoutingPurposes.Information, false, recipient));
        await WaitUntilBlockedAsync(send, "%lawms.work_items%FOR SHARE%");
        await tx.CommitAsync();
        await ShouldFailAsync(await send, "Routing.RecipientNoAccess");
    }

    /// <summary>The other way round: the send is written but not committed. The change waits for it and then ends it.</summary>
    [Theory]
    [InlineData("work_item", "raise")]
    [InlineData("work_item", "archive")]
    [InlineData("task", "archive")]
    [InlineData("report", "raise")]
    [InlineData("report", "archive")]
    [InlineData("correspondence", "archive")]
    [InlineData("correspondence", "forward returned")]
    public async Task A_change_of_the_record_ends_a_send_that_was_just_being_saved(string kind, string change)
    {
        var owner = await PersonAsync([.. Leader, P.Tasks.Archive, P.Reports.Archive, P.Correspondence.Manage]);
        var recipient = await PersonAsync(Everyone);
        Guid id;
        Doc doc;
        var forward = Guid.Empty;
        if (change == "forward returned")
        {
            id = (await RegisterAsync(owner, Incoming(await TodayAsync(owner)))).Id;
            forward = (await ForwardAsync(owner, id, recipient)).Routings.Single().Id;
            doc = await AddAsync(owner, Draft(await CategoryAsync(), level: Restricted, audience: ForRecord, link: (kind, id)));
        }
        else (id, doc) = await LinkedAsync(kind, owner, kind == "correspondence" ? [recipient.Id] : []);
        if (change == "archive")   // only a finished record is archived
        {
            var (connection, finish) = await OtherTransactionAsync($"UPDATE lawms.{TableOf(kind)} SET status = 'cancelled' WHERE id = '{id}'");
            await using (connection) await finish.CommitAsync();
        }

        Guid routing;
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<global::Infrastructure.Persistence.ApplicationDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        var hold = $"SELECT id FROM lawms.{TableOf(kind)} WHERE id = '{id}' FOR SHARE";
        await db.Database.ExecuteSqlRawAsync(hold);
        var item = kind == "work_item" ? id : (Guid?)null;
        var send = RoutingSend.Create(RoutingSubjectKinds.Document, doc.Id, item, RoutingPurposes.Information, owner.Id, 1, DateTime.UtcNow);
        var saved = Routing.Create(2900, Random.Shared.Next(100_000, 999_999), new RoutingDraft(send.Id, RoutingSubjectKinds.Document, doc.Id, item,
            RoutingPurposes.Information, owner.Id, recipient.Id, null, Priorities.Medium, null, false, null, 0, null), DateTime.UtcNow);
        db.AddRange(send, saved);
        await db.SaveChangesAsync();
        routing = saved.Id;

        var request = (kind, change) switch
        {
            ("work_item", "raise") => SendAsync(HttpMethod.Put, $"/api/work-items/{id}/confidentiality", owner, new ChangeConfidentialityRequest(Restricted, null, await ItemVersionAsync(id), OnlyMe: true)),
            ("work_item", _) => SendAsync(HttpMethod.Post, $"/api/work-items/{id}/archive", owner, new ReasonRequest("Filed", await ItemVersionAsync(id))),
            ("task", _) => SendAsync(HttpMethod.Post, $"/api/tasks/{id}/archive", owner,
                new ReasonRequest("Filed", await Data.QueryAsync(d => d.Tasks.Where(t => t.Id == id).Select(t => t.Version).SingleAsync()))),
            ("report", "raise") => SendAsync(HttpMethod.Post, $"/api/reports/{id}/confidentiality", owner, new ReportLevelRequest(Restricted, "Personal data", await ReportVersionAsync(id), OnlyMe: true)),
            ("report", _) => SendAsync(HttpMethod.Post, $"/api/reports/{id}/archive", owner, new ReasonRequest("Filed", await ReportVersionAsync(id))),
            (_, "archive") => SendAsync(HttpMethod.Post, $"/api/correspondence/{id}/archive", owner, new ReasonRequest("Filed", await VersionAsync(id))),
            _ => SendAsync(HttpMethod.Post, $"/api/routings/{forward}/return", recipient, new ReturnRoutingRequest("Not mine", (await RoutingAsync(forward)).Version)),
        };
        await WaitUntilBlockedAsync(request, $"%lawms.{TableOf(kind)}%");
        await tx.CommitAsync();
        var response = await request;
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        await EndedAsync(routing, change == "archive" ? RoutingCancelCauses.RecordArchived : RoutingCancelCauses.AccessRemoved);
    }

    /// <summary>Linking a letter locks the letter first and its documents second, so a send must not hold the document while it waits for the letter.</summary>
    [Fact]
    public async Task A_send_does_not_hold_the_document_while_it_waits_for_its_letter()
    {
        var owner = await PersonAsync(Employee);
        var recipient = await PersonAsync(Everyone);
        var (id, doc) = await LinkedAsync("correspondence", owner, recipient.Id);
        var (connection, tx) = await OtherTransactionAsync($"SELECT id FROM lawms.correspondence WHERE id = '{id}' FOR UPDATE", "SET LOCAL lock_timeout = '3s'");
        await using var _ = connection;
        var send = SendAsync(HttpMethod.Post, "/api/routings", owner, Send(doc.Id, RoutingPurposes.Information, false, recipient));
        await WaitUntilBlockedAsync(send, "%lawms.correspondence%FOR SHARE%");
        await using (var follow = new Npgsql.NpgsqlCommand($"UPDATE lawms.documents SET updated_at_utc = updated_at_utc WHERE id = '{doc.Id}'", connection, tx))
            (await follow.ExecuteNonQueryAsync()).Should().Be(1);
        await tx.CommitAsync();
        (await send).StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Created);
    }

    [Fact]
    public async Task Raising_a_work_item_makes_no_document_recipient_a_member_and_ends_their_sends()
    {
        var owner = await PersonAsync(Leader);
        var sender = await PersonAsync(Everyone);
        var recipient = await PersonAsync(Everyone);
        var named = await PersonAsync(Everyone);
        var routed = await PersonAsync(Everyone);
        var item = await WorkItemAsync(owner);
        var doc = await AddAsync(owner, Draft(await CategoryAsync(), "Zqraised lease", link: ("work_item", item.Id), people: [named.Id]));
        var lost = await SendOneAsync(sender, doc, recipient);
        var kept = await SendOneAsync(sender, doc, named);
        await OkAsync<SendRoutingResponse>(HttpMethod.Post, "/api/routings", owner, new SendRoutingRequest(RoutingSubjectKinds.WorkItem, item.Id,
            RoutingPurposes.Information, [routed.Id], null, null, null, null, false));
        await NoticesAsync(lost);

        await RaiseItemAsync(item.Id, owner);

        (await OnItemAsync(item.Id)).Should().BeEquivalentTo([owner.Id, routed.Id], "only the work item's own routings bring people in");
        await EndedAsync(lost, RoutingCancelCauses.AccessRemoved);
        await OpenAsync(kept, "a named person still sees the document");
        var notice = (await NoticesAsync(lost, NotificationTypes.InboxCancelled)).Should().ContainSingle().Subject;
        notice.RecipientUserId.Should().Be(recipient.Id);
        (notice.Title + notice.Body).Should().Contain(doc.Reference).And.NotContain("Zqraised");
        (await InboxAsync(recipient, "tab=received")).TotalCount.Should().Be(0);
    }

    [Fact]
    public async Task People_removed_from_a_work_item_lose_the_sends_of_documents_they_no_longer_see()
    {
        var owner = await PersonAsync(Leader);
        var leaves = await PersonAsync(Everyone);
        var named = await PersonAsync(Everyone);
        var category = await CategoryAsync();
        foreach (var level in new[] { Restricted, Internal })
        {
            var item = await WorkItemAsync(owner, level, members: [leaves.Id, named.Id]);
            var doc = await AddAsync(owner, Draft(category, level: Restricted, audience: ForRecord, link: ("work_item", item.Id), people: [named.Id]));
            var lost = await SendOneAsync(owner, doc, leaves);
            var kept = await SendOneAsync(owner, doc, named);
            await OkAsync<VersionResponse>(HttpMethod.Put, $"/api/work-items/{item.Id}/people", owner, new SetPeopleRequest([], [], null, false, await ItemVersionAsync(item.Id)));
            await EndedAsync(lost, RoutingCancelCauses.AccessRemoved);
            await OpenAsync(kept, $"still named on the document, {level} item");
        }
    }

    [Fact]
    public async Task Sends_end_when_the_document_itself_closes_for_the_recipient()
    {
        var owner = await PersonAsync(Leader);
        var recipient = await PersonAsync(Everyone);
        var named = await PersonAsync(Everyone);
        var category = await CategoryAsync();

        // people removed
        var doc = await AddAsync(owner, Draft(category, level: Restricted, audience: ForNamed, people: [recipient.Id, named.Id]));
        var (lost, kept) = (await SendOneAsync(owner, doc, recipient), await SendOneAsync(owner, doc, named));
        await DoAsync(doc, "people", owner, v => new SetDocumentPeopleRequest(ForNamed, [owner.Id, named.Id], null, v), HttpMethod.Put);
        await EndedAsync(lost, RoutingCancelCauses.AccessRemoved);
        await OpenAsync(kept);

        // level raised
        doc = await AddAsync(owner, Draft(category, "Zqlevel raised"));
        (lost, kept) = (await SendOneAsync(owner, doc, recipient), await SendOneAsync(owner, doc, named));
        await DoAsync(doc, "confidentiality", owner, v => new ChangeDocumentLevelRequest(Restricted, v, ForNamed, [named.Id]), HttpMethod.Put);
        await EndedAsync(lost, RoutingCancelCauses.AccessRemoved);
        await OpenAsync(kept);
        (await NoticesAsync(lost, NotificationTypes.InboxCancelled)).Should().ContainSingle().Which.Body.Should().Contain(doc.Reference).And.NotContain("Zqlevel");

        // linked to a restricted record
        doc = await AddAsync(owner);
        (lost, kept) = (await SendOneAsync(owner, doc, recipient), await SendOneAsync(owner, doc, named));
        var item = await WorkItemAsync(owner, Restricted);
        await DoAsync(doc, "link", owner, v => new LinkDocumentRequest("work_item", item.Id, v, ForRecord, [named.Id]));
        await EndedAsync(lost, RoutingCancelCauses.AccessRemoved);
        await OpenAsync(kept);
        (await RoutingAsync(kept)).WorkItemId.Should().Be(item.Id, "the sends follow the document to its work item");
        (await Data.QueryAsync(db => db.RoutingSends.Where(s => s.SubjectId == doc.Id).Select(s => s.WorkItemId).ToListAsync())).Should().OnlyContain(w => w == item.Id);

        // archived
        doc = await AddAsync(owner);
        lost = await SendOneAsync(owner, doc, recipient);
        await DoAsync(doc, "archive", owner, v => new DocumentReasonRequest("Not needed any more", v));
        await EndedAsync(lost, RoutingCancelCauses.RecordArchived);
        (await CountsAsync(recipient)).Information.Should().Be(0);
    }

    [Fact]
    public async Task Sends_survive_a_cancelled_work_item_and_end_when_it_is_archived()
    {
        var owner = await PersonAsync(Leader);
        var recipient = await PersonAsync(Everyone);
        var item = await WorkItemAsync(owner);
        var doc = await AddAsync(owner, ("work_item", item.Id));
        var id = await SendOneAsync(owner, doc, recipient);
        await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/cancel", owner, new ReasonRequest("Not needed", await ItemVersionAsync(item.Id)));
        await OpenAsync(id, "documents of a cancelled item stay usable (Q17)");
        await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/archive", owner, new ReasonRequest("Filed", await ItemVersionAsync(item.Id)));
        await EndedAsync(id, RoutingCancelCauses.RecordArchived);
    }

    [Fact]
    public async Task Sends_follow_the_people_level_and_archive_of_a_report()
    {
        var owner = await PersonAsync([.. Leader, P.Reports.Archive]);
        var recipient = await PersonAsync(Everyone);
        var named = await PersonAsync(Everyone);
        var category = await CategoryAsync();

        var report = await ReportAsync(owner);
        var doc = await AddAsync(owner, Draft(category, link: ("report", report.Id), people: [named.Id]));
        var (lost, kept) = (await SendOneAsync(owner, doc, recipient), await SendOneAsync(owner, doc, named));
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{report.Id}/confidentiality", owner,
            new ReportLevelRequest(Restricted, "Personal data", await ReportVersionAsync(report.Id), OnlyMe: true));
        await EndedAsync(lost, RoutingCancelCauses.AccessRemoved);
        await OpenAsync(kept);

        var second = await ReportAsync(owner, Restricted, readers: [recipient.Id]);
        doc = await AddAsync(owner, Draft(category, level: Restricted, audience: ForRecord, link: ("report", second.Id), people: [named.Id]));
        (lost, kept) = (await SendOneAsync(owner, doc, recipient), await SendOneAsync(owner, doc, named));
        await OkAsync<ReportVersionResponse>(HttpMethod.Put, $"/api/reports/{second.Id}/people", owner, new ReportPeopleRequest([], [], await ReportVersionAsync(second.Id)));
        await EndedAsync(lost, RoutingCancelCauses.AccessRemoved);
        await OpenAsync(kept);

        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{second.Id}/cancel", owner, new ReasonRequest("Not needed", await ReportVersionAsync(second.Id)));
        await OpenAsync(kept);
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{second.Id}/archive", owner, new ReasonRequest("Filed", await ReportVersionAsync(second.Id)));
        await EndedAsync(kept, RoutingCancelCauses.RecordArchived);
    }

    [Fact]
    public async Task Sends_end_when_the_task_or_letter_of_the_document_is_archived()
    {
        var owner = await PersonAsync([.. Leader, P.Tasks.Archive, P.Correspondence.Manage]);
        var recipient = await PersonAsync(Everyone);
        var task = await TaskAsync(owner);
        var onTask = await SendOneAsync(owner, await AddAsync(owner, ("task", task.Id)), recipient);
        async Task TaskDoAsync(string action) => await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/{action}", owner,
            new ReasonRequest("Not needed", await Data.QueryAsync(db => db.Tasks.Where(t => t.Id == task.Id).Select(t => t.Version).SingleAsync())));
        await TaskDoAsync("cancel");
        await OpenAsync(onTask);
        await TaskDoAsync("archive");
        await EndedAsync(onTask, RoutingCancelCauses.RecordArchived);

        var letter = await RegisterAsync(owner, Incoming(await TodayAsync(owner)));
        var doc = await AddAsync(owner, Draft(await CategoryAsync(), level: Restricted, audience: ForNamed, link: ("correspondence", letter.Id), people: [recipient.Id]));
        var onLetter = await SendOneAsync(owner, doc, recipient);
        await DoAsync(letter, "cancel", owner, v => new ReasonRequest("Not needed", v));
        await OpenAsync(onLetter);
        await DoAsync(letter, "archive", owner, v => new ReasonRequest("Filed", v));
        await EndedAsync(onLetter, RoutingCancelCauses.RecordArchived);
    }

    // ── a letter takes its documents with it (C5) ──

    [Fact]
    public async Task Linking_a_letter_moves_the_documents_of_the_whole_thread_and_ends_sends_without_access()
    {
        var worker = await PersonAsync(Employee);
        var member = await PersonAsync(Everyone);
        var forwarded = await PersonAsync(Employee);
        var named = await PersonAsync(Everyone);
        var today = await TodayAsync(worker);
        var incoming = await RegisterAsync(worker, Incoming(today, reply: true));
        var reply = await RegisterAsync(worker, Outgoing(today, replyTo: incoming.Id));
        await ForwardAsync(worker, incoming.Id, forwarded, RoutingPurposes.Information);
        var category = await CategoryAsync();
        var open = await AddAsync(worker, Draft(category, level: Restricted, audience: ForRecord, link: ("correspondence", incoming.Id), people: [named.Id]));
        var onReply = await AddAsync(worker, Draft(category, level: Restricted, audience: ForRecord, link: ("correspondence", reply.Id)));
        var hidden = await AddAsync(forwarded, Draft(category, level: Restricted, audience: ForNamed, link: ("correspondence", incoming.Id), people: [named.Id]));
        (await StatusAsync($"/api/documents/{hidden.Reference}", worker)).Should().Be(HttpStatusCode.NotFound);
        var lost = await SendOneAsync(worker, open, forwarded);
        var kept = await SendOneAsync(worker, open, named);
        var keptHidden = await SendOneAsync(forwarded, hidden, named);

        var item = await WorkItemAsync(worker, Restricted, members: [member.Id]);
        await DoAsync(incoming, "link", worker, v => new LinkLetterRequest(item.Id, null, true, v));

        Guid[] docs = [open.Id, onReply.Id, hidden.Id];
        (await Data.QueryAsync(db => db.Documents.Where(d => docs.Contains(d.Id)).Select(d => d.WorkItemId).ToListAsync())).Should().HaveCount(3)
            .And.OnlyContain(w => w == item.Id, "also a document the caller can't see");
        (await Data.QueryAsync(db => db.Routings.Where(r => docs.Contains(r.SubjectId)).Select(r => r.WorkItemId).ToListAsync())).Should().HaveCount(3).And.OnlyContain(w => w == item.Id);
        (await Data.QueryAsync(db => db.RoutingSends.Where(r => docs.Contains(r.SubjectId)).Select(r => r.WorkItemId).ToListAsync())).Should().HaveCount(3).And.OnlyContain(w => w == item.Id);
        await EndedAsync(lost, RoutingCancelCauses.AccessRemoved);
        await OpenAsync(kept);
        await OpenAsync(keptHidden);

        var section = await OkAsync<List<DocumentListItem>>(HttpMethod.Get, $"/api/work-items/{item.Id}/documents", member);
        section.Select(d => d.Id).Should().BeEquivalentTo([open.Id, onReply.Id]);
        (await OnItemAsync(item.Id)).Should().BeEquivalentTo([worker.Id, member.Id]);
        (await SendAsync(HttpMethod.Get, $"/api/documents/{open.Reference}", forwarded)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── handovers (C12, OD7) ──

    private Task<List<HandoverRow>> HandoversAsync(Person who) => OkAsync<List<HandoverRow>>(HttpMethod.Get, "/api/handovers", who);

    private Task DeactivateAsync(params Person[] people)
    {
        var ids = people.Select(p => p.Id).ToList();
        return Data.ExecuteAsync(db => db.Users.Where(u => ids.Contains(u.Id)).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
    }

    [Fact]
    public async Task A_document_with_nobody_left_is_handed_over_by_reference_without_being_opened()
    {
        var leaver = await PersonAsync(Employee);
        var second = await PersonAsync(Everyone);
        var next = await PersonAsync(P.Inbox.Read);
        var manager = await PersonAsync(P.Documents.Manage, P.Documents.Read);
        var denied = await DenyAsync(await PersonAsync(Everyone), P.Documents.Read);
        var doc = await AddAsync(leaver, Draft(await CategoryAsync(), "Zqleft behind", Restricted, ForNamed, people: [second.Id]));
        HandoverRequest To(Person who, string? reason = "Left the company") => new(doc.Reference, who.Id, reason);

        await DeactivateAsync(leaver);
        (await HandoversAsync(manager)).Should().NotContain(r => r.Reference == doc.Reference, "one assigned person is still active");
        await FailAsync("Handover.NotFound", HttpMethod.Post, "/api/handovers", manager, To(next), HttpStatusCode.NotFound);
        await DeactivateAsync(second);

        var listed = await SendAsync(HttpMethod.Get, "/api/handovers", manager);
        (await listed.Content.ReadAsStringAsync()).Should().NotContain("Zqleft");
        (await HandoversAsync(manager)).Should().ContainSingle(r => r.Reference == doc.Reference).Which.Should()
            .Match<HandoverRow>(r => r.Kind == "document" && r.LeftBy!.Id == leaver.Id);
        await FailAsync("Handover.NotYourself", HttpMethod.Post, "/api/handovers", manager, To(manager));
        await FailAsync("Handover.ReasonRequired", HttpMethod.Post, "/api/handovers", manager, To(next, " "));
        await FailAsync("Handover.NewOwnerInvalid", HttpMethod.Post, "/api/handovers", manager, To(second));
        await FailAsync("Handover.NewOwnerInvalid", HttpMethod.Post, "/api/handovers", manager, To(denied));

        (await SendAsync(HttpMethod.Post, "/api/handovers", manager, To(next))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await StatusAsync($"/api/documents/{doc.Reference}", next)).Should().Be(HttpStatusCode.OK);
        (await StatusAsync($"/api/documents/{doc.Reference}", manager)).Should().Be(HttpStatusCode.NotFound);
        (await HandoversAsync(manager)).Should().NotContain(r => r.Reference == doc.Reference);
        (await AuditsAsync(doc.Id, AuditAction.DocumentHandedOver)).Should().ContainSingle(a => a.UserId == manager.Id && !a.NewValues!.Contains("Zqleft"));
        (await AuditsAsync(doc.Id, AuditAction.DocumentViewed)).Should().OnlyContain(a => a.UserId == next.Id);
        (await DocActivityAsync(doc.Id)).Should().Contain(DocumentActivityKinds.PeopleChanged);
        (await NoticesAsync(doc.Id, NotificationTypes.DocumentPersonAdded)).Should().ContainSingle(n => n.RecipientUserId == next.Id);

        (await StatusAsync("/api/handovers", await PersonAsync(Employee))).Should().Be(HttpStatusCode.Forbidden);
        var lettersOnly = await PersonAsync(P.Correspondence.Manage);
        await FailAsync("Handover.NotFound", HttpMethod.Post, "/api/handovers", lettersOnly, To(next), HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("work_item")]
    [InlineData("task")]
    [InlineData("report")]
    [InlineData("correspondence")]
    public async Task The_people_of_the_record_count_when_the_document_is_for_them(string kind)
    {
        var owner = await PersonAsync(Leader);
        var leaver = await PersonAsync(Leader);
        var onRecord = await PersonAsync(Everyone);
        var manager = await PersonAsync(P.Documents.Manage);
        Guid record;
        (string Kind, Guid Id)? itemOfTask = null;   // only a task without a work item is archived itself
        if (kind == "report") record = (await ReportAsync(leaver, Restricted, readers: [onRecord.Id])).Id;
        else if (kind == "correspondence")
        {
            record = (await RegisterAsync(leaver, Incoming(await TodayAsync(leaver)))).Id;
            await ForwardAsync(leaver, record, onRecord, RoutingPurposes.Information);
        }
        else
        {
            var item = await WorkItemAsync(leaver, Restricted, members: [onRecord.Id]);
            record = kind == "task" ? (await TaskAsync(leaver, item.Id)).Id : item.Id;
            itemOfTask = ("work_item", item.Id);
        }
        var category = await CategoryAsync();
        var forRecord = await AddAsync(leaver, Draft(category, level: Restricted, audience: ForRecord, link: (kind, record)));
        var forNamed = await AddAsync(leaver, Draft(category, level: Restricted, audience: ForNamed, link: (kind, record), onlyMe: true));
        await DeactivateAsync(leaver);

        async Task<string[]> ListedAsync() => [.. (await HandoversAsync(manager)).Select(r => r.Reference).Where(r => r == forRecord.Reference || r == forNamed.Reference)];
        (await ListedAsync()).Should().Equal(forNamed.Reference);
        await DeactivateAsync(onRecord);
        (await ListedAsync()).Should().BeEquivalentTo([forRecord.Reference, forNamed.Reference]);
        var (archived, archivedId) = itemOfTask ?? (kind, record);
        await ArchiveRecordAsync(archived, archivedId, owner.Id);
        (await ListedAsync()).Should().BeEmpty("a document on an archived record is read-only");
    }

    [Fact]
    public async Task An_internal_document_needs_no_handover()
    {
        var leaver = await PersonAsync(Employee);
        var manager = await PersonAsync(P.Documents.Manage, P.Documents.Read);
        var doc = await AddAsync(leaver);
        await DeactivateAsync(leaver);
        (await HandoversAsync(manager)).Should().NotContain(r => r.Reference == doc.Reference);
    }

    // ── add_document on the records (C10, LK3) ──

    [Fact]
    public async Task An_open_record_offers_to_add_a_document_to_people_who_may()
    {
        const string add = "add_document";
        var owner = await PersonAsync(Leader);
        var reader = await PersonAsync([.. Everyone, P.Documents.Create]);
        var without = await PersonAsync(Everyone);
        var item = await WorkItemAsync(owner);
        var task = await TaskAsync(owner, item.Id);
        var report = await ReportAsync(owner);
        var letter = await RegisterAsync(owner, Incoming(await TodayAsync(owner)));
        await ForwardAsync(owner, letter.Id, reader, RoutingPurposes.Information);
        await ForwardAsync(owner, letter.Id, without, RoutingPurposes.Information);

        async Task<bool[]> OffersAsync(Person who) =>
        [
            (await ItemDetailAsync(item.Reference, who)).AllowedActions.Contains(add),
            (await OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{task.Reference}", who)).AllowedActions.Contains(add),
            (await OkAsync<ReportDetail>(HttpMethod.Get, $"/api/reports/{report.Reference}", who)).AllowedActions.Contains(add),
            (await DetailAsync(letter.Reference, who)).AllowedActions.Contains(add),
        ];
        (await OffersAsync(owner)).Should().AllBeEquivalentTo(true);
        (await OffersAsync(reader)).Should().AllBeEquivalentTo(true, "whoever sees the record and may add documents");
        (await OffersAsync(without)).Should().AllBeEquivalentTo(false);
        foreach (var (kind, id) in new[] { ("work_item", item.Id), ("report", report.Id), ("correspondence", letter.Id) })
            await ArchiveRecordAsync(kind, id, owner.Id);
        (await OffersAsync(owner)).Should().AllBeEquivalentTo(false);

        // open records on an archived work item
        var filed = await WorkItemAsync(owner);
        (task, report, letter) = (await TaskAsync(owner, filed.Id), await ReportAsync(owner, workItem: filed.Id), await RegisterAsync(owner, Incoming(await TodayAsync(owner), workItem: filed.Id)));
        (await OffersAsync(owner)).Should().Equal(false, true, true, true);
        await ArchiveRecordAsync("work_item", filed.Id, owner.Id);
        (await OffersAsync(owner)).Should().AllBeEquivalentTo(false);
    }
}
