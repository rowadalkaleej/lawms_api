using System.Net;
using Application.DTOs.Admin;
using Application.DTOs.Correspondence;
using Application.DTOs.Reports;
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

/// <summary>
/// Feature 11, 09-restricted-records: one restricted level, assignment is enough to read, an administrator's denial wins, the department
/// manager opens everything and needs no approval, and nobody else can be given that.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class RestrictedRecordsTests(LawmsApiFactory factory) : CorrespondenceTestBase(factory)
{
    private static readonly string[] Writer =
        [.. Worker, P.Reports.Read, P.Reports.Create, P.WorkItems.Manage, P.Tasks.Assign, P.Reviews.Perform];

    private Task<Person> ManagerAsync() => PersonAsync([.. PermissionCatalog.ByKey.Keys]);

    private async Task<CreateWorkItemResponse> ItemWithAsync(Person owner, string level, params Guid[] viewers) =>
        await OkAsync<CreateWorkItemResponse>(HttpMethod.Post, "/api/work-items", owner, new CreateWorkItemRequest("Supplier claim", "Details",
            await LookupAsync(LookupLists.WorkItemCategories), owner.Id, null, viewers, Priorities.Medium, level, null, null, OnlyMe: viewers.Length == 0));

    private async Task<ReportTemplateDetail> TemplateAsync(params ReportTemplateStepRequest[] steps)
    {
        var admin = await PersonAsync(P.Reports.Read, P.ReportTemplates.Manage);
        var name = "Opinion " + Guid.NewGuid().ToString("N")[..6];
        return await OkAsync<ReportTemplateDetail>(HttpMethod.Post, "/api/report-templates", admin, new SaveReportTemplateRequest(name, "رأي " + name[^6..], "Opinion",
            await LookupAsync(LookupLists.ReportTypes), [], [new ReportTemplateSectionDto("findings", "Findings", "النتائج", ReportSectionKinds.Text, true, null, null)], steps));
    }

    private static CreateReportRequest Report(Guid template, string level, Guid[]? readers = null, bool onlyMe = false) =>
        new(template, "Opinion on the claim", null, null, null, level, null, null, false, readers, onlyMe);

    private async Task<HttpStatusCode> GetAsync(string url, Person who) => (await SendAsync(HttpMethod.Get, url, who)).StatusCode;

    private Task<List<AuditLog>> AuditAsync(AuditAction action, Guid entity) => Data.QueryAsync(db => db.AuditLogs.AsNoTracking()
        .Where(a => a.Action == action && a.EntityId == entity.ToString()).ToListAsync());

    // ── assignment is enough to read (RR2, RR3) ──

    [Fact]
    public async Task Someone_assigned_without_the_permission_reads_that_one_record_and_changes_nothing()
    {
        var owner = await PersonAsync(Writer);
        var guest = await PersonAsync(P.Inbox.Read);
        var item = await ItemWithAsync(owner, Confidentiality.Restricted, guest.Id);
        var other = await ItemWithAsync(owner, Confidentiality.Restricted);
        var open = await ItemWithAsync(owner, Confidentiality.Internal);
        var task = await OkAsync<CreateTaskResponse>(HttpMethod.Post, "/api/tasks", owner, new CreateTaskRequest("Read the claim", null,
            await LookupAsync(LookupLists.TaskTypes), item.Id, null, owner.Id, false, null, null, Priorities.Medium, TaskComplexities.Simple, null, null, null, null, null, false, false));
        var report = await OkAsync<CreateReportResponse>(HttpMethod.Post, "/api/reports", owner, Report((await TemplateAsync()).Id, Confidentiality.Restricted, [guest.Id]));
        var letter = await RegisterAsync(owner, Incoming(await TodayAsync(owner)));
        var file = await FileAsync(owner, letter.Id);
        await ForwardAsync(owner, letter.Id, guest, RoutingPurposes.Information);

        foreach (var url in new[]
                 {
                     $"/api/work-items/{item.Reference}", $"/api/work-items/{item.Id}/activity", $"/api/work-items/{item.Id}/comments", $"/api/work-items/{item.Id}/attachments",
                     $"/api/work-items/{item.Id}/tasks", $"/api/work-items/{item.Id}/reports", $"/api/work-items/{item.Id}/correspondence",
                     $"/api/tasks/{task.Reference}", $"/api/tasks/{task.Id}/activity", $"/api/tasks/{task.Id}/attachments",
                     $"/api/reports/{report.Reference}", $"/api/reports/{report.Id}/activity", $"/api/reports/{report.Id}/attachments",
                     $"/api/correspondence/{letter.Reference}", Url(letter.Id, "activity"), Url(letter.Id, "attachments"), Url(letter.Id, $"attachments/{file.Id}/content"),
                 })
            (await GetAsync(url, guest)).Should().Be(HttpStatusCode.OK, url);
        (await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{item.Reference}", guest)).AllowedActions.Should().BeEmpty();
        (await OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{task.Reference}", guest)).AllowedActions.Should().BeEmpty();
        (await OkAsync<ReportDetail>(HttpMethod.Get, $"/api/reports/{report.Reference}", guest)).AllowedActions.Should().BeEmpty();
        (await DetailAsync(letter.Reference, guest)).AllowedActions.Should().BeEmpty();

        foreach (var url in new[]
                 {
                     "/api/work-items", "/api/work-items/counts", "/api/tasks", "/api/tasks/board", "/api/reports", "/api/reports/counts", "/api/correspondence",
                     "/api/correspondence/counts", "/api/calendar?from=2026-01-01&to=2026-01-31", $"/api/work-items/{other.Reference}", $"/api/work-items/{open.Reference}",
                     $"/api/work-items/{other.Id}/attachments", $"/api/tasks/TSK-1999-00001",
                 })
            (await GetAsync(url, guest)).Should().Be(HttpStatusCode.Forbidden, url);

        foreach (var (method, url, body) in new (HttpMethod, string, object)[]
                 {
                     (HttpMethod.Post, $"/api/work-items/{item.Id}/comments", new { Body = "Hello" }), (HttpMethod.Post, $"/api/work-items/{item.Id}/start", new { Version = 1 }),
                     (HttpMethod.Post, $"/api/tasks/{task.Id}/comments", new { Body = "Hello" }), (HttpMethod.Post, $"/api/reports/{report.Id}/comments", new { Body = "Hello" }),
                     (HttpMethod.Post, Url(letter.Id, "start"), new { Version = 1 }),
                 })
            (await SendAsync(method, url, guest, body)).StatusCode.Should().Be(HttpStatusCode.Forbidden, url);
    }

    [Fact]
    public async Task A_denial_wins_over_being_assigned()
    {
        var owner = await PersonAsync(Writer);
        var guest = await PersonAsync(P.Inbox.Read);
        var item = await ItemWithAsync(owner, Confidentiality.Restricted, guest.Id);
        var letter = await RegisterAsync(owner, Incoming(await TodayAsync(owner)));
        await ForwardAsync(owner, letter.Id, guest, RoutingPurposes.Information);
        (await GetAsync($"/api/work-items/{item.Reference}", guest)).Should().Be(HttpStatusCode.OK);

        var admin = await PersonAsync(P.PermissionsAdmin.Read, P.PermissionsAdmin.Grant, P.PermissionsAdmin.Deny);
        foreach (var permission in new[] { P.WorkItems.Read, P.Correspondence.Read })
            (await SendAsync(HttpMethod.Post, $"/api/users/{guest.Id}/permissions/overrides", admin, new OverrideRequest(permission, false, "Not allowed", null)))
                .StatusCode.Should().Be(HttpStatusCode.Created);
        guest = guest with { Token = (await Client.LoginAsync(guest.User.Email!)).AccessToken };
        foreach (var url in new[] { $"/api/work-items/{item.Reference}", $"/api/work-items/{item.Id}/attachments", $"/api/correspondence/{letter.Reference}", Url(letter.Id, "activity") })
            (await GetAsync(url, guest)).Should().Be(HttpStatusCode.Forbidden, url);

        await FailAsync("WorkItem.PersonInvalid", HttpMethod.Post, "/api/work-items", owner, new CreateWorkItemRequest("Supplier claim", null,
            await LookupAsync(LookupLists.WorkItemCategories), owner.Id, null, [guest.Id], Priorities.Medium, Confidentiality.Restricted, null, null));
    }

    // ── people or "only me" (RR1) ──

    [Fact]
    public async Task A_restricted_record_names_its_people_or_says_only_me()
    {
        var owner = await PersonAsync(Writer);
        var reader = await PersonAsync(P.Inbox.Read);
        var category = await LookupAsync(LookupLists.WorkItemCategories);
        var alone = new CreateWorkItemRequest("Supplier claim", null, category, owner.Id, null, null, Priorities.Medium, Confidentiality.Restricted, null, null);
        await FailAsync("WorkItem.PeopleRequired", HttpMethod.Post, "/api/work-items", owner, alone);
        await OkAsync<CreateWorkItemResponse>(HttpMethod.Post, "/api/work-items", owner, alone with { OnlyMe = true });
        await OkAsync<CreateWorkItemResponse>(HttpMethod.Post, "/api/work-items", owner, alone with { ViewerIds = [reader.Id] });

        var open = await OkAsync<CreateWorkItemResponse>(HttpMethod.Post, "/api/work-items", owner, alone with { Confidentiality = Confidentiality.Internal });
        var version = (await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{open.Reference}", owner)).Version;
        var url = $"/api/work-items/{open.Id}/confidentiality";
        await FailAsync("WorkItem.PeopleRequired", HttpMethod.Put, url, owner, new ChangeConfidentialityRequest(Confidentiality.Restricted, null, version));
        await OkAsync<object>(HttpMethod.Put, url, owner, new ChangeConfidentialityRequest(Confidentiality.Restricted, null, version, [reader.Id]));
        (await GetAsync($"/api/work-items/{open.Reference}", reader)).Should().Be(HttpStatusCode.OK);

        var template = await TemplateAsync();
        await FailAsync("Report.PeopleRequired", HttpMethod.Post, "/api/reports", owner, Report(template.Id, Confidentiality.Restricted));
        await OkAsync<CreateReportResponse>(HttpMethod.Post, "/api/reports", owner, Report(template.Id, Confidentiality.Restricted, onlyMe: true));
        var report = await OkAsync<CreateReportResponse>(HttpMethod.Post, "/api/reports", owner, Report(template.Id, Confidentiality.Internal));
        var level = $"/api/reports/{report.Id}/confidentiality";
        await FailAsync("Report.PeopleRequired", HttpMethod.Post, level, owner, new ReportLevelRequest(Confidentiality.Restricted, "Private matter", report.Version));
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, level, owner, new ReportLevelRequest(Confidentiality.Restricted, "Private matter", report.Version, [reader.Id]));
        (await GetAsync($"/api/reports/{report.Reference}", reader)).Should().Be(HttpStatusCode.OK);
    }

    // ── the department manager (09 §3, §4) ──

    [Fact]
    public async Task The_manager_opens_every_record_without_being_on_it_and_it_is_recorded()
    {
        var owner = await PersonAsync(Writer);
        var manager = await ManagerAsync();
        var item = await ItemWithAsync(owner, Confidentiality.Restricted);
        var report = await OkAsync<CreateReportResponse>(HttpMethod.Post, "/api/reports", owner, Report((await TemplateAsync()).Id, Confidentiality.Restricted, onlyMe: true));
        var letter = await RegisterAsync(owner, Incoming(await TodayAsync(owner)));

        var seen = await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{item.Reference}", manager);
        seen.People.Should().NotContain(p => p.User.Id == manager.Id);
        seen.AllowedActions.Should().Contain(WorkItemActions.Edit);
        (await GetAsync($"/api/reports/{report.Reference}", manager)).Should().Be(HttpStatusCode.OK);
        (await DetailAsync(letter.Reference, manager)).AllowedActions.Should().NotBeEmpty();
        (await ListAsync(manager, "tab=all&pageSize=100")).Items.Should().Contain(l => l.Id == letter.Id);

        foreach (var (action, id) in new[] { (AuditAction.WorkItemRestrictedViewed, item.Id), (AuditAction.ReportConfidentialViewed, report.Id), (AuditAction.CorrespondenceViewed, letter.Id) })
            (await AuditAsync(action, id)).Should().ContainSingle(a => a.UserId == manager.Id).Which.Description.Should().Contain("full access");
        await DetailAsync(letter.Reference, owner);
        (await AuditAsync(AuditAction.CorrespondenceViewed, letter.Id)).Should().Contain(a => a.UserId == owner.Id && !a.Description!.Contains("full access"));
    }

    [Fact]
    public async Task The_managers_own_work_is_approved_by_default_and_nobody_elses()
    {
        var manager = await ManagerAsync();
        var worker = await PersonAsync(Writer);
        var approver = await PersonAsync([.. Approver, P.Reviews.Perform]);
        var today = await TodayAsync(manager);

        // letters
        var letter = await RegisterAsync(manager, Outgoing(today));
        await RefusedAsync("Correspondence.FileRequired", letter, "submit", manager, v => new SubmitLetterRequest(null, v));
        await FileAsync(manager, letter.Id);
        var approved = await DoAsync(letter, "submit", manager, v => new SubmitLetterRequest(null, v));
        approved.Status.Should().Be(CorrespondenceStatuses.Approved);
        (approved.Approval.ByDefault, approved.Approval.Approver!.Id).Should().Be((true, manager.Id));
        (await PendingAsync(letter.Id)).Should().BeEmpty();
        var facts = await Data.QueryAsync(db => db.KpiFacts.AsNoTracking().Where(f => f.SubjectId == letter.Id).Select(f => f.Kind).ToListAsync());
        facts.Should().Contain(KpiFactKinds.LetterApproved).And.NotContain(KpiFactKinds.ReviewDecided);
        await DoAsync(letter, "sent", manager, v => new MarkSentRequest(null, null, v));

        var theirs = await RegisterAsync(worker, Outgoing(today));
        await FileAsync(worker, theirs.Id);
        await RefusedAsync("Correspondence.ApproverInvalid", theirs, "submit", worker, v => new SubmitLetterRequest(null, v));
        (await DoAsync(theirs, "submit", worker, v => new SubmitLetterRequest(approver.Id, v))).Status.Should().Be(CorrespondenceStatuses.InApproval);
        var decided = await DoAsync(theirs, "decide", manager, v => new LetterDecisionRequest(CorrespondenceDecisions.Approve, null, v));
        (decided.Status, decided.Approval.ByDefault, decided.Approval.Approver!.Id).Should().Be((CorrespondenceStatuses.Approved, false, manager.Id));
        (await PendingAsync(theirs.Id)).Should().BeEmpty("the approver who was asked has nothing left to do");

        // reports: the steps are skipped
        var template = await TemplateAsync(new ReportTemplateStepRequest("Approval", "اعتماد", null, (await PersonAsync(P.Reports.Read, P.Approvals.Perform)).Id));
        async Task<(CreateReportResponse Report, uint Version)> DraftAsync(Person who)
        {
            var r = await OkAsync<CreateReportResponse>(HttpMethod.Post, "/api/reports", who, Report(template.Id, Confidentiality.Internal));
            var d = await OkAsync<ReportDetail>(HttpMethod.Get, $"/api/reports/{r.Reference}", who);
            await OkAsync<SectionSavedResponse>(HttpMethod.Put, $"/api/reports/{r.Id}/sections/findings", who, new SaveSectionRequest("Acceptable.", d.Sections.Single().Version));
            return (r, (await OkAsync<ReportDetail>(HttpMethod.Get, $"/api/reports/{r.Reference}", who)).Version);
        }
        var (mine, version) = await DraftAsync(manager);
        (await OkAsync<SubmitOptions>(HttpMethod.Get, $"/api/reports/{mine.Id}/submit/options", manager)).ApprovedByDefault.Should().BeTrue();
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{mine.Id}/submit", manager, new SubmitReportRequest(null, version));
        (await OkAsync<ReportDetail>(HttpMethod.Get, $"/api/reports/{mine.Reference}", manager)).Status.Should().Be(ReportStatuses.Approved);
        (await OkAsync<List<ApprovalHistoryItem>>(HttpMethod.Get, $"/api/reports/{mine.Id}/approval-history", manager)).Should().ContainSingle(h => h.Action == ReportApprovalActions.ApprovedByDefault);
        var (others, v2) = await DraftAsync(worker);
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{others.Id}/submit", worker, new SubmitReportRequest(null, v2));
        var waiting = await OkAsync<ReportDetail>(HttpMethod.Get, $"/api/reports/{others.Reference}", manager);
        waiting.Status.Should().Be(ReportStatuses.InApproval);
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{others.Id}/decide", manager, new ReportDecisionRequest(ReportDecisions.Approve, null, waiting.Version));
        (await PendingAsync(others.Id)).Should().BeEmpty();

        // tasks: done, though a review was asked
        async Task<TaskDetail> TaskAsync(Person who)
        {
            var t = await OkAsync<CreateTaskResponse>(HttpMethod.Post, "/api/tasks", manager, new CreateTaskRequest("Check the claim", null, await LookupAsync(LookupLists.TaskTypes),
                null, null, who.Id, true, approver.Id, null, Priorities.Medium, TaskComplexities.Simple, null, null, null, null, null, false, false));
            return await OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{t.Reference}", who);
        }
        var own = await TaskAsync(manager);
        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{own.Id}/complete", manager, new CompleteTaskRequest(1, own.Version));
        (await OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{own.Reference}", manager)).Status.Should().Be(TaskStatuses.Done);
        var given = await TaskAsync(worker);
        (await SendAsync(HttpMethod.Post, $"/api/tasks/{given.Id}/complete", worker, new CompleteTaskRequest(1, given.Version))).IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task Full_access_can_not_be_given_or_taken_by_hand_and_becoming_manager_raises_a_critical_event()
    {
        var admin = await PersonAsync([.. PermissionCatalog.ByKey.Keys.Where(k => k.StartsWith("permissions.", StringComparison.Ordinal) || k.StartsWith("roles.", StringComparison.Ordinal)
            || k.StartsWith("users.", StringComparison.Ordinal))]);
        var role = await Data.CreateRoleAsync(permissions: [P.WorkItems.Read]);
        var managers = await Data.CreateRoleAsync(isSystem: true, permissions: [P.WorkItems.Read, P.Records.FullAccess]);
        var user = await PersonAsync(P.Inbox.Read);

        foreach (var (method, url, body) in new (HttpMethod, string, object)[]
                 {
                     (HttpMethod.Patch, "/api/permissions/matrix", new MatrixCellRequest(role.Id, P.Records.FullAccess, true)),
                     (HttpMethod.Patch, "/api/permissions/matrix", new MatrixCellRequest(managers.Id, P.Records.FullAccess, false)),
                     (HttpMethod.Post, $"/api/users/{user.Id}/permissions/overrides", new OverrideRequest(P.Records.FullAccess, true, "Please", null)),
                     (HttpMethod.Post, $"/api/users/{user.Id}/permissions/overrides", new OverrideRequest(P.Records.FullAccess, false, "Please", null)),
                 })
            await FailAsync("Permission.Protected", method, url, admin, body);

        (await SendAsync(HttpMethod.Put, $"/api/users/{user.Id}/roles", admin, new SetUserRolesRequest([role.Id]))).IsSuccessStatusCode.Should().BeTrue();
        (await AuditAsync(AuditAction.FullAccessGiven, user.Id)).Should().BeEmpty();
        (await SendAsync(HttpMethod.Put, $"/api/users/{user.Id}/roles", admin, new SetUserRolesRequest([managers.Id]))).IsSuccessStatusCode.Should().BeTrue();
        (await AuditAsync(AuditAction.FullAccessGiven, user.Id)).Should().ContainSingle();
        AuditEventCatalog.All.Single(e => e.Action == AuditAction.FullAccessGiven).IsCritical.Should().BeTrue();
    }
}
