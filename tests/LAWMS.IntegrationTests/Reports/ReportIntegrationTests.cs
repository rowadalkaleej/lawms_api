using System.Net;
using System.Net.Http.Json;
using Application.Abstractions.Notifications;
using Application.Abstractions.Pagination;
using Application.DTOs.Kpis;
using Application.DTOs.Reports;
using Application.DTOs.Routings;
using Application.Interfaces;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Reports;

/// <summary>Feature 09 phase 4 gate: work item hooks, inbox distribution, calendar, overview, task link, deadline notices.</summary>
[Collection(ApiCollection.Name)]
public sealed class ReportIntegrationTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    private static readonly string[] Writer =
        [P.WorkItems.Read, P.WorkItems.Create, P.Tasks.Read, P.Tasks.Create, P.Reports.Read, P.Reports.Create, P.Inbox.Read];
    private static readonly string[] Reader = [P.WorkItems.Read, P.Tasks.Read, P.Reports.Read, P.Inbox.Read];
    private static readonly string[] Manager =
        [P.WorkItems.Read, P.WorkItems.Create, P.WorkItems.Manage, P.Tasks.Read, P.Tasks.Create, P.Reports.Read, P.Reports.Create, P.Reports.Manage,
         P.Reports.Issue, P.Reports.Archive, P.WorkItems.CloseWithoutApproval, P.WorkItems.Archive, P.Reports.Delete, P.ReportTemplates.Manage];

    private sealed record Person(ApplicationUser User, string Token)
    {
        public Guid Id => User.Id;
    }

    private async Task<Person> PersonAsync(params string[] permissions)
    {
        var user = await _data.CreateUserWithPermissionsAsync(permissions);
        return new Person(user, (await _client.LoginAsync(user.Email!)).AccessToken);
    }

    private async Task<Guid> LookupAsync(string list, string? code = null)
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var item = LookupItem.Create(list, code ?? "t_" + suffix, "Kind " + suffix, "نوع " + suffix, null, 1);
        await _data.ExecuteAsync(async db => { db.LookupItems.Add(item); await db.SaveChangesAsync(); });
        return item.Id;
    }

    private Task FollowUpTypeAsync() => _data.ExecuteAsync(async db =>
    {
        if (await db.LookupItems.AnyAsync(l => l.ListKey == LookupLists.TaskTypes && l.Code == "followup")) return;
        db.LookupItems.Add(LookupItem.Create(LookupLists.TaskTypes, "followup", "Follow-up", "متابعة", null, 1));
        try { await db.SaveChangesAsync(); } catch (DbUpdateException) { /* another test added it */ }
    });

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, Person who, object? body = null) =>
        _client.SendAsBearerAsync(method, url, who.Token, body);

    private async Task<T> OkAsync<T>(HttpMethod method, string url, Person who, object? body = null)
    {
        var response = await SendAsync(method, url, who, body);
        response.IsSuccessStatusCode.Should().BeTrue($"{method} {url}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(AuthApi.Json))!;
    }

    private async Task<(HttpStatusCode Status, string? Code)> FailAsync(HttpMethod method, string url, Person who, object? body = null)
    {
        var response = await SendAsync(method, url, who, body);
        var text = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeFalse($"{method} {url} should fail: {text}");
        return (response.StatusCode, await response.ErrorCodeAsync());
    }

    private static ReportTemplateSectionDto Text(string key, bool required = false) => new(key, "Title " + key, "عنوان " + key, ReportSectionKinds.Text,
        required, null, null);

    private static readonly ReportTemplateSectionDto Recs = new("recommendations", "Recommendations", "التوصيات", ReportSectionKinds.Recommendations,
        false, null, null);

    private async Task<ReportTemplateDetail> TemplateAsync(Person admin, params ReportTemplateStepRequest[] steps)
    {
        var type = await LookupAsync(LookupLists.ReportTypes);
        var name = "Legal opinion " + Guid.NewGuid().ToString("N")[..6];
        return await OkAsync<ReportTemplateDetail>(HttpMethod.Post, "/api/report-templates", admin,
            new SaveReportTemplateRequest(name, "رأي قانوني " + name[^6..], "Opinion", type, ["Signed contract"], [Text("findings", true), Recs, Text("conclusion")],
                steps));
    }

    private Task<CreateReportResponse> CreateAsync(Person who, Guid templateId, Guid? workItemId = null, string? level = null, Guid[]? contributors = null,
        bool confirm = false) =>
        OkAsync<CreateReportResponse>(HttpMethod.Post, "/api/reports", who,
            new CreateReportRequest(templateId, "Opinion on the supplier agreement", "Chief Executive Officer", workItemId, null, level, null, contributors,
                confirm, OnlyMe: true));

    private Task<ReportDetail> DetailAsync(string reference, Person who) => OkAsync<ReportDetail>(HttpMethod.Get, $"/api/reports/{reference}", who);

    private async Task<uint> FillAsync(CreateReportResponse r, Person who)
    {
        var d = await DetailAsync(r.Reference, who);
        var findings = d.Sections.Single(s => s.Key == "findings");
        await OkAsync<SectionSavedResponse>(HttpMethod.Put, $"/api/reports/{r.Id}/sections/findings", who,
            new SaveSectionRequest("The agreement is **acceptable** with two changes.", findings.Version));
        d = await DetailAsync(r.Reference, who);
        var recs = await OkAsync<RecommendationsResponse>(HttpMethod.Put, $"/api/reports/{r.Id}/recommendations", who,
            new RecommendationsRequest([new(null, "Limit the liability clause."), new(null, "Add a termination notice of 30 days.")], d.Version));
        recs.Items.Should().HaveCount(2);
        return recs.Version;
    }

    private Task<List<PendingAction>> PendingAsync(Guid subjectId) =>
        _data.QueryAsync(db => db.PendingActions.AsNoTracking().Where(p => p.SubjectId == subjectId.ToString()).ToListAsync());

    private Task<List<KpiFact>> FactsAsync(Guid reportId) =>
        _data.QueryAsync(db => db.KpiFacts.AsNoTracking().Where(f => f.RecordId == reportId || f.SubjectId == reportId).ToListAsync());

    private async Task<CreateWorkItemResponse> ItemAsync(Person owner, string confidentiality = Confidentiality.Internal, Guid[]? members = null)
    {
        var category = await LookupAsync(LookupLists.WorkItemCategories);
        return await OkAsync<CreateWorkItemResponse>(HttpMethod.Post, "/api/work-items", owner,
            new CreateWorkItemRequest("Supplier agreement", "Details", category, owner.Id, members, null, Priorities.Medium, confidentiality, null, null, OnlyMe: true));
    }

    private async Task<DateOnly> TodayAsync(Person who) => (await OkAsync<TaskMeta>(HttpMethod.Get, "/api/tasks/meta", who)).Today;

    private async Task<int> EventsAsync(string type, Guid subjectId) =>
        (await _data.QueryAsync(db => db.NotificationEvents.AsNoTracking().Where(e => e.Type == type).Select(e => e.Payload).ToListAsync()))
        .Count(p => p.Contains(subjectId.ToString()));

    private async Task<CreateReportResponse> ApprovedAsync(Person admin, Person author, Guid? workItemId = null)
    {
        var template = await TemplateAsync(admin);
        var created = await CreateAsync(author, template.Id, workItemId);
        var version = await FillAsync(created, author);
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/finalise", author, new { version });
        return created;
    }

    private Task<WorkItemDetail> ItemDetailAsync(string reference, Person who) => OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{reference}", who);

    // ── tests ──

    /// <summary>The orphan cleanup must know every owner of a stored file: it deleted report files an hour after upload.</summary>
    [Fact]
    public async Task Attachment_maintenance_keeps_report_files_and_purges_removed_ones_after_the_keep_period()
    {
        var admin = await PersonAsync(Manager);
        var author = await PersonAsync(Writer);
        var report = await CreateAsync(author, (await TemplateAsync(admin)).Id);
        var form = new MultipartFormDataContent { { new ByteArrayContent(TestFiles.Pdf()), "files", "contract.pdf" } };
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/reports/{report.Id}/attachments") { Content = form };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", author.Token);
        var upload = await _client.SendAsync(request);
        upload.StatusCode.Should().Be(HttpStatusCode.OK, await upload.Content.ReadAsStringAsync());
        var file = (await upload.Content.ReadFromJsonAsync<UploadResult>(AuthApi.Json))!.Accepted.Should().ContainSingle().Subject;

        var key = await _data.QueryAsync(db => db.ReportAttachments.Where(a => a.Id == file.Id).Select(a => a.StorageKey).SingleAsync());
        var path = Path.Combine(LawmsApiFactory.AttachmentsPath, key);
        var orphan = Path.Combine(Path.GetDirectoryName(path)!, $"{Guid.NewGuid():N}.bin");
        await File.WriteAllTextAsync(orphan, "no row");
        foreach (var f in new[] { path, orphan })
        {
            File.SetAttributes(f, FileAttributes.Normal);
            File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddHours(-2));
        }

        await factory.RunAttachmentOrphanCleanupAsync();
        File.Exists(orphan).Should().BeFalse("a file without a row is an orphan");
        File.Exists(path).Should().BeTrue("the report still uses the file");
        (await SendAsync(HttpMethod.Get, $"/api/reports/{report.Id}/attachments/{file.Id}/content", author)).StatusCode.Should().Be(HttpStatusCode.OK);

        // Removed: kept while it can be restored, purged after the keep period.
        await _data.ExecuteAsync(db => db.ReportAttachments.Where(a => a.Id == file.Id).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.RemovedAtUtc, DateTime.UtcNow).SetProperty(a => a.RemovedById, author.Id).SetProperty(a => a.RemovalReason, "Wrong file")));
        await factory.RunAttachmentOrphanCleanupAsync();
        await factory.RunAttachmentPurgeAsync();
        File.Exists(path).Should().BeTrue("a removed file can still be restored");

        await _data.ExecuteAsync(db => db.ReportAttachments.Where(a => a.Id == file.Id).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.RemovedAtUtc, DateTime.UtcNow.AddDays(-400))));
        await factory.RunAttachmentPurgeAsync();
        File.Exists(path).Should().BeFalse("the keep period is over");
        (await _data.QueryAsync(db => db.ReportAttachments.Where(a => a.Id == file.Id).Select(a => a.PurgedAtUtc).SingleAsync())).Should().NotBeNull();
    }

    [Fact]
    public async Task Distribute_sends_information_routings_and_reports_accept_no_other_purpose()
    {
        var admin = await PersonAsync(Manager);
        var author = await PersonAsync(Writer);
        var reader = await PersonAsync(Reader);
        var noReports = await PersonAsync(P.WorkItems.Read, P.Inbox.Read);   // reading reports is denied to them (feature 11, 09 RR4)
        await _data.ExecuteAsync(async db =>
        {
            db.UserPermissionOverrides.Add(Domain.Entities.UserPermissionOverride.Create(noReports.Id, P.Reports.Read, false, "Not allowed", admin.Id, null));
            await db.SaveChangesAsync();
        });
        var template = await TemplateAsync(admin);
        var draft = await CreateAsync(author, template.Id, level: Confidentiality.Restricted);

        // a draft can't be distributed or routed
        (await FailAsync(HttpMethod.Post, "/api/routings", author,
            new SendRoutingRequest(RoutingSubjectKinds.Report, draft.Id, RoutingPurposes.Information, [reader.Id], null, null, null, null, false)))
            .Code.Should().Be("Routing.SubjectNotOpen");

        var version = await FillAsync(draft, author);
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{draft.Id}/finalise", author, new { version });
        var sent = await OkAsync<DistributeResponse>(HttpMethod.Post, $"/api/reports/{draft.Id}/distribute", author,
            new DistributeReportRequest([reader.Id, noReports.Id], "For your file."));
        sent.Sent.Should().Be(1);
        sent.Refused.Should().ContainSingle(u => u.Id == noReports.Id);

        // the reader was added as a reader of the restricted report and got an information routing
        (await DetailAsync(draft.Reference, reader)).Readers.Should().Contain(u => u.Id == reader.Id);
        var inbox = await OkAsync<PagedResult<InboxRow>>(HttpMethod.Get, "/api/inbox?tab=information", reader);
        var row = inbox.Items.Should().ContainSingle(x => x.Subject.Id == draft.Id).Which.Subject;
        row.Kind.Should().Be(RoutingSubjectKinds.Report);
        row.Link.Should().Be($"/reports/{draft.Reference}");
        (await OkAsync<PagedResult<InboxRow>>(HttpMethod.Get, $"/api/inbox?tab=information&q={draft.Reference}", reader)).Items.Should().HaveCount(1);
        var activity = await _data.QueryAsync(db => db.ReportActivities.AsNoTracking().Where(a => a.ReportId == draft.Id).Select(a => a.Kind).ToListAsync());
        activity.Should().Contain([RoutingActivityKinds.Sent, ReportActivityKinds.Distributed]);

        // only information is allowed on a report
        (await FailAsync(HttpMethod.Post, "/api/routings", author,
            new SendRoutingRequest(RoutingSubjectKinds.Report, draft.Id, RoutingPurposes.Action, [reader.Id], "Please act on this.", null, null, null, false)))
            .Code.Should().Be("Routing.NotAllowed");
        var options = await OkAsync<RoutingOptions>(HttpMethod.Get, $"/api/routings/options?subjectKind=report&subjectId={draft.Id}", author);
        options.Purposes.Should().Equal(RoutingPurposes.Information);
    }

    [Fact]
    public async Task Open_reports_block_close_and_archive_and_item_cancel_cancels_them()
    {
        var admin = await PersonAsync(Manager);
        var author = await PersonAsync(Writer);
        var template = await TemplateAsync(admin);
        var item = await ItemAsync(author);
        var report = await CreateAsync(author, template.Id, item.Id);

        var detail = await ItemDetailAsync(item.Reference, author);
        detail.AllowedActions.Should().Contain(WorkItemActions.AddReport);
        var close = await SendAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/close", author, new CloseWorkItemRequest("Signed", null, null, detail.Version));
        close.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await close.Content.ReadAsStringAsync()).Should().Contain(report.Reference);

        // close with an exception leaves the report open, so archiving the item is blocked
        var closed = await OkAsync<CloseWorkItemResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/close", admin,
            new CloseWorkItemRequest("Signed", "The report is not needed to close.", null, detail.Version));
        closed.Status.Should().Be(WorkItemStatuses.Closed);
        (await DetailAsync(report.Reference, author)).Status.Should().Be(ReportStatuses.Draft);
        (await FailAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/archive", admin, new ReasonRequest("Finished work.", closed.Version)))
            .Code.Should().Be("WorkItem.ArchiveBlocked");

        // cancelling another item cancels its draft report and resolves the waiting approval
        var approver = await PersonAsync(Reader);
        var stepped = await TemplateAsync(admin, new ReportTemplateStepRequest("Approval", "اعتماد", null, approver.Id));
        var item2 = await ItemAsync(author);
        var waiting = await CreateAsync(author, stepped.Id, item2.Id);
        var v = await FillAsync(waiting, author);
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{waiting.Id}/submit", author, new SubmitReportRequest(null, v));
        var d2 = await ItemDetailAsync(item2.Reference, author);
        await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item2.Id}/cancel", author, new ReasonRequest("The client withdrew.", d2.Version));
        var cancelled = await DetailAsync(waiting.Reference, author);
        cancelled.Status.Should().Be(ReportStatuses.Cancelled);
        (await PendingAsync(waiting.Id)).Should().OnlyContain(p => p.ResolvedAtUtc != null);
    }

    [Fact]
    public async Task Raising_the_item_level_raises_the_report_and_people_on_reports_stay_on_the_item()
    {
        var admin = await PersonAsync(Manager);
        var author = await PersonAsync(Writer);
        var helper = await PersonAsync(Writer);
        var template = await TemplateAsync(admin);
        var item = await ItemAsync(author, members: [helper.Id]);
        var report = await CreateAsync(author, template.Id, item.Id, contributors: [helper.Id]);
        (await DetailAsync(report.Reference, author)).EffectiveLevel.Should().Be(Confidentiality.Internal);

        var d = await ItemDetailAsync(item.Reference, author);
        await OkAsync<VersionResponse>(HttpMethod.Put, $"/api/work-items/{item.Id}/confidentiality", author,
            new ChangeConfidentialityRequest(Confidentiality.Restricted, null, d.Version));
        var raised = await DetailAsync(report.Reference, author);
        raised.EffectiveLevel.Should().Be(Confidentiality.Restricted);
        raised.Level.Should().Be(Confidentiality.Internal);

        // the contributor can't be taken off the restricted item while the report is open
        d = await ItemDetailAsync(item.Reference, author);
        var removed = await SendAsync(HttpMethod.Put, $"/api/work-items/{item.Id}/people", author,
            new SetPeopleRequest([], [], "No longer needed on this item.", false, d.Version));
        removed.IsSuccessStatusCode.Should().BeFalse();
        (await removed.Content.ReadAsStringAsync()).Should().Contain(report.Reference);
    }

    [Fact]
    public async Task Calendar_overview_and_task_link_show_reports_to_people_who_see_them()
    {
        var admin = await PersonAsync(Manager);
        var author = await PersonAsync([.. Writer, P.Dashboard.View]);
        var outsider = await PersonAsync(Writer);
        var template = await TemplateAsync(admin);
        var today = await TodayAsync(author);
        var report = await CreateAsync(author, template.Id);
        await _data.ExecuteAsync(db => db.Reports.Where(r => r.Id == report.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.DueDate, today.AddDays(2))));

        var range = await OkAsync<CalendarRange>(HttpMethod.Get, $"/api/calendar?from={today:yyyy-MM-dd}&to={today.AddDays(7):yyyy-MM-dd}&kinds=report", author);
        range.Entries.Should().ContainSingle(e => e.Id == report.Id && e.Kind == CalendarEntryKinds.Report && e.Link == $"/reports/{report.Reference}");
        var other = await OkAsync<CalendarRange>(HttpMethod.Get, $"/api/calendar?from={today:yyyy-MM-dd}&to={today.AddDays(7):yyyy-MM-dd}", outsider);
        other.Entries.Should().NotContain(e => e.Id == report.Id);

        var overview = await OkAsync<OverviewKpis>(HttpMethod.Get, "/api/overview/kpis", author);
        overview.MyReportsInPreparation.Should().Be(1);

        // a follow-up task names its report to people who can see the report
        await FollowUpTypeAsync();
        var item = await ItemAsync(author);
        var approved = await ApprovedAsync(admin, author, item.Id);
        var rec = (await DetailAsync(approved.Reference, author)).Recommendations[0];
        var task = await OkAsync<FollowUpResponse>(HttpMethod.Post, $"/api/reports/{approved.Id}/recommendations/{rec.Id}/follow-up", author,
            new FollowUpRequest("Limit liability", null, null, null, author.Id, null, null, null));
        var taskDetail = await OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{task.TaskReference}", author);
        taskDetail.SourceReport!.Reference.Should().Be(approved.Reference);
        taskDetail.SourceReport.RecommendationNumber.Should().Be(1);
    }

    [Fact]
    public async Task Deadline_notices_go_to_the_author_once_per_due_date()
    {
        var admin = await PersonAsync(Manager);
        var author = await PersonAsync(Writer);
        var template = await TemplateAsync(admin);
        var today = await TodayAsync(author);
        var soon = await CreateAsync(author, template.Id);
        var late = await CreateAsync(author, template.Id);
        await _data.ExecuteAsync(async db =>
        {
            await db.Reports.Where(r => r.Id == soon.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.DueDate, today.AddDays(1)));
            await db.Reports.Where(r => r.Id == late.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.DueDate, today.AddDays(-2)));
        });

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var jobs = scope.ServiceProvider.GetRequiredService<IReportJobRunner>();
            await jobs.DueSoonAsync();
            await jobs.OverdueAsync();
            await jobs.DueSoonAsync();
            await jobs.OverdueAsync();
        }
        (await EventsAsync(NotificationTypes.ReportDueSoon, soon.Id)).Should().Be(1);
        (await EventsAsync(NotificationTypes.ReportOverdue, late.Id)).Should().Be(1);
        (await EventsAsync(NotificationTypes.ReportOverdue, soon.Id)).Should().Be(0);
    }
}
