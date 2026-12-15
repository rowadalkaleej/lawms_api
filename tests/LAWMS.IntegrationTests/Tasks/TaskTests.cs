using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Application.Abstractions.Notifications;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using LAWMS.Fixtures;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Tasks;

/// <summary>Feature 06 phase 3–4 gate: tasks, review, deadline rule, T4, work item hooks, scheduled tasks, job, board, calendar, files.</summary>
[Collection(ApiCollection.Name)]
public sealed class TaskTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    private static readonly string[] Employee = [P.WorkItems.Read, P.WorkItems.Create, P.Tasks.Read, P.Tasks.Create];
    private static readonly string[] Supervisor = [P.WorkItems.Read, P.WorkItems.Create, P.Tasks.Read, P.Tasks.Create, P.Reviews.Perform];
    private static readonly string[] Lead =
        [P.WorkItems.Read, P.WorkItems.Create, P.WorkItems.Manage, P.Tasks.Read, P.Tasks.Create, P.Tasks.Assign, P.Tasks.ReadAll,
         P.Tasks.Archive, P.Tasks.Delete, P.Reviews.Perform, P.Records.ViewConfidential];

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
        var item = LookupItem.Create(list, "t_" + suffix, "Drafting " + suffix, "صياغة " + suffix, null, 1);
        await _data.ExecuteAsync(async db => { db.LookupItems.Add(item); await db.SaveChangesAsync(); });
        return item.Id;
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

    private async Task<CreateWorkItemResponse> ItemAsync(Person owner, string confidentiality = Confidentiality.Internal, Guid[]? members = null)
    {
        var category = await LookupAsync(LookupLists.WorkItemCategories);
        return await OkAsync<CreateWorkItemResponse>(HttpMethod.Post, "/api/work-items", owner,
            new CreateWorkItemRequest("Supplier agreement review", "Details", category, owner.Id, members, null, Priorities.Medium, confidentiality,
                null, null));
    }

    private async Task<CreateTaskRequest> RequestAsync(string title = "Draft the reply letter", Guid? workItemId = null, Guid? assigneeId = null,
        bool requiresReview = false, Guid? reviewerId = null, DateOnly? start = null, DateOnly? due = null, bool hidden = false,
        RecurrenceRequest? recurrence = null, Guid[]? participants = null, bool confirm = false, Guid? parentId = null) =>
        new(title, "Details", await LookupAsync(LookupLists.TaskTypes), workItemId, parentId, assigneeId, requiresReview, reviewerId, participants,
            Priorities.High, TaskComplexities.Moderate, start, due, 2m, ["Read the file", "Write the draft"], recurrence, hidden, confirm);

    private Task<CreateTaskResponse> CreateAsync(Person who, CreateTaskRequest request) =>
        OkAsync<CreateTaskResponse>(HttpMethod.Post, "/api/tasks", who, request);

    /// <summary>Ticks every checklist line (completing needs a full checklist).</summary>
    private async Task TickAllAsync(Guid taskId, string reference, Person who)
    {
        foreach (var line in (await DetailAsync(reference, who)).Checklist.Where(l => !l.Done))
            await OkAsync<ChecklistItemDto>(HttpMethod.Put, $"/api/tasks/{taskId}/checklist/{line.Id}", who, new ChecklistUpdateRequest(null, true));
    }

    private Task<TaskDetail> DetailAsync(string reference, Person who) => OkAsync<TaskDetail>(HttpMethod.Get, $"/api/tasks/{reference}", who);

    private async Task<DateOnly> TodayAsync()
    {
        var anyone = await PersonAsync(Employee);
        return (await OkAsync<TaskMeta>(HttpMethod.Get, "/api/tasks/meta", anyone)).Today;
    }

    private async Task<T> JobAsync<T>(Func<ITaskJobRunner, Task<T>> step)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await step(scope.ServiceProvider.GetRequiredService<ITaskJobRunner>());
    }

    private Task<List<PendingAction>> PendingAsync(Guid subjectId) =>
        _data.QueryAsync(db => db.PendingActions.AsNoTracking().Where(p => p.SubjectId == subjectId.ToString()).ToListAsync());

    private async Task<List<NotificationEvent>> EventsAsync(Guid subjectId, string type) =>
        (await _data.QueryAsync(db => db.NotificationEvents.AsNoTracking().Where(e => e.Type == type).ToListAsync()))
            .Where(e => e.Payload.Contains(subjectId.ToString())).ToList();

    // ── create, list, lifecycle ──

    [Fact]
    public async Task Create_standalone_task_for_someone_else_notifies_and_opens_the_start_action()
    {
        var lead = await PersonAsync(Lead);
        var worker = await PersonAsync(Employee);

        var created = await CreateAsync(lead, await RequestAsync(assigneeId: worker.Id));
        created.Reference.Should().MatchRegex(@"^TSK-\d{4}-\d{5}$");

        var detail = await DetailAsync(created.Reference.ToLowerInvariant(), worker);
        detail.Status.Should().Be(TaskStatuses.Todo);
        detail.Assignee!.Id.Should().Be(worker.Id);
        detail.Confidentiality.Should().Be(Confidentiality.Internal);
        detail.Checklist.Should().HaveCount(2);
        detail.AllowedActions.Should().Contain(TaskActions.Start).And.NotContain(TaskActions.ChangeDeadline);

        (await PendingAsync(created.Id)).Should().ContainSingle(p => p.Kind == TaskPendingKinds.Start && p.AssigneeUserId == worker.Id);
        (await EventsAsync(created.Id, NotificationTypes.TaskAssigned)).Should().ContainSingle();

        var mine = await OkAsync<PagedResult<TaskListItem>>(HttpMethod.Get, "/api/tasks?scope=mine", worker);
        mine.Items.Should().ContainSingle(t => t.Id == created.Id);
        var counts = await OkAsync<TaskCounts>(HttpMethod.Get, "/api/tasks/counts", worker);
        counts.Mine.Should().Be(1);
        counts.All.Should().BeNull();
        (await FailAsync(HttpMethod.Get, "/api/tasks?scope=all", worker)).Status.Should().Be(HttpStatusCode.Forbidden);

        var started = await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{created.Id}/start", worker, new { version = detail.Version });
        (await PendingAsync(created.Id)).Should().OnlyContain(p => p.ResolvedAtUtc != null);
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{created.Id}/complete", worker, new { version = started.Version })).Code
            .Should().Be("Task.ChecklistIncomplete");
        await TickAllAsync(created.Id, created.Reference, worker);
        var completed = await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{created.Id}/complete", worker,
            new { version = started.Version, actualHours = 1.5m });
        (await DetailAsync(created.Reference, worker)).Status.Should().Be(TaskStatuses.Done);
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{created.Id}/start", worker, new { version = completed.Version })).Status
            .Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Review_group_is_supervisors_on_the_item_plus_the_chosen_reviewer_and_first_decision_wins()
    {
        var owner = await PersonAsync(Employee);
        var supervisor = await PersonAsync(Supervisor);
        var chosen = await PersonAsync(Supervisor);
        var outsiderSupervisor = await PersonAsync(Supervisor);
        var item = await ItemAsync(owner, members: [supervisor.Id]);

        var created = await CreateAsync(owner, await RequestAsync(workItemId: item.Id, assigneeId: owner.Id, requiresReview: true, reviewerId: chosen.Id));
        var d = await DetailAsync(created.Reference, owner);
        var started = await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{created.Id}/start", owner, new { version = d.Version });
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{created.Id}/complete", owner, new { version = started.Version })).Code
            .Should().Be("Task.ReviewRequired");
        await TickAllAsync(created.Id, created.Reference, owner);
        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{created.Id}/submit-review", owner,
            new SubmitReviewRequest(null, "Ready", started.Version));

        d = await DetailAsync(created.Reference, owner);
        d.Status.Should().Be(TaskStatuses.InReview);
        d.ReviewGroup.Select(r => r.Id).Should().BeEquivalentTo([supervisor.Id, chosen.Id]);
        (await PendingAsync(created.Id)).Where(p => p.Kind == TaskPendingKinds.Review && p.ResolvedAtUtc == null)
            .Select(p => p.AssigneeUserId).Should().BeEquivalentTo([supervisor.Id, chosen.Id]);

        (await FailAsync(HttpMethod.Post, $"/api/tasks/{created.Id}/review", outsiderSupervisor,
            new ReviewDecisionRequest(ReviewDecisions.Approve, null, d.Version))).Status.Should().Be(HttpStatusCode.Forbidden);
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{created.Id}/review", supervisor,
            new ReviewDecisionRequest(ReviewDecisions.Changes, null, d.Version))).Status.Should().Be(HttpStatusCode.BadRequest);

        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{created.Id}/review", supervisor,
            new ReviewDecisionRequest(ReviewDecisions.Approve, "Good", d.Version));
        var late = await FailAsync(HttpMethod.Post, $"/api/tasks/{created.Id}/review", chosen, new ReviewDecisionRequest(ReviewDecisions.Approve, null, d.Version));
        late.Status.Should().Be(HttpStatusCode.Conflict);

        var done = await DetailAsync(created.Reference, owner);
        done.Status.Should().Be(TaskStatuses.Done);
        done.ReviewedBy!.Id.Should().Be(supervisor.Id);
        (await PendingAsync(created.Id)).Where(p => p.Kind == TaskPendingKinds.Review).Should().OnlyContain(p => p.ResolvedAtUtc != null);
        (await EventsAsync(created.Id, NotificationTypes.TaskReviewDecided)).Should().NotBeEmpty();
    }

    [Fact]
    public async Task Only_the_creator_and_supervisors_on_the_item_set_the_due_date()
    {
        var owner = await PersonAsync(Employee);
        var supervisor = await PersonAsync(Supervisor);
        var worker = await PersonAsync(Employee);
        var item = await ItemAsync(owner, members: [supervisor.Id, worker.Id]);
        var today = await TodayAsync();
        var created = await CreateAsync(owner, await RequestAsync(workItemId: item.Id, assigneeId: worker.Id));
        var d = await DetailAsync(created.Reference, worker);
        d.DueDate.Should().BeNull();

        (await FailAsync(HttpMethod.Post, $"/api/tasks/{created.Id}/deadline", worker, new DeadlineRequest(today.AddDays(5), "Need time", d.Version)))
            .Status.Should().Be(HttpStatusCode.Forbidden);
        var v = await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{created.Id}/deadline", owner, new DeadlineRequest(today.AddDays(5), null, d.Version));
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{created.Id}/deadline", supervisor, new DeadlineRequest(today.AddDays(9), null, v.Version)))
            .Status.Should().Be(HttpStatusCode.BadRequest);   // changing needs a reason
        v = await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{created.Id}/deadline", supervisor,
            new DeadlineRequest(today.AddDays(9), "Court moved the hearing", v.Version));
        var after = await DetailAsync(created.Reference, worker);
        after.DueDate.Should().Be(today.AddDays(9));
        after.OriginalDueDate.Should().Be(today.AddDays(5));
        (await EventsAsync(created.Id, NotificationTypes.TaskDeadlineChanged)).Should().NotBeEmpty();
    }

    // ── confidentiality and the work item ──

    [Fact]
    public async Task People_of_a_confidential_task_must_be_on_the_item_and_are_added_on_confirm()
    {
        var owner = await PersonAsync(Employee);
        var outsider = await PersonAsync(Employee);
        var item = await ItemAsync(owner, Confidentiality.Confidential);

        var refused = await FailAsync(HttpMethod.Post, "/api/tasks", owner, await RequestAsync(workItemId: item.Id, assigneeId: outsider.Id));
        refused.Code.Should().Be("Task.PersonNotOnItem");
        refused.Body.Should().Contain(outsider.Id.ToString()).And.Contain("\"canAdd\":true");

        var created = await CreateAsync(owner, await RequestAsync(workItemId: item.Id, assigneeId: outsider.Id, confirm: true));
        created.AddedToWorkItem.Should().ContainSingle(p => p.Id == outsider.Id);
        var wi = await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{item.Reference}", owner);
        wi.People.Should().Contain(p => p.User.Id == outsider.Id && p.Role == WorkItemRoles.Member);
        wi.TaskCounts!.Open.Should().Be(1);
        wi.AllowedActions.Should().Contain(WorkItemActions.AddTask);

        // Q6: can't leave the item while holding an open task there
        var people = await FailAsync(HttpMethod.Put, $"/api/work-items/{item.Id}/people", owner,
            new SetPeopleRequest([], [], null, false, wi.Version));
        people.Status.Should().Be(HttpStatusCode.Conflict);
        people.Code.Should().Be("WorkItem.PersonHasOpenTasks");
        people.Body.Should().Contain(created.Reference);

        // invisible to someone not on the item
        var stranger = await PersonAsync(Employee);
        (await FailAsync(HttpMethod.Get, $"/api/tasks/{created.Reference}", stranger)).Status.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Closing_the_item_needs_an_exception_with_open_tasks_and_cancels_them()
    {
        var owner = await PersonAsync([.. Employee, P.WorkItems.CloseWithoutApproval]);
        var worker = await PersonAsync(Employee);
        var item = await ItemAsync(owner, members: [worker.Id]);
        var created = await CreateAsync(owner, await RequestAsync(workItemId: item.Id, assigneeId: worker.Id));
        var wi = await OkAsync<WorkItemDetail>(HttpMethod.Get, $"/api/work-items/{item.Reference}", owner);

        var blocked = await FailAsync(HttpMethod.Post, $"/api/work-items/{item.Id}/close", owner, new CloseWorkItemRequest("Done", null, null, wi.Version));
        blocked.Code.Should().Be("WorkItem.ExceptionRequired");
        blocked.Body.Should().Contain(created.Reference);

        await OkAsync<CloseWorkItemResponse>(HttpMethod.Post, $"/api/work-items/{item.Id}/close", owner,
            new CloseWorkItemRequest("Settled", "Client withdrew", null, wi.Version));
        var task = await DetailAsync(created.Reference, worker);
        task.Status.Should().Be(TaskStatuses.Cancelled);
        task.StatusReason.Should().Contain("Client withdrew");
        (await PendingAsync(created.Id)).Should().OnlyContain(p => p.ResolvedAtUtc != null);
    }

    // ── scheduled ──

    [Fact]
    public async Task Scheduled_task_stays_hidden_from_the_assignee_until_released()
    {
        var lead = await PersonAsync(Lead);
        var worker = await PersonAsync(Employee);
        var today = await TodayAsync();
        var created = await CreateAsync(lead, await RequestAsync(assigneeId: worker.Id, start: today.AddDays(3), due: today.AddDays(6), hidden: true));

        (await DetailAsync(created.Reference, lead)).Status.Should().Be(TaskStatuses.Scheduled);
        (await FailAsync(HttpMethod.Get, $"/api/tasks/{created.Reference}", worker)).Status.Should().Be(HttpStatusCode.NotFound);
        (await OkAsync<PagedResult<TaskListItem>>(HttpMethod.Get, "/api/tasks?scope=mine", worker)).Items.Should().NotContain(t => t.Id == created.Id);
        (await PendingAsync(created.Id)).Should().BeEmpty();
        (await EventsAsync(created.Id, NotificationTypes.TaskAssigned)).Should().BeEmpty();

        // the job releases it once the start date's working time comes (here: moved a week into the past; "today" at the
        // start of the app's day would still be before working time and the job would rightly wait)
        var past = today.AddDays(-7);
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE lawms.tasks SET start_date = {past}, release_at_utc = now() - interval '1 minute' WHERE id = {created.Id}"));
        (await JobAsync(j => j.ReleaseDueAsync())).Should().BeGreaterThanOrEqualTo(1);

        var released = await DetailAsync(created.Reference, worker);
        released.Status.Should().Be(TaskStatuses.Todo);
        released.ReleasedAt.Should().NotBeNull();
        (await PendingAsync(created.Id)).Should().ContainSingle(p => p.Kind == TaskPendingKinds.Start && p.AssigneeUserId == worker.Id);
        (await EventsAsync(created.Id, NotificationTypes.TaskAssigned)).Should().ContainSingle();
        (await EventsAsync(created.Id, NotificationTypes.TaskReleased)).Should().ContainSingle();
    }

    // ── job ──

    [Fact]
    public async Task Overdue_and_due_soon_notices_go_once_per_due_date()
    {
        var worker = await PersonAsync(Employee);
        var today = await TodayAsync();
        var soon = await CreateAsync(worker, await RequestAsync(title: "File the memo", due: today));
        var late = await CreateAsync(worker, await RequestAsync(title: "Send the notice", due: today.AddDays(1)));
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE lawms.tasks SET start_date = {today.AddDays(-5)}, due_date = {today.AddDays(-2)} WHERE id = {late.Id}"));

        await JobAsync(j => j.DueSoonAsync());
        await JobAsync(j => j.OverdueAsync());
        await JobAsync(j => j.DueSoonAsync());
        await JobAsync(j => j.OverdueAsync());

        (await EventsAsync(soon.Id, NotificationTypes.TaskDueSoon)).Should().ContainSingle();
        (await EventsAsync(late.Id, NotificationTypes.TaskOverdue)).Should().ContainSingle();
        (await PendingAsync(late.Id)).Should().ContainSingle(p => p.Kind == TaskPendingKinds.Overdue && p.AssigneeUserId == worker.Id);
        (await DetailAsync(late.Reference, worker)).Overdue.Should().BeTrue();
        (await OkAsync<TaskCounts>(HttpMethod.Get, "/api/tasks/counts", worker)).Overdue.Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Repeating_task_creates_its_next_occurrence_within_the_lead_days()
    {
        var worker = await PersonAsync(Employee);
        var today = await TodayAsync();
        var first = await CreateAsync(worker, await RequestAsync(title: "Weekly status report", due: today,
            recurrence: new RecurrenceRequest(RecurrenceFrequencies.Weekly, (int)today.DayOfWeek, null)));
        var detail = await DetailAsync(first.Reference, worker);
        detail.Series.Should().NotBeNull();
        detail.Series!.NextDueDate.Should().Be(today.AddDays(7));

        (await JobAsync(j => j.RecurrenceAsync())).Should().BeGreaterThanOrEqualTo(1);
        var seriesId = detail.Series.Id;
        var occurrences = await _data.QueryAsync(db => db.Tasks.AsNoTracking().Where(t => t.SeriesId == seriesId).OrderBy(t => t.DueDate).ToListAsync());
        occurrences.Should().HaveCount(2);
        occurrences[1].DueDate.Should().Be(today.AddDays(7));
        occurrences[1].Checklist.Should().BeEmpty();   // not loaded; the row exists
        (await DetailAsync(occurrences[1].Reference, worker)).Checklist.Should().HaveCount(2);
    }

    // ── board ──

    [Fact]
    public async Task Board_columns_carry_cards_with_the_moves_the_caller_may_make()
    {
        var worker = await PersonAsync(Employee);
        var a = await CreateAsync(worker, await RequestAsync(title: "Board card one"));
        var b = await CreateAsync(worker, await RequestAsync(title: "Board card two"));
        var bd = await DetailAsync(b.Reference, worker);
        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{b.Id}/start", worker, new { version = bd.Version });

        var board = await OkAsync<TaskBoard>(HttpMethod.Get, "/api/tasks/board?scope=mine", worker);
        board.Columns.Select(c => c.Status).Should().Equal(TaskStatuses.Todo, TaskStatuses.InProgress, TaskStatuses.InReview, TaskStatuses.Done);
        var todo = board.Columns.Single(c => c.Status == TaskStatuses.Todo);
        todo.Cards.Should().ContainSingle(c => c.Id == a.Id).Which.AllowedMoves.Should().Contain(TaskStatuses.InProgress);
        var doing = board.Columns.Single(c => c.Status == TaskStatuses.InProgress);
        doing.Cards.Should().ContainSingle(c => c.Id == b.Id).Which.AllowedMoves.Should().Contain(TaskStatuses.Done);
        board.Columns.Single(c => c.Status == TaskStatuses.Done).Since.Should().NotBeNull();
    }

    // ── calendar ──

    [Fact]
    public async Task Legal_date_needs_a_verifier_who_verifies_it_and_the_calendar_shows_it()
    {
        var creator = await PersonAsync(Employee);
        var verifier = await PersonAsync(Supervisor);
        var today = await TodayAsync();
        var date = today.AddDays(10);

        (await FailAsync(HttpMethod.Post, "/api/calendar/events", creator,
            new CreateEventRequest(CalendarEventTypes.LegalDate, "Appeal deadline", date, null, null, null, null, null, null, verifier.Id, null)))
            .Code.Should().Be("Calendar.SourceNoteRequired");
        var created = await OkAsync<CreateEventResponse>(HttpMethod.Post, "/api/calendar/events", creator,
            new CreateEventRequest(CalendarEventTypes.LegalDate, "Appeal deadline", date, new TimeOnly(9, 0), null, null, null, null,
                "From judgment no. 12", verifier.Id, null));
        (await PendingAsync(created.Id)).Should().ContainSingle(p => p.Kind == TaskPendingKinds.VerifyLegalDate && p.AssigneeUserId == verifier.Id);

        var range = await OkAsync<CalendarRange>(HttpMethod.Get, $"/api/calendar?from={today:yyyy-MM-dd}&to={today.AddDays(20):yyyy-MM-dd}", creator);
        range.Entries.Should().ContainSingle(e => e.Id == created.Id).Which.Verification.Should().Be(LegalDateVerification.NotVerified);
        (await FailAsync(HttpMethod.Get, $"/api/calendar?from={today:yyyy-MM-dd}&to={today.AddDays(60):yyyy-MM-dd}", creator)).Code
            .Should().Be("Calendar.RangeTooLarge");
        (await FailAsync(HttpMethod.Get, $"/api/calendar?from={today:yyyy-MM-dd}&to={today.AddDays(5):yyyy-MM-dd}&scope=everyone", creator)).Status
            .Should().Be(HttpStatusCode.Forbidden);

        (await FailAsync(HttpMethod.Post, $"/api/calendar/events/{created.Id}/verify", creator, new VerifyEventRequest("verify", null, created.Version)))
            .Status.Should().Be(HttpStatusCode.Forbidden);
        await OkAsync<UpdateEventResponse>(HttpMethod.Post, $"/api/calendar/events/{created.Id}/verify", verifier,
            new VerifyEventRequest("verify", null, created.Version));
        var ev = await OkAsync<CalendarEventDetail>(HttpMethod.Get, $"/api/calendar/events/{created.Id}", creator);
        ev.Verification.Should().Be(LegalDateVerification.Verified);

        // moving a verified legal date asks again
        var moved = await OkAsync<UpdateEventResponse>(HttpMethod.Put, $"/api/calendar/events/{created.Id}", creator,
            new UpdateEventRequest("Appeal deadline", date.AddDays(1), new TimeOnly(9, 0), null, null, null, "From judgment no. 12", verifier.Id, null,
                ev.Version));
        moved.VerificationReset.Should().BeTrue();
        (await PendingAsync(created.Id)).Count(p => p.ResolvedAtUtc == null).Should().Be(1);
    }

    // ── files and archive ──

    [Fact]
    public async Task Task_files_upload_list_download_and_standalone_archive()
    {
        var lead = await PersonAsync(Lead);
        var worker = await PersonAsync(Employee);
        var created = await CreateAsync(lead, await RequestAsync(assigneeId: worker.Id));

        var form = new MultipartFormDataContent();
        var part = new ByteArrayContent(TestFiles.Pdf());
        part.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(part, "files", "draft.pdf");
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/tasks/{created.Id}/attachments") { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", worker.Token);
        var upload = await _client.SendAsync(request);
        upload.StatusCode.Should().Be(HttpStatusCode.OK, await upload.Content.ReadAsStringAsync());
        var result = (await upload.Content.ReadFromJsonAsync<UploadResult>(AuthApi.Json))!;
        result.Accepted.Should().ContainSingle();

        var list = await OkAsync<AttachmentList>(HttpMethod.Get, $"/api/tasks/{created.Id}/attachments", lead);
        list.Items.Should().ContainSingle(i => i.Name == "draft.pdf");
        var download = await SendAsync(HttpMethod.Get, $"/api/tasks/{created.Id}/attachments/{result.Accepted[0].Id}/content", lead);
        download.StatusCode.Should().Be(HttpStatusCode.OK);
        (await EventsAsync(created.Id, NotificationTypes.TaskAttachmentAdded)).Should().ContainSingle();
        (await DetailAsync(created.Reference, lead)).AttachmentCount.Should().Be(1);

        // archive: standalone and finished only
        var d = await DetailAsync(created.Reference, lead);
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{created.Id}/archive", lead, new ReasonRequest("Old work", d.Version))).Status
            .Should().Be(HttpStatusCode.Conflict);
        var cancelled = await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{created.Id}/cancel", lead,
            new { version = d.Version, reason = "No longer needed" });
        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{created.Id}/archive", lead, new ReasonRequest("Old work", cancelled.Version));
        var archived = await DetailAsync(created.Reference, lead);
        archived.Archive.Should().NotBeNull();
        archived.AllowedActions.Should().Contain(TaskActions.Unarchive);
        (await OkAsync<PagedResult<TaskListItem>>(HttpMethod.Get, "/api/tasks?scope=all&archived=true", lead)).Items
            .Should().Contain(t => t.Id == created.Id);
        (await FailAsync(HttpMethod.Post, $"/api/tasks/{created.Id}/delete", lead,
            new DeleteTaskRequest("Clean up", created.Reference, TestDataBuilder.Password))).Code.Should().Be("Task.DeleteTooEarly");
    }

    [Fact]
    public async Task Subtasks_one_level_and_cancel_cascades()
    {
        var worker = await PersonAsync(Employee);
        var parent = await CreateAsync(worker, await RequestAsync(title: "Prepare the defence"));
        var child = await CreateAsync(worker, await RequestAsync(title: "Collect evidence", parentId: parent.Id));
        (await FailAsync(HttpMethod.Post, "/api/tasks", worker, await RequestAsync(title: "Too deep", parentId: child.Id))).Code
            .Should().Be("Task.SubtaskDepth");
        var subtasks = await OkAsync<List<TaskListItem>>(HttpMethod.Get, $"/api/tasks/{parent.Id}/subtasks", worker);
        subtasks.Should().ContainSingle(s => s.Id == child.Id);

        var p = await DetailAsync(parent.Reference, worker);
        p.Subtasks.Should().ContainSingle();
        await OkAsync<TaskVersionResponse>(HttpMethod.Post, $"/api/tasks/{parent.Id}/cancel", worker, new { version = p.Version, reason = "Case settled" });
        (await DetailAsync(child.Reference, worker)).Status.Should().Be(TaskStatuses.Cancelled);
    }

    // ── review 2026-12-15 (security) ──

    [Fact]
    public async Task Scheduled_subtask_and_the_raise_preview_stay_hidden_from_people_who_may_not_see_them()
    {
        var lead = await PersonAsync(Lead);
        var worker = await PersonAsync(Employee);
        var today = await TodayAsync();
        var item = await ItemAsync(lead);
        var parent = await CreateAsync(lead, await RequestAsync(title: "Prepare the defence", workItemId: item.Id, assigneeId: worker.Id));
        var hidden = await CreateAsync(lead, await RequestAsync(title: "Surprise review", workItemId: item.Id, assigneeId: worker.Id,
            parentId: parent.Id, start: today.AddDays(5), hidden: true));

        (await DetailAsync(parent.Reference, lead)).Subtasks.Should().ContainSingle(s => s.Id == hidden.Id);
        (await DetailAsync(parent.Reference, worker)).Subtasks.Should().NotContain(s => s.Id == hidden.Id);
        (await OkAsync<List<TaskListItem>>(HttpMethod.Get, $"/api/tasks/{parent.Id}/subtasks", worker)).Should().NotContain(s => s.Id == hidden.Id);

        // the preview names people on the item's tasks (scheduled ones too): only the owner / work_items.manage may ask
        var url = $"/api/work-items/{item.Id}/confidentiality/preview?level={Confidentiality.Restricted}";
        var refused = await FailAsync(HttpMethod.Get, url, worker);
        refused.Status.Should().Be(HttpStatusCode.Forbidden);
        refused.Code.Should().Be("WorkItem.NotOwner");
        (await OkAsync<List<UserReference>>(HttpMethod.Get, url, lead)).Should().Contain(u => u.Id == worker.Id);
    }
}
