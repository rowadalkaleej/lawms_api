using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using Domain.Services;

namespace LAWMS.UnitTests.Domain;

/// <summary>Feature 07 phase 1 gate: routing life cycle, purpose rules, who may send, recipient access, allowed actions.</summary>
public sealed class RoutingDomainTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Sender = Guid.NewGuid();
    private static readonly Guid Recipient = Guid.NewGuid();

    private static Routing New(string purpose, bool ack = true, DateOnly? due = null) =>
        Routing.Create(2026, 41, new RoutingDraft(Guid.NewGuid(), RoutingSubjectKinds.WorkItem, Guid.NewGuid(), Guid.NewGuid(), purpose,
            Sender, Recipient, "  Please check the papers ", Priorities.High, due, ack, null, 0, null), Now);

    private static WorkItemViewer Viewer(params string[] permissions) =>
        new(Guid.NewGuid(), new HashSet<string>([Permissions.Inbox.Read, .. permissions]));

    [Fact]
    public void Create_formats_reference_trims_and_applies_purpose_rules()
    {
        var r = New(RoutingPurposes.Action, due: new DateOnly(2026, 12, 20));
        r.Reference.Should().Be("RT-2026-00041");
        r.Instructions.Should().Be("Please check the papers");
        r.Status.Should().Be(RoutingStatuses.Received);
        r.DueDate.Should().Be(new DateOnly(2026, 12, 20));

        New(RoutingPurposes.Information, due: new DateOnly(2026, 12, 20)).DueDate.Should().BeNull();
        New(RoutingPurposes.Transfer, ack: false).RequiresAck.Should().BeTrue("transfer always needs an acknowledgment");
    }

    [Fact]
    public void Purpose_table_has_six_purposes_with_the_planned_rules()
    {
        RoutingPurposes.All.Select(p => p.Key).Should().Equal(
            RoutingPurposes.Action, RoutingPurposes.Response, RoutingPurposes.Coordination, RoutingPurposes.Information,
            RoutingPurposes.Delegation, RoutingPurposes.Transfer);
        RoutingPurposes.All.Where(p => p.SingleRecipient).Select(p => p.Key).Should().BeEquivalentTo([RoutingPurposes.Delegation, RoutingPurposes.Transfer]);
        RoutingPurposes.All.Where(p => !p.AllowsDue).Select(p => p.Key).Should().BeEquivalentTo([RoutingPurposes.Information, RoutingPurposes.Transfer]);
        RoutingPurposes.All.Where(p => p.OpensPending).Select(p => p.Key).Should().BeEquivalentTo(
            [RoutingPurposes.Action, RoutingPurposes.Response, RoutingPurposes.Coordination, RoutingPurposes.Delegation]);
        RoutingPurposes.All.Where(p => p.NeedsInstructions).Select(p => p.Key).Should().BeEquivalentTo(
            [RoutingPurposes.Coordination, RoutingPurposes.Delegation, RoutingPurposes.Transfer]);
        SystemValues.RoutingPurposes.Should().HaveCount(6);
    }

    [Fact]
    public void Start_then_complete_sets_times_and_acknowledges()
    {
        var r = New(RoutingPurposes.Action);
        r.Start(Now).IsSuccess.Should().BeTrue();
        r.Status.Should().Be(RoutingStatuses.InAction);
        r.AcknowledgedAtUtc.Should().Be(Now);
        r.Start(Now).IsFailure.Should().BeTrue();
        r.Complete("done", Now.AddHours(1)).IsSuccess.Should().BeTrue();
        r.Status.Should().Be(RoutingStatuses.Completed);
        r.FinishedAtUtc.Should().Be(Now.AddHours(1));
        r.FinishedById.Should().Be(Recipient);
        r.Complete(null, Now).IsFailure.Should().BeTrue("finished routings are read-only");
    }

    [Fact]
    public void Response_needs_text_to_complete()
    {
        var r = New(RoutingPurposes.Response);
        r.Complete(null, Now).Error.Code.Should().Be("Routing.ResponseRequired");
        r.Complete("ok", Now).Error.Code.Should().Be("Routing.ResponseRequired");
        r.Complete("Agreed, go ahead.", Now).IsSuccess.Should().BeTrue();
        r.Response.Should().Be("Agreed, go ahead.");
    }

    [Fact]
    public void Information_is_only_marked_read()
    {
        var r = New(RoutingPurposes.Information, ack: false);
        r.Start(Now).IsFailure.Should().BeTrue();
        r.Complete(null, Now).IsFailure.Should().BeTrue();
        r.Acknowledge(Now).IsFailure.Should().BeTrue("no acknowledgment was asked");
        r.MarkRead(Now).IsSuccess.Should().BeTrue();
        r.Status.Should().Be(RoutingStatuses.Completed);
        New(RoutingPurposes.Action).MarkRead(Now).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Transfer_is_completed_by_acknowledgment_and_cannot_be_returned_or_cancelled_by_sender()
    {
        var r = New(RoutingPurposes.Transfer);
        r.Start(Now).IsFailure.Should().BeTrue();
        r.Return("not mine", Now).IsFailure.Should().BeTrue();
        r.Cancel(RoutingCancelCauses.Sender, null, Sender, Now).IsFailure.Should().BeTrue();
        r.Acknowledge(Now).IsSuccess.Should().BeTrue();
        r.Status.Should().Be(RoutingStatuses.Completed);
    }

    [Fact]
    public void Acknowledge_once_and_keeps_status()
    {
        var r = New(RoutingPurposes.Action);
        r.Acknowledge(Now).IsSuccess.Should().BeTrue();
        r.Status.Should().Be(RoutingStatuses.Received);
        r.Acknowledge(Now).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Return_needs_reason()
    {
        var r = New(RoutingPurposes.Coordination);
        r.Return("no", Now).Error.Code.Should().Be("Routing.ReasonRequired");
        r.Return("Not in my area", Now).IsSuccess.Should().BeTrue();
        r.Status.Should().Be(RoutingStatuses.Returned);
        r.ReturnReason.Should().Be("Not in my area");
    }

    [Fact]
    public void Cancel_by_hook_records_cause_without_actor()
    {
        var r = New(RoutingPurposes.Delegation);
        r.Cancel(RoutingCancelCauses.RecordClosed, null, null, Now).IsSuccess.Should().BeTrue();
        r.CancelCause.Should().Be(RoutingCancelCauses.RecordClosed);
        r.FinishedById.Should().BeNull();
        r.Cancel(RoutingCancelCauses.Sender, null, Sender, Now).IsFailure.Should().BeTrue();
        New(RoutingPurposes.Transfer).Cancel(RoutingCancelCauses.RecordCancelled, null, null, Now).IsSuccess.Should().BeTrue("hooks end any open routing");
    }

    [Fact]
    public void Overdue_notice_once_per_deadline()
    {
        var r = New(RoutingPurposes.Action, due: new DateOnly(2026, 12, 15));
        r.IsOverdue(new DateOnly(2026, 12, 16)).Should().BeTrue();
        r.IsOverdue(new DateOnly(2026, 12, 15)).Should().BeFalse();
        r.MarkOverdueNotified().Should().BeTrue();
        r.MarkOverdueNotified().Should().BeFalse();
    }

    // ── who may send (03-design §4) ──

    [Theory]
    [InlineData(RoutingPurposes.Information, WorkItemRoles.Viewer, false, true)]
    [InlineData(RoutingPurposes.Action, WorkItemRoles.Viewer, false, false)]   // V2
    [InlineData(RoutingPurposes.Action, null, false, true)]                     // sees an internal item, not on it
    [InlineData(RoutingPurposes.Coordination, WorkItemRoles.Member, false, true)]
    [InlineData(RoutingPurposes.Delegation, WorkItemRoles.Member, false, false)]
    [InlineData(RoutingPurposes.Delegation, WorkItemRoles.Owner, true, true)]
    [InlineData(RoutingPurposes.Transfer, WorkItemRoles.Owner, true, false)]   // needs work_items.transfer
    public void Work_item_sender_table(string purpose, string? role, bool owner, bool expected) =>
        RoutingPolicy.CanSend(purpose, new RoutingSenderFacts(RoutingSubjectKinds.WorkItem, role, owner, false), Viewer()).Should().Be(expected);

    [Fact]
    public void Work_item_managers_and_transfer_holders()
    {
        var facts = new RoutingSenderFacts(RoutingSubjectKinds.WorkItem, WorkItemRoles.Viewer, false, false);
        RoutingPolicy.CanSend(RoutingPurposes.Delegation, facts, Viewer(Permissions.WorkItems.Manage)).Should().BeTrue();
        RoutingPolicy.CanSend(RoutingPurposes.Action, facts, Viewer(Permissions.WorkItems.Manage)).Should().BeTrue();
        RoutingPolicy.CanSend(RoutingPurposes.Transfer, facts, Viewer(Permissions.WorkItems.Transfer)).Should().BeTrue();
        RoutingPolicy.CanSend(RoutingPurposes.Information, facts,
            new WorkItemViewer(Guid.NewGuid(), new HashSet<string>())).Should().BeFalse("inbox.read is required");
    }

    [Theory]
    [InlineData(RoutingPurposes.Action, false, false, false, true)]
    [InlineData(RoutingPurposes.Delegation, false, false, false, false)]
    [InlineData(RoutingPurposes.Delegation, true, false, false, true)]    // assignee (V3)
    [InlineData(RoutingPurposes.Delegation, false, true, false, true)]    // item owner
    [InlineData(RoutingPurposes.Delegation, false, false, true, true)]    // tasks.assign
    [InlineData(RoutingPurposes.Transfer, true, false, false, false)]     // the assignee can't give the task away
    [InlineData(RoutingPurposes.Transfer, false, true, false, true)]
    [InlineData(RoutingPurposes.Transfer, false, false, true, true)]
    public void Task_sender_table(string purpose, bool assignee, bool itemOwner, bool assigner, bool expected)
    {
        var v = assigner ? Viewer(Permissions.Tasks.Assign) : Viewer();
        RoutingPolicy.CanSend(purpose, new RoutingSenderFacts(RoutingSubjectKinds.Task, null, itemOwner, assignee), v).Should().Be(expected);
    }

    [Fact]
    public void Documents_are_sent_for_information_only()
    {
        RoutingSubjectKinds.IsValid(RoutingSubjectKinds.Document).Should().BeTrue();
        // Being an owner or manager of the work item makes no difference.
        var facts = new RoutingSenderFacts(RoutingSubjectKinds.Document, WorkItemRoles.Owner, true, true, true);
        RoutingPolicy.SendablePurposes(facts, Viewer(Permissions.WorkItems.Manage, Permissions.WorkItems.Transfer, Permissions.Tasks.Assign))
            .Should().Equal(RoutingPurposes.Information);
        RoutingPolicy.SendablePurposes(facts, new WorkItemViewer(Guid.NewGuid(), new HashSet<string>())).Should().BeEmpty("inbox.read is required");
    }

    // ── recipient access truth table (03-design §4) ──

    [Theory]
    [InlineData(Confidentiality.Internal, true, true, false, RecipientAccessStates.Ok)]
    [InlineData(Confidentiality.Internal, false, false, true, RecipientAccessStates.Refused)]
    [InlineData(Confidentiality.Restricted, true, true, false, RecipientAccessStates.Ok)]
    [InlineData(Confidentiality.Restricted, false, true, true, RecipientAccessStates.WillBeAdded)]
    [InlineData(Confidentiality.Restricted, false, true, false, RecipientAccessStates.Refused)]
    [InlineData(Confidentiality.Restricted, false, false, true, RecipientAccessStates.Refused)]
    public void Recipient_access(string level, bool sees, bool hasRead, bool senderManages, string expected) =>
        RoutingPolicy.RecipientAccess(level, sees, hasRead, senderManages).Should().Be(expected);

    [Fact]
    public void Max_recipients_per_purpose()
    {
        RoutingPolicy.MaxRecipients(RoutingPurposes.Transfer, 20).Should().Be(1);
        RoutingPolicy.MaxRecipients(RoutingPurposes.Delegation, 20).Should().Be(1);
        RoutingPolicy.MaxRecipients(RoutingPurposes.Action, 20).Should().Be(20);
    }

    // ── allowed actions (03-design §9) ──

    private static readonly RoutingRecordState OpenRecord = new(false, false, false);

    private static IReadOnlyList<string> Actions(string purpose, string status, bool recipient, bool sender = false, bool ack = true,
        bool acknowledged = false, bool forward = true, RoutingRecordState? record = null, string? cause = null) =>
        RoutingPolicy.AllowedActions(new RoutingFacts(purpose, status, cause, ack, acknowledged, sender, recipient, forward, record ?? OpenRecord));

    [Fact]
    public void Recipient_of_open_action_routing()
    {
        Actions(RoutingPurposes.Action, RoutingStatuses.Received, true).Should().BeEquivalentTo(
        [
            RoutingActions.Acknowledge, RoutingActions.Start, RoutingActions.Complete, RoutingActions.Return, RoutingActions.Forward,
            RoutingActions.OpenRecord,
        ]);
        Actions(RoutingPurposes.Action, RoutingStatuses.InAction, true, acknowledged: true).Should().BeEquivalentTo(
            [RoutingActions.Complete, RoutingActions.Return, RoutingActions.Forward, RoutingActions.OpenRecord]);
        Actions(RoutingPurposes.Action, RoutingStatuses.Received, true, forward: false).Should().NotContain(RoutingActions.Forward);
    }

    [Fact]
    public void Information_and_transfer_actions()
    {
        Actions(RoutingPurposes.Information, RoutingStatuses.Received, true, ack: false).Should().BeEquivalentTo(
            [RoutingActions.MarkRead, RoutingActions.Return, RoutingActions.Forward, RoutingActions.OpenRecord]);
        Actions(RoutingPurposes.Transfer, RoutingStatuses.Received, true).Should().BeEquivalentTo(
            [RoutingActions.Acknowledge, RoutingActions.OpenRecord]);
        Actions(RoutingPurposes.Transfer, RoutingStatuses.Received, false, sender: true).Should().BeEquivalentTo([RoutingActions.OpenRecord]);
    }

    [Fact]
    public void Sender_cancels_open_and_resends_returned()
    {
        Actions(RoutingPurposes.Action, RoutingStatuses.Received, false, sender: true).Should().BeEquivalentTo(
            [RoutingActions.Cancel, RoutingActions.OpenRecord]);
        Actions(RoutingPurposes.Action, RoutingStatuses.Returned, false, sender: true).Should().Contain(RoutingActions.Resend);
        Actions(RoutingPurposes.Action, RoutingStatuses.Cancelled, false, sender: true, cause: RoutingCancelCauses.Sender)
            .Should().Contain(RoutingActions.Resend);
        Actions(RoutingPurposes.Action, RoutingStatuses.Cancelled, false, sender: true, cause: RoutingCancelCauses.RecordClosed)
            .Should().NotContain(RoutingActions.Resend);
    }

    [Fact]
    public void Finished_record_keeps_answering_but_no_start_forward_or_resend()   // V5
    {
        var done = new RoutingRecordState(false, false, true);
        Actions(RoutingPurposes.Response, RoutingStatuses.Received, true, record: done).Should().BeEquivalentTo(
            [RoutingActions.Acknowledge, RoutingActions.Complete, RoutingActions.Return, RoutingActions.OpenRecord]);
        Actions(RoutingPurposes.Action, RoutingStatuses.Returned, false, sender: true, record: done).Should().NotContain(RoutingActions.Resend);
    }

    [Fact]
    public void Archived_or_cancelled_record_is_read_only()
    {
        Actions(RoutingPurposes.Action, RoutingStatuses.Received, true, record: new RoutingRecordState(true, false, false))
            .Should().Equal(RoutingActions.OpenRecord);
        Actions(RoutingPurposes.Action, RoutingStatuses.Received, false, sender: true, record: new RoutingRecordState(false, true, false))
            .Should().Equal(RoutingActions.OpenRecord);
    }

    [Fact]
    public void Settings_ranges()
    {
        var s = RoutingSettings.Default();
        (s.DefaultResponseWorkingDays, s.MaxRecipients, s.AllowForward, s.CompletedTabDays).Should().Be(((short)0, (short)20, true, (short)90));
        RoutingSettings.InRange(0, 20, 90).Should().BeTrue();
        RoutingSettings.InRange(31, 20, 90).Should().BeFalse();
        RoutingSettings.InRange(0, 51, 90).Should().BeFalse();
        RoutingSettings.InRange(0, 20, 6).Should().BeFalse();
    }

    // ── task delegate rights (03-design §7, C2) ──

    [Fact]
    public void Task_delegate_gets_assignee_work_actions_only()
    {
        var assignee = Guid.NewGuid();
        var facts = new TaskFacts(TaskStatuses.Todo, false, true, false, false, Guid.NewGuid(), assignee, null, false, false, false, false,
            true, ViewerIsActiveDelegate: true);
        var delegateViewer = new WorkItemViewer(Guid.NewGuid(), new HashSet<string>([Permissions.Tasks.Read, Permissions.Tasks.Create]));
        var actions = TaskPolicy.AllowedActions(facts, delegateViewer);
        actions.Should().Contain([TaskActions.Start, TaskActions.Complete, TaskActions.Hold, TaskActions.ChecklistTick, TaskActions.Effort,
            TaskActions.PostUpdate, TaskActions.Attach]);
        actions.Should().NotContain([TaskActions.Reassign, TaskActions.Cancel, TaskActions.ChangeDeadline, TaskActions.ChangeReviewer,
            TaskActions.Participants, TaskActions.AddSubtask]);
        TaskPolicy.AllowedActions(facts with { ViewerIsActiveDelegate = false }, delegateViewer).Should().NotContain(TaskActions.Start);
    }

    [Fact]
    public void Inbox_catalogs_are_registered()
    {
        AuditModules.All.Should().Contain(AuditModules.Inbox);
        AuditEventCatalog.All.Count(e => e.Module == AuditModules.Inbox).Should().Be(10);
        NotificationCatalog.All.Count(t => t.Category == NotificationCategories.Inbox).Should().Be(6);
        NotificationCatalog.All.Where(t => t.Category == NotificationCategories.Inbox).Should().OnlyContain(t => !t.IsMandatory(NotificationChannel.InApp));
    }
}
