using System.Net;
using System.Net.Http.Json;
using Application.Abstractions.Notifications;
using Application.Abstractions.Pagination;
using Application.DTOs.Reports;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Reports;

/// <summary>Feature 09 phase 3 gate: templates, create, sections, basic approval, versions, issue, follow-ups, visibility, archive.</summary>
[Collection(ApiCollection.Name)]
public sealed class ReportTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    private static readonly string[] Writer = [P.WorkItems.Read, P.WorkItems.Create, P.Tasks.Read, P.Tasks.Create, P.Reports.Read, P.Reports.Create];
    private static readonly string[] Reader = [P.WorkItems.Read, P.Tasks.Read, P.Reports.Read];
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

    // ── tests ──

    [Fact]
    public async Task Two_step_approval_approves_issues_and_records_kpis()
    {
        var admin = await PersonAsync(Manager);
        var author = await PersonAsync(Writer);
        var first = await PersonAsync(Reader);
        var second = await PersonAsync(Reader);
        var role = await _data.QueryAsync(db => db.UserRoles.Where(r => r.UserId == first.Id).Select(r => r.RoleId).FirstAsync());
        var template = await TemplateAsync(admin, new ReportTemplateStepRequest("Legal review", "مراجعة قانونية", role, null),
            new ReportTemplateStepRequest("Final approval", "الاعتماد النهائي", null, second.Id));
        template.Steps.Should().HaveCount(2);

        var created = await CreateAsync(author, template.Id);
        created.Reference.Should().MatchRegex(@"^RPT-\d{4}-\d{4}$");
        var version = await FillAsync(created, author);

        var options = await OkAsync<SubmitOptions>(HttpMethod.Get, $"/api/reports/{created.Id}/submit/options", author);
        options.Steps[0].Candidates.Select(c => c.User.Id).Should().Contain(first.Id).And.NotContain(author.Id);
        options.Steps[1].FixedUser!.Id.Should().Be(second.Id);
        options.RequiredAttachments.Should().Contain("Signed contract");
        options.EmptyRequiredSections.Should().BeEmpty();

        var submitted = await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/submit", author,
            new SubmitReportRequest(new Dictionary<int, Guid> { [1] = first.Id }, version));
        (await PendingAsync(created.Id)).Should().ContainSingle(p => p.Kind == ReportPendingKinds.Approval && p.AssigneeUserId == first.Id && p.ResolvedAtUtc == null);

        // the second approver can see it (reader) but can't decide yet
        (await FailAsync(HttpMethod.Post, $"/api/reports/{created.Id}/decide", second,
            new ReportDecisionRequest(ReportDecisions.Approve, null, submitted.Version))).Code.Should().Be("Report.NotApprover");
        var decide = await DetailAsync(created.Reference, first);
        decide.AllowedActions.Should().Contain(ReportActions.Decide);
        decide.CurrentStep!.Position.Should().Be(1);
        var step1 = await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/decide", first,
            new ReportDecisionRequest(ReportDecisions.Approve, "Fine.", decide.Version));

        var pending = await PendingAsync(created.Id);
        pending.Should().Contain(p => p.Kind == ReportPendingKinds.Approval && p.AssigneeUserId == second.Id && p.ResolvedAtUtc == null);
        var counts = await OkAsync<ReportCounts>(HttpMethod.Get, "/api/reports/counts", second);
        counts.Decide.Should().Be(1);
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/decide", second,
            new ReportDecisionRequest(ReportDecisions.Approve, null, step1.Version));

        var approved = await DetailAsync(created.Reference, author);
        approved.Status.Should().Be(ReportStatuses.Approved);
        approved.ApprovedVersion.Should().Be(1);
        approved.Steps.Should().OnlyContain(s => s.State == "approved");
        approved.AllowedActions.Should().Contain([ReportActions.Issue, ReportActions.Revise, ReportActions.CreateFollowUp]);
        var history = await OkAsync<List<ApprovalHistoryItem>>(HttpMethod.Get, $"/api/reports/{created.Id}/approval-history", author);
        history.Select(h => h.Action).Should().Equal(ReportApprovalActions.Submitted, ReportApprovalActions.Approved, ReportApprovalActions.Approved);

        var facts = await FactsAsync(created.Id);
        facts.Should().ContainSingle(f => f.Kind == KpiFactKinds.ReportSubmitted && f.UserId == author.Id);
        facts.Should().ContainSingle(f => f.Kind == KpiFactKinds.ReportDecided);
        facts.Count(f => f.Kind == KpiFactKinds.ReviewDecided && f.SubjectKind == KpiSubjectKinds.Report).Should().Be(2);

        var issued = await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/issue", author,
            new IssueReportRequest(null, null, null, approved.Version));
        (await DetailAsync(created.Reference, author)).Status.Should().Be(ReportStatuses.Issued);
        var versions = await OkAsync<List<ReportVersionItem>>(HttpMethod.Get, $"/api/reports/{created.Id}/versions", first);
        versions.Should().ContainSingle(v => v.VersionNumber == 1 && v.Status == ReportVersionStatuses.Approved && v.IssuedOn != null);
        issued.Version.Should().NotBe(0u);
    }

    [Fact]
    public async Task Return_needs_a_note_and_resubmit_starts_at_step_one_counting_one_version()
    {
        var admin = await PersonAsync(Manager);
        var author = await PersonAsync(Writer);
        var approver = await PersonAsync(Reader);
        var template = await TemplateAsync(admin, new ReportTemplateStepRequest("Approval", "اعتماد", null, approver.Id));
        var created = await CreateAsync(author, template.Id);
        var version = await FillAsync(created, author);
        var submitted = await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/submit", author,
            new SubmitReportRequest(null, version));

        (await FailAsync(HttpMethod.Post, $"/api/reports/{created.Id}/decide", approver,
            new ReportDecisionRequest(ReportDecisions.Return, null, submitted.Version))).Code.Should().Be("Report.NoteRequired");
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/decide", approver,
            new ReportDecisionRequest(ReportDecisions.Return, "Add the payment terms.", submitted.Version));

        var draft = await DetailAsync(created.Reference, author);
        draft.Status.Should().Be(ReportStatuses.Draft);
        draft.ReturnsCount.Should().Be(1);
        draft.LastReturnNote.Should().Be("Add the payment terms.");
        (await PendingAsync(created.Id)).Should().ContainSingle(p => p.Kind == ReportPendingKinds.Revise && p.AssigneeUserId == author.Id && p.ResolvedAtUtc == null);

        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/submit", author, new SubmitReportRequest(null, draft.Version));
        var again = await DetailAsync(created.Reference, approver);
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/decide", approver,
            new ReportDecisionRequest(ReportDecisions.Approve, null, again.Version));

        var facts = await FactsAsync(created.Id);
        facts.Should().ContainSingle(f => f.Kind == KpiFactKinds.ReportSubmitted);
        (await PendingAsync(created.Id)).Should().OnlyContain(p => p.ResolvedAtUtc != null);
        var versions = await OkAsync<List<ReportVersionItem>>(HttpMethod.Get, $"/api/reports/{created.Id}/versions", author);
        versions.Should().ContainSingle().Which.Returns.Should().Be(1);
    }

    [Fact]
    public async Task Writers_cannot_approve_and_recall_cancels_the_waiting_action()
    {
        var admin = await PersonAsync(Manager);
        var author = await PersonAsync(Writer);
        var helper = await PersonAsync(Writer);
        var template = await TemplateAsync(admin, new ReportTemplateStepRequest("Approval", "اعتماد", null, helper.Id));
        var created = await CreateAsync(author, template.Id, contributors: [helper.Id]);
        var version = await FillAsync(created, author);
        (await FailAsync(HttpMethod.Post, $"/api/reports/{created.Id}/submit", author, new SubmitReportRequest(null, version)))
            .Code.Should().Be("Report.SelfDecision");

        var other = await PersonAsync(Reader);
        await OkAsync<ReportVersionResponse>(HttpMethod.Put, $"/api/reports/{created.Id}/people", author, new ReportPeopleRequest([], [], version));
        var d = await DetailAsync(created.Reference, author);
        var template2 = await TemplateAsync(admin, new ReportTemplateStepRequest("Approval", "اعتماد", null, other.Id));
        var created2 = await CreateAsync(author, template2.Id);
        var v2 = await FillAsync(created2, author);
        var submitted = await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created2.Id}/submit", author, new SubmitReportRequest(null, v2));
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created2.Id}/recall", author, new { version = submitted.Version });
        (await PendingAsync(created2.Id)).Should().OnlyContain(p => p.ResolvedAtUtc != null);
        (await DetailAsync(created2.Reference, author)).Status.Should().Be(ReportStatuses.Draft);
        d.Contributors.Should().BeEmpty();
    }

    [Fact]
    public async Task Section_save_conflict_returns_the_other_text_and_finalise_without_steps()
    {
        var admin = await PersonAsync(Manager);
        var author = await PersonAsync(Writer);
        var helper = await PersonAsync(Writer);
        var template = await TemplateAsync(admin);
        var created = await CreateAsync(author, template.Id, contributors: [helper.Id]);
        var start = (await DetailAsync(created.Reference, author)).Sections.Single(s => s.Key == "conclusion").Version;

        await OkAsync<SectionSavedResponse>(HttpMethod.Put, $"/api/reports/{created.Id}/sections/conclusion", helper, new SaveSectionRequest("Helper text", start));
        var response = await SendAsync(HttpMethod.Put, $"/api/reports/{created.Id}/sections/conclusion", author, new SaveSectionRequest("Author text", start));
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Helper text");

        var d = await DetailAsync(created.Reference, author);
        d.AllowedActions.Should().Contain(ReportActions.Finalise).And.NotContain(ReportActions.Submit);
        (await FailAsync(HttpMethod.Post, $"/api/reports/{created.Id}/finalise", author, new { version = d.Version }))
            .Code.Should().Be("Report.RequiredSectionEmpty");
        var version = await FillAsync(created, author);
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/finalise", author, new { version });
        (await DetailAsync(created.Reference, author)).Status.Should().Be(ReportStatuses.Approved);
        var facts = await FactsAsync(created.Id);
        facts.Should().ContainSingle(f => f.Kind == KpiFactKinds.ReportSubmitted);
        facts.Should().NotContain(f => f.Kind == KpiFactKinds.ReportDecided);
    }

    [Fact]
    public async Task Revise_keeps_the_version_in_force_for_readers_and_discard_restores_it()
    {
        var admin = await PersonAsync(Manager);
        var author = await PersonAsync(Writer);
        var reader = await PersonAsync(Reader);
        var template = await TemplateAsync(admin);
        var created = await CreateAsync(author, template.Id);
        var version = await FillAsync(created, author);
        var final = await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/finalise", author, new { version });

        var revised = await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/revise", author,
            new ReasonRequest("New facts arrived.", final.Version));
        var draft = await DetailAsync(created.Reference, author);
        draft.IsRevision.Should().BeTrue();
        draft.VersionNumber.Should().Be(2);
        var findings = draft.Sections.Single(s => s.Key == "findings");
        await OkAsync<SectionSavedResponse>(HttpMethod.Put, $"/api/reports/{created.Id}/sections/findings", author,
            new SaveSectionRequest("Changed text", findings.Version));

        var seen = await DetailAsync(created.Reference, reader);
        seen.ShowingVersion.Should().Be(1);
        seen.Sections.Single(s => s.Key == "findings").Body.Should().Contain("acceptable");

        var now = await DetailAsync(created.Reference, author);
        (await FailAsync(HttpMethod.Post, $"/api/reports/{created.Id}/cancel", author, new ReasonRequest("Not needed", now.Version)))
            .Code.Should().Be("Report.UseDiscardRevision");
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/discard-revision", author, new { version = now.Version });
        var back = await DetailAsync(created.Reference, author);
        back.Status.Should().Be(ReportStatuses.Approved);
        back.VersionNumber.Should().Be(1);
        back.Sections.Single(s => s.Key == "findings").Body.Should().Contain("acceptable");
        revised.Version.Should().NotBe(0u);
    }

    [Fact]
    public async Task Confidential_reports_are_hidden_from_other_employees_and_follow_ups_respect_RP12()
    {
        var admin = await PersonAsync(Manager);
        var author = await PersonAsync(Writer);
        var outsider = await PersonAsync(Writer);
        await FollowUpTypeAsync();
        var template = await TemplateAsync(admin);
        var created = await CreateAsync(author, template.Id, level: Confidentiality.Restricted);

        (await FailAsync(HttpMethod.Get, $"/api/reports/{created.Reference}", outsider)).Status.Should().Be(HttpStatusCode.NotFound);
        var list = await OkAsync<PagedResult<ReportListItem>>(HttpMethod.Get, "/api/reports?tab=all", outsider);
        list.Items.Should().NotContain(r => r.Id == created.Id);
        (await FailAsync(HttpMethod.Get, $"/api/reports/{created.Reference}", admin)).Status.Should().Be(HttpStatusCode.NotFound, "managing reports does not open them");
        (await DetailAsync(created.Reference, author)).EffectiveLevel.Should().Be(Confidentiality.Restricted);

        var version = await FillAsync(created, author);
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/finalise", author, new { version });
        var detail = await DetailAsync(created.Reference, author);
        var rec = detail.Recommendations[0];
        (await FailAsync(HttpMethod.Post, $"/api/reports/{created.Id}/recommendations/{rec.Id}/follow-up", author,
            new FollowUpRequest("Limit liability", null, null, null, author.Id, null, null, null))).Code.Should().Be("Report.FollowUpNeedsItem");

        // an internal report on an item: follow-up task goes on the item and is linked once
        var item = await ItemAsync(author);
        var onItem = await CreateAsync(author, template.Id, item.Id);
        var v2 = await FillAsync(onItem, author);
        await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{onItem.Id}/finalise", author, new { version = v2 });
        var r2 = (await DetailAsync(onItem.Reference, author)).Recommendations[1];
        var task = await OkAsync<FollowUpResponse>(HttpMethod.Post, $"/api/reports/{onItem.Id}/recommendations/{r2.Id}/follow-up", author,
            new FollowUpRequest("Add the termination notice", null, null, null, author.Id, null, null, null));
        (await FailAsync(HttpMethod.Post, $"/api/reports/{onItem.Id}/recommendations/{r2.Id}/follow-up", author,
            new FollowUpRequest("Again", null, null, null, null, null, null, null))).Code.Should().Be("Report.FollowUpExists");
        var linked = await _data.QueryAsync(db => db.Tasks.AsNoTracking().FirstAsync(t => t.Id == task.TaskId));
        linked.SourceReportId.Should().Be(onItem.Id);
        linked.WorkItemId.Should().Be(item.Id);
        var after = await DetailAsync(onItem.Reference, author);
        after.Recommendations[1].FollowUp!.Reference.Should().Be(task.TaskReference);
        after.FollowUps.Total.Should().Be(1);
        var forItem = await OkAsync<List<ReportListItem>>(HttpMethod.Get, $"/api/work-items/{item.Id}/reports", author);
        forItem.Should().ContainSingle(r => r.Id == onItem.Id);
    }

    [Fact]
    public async Task Cancel_archive_and_delete_wait_for_the_archive_period()
    {
        var admin = await PersonAsync(Manager);
        var author = await PersonAsync(Writer);
        var template = await TemplateAsync(admin);
        var created = await CreateAsync(author, template.Id);
        var d = await DetailAsync(created.Reference, author);
        var cancelled = await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/cancel", author,
            new ReasonRequest("Not needed any more.", d.Version));
        (await FailAsync(HttpMethod.Post, $"/api/reports/{created.Id}/archive", author, new ReasonRequest("Done.", cancelled.Version)))
            .Status.Should().Be(HttpStatusCode.Forbidden);
        var archived = await OkAsync<ReportVersionResponse>(HttpMethod.Post, $"/api/reports/{created.Id}/archive", admin,
            new ReasonRequest("Done with it.", cancelled.Version));
        (await DetailAsync(created.Reference, admin)).Archive.Should().NotBeNull();
        var preview = await OkAsync<ReportDeletePreview>(HttpMethod.Get, $"/api/reports/{created.Id}/delete-preview", admin);
        preview.Versions.Should().Be(0);
        (await FailAsync(HttpMethod.Post, $"/api/reports/{created.Id}/delete", admin,
            new DeleteReportRequest("Clean up the archive.", created.Reference, TestDataBuilder.Password))).Code.Should().Be("Report.DeleteTooEarly");
        archived.Version.Should().NotBe(0u);
    }

    [Fact]
    public async Task Template_names_are_unique_among_active_templates_and_settings_validate()
    {
        var admin = await PersonAsync(Manager);
        var template = await TemplateAsync(admin);
        var type = await LookupAsync(LookupLists.ReportTypes);
        (await FailAsync(HttpMethod.Post, "/api/report-templates", admin,
            new SaveReportTemplateRequest(template.NameEn.ToUpperInvariant(), "اسم آخر", null, type, null, [Text("body")], null)))
            .Code.Should().Be("ReportTemplate.NameTaken");
        (await FailAsync(HttpMethod.Post, "/api/report-templates", admin,
            new SaveReportTemplateRequest("Another one", "واحد آخر", null, type, null, [Recs, Recs with { Key = "more" }], null)))
            .Status.Should().Be(HttpStatusCode.BadRequest);
        var copy = await OkAsync<ReportTemplateDetail>(HttpMethod.Post, $"/api/report-templates/{template.Id}/copy", admin);
        copy.IsActive.Should().BeFalse();
        var meta = await OkAsync<ReportMeta>(HttpMethod.Get, "/api/reports/meta", admin);
        meta.Templates.Should().Contain(t => t.Id == template.Id).And.NotContain(t => t.Id == copy.Id);

        var settings = await _client.SendAsBearerAsync(HttpMethod.Put, "/api/admin/report-settings", admin.Token, new UpdateReportSettingsRequest(0, 3, 30));
        settings.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
