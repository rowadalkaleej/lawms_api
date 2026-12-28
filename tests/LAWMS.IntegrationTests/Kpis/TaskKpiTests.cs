using System.Net;
using System.Net.Http.Json;
using Application.DTOs.Kpis;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Kpis;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Kpis;

/// <summary>Feature 08 phase 3b gate: excused delays (X11), time entries and timer (X12), evaluation (Q22) and blind self-assessment (X13).</summary>
[Collection(ApiCollection.Name)]
public sealed class TaskKpiTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    private static readonly string[] Employee = [P.Inbox.Read, P.WorkItems.Read, P.WorkItems.Create, P.Tasks.Read, P.Tasks.Create];
    private static readonly string[] Supervisor = [.. Employee, P.Reviews.Perform];
    private static readonly string[] Evaluator = [.. Employee, P.Tasks.Evaluate];
    private static readonly string[] Manager =
        [P.Inbox.Read, P.WorkItems.Read, P.WorkItems.Create, P.WorkItems.Manage, P.WorkItems.Archive, P.WorkItems.Delete,
         P.WorkItems.CloseWithoutApproval, P.Tasks.Read, P.Tasks.Create, P.Tasks.Assign, P.Tasks.ReadAll, P.Tasks.Archive, P.Tasks.Delete];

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
                Priorities.Medium, level, null, null, OnlyMe: true));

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

    private async Task<(HttpStatusCode Status, string? Code)> FailAsync(HttpMethod method, string url, Person who, object? body = null)
    {
        var response = await _client.SendAsBearerAsync(method, url, who.Token, body);
        response.IsSuccessStatusCode.Should().BeFalse($"{method} {url} should fail: {await response.Content.ReadAsStringAsync()}");
        return (response.StatusCode, await response.ErrorCodeAsync());
    }

    private Task<decimal?> ActualHoursAsync(Guid taskId) =>
        _data.QueryAsync(db => db.Tasks.AsNoTracking().Where(t => t.Id == taskId).Select(t => t.ActualHours).SingleAsync());

    // ── X12 time ──

    [Fact]
    public async Task Time_entries_and_the_timer_keep_actual_hours_as_the_logged_sum()
    {
        var lead = await PersonAsync(Manager);
        var worker = await PersonAsync(Employee);
        var outsider = await PersonAsync(Employee);
        var task = await TaskAsync(lead, null, worker.Id);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));

        var entry = await OkAsync<TimeEntryDto>(HttpMethod.Post, $"/api/tasks/{task.Id}/time-entries", worker, new TimeEntryRequest(today, 90, "Research"));
        entry.CanEdit.Should().BeTrue();
        (await ActualHoursAsync(task.Id)).Should().Be(1.5m);
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{task.Id}/time-entries", worker, new TimeEntryRequest(today, 0, null))).Code
            .Should().Be("Kpi.TimeInvalid");
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{task.Id}/time-entries", worker, new TimeEntryRequest(today.AddDays(2), 30, null))).Code
            .Should().Be("Kpi.TimeInvalid");
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{task.Id}/time-entries", outsider, new TimeEntryRequest(today, 30, null))).Status
            .Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);

        await OkAsync<TimeEntryDto>(HttpMethod.Patch, $"/api/tasks/{task.Id}/time-entries/{entry.Id}", worker, new TimeEntryRequest(today, 120, null));
        (await ActualHoursAsync(task.Id)).Should().Be(2m);

        var running = await OkAsync<TimeEntryDto>(HttpMethod.Post, $"/api/tasks/{task.Id}/timer/start", worker);
        running.Minutes.Should().BeNull();
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{task.Id}/timer/start", worker)).Code.Should().Be("Kpi.TimerRunning");
        (await OkAsync<RunningTimer>(HttpMethod.Get, "/api/me/timer", worker)).TaskId.Should().Be(task.Id);
        var stopped = await OkAsync<TimeEntryDto>(HttpMethod.Post, $"/api/tasks/{task.Id}/timer/stop", worker);
        stopped.Minutes.Should().Be(1);
        (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/me/timer", worker.Token)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // F06 "actual hours" on complete adds the missing time as an entry (Q39).
        var d = await DetailAsync(task.Reference, worker);
        var started = await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/start", worker, new { version = d.Version });
        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{task.Id}/complete", worker, new { version = started.Version, actualHours = 4m });
        (await ActualHoursAsync(task.Id)).Should().Be(4m);
        var list = await OkAsync<TimeEntryList>(HttpMethod.Get, $"/api/tasks/{task.Id}/time-entries", lead);
        list.TotalMinutes.Should().Be(240);
        list.Entries.Should().HaveCount(3);

        await NoContentAsync(HttpMethod.Delete, $"/api/tasks/{task.Id}/time-entries/{entry.Id}", lead);   // correction by tasks.assign
        (await ActualHoursAsync(task.Id)).Should().Be(2m);
        (await _data.QueryAsync(db => db.AuditLogs.AsNoTracking().AnyAsync(a => a.Action == AuditAction.TimeEntryCorrected && a.EntityId == task.Id.ToString())))
            .Should().BeTrue();
    }

    // ── X11 excused delays ──

    [Fact]
    public async Task Late_task_delay_excused_by_a_supervisor_counts_as_on_time()
    {
        var owner = await PersonAsync(Employee);
        var supervisor = await PersonAsync(Supervisor);
        var worker = await PersonAsync(Employee);
        var item = await ItemAsync(owner, members: [supervisor.Id, worker.Id]);
        var task = await TaskAsync(owner, item.Id, worker.Id);
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE lawms.tasks SET start_date = (now() AT TIME ZONE 'Asia/Riyadh')::date - 10, due_date = (now() AT TIME ZONE 'Asia/Riyadh')::date - 3, original_due_date = (now() AT TIME ZONE 'Asia/Riyadh')::date - 3 WHERE id = {task.Id}"));
        await FinishAsync(task, worker);
        var fact = (await FactsAsync(task.Id)).Single(f => f.Kind == KpiFactKinds.TaskFinished);
        fact.OnTime.Should().BeFalse();

        (await FailAsync(HttpMethod.Post, $"/api/tasks/{task.Id}/delay-excuse", owner, new DelayExcuseRequest(DelayExcuseReasons.ExternalParty, "Court moved"))).Code
            .Should().Be("Kpi.ExcuseNotAllowed");
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{task.Id}/delay-excuse", worker, new DelayExcuseRequest("bad", "Court moved"))).Code
            .Should().Be("Kpi.ReasonKindInvalid");
        var asked = await OkAsync<DelayExcuseState>(HttpMethod.Post, $"/api/tasks/{task.Id}/delay-excuse", worker,
            new DelayExcuseRequest(DelayExcuseReasons.AuthoritySchedule, "The hearing was moved by the court."));
        asked.Late.Should().BeTrue();
        asked.Excuse!.Decision.Should().BeNull();
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{task.Id}/delay-excuse", worker,
            new DelayExcuseRequest(DelayExcuseReasons.Other, "Again"))).Code.Should().Be("Kpi.ExcusePending");
        (await _data.QueryAsync(db => db.PendingActions.AsNoTracking()
                .Where(p => p.Kind == KpiPendingKinds.ExcuseDelay && p.SubjectId == task.Id.ToString() && p.ResolvedAtUtc == null)
                .Select(p => p.AssigneeUserId).ToListAsync()))
            .Should().Equal(supervisor.Id);
        (await OkAsync<DelayExcuseState>(HttpMethod.Get, $"/api/tasks/{task.Id}/delay-excuse", supervisor)).Excuse!.CanDecide.Should().BeTrue();
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{task.Id}/delay-excuse/decision", owner, new DelayExcuseDecisionRequest(true, null))).Code
            .Should().Be("Kpi.ExcuseNotAllowed");

        var decided = await OkAsync<DelayExcuseState>(HttpMethod.Post, $"/api/tasks/{task.Id}/delay-excuse/decision", supervisor,
            new DelayExcuseDecisionRequest(true, "Agreed"));
        decided.Excuse!.Decision.Should().Be(DelayExcuseDecisions.Approved);
        fact = (await FactsAsync(task.Id)).Single(f => f.Kind == KpiFactKinds.TaskFinished);
        fact.OnTime.Should().BeTrue();
        fact.Excused.Should().BeTrue();
        (await _data.QueryAsync(db => db.PendingActions.AsNoTracking()
            .AnyAsync(p => p.Kind == KpiPendingKinds.ExcuseDelay && p.SubjectId == task.Id.ToString() && p.ResolvedAtUtc == null))).Should().BeFalse();
    }

    [Fact]
    public async Task On_time_task_has_no_delay_to_excuse()
    {
        var lead = await PersonAsync(Manager);
        var worker = await PersonAsync(Employee);
        var task = await TaskAsync(lead, null, worker.Id, due: DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10));
        await FinishAsync(task, worker);
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{task.Id}/delay-excuse", worker,
            new DelayExcuseRequest(DelayExcuseReasons.Other, "Nothing late"))).Code.Should().Be("Kpi.ExcuseNotLate");
    }

    // ── Q22 evaluation, X13 self-assessment ──

    private static EvaluationRequest Scores(short v, string? note = null) => new(v, v, v, v, v, note);

    [Fact]
    public async Task Evaluation_writes_a_quality_fact_and_both_ratings_stay_blind_until_each_side_rated()
    {
        var lead = await PersonAsync(Manager);
        var worker = await PersonAsync([.. Employee, P.Tasks.Evaluate]);
        var evaluator = await PersonAsync(Evaluator);
        var second = await PersonAsync(Evaluator);
        var task = await TaskAsync(lead, null, worker.Id);

        (await FailAsync(HttpMethod.Put, $"/api/tasks/{task.Id}/evaluation", evaluator, Scores(4))).Code.Should().Be("Kpi.TaskNotDone");
        await FinishAsync(task, worker);
        (await FailAsync(HttpMethod.Put, $"/api/tasks/{task.Id}/evaluation", worker, Scores(5))).Code.Should().Be("Kpi.EvaluationNotAllowed");
        (await FailAsync(HttpMethod.Put, $"/api/tasks/{task.Id}/evaluation", evaluator, new EvaluationRequest(4, 4, 6, 4, 4, null))).Code
            .Should().Be("Kpi.ScoresInvalid");
        (await OkAsync<TaskEvaluationDto>(HttpMethod.Get, $"/api/tasks/{task.Id}/evaluation", evaluator)).CanEvaluate.Should().BeTrue();

        var saved = await OkAsync<TaskEvaluationDto>(HttpMethod.Put, $"/api/tasks/{task.Id}/evaluation", evaluator, Scores(4, "Clear and complete"));
        saved.Evaluation!.Average.Should().Be(4m);
        saved.CanEdit.Should().BeTrue();
        (await FactsAsync(task.Id)).Should().ContainSingle(f => f.Kind == KpiFactKinds.TaskEvaluated && f.UserId == worker.Id && f.Score == 4m);
        (await FailAsync(HttpMethod.Put, $"/api/tasks/{task.Id}/evaluation", second, Scores(2))).Code.Should().Be("Kpi.EvaluationExists");

        // The assignee doesn't see the scores until rating themselves.
        var mine = await OkAsync<TaskEvaluationDto>(HttpMethod.Get, $"/api/tasks/{task.Id}/evaluation", worker);
        mine.HasEvaluation.Should().BeTrue();
        mine.Evaluation.Should().BeNull();
        mine.CanAssessSelf.Should().BeTrue();
        var self = await OkAsync<TaskEvaluationDto>(HttpMethod.Put, $"/api/tasks/{task.Id}/self-assessment", worker, Scores(5));
        self.Self!.Average.Should().Be(5m);
        self.Evaluation!.Average.Should().Be(4m);
        (await FailAsync(HttpMethod.Put, $"/api/tasks/{task.Id}/self-assessment", worker, Scores(3))).Code.Should().Be("Kpi.SelfAssessmentExists");
        (await OkAsync<TaskEvaluationDto>(HttpMethod.Get, $"/api/tasks/{task.Id}/evaluation", evaluator)).Self!.Average.Should().Be(5m);

        // Someone who may see the task but not the scores gets the flags only.
        var other = await OkAsync<TaskEvaluationDto>(HttpMethod.Get, $"/api/tasks/{task.Id}/evaluation", second);
        other.Evaluation.Should().BeNull();
        other.Self.Should().BeNull();

        await NoContentAsync(HttpMethod.Delete, $"/api/tasks/{task.Id}/evaluation", evaluator, new EvaluationRemoveRequest(null));
        (await FactsAsync(task.Id)).Should().NotContain(f => f.Kind == KpiFactKinds.TaskEvaluated);
        (await OkAsync<TaskEvaluationDto>(HttpMethod.Get, $"/api/tasks/{task.Id}/evaluation", worker)).HasSelf.Should().BeTrue();
    }

    [Fact]
    public async Task Self_assessment_before_the_evaluation_stays_hidden_from_the_evaluator_until_they_rate()
    {
        var lead = await PersonAsync(Manager);
        var worker = await PersonAsync(Employee);
        var evaluator = await PersonAsync(Evaluator);
        var task = await TaskAsync(lead, null, worker.Id);
        await FinishAsync(task, worker);

        await OkAsync<TaskEvaluationDto>(HttpMethod.Put, $"/api/tasks/{task.Id}/self-assessment", worker, Scores(3));
        var before = await OkAsync<TaskEvaluationDto>(HttpMethod.Get, $"/api/tasks/{task.Id}/evaluation", evaluator);
        before.HasSelf.Should().BeTrue();
        before.Self.Should().BeNull();
        var after = await OkAsync<TaskEvaluationDto>(HttpMethod.Put, $"/api/tasks/{task.Id}/evaluation", evaluator, Scores(2));
        after.Self!.Average.Should().Be(3m);
    }

    // ── review 2026-12-16 ──

    [Fact]
    public async Task Requester_with_the_deadline_right_cannot_excuse_their_own_delay()
    {
        var lead = await PersonAsync(Manager);
        var worker = await PersonAsync([.. Employee, P.Tasks.ExtendDeadline]);
        var task = await TaskAsync(lead, null, worker.Id);
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE lawms.tasks SET start_date = (now() AT TIME ZONE 'Asia/Riyadh')::date - 10, due_date = (now() AT TIME ZONE 'Asia/Riyadh')::date - 3, original_due_date = (now() AT TIME ZONE 'Asia/Riyadh')::date - 3 WHERE id = {task.Id}"));
        await FinishAsync(task, worker);
        var asked = await OkAsync<DelayExcuseState>(HttpMethod.Post, $"/api/tasks/{task.Id}/delay-excuse", worker,
            new DelayExcuseRequest(DelayExcuseReasons.Other, "Waiting for the signed copy."));
        asked.Excuse!.CanDecide.Should().BeFalse();
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{task.Id}/delay-excuse/decision", worker, new DelayExcuseDecisionRequest(true, null))).Code
            .Should().Be("Kpi.ExcuseNotAllowed");
        (await FactsAsync(task.Id)).Single(f => f.Kind == KpiFactKinds.TaskFinished).Excused.Should().NotBe(true);
    }

    [Fact]
    public async Task Own_timer_can_be_stopped_after_losing_access_to_the_task()
    {
        var owner = await PersonAsync(Employee);
        var worker = await PersonAsync(Employee);
        var item = await ItemAsync(owner, Confidentiality.Restricted, members: [worker.Id]);
        var task = await TaskAsync(owner, item.Id, worker.Id);
        await OkAsync<TimeEntryDto>(HttpMethod.Post, $"/api/tasks/{task.Id}/timer/start", worker);
        await _data.ExecuteAsync(async db =>
        {
            await db.Database.ExecuteSqlAsync($"UPDATE lawms.tasks SET assignee_id = {owner.Id} WHERE id = {task.Id}");
            await db.Database.ExecuteSqlAsync($"DELETE FROM lawms.work_item_people WHERE work_item_id = {item.Id} AND user_id = {worker.Id}");
        });
        (await FailAsync(HttpMethod.Get, $"/api/tasks/{task.Id}/time-entries", worker)).Status.Should().Be(HttpStatusCode.NotFound);

        var stopped = await OkAsync<TimeEntryDto>(HttpMethod.Post, $"/api/tasks/{task.Id}/timer/stop", worker);
        stopped.Minutes.Should().Be(1);
        (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/me/timer", worker.Token)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Kpi_history_count_needs_a_record_the_caller_can_see()
    {
        var owner = await PersonAsync(Employee);
        var deleter = await PersonAsync([.. Employee, P.WorkItems.Delete, P.Tasks.Delete]);
        var secret = await ItemAsync(owner, Confidentiality.Restricted);
        var task = await TaskAsync(owner, secret.Id, owner.Id);
        (await FailAsync(HttpMethod.Get, $"/api/kpi-history/count?workItemId={secret.Id}", deleter)).Status.Should().Be(HttpStatusCode.Forbidden);
        (await FailAsync(HttpMethod.Get, $"/api/kpi-history/count?taskId={task.Id}", deleter)).Status.Should().Be(HttpStatusCode.Forbidden);
    }
}
