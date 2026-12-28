using System.Net;
using System.Net.Http.Json;
using Application.Abstractions.Pagination;
using Application.DTOs.Correspondence;
using Application.DTOs.Kpis;
using Application.DTOs.Reports;
using Application.DTOs.Routings;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Correspondence;

/// <summary>Feature 10, 09-assigned-only: restricted records open only for the people assigned to them, whatever permissions others hold.</summary>
[Collection(ApiCollection.Name)]
public sealed class AssignedOnlyTests(LawmsApiFactory factory) : CorrespondenceTestBase(factory)
{
    /// <summary>Everything an administrator can give. Full access belongs to the manager role (feature 11, 09 §3).</summary>
    private static readonly string[] Everything = [.. PermissionCatalog.ByKey.Keys.Where(k => !P.IsProtected(k))];

    private static string NewTag() => "Zq" + Guid.NewGuid().ToString("N")[..10];

    private async Task<CreateWorkItemResponse> SecretItemAsync(Person owner, string tag, string level, params Guid[] members) =>
        await OkAsync<CreateWorkItemResponse>(HttpMethod.Post, "/api/work-items", owner, new CreateWorkItemRequest(tag + " subject", tag,
            await LookupAsync(LookupLists.WorkItemCategories), owner.Id, members, null, Priorities.Medium, level, null, null, OnlyMe: true));

    private async Task<CreateTaskResponse> SecretTaskAsync(Person creator, string tag, Guid itemId, Guid assignee, DateOnly due, Guid? reviewer = null) =>
        await OkAsync<CreateTaskResponse>(HttpMethod.Post, "/api/tasks", creator, new CreateTaskRequest(tag + " task", tag, await LookupAsync(LookupLists.TaskTypes),
            itemId, null, assignee, reviewer is not null, reviewer, null, Priorities.Medium, TaskComplexities.Simple, null, due, 2m, null, null, false, false));

    private async Task<CreateReportResponse> SecretReportAsync(Person author, string tag, Guid? itemId, string level = Confidentiality.Restricted)
    {
        var admin = await PersonAsync(P.Reports.Read, P.ReportTemplates.Manage);
        var name = "Opinion " + Guid.NewGuid().ToString("N")[..6];
        var template = await OkAsync<ReportTemplateDetail>(HttpMethod.Post, "/api/report-templates", admin, new SaveReportTemplateRequest(name, "رأي " + name[^6..],
            "Opinion", await LookupAsync(LookupLists.ReportTypes), [], [new ReportTemplateSectionDto("findings", "Findings", "النتائج", ReportSectionKinds.Text, true, null, null)], []));
        return await OkAsync<CreateReportResponse>(HttpMethod.Post, "/api/reports", author, new CreateReportRequest(template.Id, tag + " report", "Department", itemId, null,
            level, null, null, OnlyMe: true));
    }

    /// <summary>One record of every module, then every read route as someone with every permission who is assigned to none of them.</summary>
    [Fact]
    public async Task Every_permission_together_opens_nothing_restricted_in_any_module()
    {
        const string level = Confidentiality.Restricted;
        var owner = await PersonAsync(Everything);
        var member = await PersonAsync(Everything);
        var outsider = await PersonAsync(Everything);
        var today = await TodayAsync(owner);
        var tag = NewTag();
        var item = await SecretItemAsync(owner, tag, level, member.Id);
        var task = await SecretTaskAsync(owner, tag, item.Id, member.Id, today.AddDays(2));
        var report = await SecretReportAsync(owner, tag, item.Id, level);
        var letter = await RegisterAsync(owner, Incoming(today, workItem: item.Id, reply: true, due: today.AddDays(2), subject: tag + " letter"));
        var alone = await RegisterAsync(owner, Incoming(today, reply: true, due: today.AddDays(2), subject: tag + " alone"));
        var file = await FileAsync(owner, letter.Id);
        var sent = (await ForwardAsync(owner, letter.Id, member)).Routings.Single();
        await OkAsync<SendRoutingResponse>(HttpMethod.Post, "/api/routings", owner, new SendRoutingRequest(RoutingSubjectKinds.WorkItem, item.Id,
            RoutingPurposes.Action, [member.Id], tag, null, null, null, false));
        var references = new[] { item.Reference, task.Reference, report.Reference, letter.Reference, alone.Reference, sent.Reference };

        // the records themselves do not exist for them
        var open = new List<string>();
        foreach (var url in new[]
                 {
                     $"/api/work-items/{item.Reference}", $"/api/work-items/{item.Id}/activity", $"/api/work-items/{item.Id}/updates", $"/api/work-items/{item.Id}/comments",
                     $"/api/work-items/{item.Id}/attachments", $"/api/work-items/{item.Id}/tasks", $"/api/work-items/{item.Id}/reports",
                     $"/api/work-items/{item.Id}/correspondence", $"/api/work-items/{item.Id}/routings", $"/api/work-items/{item.Id}/mentionable",
                     $"/api/tasks/{task.Reference}", $"/api/tasks/{task.Id}/activity", $"/api/tasks/{task.Id}/updates", $"/api/tasks/{task.Id}/comments",
                     $"/api/tasks/{task.Id}/attachments", $"/api/tasks/{task.Id}/routings", $"/api/tasks/{task.Id}/time-entries", $"/api/tasks/{task.Id}/correspondence",
                     $"/api/reports/{report.Reference}", $"/api/reports/{report.Id}/activity", $"/api/reports/{report.Id}/comments", $"/api/reports/{report.Id}/versions",
                     $"/api/reports/{report.Id}/attachments", $"/api/reports/{report.Id}/delete-preview",
                     $"/api/correspondence/{letter.Reference}", Url(letter.Id, "activity"), Url(letter.Id, "attachments"), Url(letter.Id, "routings"),
                     Url(letter.Id, $"attachments/{file.Id}/content"), $"/api/correspondence/{alone.Reference}", Url(alone.Id, "approvers"),
                     $"/api/routings/options?subjectKind=correspondence&subjectId={alone.Id}", $"/api/routings/{sent.Id}",
                 })
        {
            var status = (await SendAsync(HttpMethod.Get, url, outsider)).StatusCode;
            // the item's report list answers 400 for an item that does not exist, and the same here
            if (status != HttpStatusCode.NotFound && !(status == HttpStatusCode.BadRequest && url.EndsWith("/reports", StringComparison.Ordinal))) open.Add($"{(int)status} {url}");
        }

        // no list, board, calendar, total or export gives them away either
        var range = $"from={today.AddDays(-3):yyyy-MM-dd}&to={today.AddDays(10):yyyy-MM-dd}";
        foreach (var url in new[]
                 {
                     $"/api/work-items?tab=all&pageSize=100&q={tag}", $"/api/tasks?scope=all&pageSize=100&q={tag}", $"/api/tasks/board?scope=all&q={tag}",
                     $"/api/reports?tab=all&pageSize=100&q={tag}", $"/api/correspondence?tab=all&pageSize=100&q={tag}",
                     $"/api/calendar?{range}&scope=everyone", "/api/inbox?tab=pending", "/api/inbox/sent",
                     $"/api/workload/{member.Id}", $"/api/workload/{owner.Id}", $"/api/performance/{member.Id}/records?kpi=completed", $"/api/performance/{owner.Id}/records?kpi=completed",
                     $"/api/dashboard?userId={member.Id}", "/api/performance/team/letters", "/api/performance/team/routings", "/api/overview/kpis", "/api/handovers",
                     "/api/notifications", "/api/notifications/actions", $"/api/work-items/{item.Id}/task-files",
                 })
        {
            var response = await SendAsync(HttpMethod.Get, url, outsider);
            var text = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode) open.Add($"{(int)response.StatusCode} {url}: {text}");
            open.AddRange(references.Append(tag).Where(text.Contains).Select(leak => $"{leak} in {url}"));
        }
        string.Join("\n", open).Should().BeEmpty();

        // the people assigned to it do see it
        foreach (var url in new[] { $"/api/work-items/{item.Reference}", $"/api/tasks/{task.Reference}", $"/api/correspondence/{letter.Reference}" })
            (await SendAsync(HttpMethod.Get, url, member)).StatusCode.Should().Be(HttpStatusCode.OK, url);
        (await SendAsync(HttpMethod.Get, $"/api/correspondence/{alone.Reference}", member)).StatusCode.Should().Be(HttpStatusCode.NotFound,
            "a letter outside the work item has its own people");
    }

    [Fact]
    public async Task Every_opening_of_a_letter_or_its_file_is_recorded()
    {
        var worker = await PersonAsync(Worker);
        var reader = await PersonAsync(Reader);
        var letter = await RegisterAsync(worker, Incoming(await TodayAsync(worker)));
        var file = await FileAsync(worker, letter.Id);
        await ForwardAsync(worker, letter.Id, reader, RoutingPurposes.Information);
        for (var i = 0; i < 2; i++)
        {
            await DetailAsync(letter.Reference, reader);
            (await SendAsync(HttpMethod.Get, Url(letter.Id, $"attachments/{file.Id}/content"), reader)).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        var seen = await Data.QueryAsync(db => db.AuditLogs.AsNoTracking().Where(a => a.UserId == reader.Id
            && (a.EntityId == letter.Id.ToString() || a.EntityId == file.Id.ToString())).Select(a => a.Action).ToListAsync());
        seen.Count(a => a == AuditAction.CorrespondenceViewed).Should().Be(2);
        seen.Should().HaveCount(4, "two openings of the letter and two of the file");
        AuditEventCatalog.All.Where(e => e.Module == AuditModules.Correspondence).Should().OnlyContain(e => e.IsSecurity, "letter events can't be switched off");
    }

    [Fact]
    public async Task Only_a_recipient_who_must_act_and_may_pass_on_forwards_a_letter()
    {
        var worker = await PersonAsync(Worker);
        var acts = await PersonAsync(Reader);
        var reads = await PersonAsync(Reader);
        var third = await PersonAsync(Reader);
        var letter = await RegisterAsync(worker, Incoming(await TodayAsync(worker)));
        var action = (await ForwardAsync(worker, letter.Id, acts)).Routings.Single();
        var info = (await ForwardAsync(worker, letter.Id, reads, RoutingPurposes.Information)).Routings.Single();

        foreach (var person in new[] { acts, reads })
            (await SendAsync(HttpMethod.Post, "/api/routings", person, new SendRoutingRequest(RoutingSubjectKinds.Correspondence, letter.Id,
                RoutingPurposes.Information, [third.Id], null, null, null, null, true))).IsSuccessStatusCode.Should().BeFalse("they have no role on the letter itself");
        (await SendAsync(HttpMethod.Post, $"/api/routings/{info.Id}/forward", reads, new ForwardRoutingRequest(RoutingPurposes.Information, [third.Id], null, null,
            null, null, true))).IsSuccessStatusCode.Should().BeFalse("a reader never gives the letter to others");
        (await SendAsync(HttpMethod.Get, $"/api/correspondence/{letter.Reference}", third)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await OkAsync<SendRoutingResponse>(HttpMethod.Post, $"/api/routings/{action.Id}/forward", acts,
            new ForwardRoutingRequest(RoutingPurposes.Action, [third.Id], "Yours to answer", null, null, null, true));
        await DetailAsync(letter.Reference, third);
    }

    [Fact]
    public async Task Someone_who_changed_the_files_never_approves_the_letter()
    {
        var worker = await PersonAsync(Worker);
        var helper = await PersonAsync([.. Manager]);
        var letter = await RegisterAsync(worker, Outgoing(await TodayAsync(worker)));
        await ForwardAsync(worker, letter.Id, helper);
        await FileAsync(helper, letter.Id);
        (await OkAsync<List<PersonOption>>(HttpMethod.Get, Url(letter.Id, "approvers"), worker)).Should().NotContain(o => o.User.Id == helper.Id);
        await RefusedAsync("Correspondence.SelfDecision", letter, "submit", worker, v => new SubmitLetterRequest(helper.Id, v));
    }

    [Fact]
    public async Task People_who_lose_a_letter_are_told_by_reference_without_a_link()
    {
        var manager = await PersonAsync(Manager);
        var worker = await PersonAsync(Worker);
        var next = await PersonAsync(Worker);
        var letter = await RegisterAsync(manager, Incoming(await TodayAsync(manager), responsible: worker.Id, subject: NewTag()));
        await DoAsync(letter, "responsible", manager, v => new ChangeResponsibleRequest(next.Id, "On leave", v), HttpMethod.Put);
        Notification? notice = null;
        for (var i = 0; i < 80 && notice is null; i++)
        {
            notice = await Data.QueryAsync(db => db.Notifications.AsNoTracking()
                .FirstOrDefaultAsync(n => n.RecipientUserId == worker.Id && n.Type == NotificationTypes.CorrespondenceUnassigned));
            if (notice is null) await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        notice.Should().NotBeNull();
        notice!.Link.Should().BeNull();
        (notice.Title + notice.Body).Should().Contain(letter.Reference).And.NotContain("Zq");
    }

    // ── handover ──

    [Fact]
    public async Task A_record_whose_person_left_is_handed_over_by_reference_without_being_seen()
    {
        var leaver = await PersonAsync(Everything);
        var next = await PersonAsync(Everything);
        var manager = await PersonAsync(Everything);
        var today = await TodayAsync(leaver);
        var tag = NewTag();
        var item = await SecretItemAsync(leaver, tag, Confidentiality.Restricted);
        var report = await SecretReportAsync(leaver, tag, null);
        var letter = await RegisterAsync(leaver, Incoming(today, subject: tag));
        const string url = "/api/handovers";
        var references = new[] { item.Reference, report.Reference, letter.Reference };

        await FailAsync("Handover.NotFound", HttpMethod.Post, url, manager, new HandoverRequest(letter.Reference, next.Id, "Left the company"), HttpStatusCode.NotFound);
        (await OkAsync<List<HandoverRow>>(HttpMethod.Get, url, manager)).Should().NotContain(r => references.Contains(r.Reference));
        await Data.ExecuteAsync(db => db.Users.Where(u => u.Id == leaver.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));

        var listed = await SendAsync(HttpMethod.Get, url, manager);
        (await listed.Content.ReadAsStringAsync()).Should().NotContain(tag);
        (await listed.Content.ReadFromJsonAsync<List<HandoverRow>>(AuthApi.Json))!.Where(r => references.Contains(r.Reference)).Should().HaveCount(3)
            .And.OnlyContain(r => r.LeftBy!.Id == leaver.Id);

        foreach (var reference in references)
        {
            await FailAsync("Handover.NotYourself", HttpMethod.Post, url, manager, new HandoverRequest(reference, manager.Id, "Left the company"));
            await FailAsync("Handover.ReasonRequired", HttpMethod.Post, url, manager, new HandoverRequest(reference, next.Id, " "));
            await FailAsync("Handover.NewOwnerInvalid", HttpMethod.Post, url, manager, new HandoverRequest(reference, Guid.NewGuid(), "Left the company"));
            var done = await SendAsync(HttpMethod.Post, url, manager, new HandoverRequest(reference, next.Id, "Left the company"));
            done.StatusCode.Should().Be(HttpStatusCode.NoContent, await done.Content.ReadAsStringAsync());
        }
        foreach (var (path, id) in new[] { ($"/api/work-items/{item.Reference}", item.Id), ($"/api/reports/{report.Reference}", report.Id),
                     ($"/api/correspondence/{letter.Reference}", letter.Id) })
        {
            (await SendAsync(HttpMethod.Get, path, next)).StatusCode.Should().Be(HttpStatusCode.OK, path);
            (await SendAsync(HttpMethod.Get, path, manager)).StatusCode.Should().Be(HttpStatusCode.NotFound, path);
            (await Data.QueryAsync(db => db.AuditLogs.CountAsync(a => a.Action == AuditAction.RecordHandedOver && a.EntityId == id.ToString() && a.UserId == manager.Id)))
                .Should().Be(1, path);
        }
        await FailAsync("Handover.NotFound", HttpMethod.Post, url, manager, new HandoverRequest(letter.Reference, next.Id, "Once more"), HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Get, url, await PersonAsync(Worker))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ── KPIs ──

    [Fact]
    public async Task Each_step_of_a_letter_is_measured_per_person_and_for_the_team()
    {
        var worker = await PersonAsync([.. Worker, P.Correspondence.Manage]);
        var approver = await PersonAsync(Approver);
        var lead = await PersonAsync(P.Performance.ViewTeam);
        var today = await TodayAsync(worker);
        var incoming = await RegisterAsync(worker, Incoming(today, reply: true, due: today.AddDays(4)));
        await DoAsync(incoming, "start", worker, v => new { Version = v });
        await DoAsync(incoming, "reply-deadline", worker, v => new ReplyDeadlineRequest(true, today.AddDays(8), "More time given", v), HttpMethod.Put);
        var reply = await RegisterAsync(worker, Outgoing(today, replyTo: incoming.Id));
        await FileAsync(worker, reply.Id);
        await DoAsync(reply, "submit", worker, v => new SubmitLetterRequest(approver.Id, v));
        await DoAsync(reply, "decide", approver, v => new LetterDecisionRequest(CorrespondenceDecisions.Return, "Add the date", v), readBy: worker);
        await DoAsync(reply, "submit", worker, v => new SubmitLetterRequest(approver.Id, v));
        await DoAsync(reply, "decide", approver, v => new LetterDecisionRequest(CorrespondenceDecisions.Approve, null, v));
        await DoAsync(reply, "sent", worker, v => new MarkSentRequest(null, true, v));
        await DoAsync(incoming, "close", worker, v => new ReasonRequest(null, v));
        await DoAsync(incoming, "reopen", worker, v => new ReopenLetterRequest("They asked again", today.AddDays(5), false, v));
        await SetDatesAsync(incoming.Id, today.AddDays(-9), today.AddDays(-2));

        (await SendAsync(HttpMethod.Get, "/api/performance/team/letters", worker)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var team = await OkAsync<LetterReport>(HttpMethod.Get, "/api/performance/team/letters", lead);
        var row = team.Rows.Single(r => r.Person!.User.Id == worker.Id);
        (row.Started, row.Answered, row.Approved, row.Returns, row.Sent, row.DeadlineChanges, row.Reopened, row.OverdueNow).Should().Be((1, 1, 1, 1, 1, 1, 1, 1));
        row.OnTimeRate.Base.Should().Be(1);
        team.Rows.Single(r => r.Person!.User.Id == approver.Id).Decisions.Should().Be(2);
        team.Team.Sent.Should().BeGreaterThanOrEqualTo(1);
        (await OkAsync<LetterReport>(HttpMethod.Get, "/api/performance/me/letters", worker)).Rows.Should().ContainSingle().Which.Should().BeEquivalentTo(row);
    }
}
