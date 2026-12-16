using System.Net;
using System.Net.Http.Json;
using Application.DTOs.Routings;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Infrastructure.Kpis;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Kpis;

/// <summary>Feature 08 phase 3 gate: each event writes the right fact, reopen removes it, Q8 keep / remove, backfill idempotent.</summary>
[Collection(ApiCollection.Name)]
public sealed class KpiFactTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    private static readonly string[] Employee = [P.Inbox.Read, P.WorkItems.Read, P.WorkItems.Create, P.Tasks.Read, P.Tasks.Create];
    private static readonly string[] Supervisor = [.. Employee, P.Reviews.Perform];
    private static readonly string[] Manager =
        [P.Inbox.Read, P.WorkItems.Read, P.WorkItems.Create, P.WorkItems.Manage, P.WorkItems.Archive, P.WorkItems.Delete,
         P.WorkItems.CloseWithoutApproval, P.Tasks.Read, P.Tasks.Create, P.Tasks.Assign, P.Tasks.ReadAll, P.Tasks.Archive, P.Tasks.Delete,
         P.Records.ViewConfidential];

    private sealed record Person(ApplicationUser User, string Token)
    {
        public Guid Id => User.Id;
    }

    private async Task<Person> PersonAsync(params string[] permissions)
    {
        var user = await _data.CreateUserWithPermissionsAsync(permissions);
        return new Person(user, (await _client.LoginAsync(user.Email!)).AccessToken);
    }

    private async Task<Guid> LookupAsync(string list)
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var item = LookupItem.Create(list, "k_" + suffix, "KPI " + suffix, "مؤشر " + suffix, null, 1);
        await _data.ExecuteAsync(async db => { db.LookupItems.Add(item); await db.SaveChangesAsync(); });
        return item.Id;
    }

    private async Task<T> OkAsync<T>(HttpMethod method, string url, Person who, object? body = null)
    {
        var response = await _client.SendAsBearerAsync(method, url, who.Token, body);
        response.IsSuccessStatusCode.Should().BeTrue($"{method} {url}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(AuthApi.Json))!;
    }

    private async Task NoContentAsync(HttpMethod method, string url, Person who, object? body = null)
    {
        var response = await _client.SendAsBearerAsync(method, url, who.Token, body);
        response.IsSuccessStatusCode.Should().BeTrue($"{method} {url}: {await response.Content.ReadAsStringAsync()}");
    }

    private async Task<CreateWorkItemResponse> ItemAsync(Person owner, string level = Confidentiality.Internal, Guid[]? members = null) =>
        await OkAsync<CreateWorkItemResponse>(HttpMethod.Post, "/api/work-items", owner,
            new CreateWorkItemRequest("Lease renewal file", "Details", await LookupAsync(LookupLists.WorkItemCategories), owner.Id, members, null,
                Priorities.Medium, level, null, null));

    private async Task<CreateTaskResponse> TaskAsync(Person creator, Guid? itemId, Guid assignee, bool review = false, DateOnly? due = null) =>
        await OkAsync<CreateTaskResponse>(HttpMethod.Post, "/api/tasks", creator,
            new CreateTaskRequest("Draft the notice", "Details", await LookupAsync(LookupLists.TaskTypes), itemId, null, assignee, review, null, null,
                Priorities.High, TaskComplexities.Moderate, null, due, 2m, null, null, false, false));

    private Task<TaskDetail> DetailAsync(string reference, Person who) => OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{reference}", who);

    /// <summary>Start then complete (or submit for review) as the assignee.</summary>
    private async Task<uint> FinishAsync(CreateTaskResponse task, Person worker, bool review = false)
    {
        var d = await DetailAsync(task.Reference, worker);
        var started = await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/start", worker, new { version = d.Version });
        return review
            ? (await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/submit-review", worker,
                new SubmitReviewRequest(null, "Ready", started.Version))).Version
            : (await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/complete", worker,
                new { version = started.Version })).Version;
    }

    private Task<List<KpiFact>> FactsAsync(params Guid[] subjects) =>
        _data.QueryAsync(db => db.KpiFacts.AsNoTracking().Where(f => subjects.Contains(f.SubjectId) || subjects.Contains(f.RecordId)).ToListAsync());

    [Fact]
    public async Task Completing_a_task_writes_assigned_and_finished_facts_and_reopen_removes_the_completion()
    {
        var lead = await PersonAsync(Manager);
        var worker = await PersonAsync(Employee);
        var task = await TaskAsync(lead, null, worker.Id, due: DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30));

        var facts = await FactsAsync(task.Id);
        facts.Should().ContainSingle(f => f.Kind == KpiFactKinds.TaskAssigned && f.UserId == worker.Id && f.Source == KpiFactSources.Live);

        var version = await FinishAsync(task, worker);
        facts = await FactsAsync(task.Id);
        var finished = facts.Should().ContainSingle(f => f.Kind == KpiFactKinds.TaskFinished).Subject;
        finished.UserId.Should().Be(worker.Id);
        finished.Outcome.Should().Be(KpiOutcomes.Done);
        finished.OnTime.Should().BeTrue();
        finished.WorkingMinutes.Should().NotBeNull();
        finished.Level.Should().Be(Confidentiality.Internal);
        finished.Complexity.Should().Be(TaskComplexities.Moderate);

        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/reopen", lead, new ReasonRequest("Missing a clause", version));
        (await FactsAsync(task.Id)).Should().NotContain(f => f.Kind == KpiFactKinds.TaskFinished, "a reopened task leaves the KPIs (K11)");

        var d = await DetailAsync(task.Reference, worker);
        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/complete", worker, new { version = d.Version });
        (await FactsAsync(task.Id)).Where(f => f.Kind == KpiFactKinds.TaskFinished).Should().ContainSingle();
    }

    [Fact]
    public async Task Reassigning_credits_the_new_person_with_an_assignment()
    {
        var lead = await PersonAsync(Manager);
        var first = await PersonAsync(Employee);
        var second = await PersonAsync(Employee);
        var task = await TaskAsync(lead, null, first.Id);
        var d = await DetailAsync(task.Reference, lead);
        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/assign", lead, new AssignTaskRequest(second.Id, null, d.Version));

        var assigned = (await FactsAsync(task.Id)).Where(f => f.Kind == KpiFactKinds.TaskAssigned).Select(f => f.UserId).ToList();
        assigned.Should().BeEquivalentTo([first.Id, second.Id]);
    }

    [Fact]
    public async Task Review_decision_is_credited_to_the_reviewer_with_its_turnaround()
    {
        var owner = await PersonAsync(Employee);
        var supervisor = await PersonAsync(Supervisor);
        var item = await ItemAsync(owner, members: [supervisor.Id]);
        var task = await TaskAsync(owner, item.Id, owner.Id, review: true);
        var version = await FinishAsync(task, owner, review: true);

        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/review", supervisor,
            new ReviewDecisionRequest(ReviewDecisions.Approve, "Fine", version));

        var facts = await FactsAsync(task.Id);
        var review = facts.Should().ContainSingle(f => f.Kind == KpiFactKinds.ReviewDecided).Subject;
        review.UserId.Should().Be(supervisor.Id);
        review.Outcome.Should().Be(KpiOutcomes.Approved);
        review.WorkingMinutes.Should().NotBeNull();
        review.WorkItemId.Should().Be(item.Id);
        facts.Should().ContainSingle(f => f.Kind == KpiFactKinds.TaskFinished && f.UserId == owner.Id && f.Reviewed == true);
    }

    [Fact]
    public async Task Closing_an_item_writes_its_result_and_the_cancelled_tasks_and_reopen_removes_the_result()
    {
        var owner = await PersonAsync(Manager);
        var worker = await PersonAsync(Employee);
        var item = await ItemAsync(owner, members: [worker.Id]);
        var task = await TaskAsync(owner, item.Id, worker.Id);
        var wi = await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{item.Reference}", owner);
        await OkAsync<CloseWorkItemResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/close", owner,
            new CloseWorkItemRequest("Settled", "Client withdrew", null, wi.Version));

        var facts = await FactsAsync(item.Id, task.Id);
        facts.Should().ContainSingle(f => f.Kind == KpiFactKinds.WorkItemFinished && f.UserId == owner.Id && f.Outcome == KpiOutcomes.Closed);
        facts.Should().ContainSingle(f => f.Kind == KpiFactKinds.TaskFinished && f.UserId == worker.Id && f.Outcome == KpiOutcomes.Cancelled);

        wi = await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{item.Reference}", owner);
        await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/reopen", owner, new ReasonRequest("New documents", wi.Version));
        (await FactsAsync(item.Id)).Should().NotContain(f => f.Kind == KpiFactKinds.WorkItemFinished);
    }

    [Fact]
    public async Task Completing_a_routing_writes_a_response_fact_for_the_recipient()
    {
        var sender = await PersonAsync(Employee);
        var to = await PersonAsync(Employee);
        var item = await ItemAsync(sender);
        var sent = await OkAsync<SendRoutingResponse>(HttpMethod.Post, "/api/routings", sender,
            new SendRoutingRequest(RoutingSubjectKinds.WorkItem, item.Id, RoutingPurposes.Action, [to.Id], "Please check", null, null, null, false));
        var id = sent.Routings[0].Id;
        var version = await _data.QueryAsync(db => db.Routings.Where(r => r.Id == id).Select(r => r.Version).SingleAsync());
        await OkAsync<RoutingVersionResponse>(HttpMethod.Post, $"/api/routings/{id}/complete", to, new CompleteRoutingRequest("Checked", version));

        var fact = (await FactsAsync(id)).Should().ContainSingle(f => f.Kind == KpiFactKinds.RoutingFinished).Subject;
        fact.UserId.Should().Be(to.Id);
        fact.Outcome.Should().Be(KpiOutcomes.Completed);
        fact.Purpose.Should().Be(RoutingPurposes.Action);
        fact.WorkItemId.Should().Be(item.Id);
    }

    // ── Q8 delete ──

    private async Task<(CreateWorkItemResponse Item, CreateTaskResponse Task)> ArchivedItemWithDoneTaskAsync(Person owner, Person worker)
    {
        var item = await ItemAsync(owner, Confidentiality.Confidential, members: [worker.Id]);
        var task = await TaskAsync(owner, item.Id, worker.Id);
        await FinishAsync(task, worker);
        var wi = await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{item.Reference}", owner);
        await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/cancel", owner, new ReasonRequest("Duplicate file", wi.Version));
        wi = await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{item.Reference}", owner);
        await OkAsync<VersionResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/archive", owner, new ReasonRequest("Filed", wi.Version));
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE lawms.work_items SET archived_at_utc = now() - make_interval(days => 400) WHERE id = {item.Id}"));
        return (item, task);
    }

    [Fact]
    public async Task Deleting_an_item_keeps_its_KPI_history_by_default_with_the_level_snapshot()
    {
        var owner = await PersonAsync(Manager);
        var worker = await PersonAsync(Employee);
        var (item, task) = await ArchivedItemWithDoneTaskAsync(owner, worker);
        (await FactsAsync(item.Id, task.Id)).Should().HaveCountGreaterThanOrEqualTo(3);

        await NoContentAsync(HttpMethod.Delete, $"/api/work-items/{item.Id}", owner,
            new DeleteWorkItemRequest("Duplicate registration", item.Reference, TestDataBuilder.Password));

        var kept = await FactsAsync(item.Id, task.Id);
        kept.Should().Contain(f => f.Kind == KpiFactKinds.TaskFinished && f.UserId == worker.Id);
        kept.Should().OnlyContain(f => f.WorkItemId == null && f.Level == Confidentiality.Confidential);
        var tombstone = await _data.QueryAsync(db => db.DeletedRecords.AsNoTracking().SingleAsync(d => d.RecordId == item.Id));
        tombstone.KpiHistory.Should().Be(KpiHistoryChoices.Keep);
        tombstone.KpiFactsRemoved.Should().BeNull();
    }

    [Fact]
    public async Task Deleting_an_item_with_remove_drops_its_KPI_facts_and_records_the_choice()
    {
        var owner = await PersonAsync(Manager);
        var worker = await PersonAsync(Employee);
        var (item, task) = await ArchivedItemWithDoneTaskAsync(owner, worker);
        var before = (await FactsAsync(item.Id, task.Id)).Count;

        var bad = await _client.SendAsBearerAsync(HttpMethod.Delete, $"/api/work-items/{item.Id}", owner.Token,
            new DeleteWorkItemRequest("Duplicate registration", item.Reference, TestDataBuilder.Password, "forget"));
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await bad.ErrorCodeAsync()).Should().Be("Kpi.HistoryChoiceInvalid");

        await NoContentAsync(HttpMethod.Delete, $"/api/work-items/{item.Id}", owner,
            new DeleteWorkItemRequest("Duplicate registration", item.Reference, TestDataBuilder.Password, KpiHistoryChoices.Remove));

        (await FactsAsync(item.Id, task.Id)).Should().BeEmpty();
        var tombstone = await _data.QueryAsync(db => db.DeletedRecords.AsNoTracking().SingleAsync(d => d.RecordId == item.Id));
        tombstone.KpiHistory.Should().Be(KpiHistoryChoices.Remove);
        tombstone.KpiFactsRemoved.Should().Be(before);
    }

    [Fact]
    public async Task Deleting_a_standalone_task_with_remove_drops_its_facts()
    {
        var lead = await PersonAsync(Manager);
        var task = await TaskAsync(lead, null, lead.Id);
        var version = await FinishAsync(task, lead);
        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/archive", lead, new ReasonRequest("Filed", version));
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE lawms.tasks SET archived_at_utc = now() - make_interval(days => 400) WHERE id = {task.Id}"));

        await NoContentAsync(HttpMethod.Post, $"/api/tasks/{task.Id}/delete", lead,
            new DeleteTaskRequest("Created by mistake", task.Reference, TestDataBuilder.Password, KpiHistoryChoices.Remove));

        (await FactsAsync(task.Id)).Should().BeEmpty();
        (await _data.QueryAsync(db => db.DeletedRecords.AsNoTracking().SingleAsync(d => d.RecordId == task.Id))).KpiHistory
            .Should().Be(KpiHistoryChoices.Remove);
    }

    // ── backfill ──

    [Fact]
    public async Task Backfill_rebuilds_missing_facts_once_and_a_second_run_adds_nothing()
    {
        var owner = await PersonAsync(Employee);
        var supervisor = await PersonAsync(Supervisor);
        var item = await ItemAsync(owner, members: [supervisor.Id]);
        var task = await TaskAsync(owner, item.Id, owner.Id, review: true);
        var version = await FinishAsync(task, owner, review: true);
        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/review", supervisor,
            new ReviewDecisionRequest(ReviewDecisions.Approve, null, version));
        var live = (await FactsAsync(task.Id)).Select(f => (f.Kind, f.UserId)).OrderBy(x => x.Kind).ToList();

        // As if the records came from before feature 08.
        await _data.ExecuteAsync(db => db.KpiFacts.Where(f => f.SubjectId == task.Id).ExecuteDeleteAsync());

        async Task<int> RunAsync()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IKpiBackfill>().RunAsync(force: true);
        }

        (await RunAsync()).Should().BeGreaterThanOrEqualTo(3);
        var rebuilt = await FactsAsync(task.Id);
        rebuilt.Should().OnlyContain(f => f.Source == KpiFactSources.Backfill);
        rebuilt.Select(f => (f.Kind, f.UserId)).OrderBy(x => x.Kind).Should().Equal(live);

        await RunAsync();
        (await FactsAsync(task.Id)).Should().HaveCount(rebuilt.Count, "the backfill is idempotent");
        (await _data.QueryAsync(db => db.KpiSettings.AsNoTracking().SingleAsync())).BackfilledAtUtc.Should().NotBeNull();
    }
}
