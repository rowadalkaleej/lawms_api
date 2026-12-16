using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using Domain.Errors;
using Domain.Services;
using SharedKernel;

namespace LAWMS.UnitTests.Domain;

/// <summary>Feature 06 phase 1 gate: task lifecycle, review group, checklist, due dates, recurrence, events, policy.</summary>
public sealed class TaskDomainTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 15);
    private static readonly Guid Creator = Guid.NewGuid();
    private static readonly Guid Worker = Guid.NewGuid();
    private static readonly Guid Supervisor = Guid.NewGuid();
    private static readonly Guid Chosen = Guid.NewGuid();

    private static WorkTask NewTask(bool review = false, DateOnly? due = null, string[]? checklist = null, Guid? assignee = null,
        DateTime? releaseAt = null, Guid? item = null) =>
        WorkTask.Create(2026, 41, new TaskDraft("  Draft the reply ", null, Guid.NewGuid(), item, null, null, assignee ?? Worker, review,
            null, [], Priorities.High, TaskComplexities.Moderate, Today, due, null, checklist ?? []), Creator, Now, releaseAt);

    private static WorkTask InStatus(string status, bool review = false)
    {
        var t = NewTask(review);
        switch (status)
        {
            case TaskStatuses.Todo: break;
            case TaskStatuses.InProgress: t.Start(Now); break;
            case TaskStatuses.InReview:
                t.Start(Now);
                t.SubmitForReview([(Supervisor, TaskReviewerSources.ItemSupervisor)], Now).IsSuccess.Should().BeTrue();
                break;
            case TaskStatuses.Done: t.Complete(null, false, Now).IsSuccess.Should().BeTrue(); break;
            case TaskStatuses.OnHold: t.Hold("waiting for papers", Now); break;
            case TaskStatuses.Cancelled: t.Cancel("not needed", Now); break;
            case TaskStatuses.Scheduled: t = NewTask(review, releaseAt: Now.AddDays(3)); break;
        }
        t.Status.Should().Be(status);
        return t;
    }

    [Theory]
    [InlineData(1, "TSK-2026-00001")]
    [InlineData(41, "TSK-2026-00041")]
    [InlineData(123456, "TSK-2026-123456")]
    public void Reference_format(int number, string expected) => WorkTask.FormatReference(2026, number).Should().Be(expected);

    [Fact]
    public void Create_trims_the_title_starts_as_todo_and_keeps_the_first_due_date()
    {
        var t = NewTask(due: Today.AddDays(5), checklist: ["one", " ", "two"]);
        t.Title.Should().Be("Draft the reply");
        t.Status.Should().Be(TaskStatuses.Todo);
        t.OriginalDueDate.Should().Be(Today.AddDays(5));
        t.Checklist.Select(c => c.Text).Should().Equal("one", "two");
        t.AssignedById.Should().Be(Creator);
    }

    [Fact]
    public void A_scheduled_task_is_released_once_into_todo()
    {
        var t = NewTask(releaseAt: Now.AddDays(2));
        t.Status.Should().Be(TaskStatuses.Scheduled);
        t.Start(Now).Error.Should().Be(TaskErrors.InvalidTransition);
        t.Release(Now.AddDays(2)).IsSuccess.Should().BeTrue();
        t.Status.Should().Be(TaskStatuses.Todo);
        t.ReleasedAtUtc.Should().Be(Now.AddDays(2));
        t.ReleaseAtUtc.Should().BeNull();
        t.Release(Now.AddDays(2)).Error.Should().Be(TaskErrors.InvalidTransition);
    }

    public static TheoryData<string, string, string?> Transitions => new()
    {
        // action, from, expected (null = refused)
        { "start", TaskStatuses.Todo, TaskStatuses.InProgress },
        { "start", TaskStatuses.InProgress, null },
        { "start", TaskStatuses.Scheduled, null },
        { "complete", TaskStatuses.Todo, TaskStatuses.Done },
        { "complete", TaskStatuses.InProgress, TaskStatuses.Done },
        { "complete", TaskStatuses.OnHold, null },
        { "complete", TaskStatuses.Done, null },
        { "hold", TaskStatuses.Todo, TaskStatuses.OnHold },
        { "hold", TaskStatuses.InProgress, TaskStatuses.OnHold },
        { "hold", TaskStatuses.InReview, null },
        { "hold", TaskStatuses.Scheduled, null },
        { "resume", TaskStatuses.OnHold, TaskStatuses.InProgress },
        { "resume", TaskStatuses.Todo, null },
        { "reopen", TaskStatuses.Done, TaskStatuses.InProgress },
        { "reopen", TaskStatuses.Cancelled, null },
        { "cancel", TaskStatuses.Scheduled, TaskStatuses.Cancelled },
        { "cancel", TaskStatuses.Todo, TaskStatuses.Cancelled },
        { "cancel", TaskStatuses.InProgress, TaskStatuses.Cancelled },
        { "cancel", TaskStatuses.InReview, TaskStatuses.Cancelled },
        { "cancel", TaskStatuses.OnHold, TaskStatuses.Cancelled },
        { "cancel", TaskStatuses.Done, null },
        { "cancel", TaskStatuses.Cancelled, null },
        { "withdraw", TaskStatuses.InReview, TaskStatuses.InProgress },
        { "withdraw", TaskStatuses.InProgress, null },
    };

    [Theory]
    [MemberData(nameof(Transitions))]
    public void State_machine(string action, string from, string? expected)
    {
        var t = InStatus(from, review: from == TaskStatuses.InReview);
        Result result = action switch
        {
            "start" => t.Start(Now),
            "complete" => t.Complete(null, false, Now),
            "hold" => t.Hold("reason", Now),
            "resume" => t.Resume(Now),
            "reopen" => t.Reopen("reason", Now),
            "cancel" => t.Cancel("reason", Now),
            "withdraw" => t.WithdrawReview(Now),
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
        if (expected is null)
        {
            result.IsFailure.Should().BeTrue();
            t.Status.Should().Be(from);
        }
        else
        {
            result.IsSuccess.Should().BeTrue();
            t.Status.Should().Be(expected);
            (t.CompletedAtUtc is not null).Should().Be(expected == TaskStatuses.Done);
        }
    }

    [Fact]
    public void Start_needs_an_assignee()
    {
        var t = WorkTask.Create(2026, 1, new TaskDraft("Unassigned work", null, Guid.NewGuid(), null, null, null, null, false, null, [],
            Priorities.Low, TaskComplexities.Simple, Today, null, null, []), Creator, Now);
        t.Start(Now).Error.Should().Be(TaskErrors.AssigneeRequired);
    }

    [Fact]
    public void Complete_is_refused_when_review_is_required_the_checklist_is_open_or_subtasks_are_open()
    {
        InStatus(TaskStatuses.InProgress, review: true).Complete(null, false, Now).Error.Should().Be(TaskErrors.ReviewRequired);
        var withChecklist = NewTask(checklist: ["file the memo"]);
        withChecklist.Complete(null, false, Now).Error.Should().Be(TaskErrors.ChecklistIncomplete);
        withChecklist.TickChecklistLine(withChecklist.Checklist[0].Id, true, Worker, Now).IsSuccess.Should().BeTrue();
        withChecklist.Complete(null, true, Now).Error.Should().Be(TaskErrors.OpenSubtasks);
        withChecklist.Complete(2.5m, false, Now).IsSuccess.Should().BeTrue();
        withChecklist.ActualHours.Should().Be(2.5m);
    }

    [Fact]
    public void Submit_builds_the_review_group_without_the_assignee_and_refuses_an_empty_group()
    {
        var t = InStatus(TaskStatuses.InProgress, review: true);
        t.SubmitForReview([(Worker, TaskReviewerSources.ItemSupervisor)], Now).Error.Should().Be(TaskErrors.ReviewerRequired);
        t.SubmitForReview([(Supervisor, TaskReviewerSources.ItemSupervisor), (Chosen, TaskReviewerSources.Chosen),
            (Worker, TaskReviewerSources.ItemSupervisor), (Supervisor, TaskReviewerSources.Chosen)], Now).IsSuccess.Should().BeTrue();
        t.Status.Should().Be(TaskStatuses.InReview);
        t.Reviewers.Select(r => r.UserId).Should().BeEquivalentTo([Supervisor, Chosen]);
        t.IsInReviewGroup(Worker).Should().BeFalse();
    }

    [Fact]
    public void Submit_needs_review_to_be_required_and_the_checklist_complete()
    {
        InStatus(TaskStatuses.InProgress).SubmitForReview([(Supervisor, "item_supervisor")], Now).Error.Should().Be(TaskErrors.ReviewNotRequired);
        var t = NewTask(review: true, checklist: ["check"]);
        t.Start(Now);
        t.SubmitForReview([(Supervisor, "item_supervisor")], Now).Error.Should().Be(TaskErrors.ChecklistIncomplete);
    }

    [Fact]
    public void Any_member_decides_and_the_first_decision_wins()
    {
        var t = InStatus(TaskStatuses.InProgress, review: true);
        t.SubmitForReview([(Supervisor, TaskReviewerSources.ItemSupervisor), (Chosen, TaskReviewerSources.Chosen)], Now);
        t.Decide(ReviewDecisions.Approve, null, Worker, false, Now).Error.Should().Be(TaskErrors.NotReviewer);
        t.Decide(ReviewDecisions.Approve, "fine", Chosen, false, Now).IsSuccess.Should().BeTrue();
        t.Status.Should().Be(TaskStatuses.Done);
        t.ReviewedById.Should().Be(Chosen);
        t.Reviewers.Should().BeEmpty();
        t.Decide(ReviewDecisions.Changes, "late change", Supervisor, false, Now).Error.Should().Be(TaskErrors.ReviewAlreadyDecided);
    }

    [Fact]
    public void Request_changes_needs_a_note_and_counts_rework()
    {
        var t = InStatus(TaskStatuses.InReview, review: true);
        t.Decide(ReviewDecisions.Changes, " ", Supervisor, false, Now).Error.Should().Be(TaskErrors.NoteRequired);
        t.Decide(ReviewDecisions.Changes, "Add the annex", Supervisor, false, Now).IsSuccess.Should().BeTrue();
        t.Status.Should().Be(TaskStatuses.InProgress);
        t.ReworkCount.Should().Be(1);
        t.StatusReason.Should().Be("Add the annex");
    }

    [Fact]
    public void Approve_is_refused_while_subtasks_are_open()
    {
        var t = InStatus(TaskStatuses.InReview, review: true);
        t.Decide(ReviewDecisions.Approve, null, Supervisor, true, Now).Error.Should().Be(TaskErrors.OpenSubtasks);
        t.Status.Should().Be(TaskStatuses.InReview);
    }

    [Fact]
    public void Changing_the_specific_reviewer_while_in_review_swaps_them_in_the_group()
    {
        var t = InStatus(TaskStatuses.InProgress, review: true);
        t.SubmitForReview([(Supervisor, TaskReviewerSources.ItemSupervisor), (Chosen, TaskReviewerSources.Chosen)], Now);
        var other = Guid.NewGuid();
        t.ReplaceChosenReviewer(Chosen, other, Now);
        t.Reviewers.Select(r => r.UserId).Should().BeEquivalentTo([Supervisor, other]);
    }

    [Fact]
    public void Review_cannot_be_turned_off_while_in_review_and_the_reviewer_is_never_the_assignee()
    {
        InStatus(TaskStatuses.InReview, review: true).SetReview(false, null, Now).Error.Should().Be(TaskErrors.InvalidTransition);
        NewTask().SetReview(true, Worker, Now).Error.Should().Be(TaskErrors.ReviewerInvalid);
        var t = NewTask();
        t.SetReview(true, Chosen, Now).IsSuccess.Should().BeTrue();
        t.Assign(Chosen, Creator, Now).Error.Should().Be(TaskErrors.ReviewerInvalid);
    }

    [Fact]
    public void Tasks_without_a_due_date_are_never_overdue_and_only_active_tasks_are()
    {
        NewTask().IsOverdue(Today.AddYears(5)).Should().BeFalse();
        var t = NewTask(due: Today);
        t.IsOverdue(Today).Should().BeFalse();
        t.IsOverdue(Today.AddDays(1)).Should().BeTrue();
        t.Hold("waiting", Now);
        t.IsOverdue(Today.AddDays(1)).Should().BeFalse();
    }

    [Fact]
    public void Due_date_is_optional_kept_after_start_and_the_first_one_is_remembered()
    {
        var t = NewTask();
        t.SetDueDate(Today.AddDays(-1), Now).Error.Should().Be(TaskErrors.DueBeforeStart);
        t.SetDueDate(Today.AddDays(3), Now).IsSuccess.Should().BeTrue();
        t.SetDueDate(Today.AddDays(9), Now).IsSuccess.Should().BeTrue();
        t.SetDueDate(null, Now).IsSuccess.Should().BeTrue();
        t.DueDate.Should().BeNull();
        t.OriginalDueDate.Should().Be(Today.AddDays(3));
    }

    [Fact]
    public void Checklist_rules()
    {
        var t = NewTask();
        for (var i = 0; i < TaskLimits.MaxChecklist; i++)
            t.AddChecklistLine($"line {i}", Now).IsSuccess.Should().BeTrue();
        t.AddChecklistLine("one too many", Now).Error.Should().Be(TaskErrors.ChecklistTooLong);
        t.AddChecklistLine(new string('x', 301), Now).Error.Should().Be(TaskErrors.ChecklistTooLong);
        var first = t.Checklist[0];
        t.TickChecklistLine(first.Id, true, Worker, Now).Value.DoneById.Should().Be(Worker);
        t.TickChecklistLine(first.Id, false, Worker, Now).Value.DoneAtUtc.Should().BeNull();
        var reversed = t.Checklist.Select(c => c.Id).Reverse().ToList();
        t.ReorderChecklist(reversed, Now).IsSuccess.Should().BeTrue();
        t.Checklist.OrderBy(c => c.Position).First().Id.Should().Be(reversed[0]);
        t.ReorderChecklist([reversed[0]], Now).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Participants_never_include_the_assignee()
    {
        var t = NewTask();
        var p = Guid.NewGuid();
        var (added, removed) = t.SetParticipants([p, Worker, p], Creator, Now);
        added.Should().Equal(p);
        removed.Should().BeEmpty();
        t.Assign(p, Creator, Now).IsSuccess.Should().BeTrue();
        t.Participants.Should().BeEmpty();
    }

    [Fact]
    public void Finished_or_archived_tasks_refuse_edits()
    {
        InStatus(TaskStatuses.Done).UpdateDetails("New title", null, Guid.NewGuid(), Priorities.Low, TaskComplexities.Simple, Today, Now)
            .Error.Should().Be(TaskErrors.InvalidTransition);
        var t = InStatus(TaskStatuses.Cancelled);
        t.Archive("tidy up", Creator, Now).IsSuccess.Should().BeTrue();
        t.SetEffort(1, 1, Now).Error.Should().Be(TaskErrors.Archived);
        t.Unarchive(Now).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Only_finished_standalone_tasks_are_archived()
    {
        NewTask().Archive("x", Creator, Now).Error.Should().Be(TaskErrors.ArchiveNotAllowed);
        var onItem = NewTask(item: Guid.NewGuid());
        onItem.Cancel("not needed", Now);
        onItem.Archive("x", Creator, Now).Error.Should().Be(TaskErrors.ArchiveNotAllowed);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(0.5, true)]
    [InlineData(999.5, true)]
    [InlineData(1000, false)]
    [InlineData(1.25, false)]
    [InlineData(-1, false)]
    public void Hours_are_half_hour_steps(double hours, bool valid) => TaskLimits.ValidHours((decimal)hours).Should().Be(valid);

    // ── recurrence (03-design §10) ──

    [Theory]
    [InlineData("2026-12-15", 0, "2026-12-20")]   // Tue → next Sunday
    [InlineData("2026-12-20", 0, "2026-12-27")]   // Sunday → the Sunday after
    [InlineData("2026-12-15", 2, "2026-12-22")]   // Tue → next Tue
    public void Weekly_next(string after, int day, string expected) =>
        Recurrence.Next(RecurrenceFrequencies.Weekly, day, DateOnly.Parse(after)).Should().Be(DateOnly.Parse(expected));

    [Theory]
    [InlineData("2027-01-31", 31, "2027-02-28")]
    [InlineData("2027-02-28", 31, "2027-03-31")]
    [InlineData("2028-01-31", 31, "2028-02-29")]   // leap year
    [InlineData("2026-12-10", 15, "2026-12-15")]
    [InlineData("2026-12-15", 15, "2027-01-15")]
    [InlineData("2027-04-30", 30, "2027-05-30")]
    public void Monthly_next_uses_the_last_day_of_short_months(string after, int day, string expected) =>
        Recurrence.Next(RecurrenceFrequencies.Monthly, day, DateOnly.Parse(after)).Should().Be(DateOnly.Parse(expected));

    [Fact]
    public void A_series_advances_and_stops_after_its_end_date()
    {
        var series = TaskSeries.Create(null, RecurrenceFrequencies.Weekly, 2, new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 29), "{}", Creator, Now);
        series.NextDueDate.Should().Be(new DateOnly(2026, 12, 22));
        series.IsDue(new DateOnly(2026, 12, 15), 7).Should().BeTrue();
        series.IsDue(new DateOnly(2026, 12, 14), 7).Should().BeFalse();
        series.Advance(Now);
        series.NextDueDate.Should().Be(new DateOnly(2026, 12, 29));
        series.Active.Should().BeTrue();
        series.Advance(Now);
        series.Active.Should().BeFalse();
        series.StoppedReason.Should().Be(TaskSeriesStopReasons.Ended);
    }

    [Fact]
    public void Event_occurrences_in_a_range_cross_month_ends()
    {
        var e = CalendarEvent.Create(CalendarEventTypes.Meeting, "Monthly review", new DateOnly(2026, 10, 31), null, null, null, null, null, null,
            RecurrenceFrequencies.Monthly, 31, new DateOnly(2027, 2, 28), [], Creator, Now);
        e.OccurrencesIn(new DateOnly(2026, 11, 1), new DateOnly(2027, 3, 31)).Should().Equal(
            new DateOnly(2026, 11, 30), new DateOnly(2026, 12, 31), new DateOnly(2027, 1, 31), new DateOnly(2027, 2, 28));
        e.OccurrencesIn(new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 1)).Should().Equal(new DateOnly(2026, 10, 31));
    }

    [Fact]
    public void A_single_event_appears_only_on_its_date()
    {
        var e = CalendarEvent.Create(CalendarEventTypes.FollowUp, "Call back", Today, new TimeOnly(9, 0), new TimeOnly(9, 30), null, null, null,
            null, null, null, null, [], Creator, Now);
        e.OccurrencesIn(Today, Today.AddDays(1)).Should().Equal(Today);
        e.OccurrencesIn(Today.AddDays(1), Today.AddDays(30)).Should().BeEmpty();
    }

    [Fact]
    public void Legal_date_verification_and_reset_on_date_change()
    {
        var e = CalendarEvent.Create(CalendarEventTypes.LegalDate, "Appeal deadline", Today.AddDays(10), null, null, null, null,
            "From judgment no. 12", Supervisor, null, null, null, [], Creator, Now);
        e.Verification.Should().Be(LegalDateVerification.NotVerified);
        e.Verify(true, null, Creator, Now).Error.Should().Be(CalendarErrors.NotVerifier);
        e.Verify(false, "Check the year", Supervisor, Now).IsSuccess.Should().BeTrue();
        e.Verification.Should().Be(LegalDateVerification.NotVerified);
        e.Verify(true, null, Supervisor, Now).IsSuccess.Should().BeTrue();
        e.Verification.Should().Be(LegalDateVerification.Verified);

        e.Update("Appeal deadline", Today.AddDays(10), null, null, "room 2", "From judgment no. 12", Supervisor, null, null, null, Now)
            .Value.Should().BeFalse("only the note changed");
        e.Update("Appeal deadline", Today.AddDays(11), null, null, null, "From judgment no. 12", Supervisor, null, null, null, Now)
            .Value.Should().BeTrue();
        e.Verification.Should().Be(LegalDateVerification.NotVerified);
        e.Cancel("moved", Now).IsSuccess.Should().BeTrue();
        e.Verify(true, null, Supervisor, Now).Error.Should().Be(CalendarErrors.Cancelled);
    }

    // ── policy (03-design §6, 09 SC3) ──

    private static WorkItemViewer Viewer(Guid id, params string[] permissions) =>
        new(id, new HashSet<string>([Permissions.Tasks.Read, .. permissions]));

    private static TaskFacts Facts(string status, Guid? itemOwner = null, bool onItem = false, bool inGroup = false, bool review = false,
        bool standalone = false, bool archived = false, bool participant = false) =>
        new(status, archived, standalone, false, false, Creator, Worker, standalone ? null : itemOwner ?? Guid.NewGuid(), onItem, participant,
            inGroup, review, AttachmentsEnabled: true);

    [Fact]
    public void Task_managers_are_the_creator_assigners_the_item_owner_and_item_managers()
    {
        var owner = Guid.NewGuid();
        var f = Facts(TaskStatuses.Todo, itemOwner: owner);
        TaskPolicy.IsManager(f, Viewer(Creator)).Should().BeTrue();
        TaskPolicy.IsManager(f, Viewer(owner)).Should().BeTrue();
        TaskPolicy.IsManager(f, Viewer(Guid.NewGuid(), Permissions.Tasks.Assign)).Should().BeTrue();
        TaskPolicy.IsManager(f, Viewer(Guid.NewGuid(), Permissions.WorkItems.Manage)).Should().BeTrue();
        TaskPolicy.IsManager(f with { IsStandalone = true, ItemOwnerId = null }, Viewer(Guid.NewGuid(), Permissions.WorkItems.Manage))
            .Should().BeFalse("work_items.manage covers tasks of items only");
        TaskPolicy.IsManager(f, Viewer(Worker)).Should().BeFalse();
    }

    [Fact]
    public void Assignee_works_the_task_but_does_not_cancel_reopen_or_reassign()
    {
        var actions = TaskPolicy.AllowedActions(Facts(TaskStatuses.Todo), Viewer(Worker, Permissions.Tasks.Create));
        actions.Should().Contain([TaskActions.Start, TaskActions.Complete, TaskActions.Hold, TaskActions.ChecklistTick, TaskActions.ChecklistAdd,
            TaskActions.PostUpdate, TaskActions.Comment, TaskActions.Effort, TaskActions.AddSubtask, TaskActions.Attach]);
        actions.Should().NotContain([TaskActions.Cancel, TaskActions.Reassign, TaskActions.Edit, TaskActions.ChangeDeadline,
            TaskActions.Participants, TaskActions.SubmitReview]);
        TaskPolicy.AllowedActions(Facts(TaskStatuses.InProgress, review: true), Viewer(Worker))
            .Should().Contain(TaskActions.SubmitReview).And.NotContain(TaskActions.Complete);
    }

    [Fact]
    public void Due_date_is_set_by_the_creator_and_supervisors_on_the_item_only()
    {
        var f = Facts(TaskStatuses.InProgress, onItem: true);
        TaskPolicy.CanSetDeadline(f, Viewer(Creator)).Should().BeTrue();
        TaskPolicy.CanSetDeadline(f, Viewer(Supervisor, Permissions.Reviews.Perform)).Should().BeTrue();
        TaskPolicy.CanSetDeadline(f with { ViewerOnItem = false }, Viewer(Supervisor, Permissions.Reviews.Perform)).Should().BeFalse();
        TaskPolicy.CanSetDeadline(f, Viewer(Guid.NewGuid(), Permissions.Tasks.Assign, Permissions.Tasks.ExtendDeadline))
            .Should().BeFalse("tasks.extend_deadline is not used (owner answer Q17)");
        TaskPolicy.CanSetDeadline(f with { IsStandalone = true }, Viewer(Supervisor, Permissions.Reviews.Perform)).Should().BeFalse();
    }

    [Fact]
    public void Only_review_group_members_decide()
    {
        var group = TaskPolicy.AllowedActions(Facts(TaskStatuses.InReview, inGroup: true, review: true), Viewer(Supervisor));
        group.Should().Contain([TaskActions.Approve, TaskActions.RequestChanges]);
        TaskPolicy.AllowedActions(Facts(TaskStatuses.InReview, review: true), Viewer(Creator))
            .Should().NotContain(TaskActions.Approve).And.Contain(TaskActions.WithdrawReview);
    }

    [Fact]
    public void Scheduled_tasks_are_seen_by_managers_and_item_supervisors_only()
    {
        var f = Facts(TaskStatuses.Scheduled, onItem: true);
        TaskPolicy.CanSeeScheduled(f, Viewer(Creator)).Should().BeTrue();
        TaskPolicy.CanSeeScheduled(f, Viewer(Supervisor, Permissions.Reviews.Perform)).Should().BeTrue();
        TaskPolicy.CanSeeScheduled(f with { ViewerOnItem = false }, Viewer(Worker)).Should().BeFalse();
        var actions = TaskPolicy.AllowedActions(f, Viewer(Creator));
        actions.Should().Contain([TaskActions.Release, TaskActions.Edit, TaskActions.Cancel]).And.NotContain(TaskActions.Start);
    }

    [Fact]
    public void Archived_tasks_allow_only_restore_and_delete_for_holders()
    {
        var f = Facts(TaskStatuses.Done, standalone: true, archived: true);
        TaskPolicy.AllowedActions(f, Viewer(Creator)).Should().BeEmpty();
        TaskPolicy.AllowedActions(f, Viewer(Guid.NewGuid(), Permissions.Tasks.Archive, Permissions.Tasks.Delete))
            .Should().Equal(TaskActions.Unarchive, TaskActions.Delete);
        TaskPolicy.AllowedActions(Facts(TaskStatuses.Done, standalone: true), Viewer(Guid.NewGuid(), Permissions.Tasks.Archive))
            .Should().Contain(TaskActions.Archive);
        TaskPolicy.AllowedActions(Facts(TaskStatuses.Done), Viewer(Guid.NewGuid(), Permissions.Tasks.Archive))
            .Should().NotContain(TaskActions.Archive, "tasks of a work item follow their item");
    }

    [Fact]
    public void Board_moves_follow_the_allowed_actions()
    {
        var todo = TaskPolicy.AllowedActions(Facts(TaskStatuses.Todo), Viewer(Worker));
        TaskPolicy.AllowedMoves(TaskStatuses.Todo, todo).Should().BeEquivalentTo([TaskStatuses.InProgress, TaskStatuses.Done, TaskStatuses.OnHold]);
        var done = TaskPolicy.AllowedActions(Facts(TaskStatuses.Done), Viewer(Worker));
        TaskPolicy.AllowedMoves(TaskStatuses.Done, done).Should().BeEmpty("only managers reopen");
        var doneManager = TaskPolicy.AllowedActions(Facts(TaskStatuses.Done), Viewer(Creator));
        TaskPolicy.AllowedMoves(TaskStatuses.Done, doneManager).Should().Equal(TaskStatuses.InProgress);
    }

    [Fact]
    public void Attach_rules_follow_TA3()
    {
        var f = Facts(TaskStatuses.InProgress);
        TaskPolicy.CanAttach(f, Viewer(Worker)).Should().BeTrue();
        TaskPolicy.CanAttach(f with { ViewerIsParticipant = true }, Viewer(Guid.NewGuid())).Should().BeTrue();
        TaskPolicy.CanAttach(f, Viewer(Guid.NewGuid())).Should().BeFalse();
        TaskPolicy.CanAttach(f with { Status = TaskStatuses.Done }, Viewer(Worker)).Should().BeFalse();
        TaskPolicy.CanAttach(f with { AttachmentsEnabled = false }, Viewer(Worker)).Should().BeFalse();
    }

    [Fact]
    public void Catalogs_hold_the_new_permissions_types_and_events()
    {
        Permissions.Exists(Permissions.Tasks.Archive).Should().BeTrue();
        Permissions.Exists(Permissions.Tasks.Delete).Should().BeTrue();
        var leader = DefaultRoles.All.Single(r => r.Name == DefaultRoles.Leader).Permissions;
        leader.Should().Contain([Permissions.Tasks.ReadAll, Permissions.Tasks.Archive]).And.NotContain(Permissions.Tasks.Delete);
        DefaultRoles.All.Single(r => r.Name == DefaultRoles.Manager).Permissions.Should().Contain([Permissions.Tasks.Archive, Permissions.Tasks.Delete]);

        NotificationCatalog.All.Where(t => t.Category == NotificationCategories.Tasks).Should().HaveCount(20);   // 17 + feature 08 (evaluated, excuse requested / decided)
        NotificationCatalog.All.Where(t => t.Category == NotificationCategories.Tasks).Should().OnlyContain(t => t.Mandatory == 0);
        NotificationCatalog.Get(NotificationTypes.TaskStatusChanged).Throttle.Should().Be(TimeSpan.FromMinutes(10));

        AuditModules.All.Should().Contain(AuditModules.Tasks);
        AuditEventCatalog.Get(AuditAction.TaskDeleted).IsCritical.Should().BeTrue();
        AuditEventCatalog.Get(AuditAction.TaskArchived).IsSecurity.Should().BeTrue();
        Enum.GetValues<AuditAction>().Should().OnlyContain(a => AuditEventCatalog.All.Any(e => e.Action == a));
    }
}
