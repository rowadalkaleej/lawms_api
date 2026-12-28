using Domain.Constants;
using Domain.Entities;
using Domain.Errors;
using Domain.Services;
using A = Domain.Constants.CorrespondenceActions;
using S = Domain.Constants.CorrespondenceStatuses;

namespace LAWMS.UnitTests.Domain;

/// <summary>Feature 10: state machine and the "who may do what" table (03-design §5, §7–§9).</summary>
public class CorrespondenceDomainTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 23);
    private static readonly Guid Creator = Guid.NewGuid(), Responsible = Guid.NewGuid(), Approver = Guid.NewGuid(), Other = Guid.NewGuid();

    private static readonly string[] EmployeePerms =
        [Permissions.Correspondence.Read, Permissions.Correspondence.Create, Permissions.Inbox.Read, Permissions.Tasks.Create];
    private static readonly string[] ManagerPerms = [.. EmployeePerms, Permissions.Correspondence.Manage];

    private static Letter New(string type, string? direction = null, DateOnly? replyBy = null) =>
        Letter.Create(2026, 1, new LetterDraft(type, CorrespondenceTypes.Direction(type, direction)!, "  Subject  ", " Example Authority ", " ", Today,
            null, Responsible, null, null, null, replyBy), Creator, Now);

    private static Letter InState(string type, string status)
    {
        var l = New(type, type == CorrespondenceTypes.Internal ? CorrespondenceDirections.Sent : null);
        switch (status)
        {
            case S.InProgress: l.Start(Now); break;
            case S.Responded: l.MarkAnswered(Now); break;
            case S.Closed: l.Close(null, Now); break;
            case S.InApproval: l.Submit(Approver, Responsible, Now); break;
            case S.Approved: l.Submit(Approver, Responsible, Now); l.Approve(Approver, Now); break;
            case S.Sent: l.Submit(Approver, Responsible, Now); l.Approve(Approver, Now); l.MarkSent(Today, Now); break;
            case S.Cancelled: l.Cancel("Registered twice", Now); break;
        }
        Assert.Equal(status, l.Status);
        return l;
    }

    private static CorrespondenceFacts Facts(Letter l, Guid viewer, bool itemArchived = false) => new(
        l.Type, l.Direction, l.Status, l.IsArchived, l.WorkItemId is not null, l.ResponsibleId == viewer, l.CreatedById == viewer,
        l.ApproverId == viewer, l.SubmittedById == viewer, itemArchived);

    private static string[] Actions(Letter l, Guid viewer, string[] perms) =>
        [.. CorrespondencePolicy.AllowedActions(Facts(l, viewer), new WorkItemViewer(viewer, perms.ToHashSet()))];

    [Theory]
    [InlineData("incoming", null, "received")]
    [InlineData("incoming", "sent", null)]
    [InlineData("outgoing", null, "sent")]
    [InlineData("outgoing", "received", null)]
    [InlineData("internal", null, null)]
    [InlineData("internal", "received", "received")]
    [InlineData("internal", "sent", "sent")]
    [InlineData("fax", "sent", null)]
    public void The_type_decides_the_direction(string type, string? chosen, string? expected) =>
        Assert.Equal(expected, CorrespondenceTypes.Direction(type, chosen));

    [Fact]
    public void A_new_letter_starts_in_the_first_state_of_its_direction()
    {
        var received = New("incoming", replyBy: Today.AddDays(7));
        Assert.Equal(S.Registered, received.Status);
        Assert.Equal("COR-2026-0001", received.Reference);
        Assert.Equal("Subject", received.Subject);
        Assert.Null(received.PartyReference);
        Assert.True(received.AwaitsReply);
        Assert.Equal(S.Draft, New("outgoing").Status);
        Assert.Equal(S.Draft, New("internal", "sent").Status);
        Assert.Equal(S.Registered, New("internal", "received").Status);
    }

    // ── every action in every state, per actor (03-design §5) ──

    public static TheoryData<string, string, string[], string[], string[]> Table => new()
    {
        // type, status, the responsible person, the creator (not responsible), a manager
        {
            "incoming", S.Registered,
            [A.Edit, A.ChangeDeadline, A.Start, A.Reply, A.Close, A.Cancel, A.Link, A.Forward, A.Attach, A.ManageFiles, A.CreateFollowUp],
            [A.Edit, A.Attach, A.ManageFiles],
            [A.Edit, A.ChangeDeadline, A.Start, A.Reply, A.Close, A.Cancel, A.ChangeResponsible, A.Link, A.Forward, A.Attach, A.ManageFiles, A.CreateFollowUp]
        },
        {
            "incoming", S.InProgress,
            [A.Edit, A.ChangeDeadline, A.Reply, A.Close, A.Cancel, A.Link, A.Forward, A.Attach, A.ManageFiles, A.CreateFollowUp],
            [],
            [A.Edit, A.ChangeDeadline, A.Reply, A.Close, A.Cancel, A.ChangeResponsible, A.Link, A.Forward, A.Attach, A.ManageFiles, A.CreateFollowUp]
        },
        {
            "incoming", S.Responded,
            [A.Reply, A.Close, A.Link, A.Forward, A.Attach, A.CreateFollowUp],
            [],
            [A.Reply, A.Close, A.Link, A.Forward, A.Attach, A.CreateFollowUp]
        },
        {
            "incoming", S.Closed,
            [A.Reply, A.Link, A.Attach, A.CreateFollowUp],
            [],
            [A.Reply, A.Reopen, A.Link, A.Attach, A.CreateFollowUp, A.Archive]
        },
        { "incoming", S.Cancelled, [], [], [A.Archive] },
        {
            "outgoing", S.Draft,
            [A.Edit, A.Submit, A.Cancel, A.Link, A.Forward, A.Attach, A.ManageFiles, A.CreateFollowUp],
            [A.Edit, A.Attach, A.ManageFiles],
            [A.Edit, A.Submit, A.Cancel, A.ChangeResponsible, A.Link, A.Forward, A.Attach, A.ManageFiles, A.CreateFollowUp]
        },
        {
            "internal", S.Draft,
            [A.Edit, A.Submit, A.Cancel, A.Link, A.Forward, A.Attach, A.ManageFiles, A.CreateFollowUp],
            [A.Edit, A.Attach, A.ManageFiles],
            [A.Edit, A.Submit, A.Cancel, A.ChangeResponsible, A.Link, A.Forward, A.Attach, A.ManageFiles, A.CreateFollowUp]
        },
        {
            "outgoing", S.InApproval,
            [A.Recall, A.Cancel, A.Link, A.Forward, A.CreateFollowUp],
            [],
            [A.Recall, A.Cancel, A.ChangeResponsible, A.Link, A.Forward, A.CreateFollowUp]
        },
        {
            "outgoing", S.Approved,
            [A.Recall, A.MarkSent, A.Cancel, A.Link, A.Forward, A.CreateFollowUp],
            [],
            [A.Recall, A.MarkSent, A.Cancel, A.ChangeResponsible, A.Link, A.Forward, A.CreateFollowUp]
        },
        {
            "outgoing", S.Sent,
            [A.Reply, A.Link, A.Forward, A.Attach, A.CreateFollowUp],
            [],
            [A.Reply, A.Link, A.Forward, A.Attach, A.CreateFollowUp, A.Archive]
        },
        { "outgoing", S.Cancelled, [], [], [A.Archive] },
    };

    [Theory, MemberData(nameof(Table))]
    public void Allowed_actions_follow_the_table(string type, string status, string[] responsible, string[] creator, string[] manager)
    {
        var l = InState(type, status);
        Assert.Equal(responsible, Actions(l, Responsible, EmployeePerms));
        Assert.Equal(creator, Actions(l, Creator, EmployeePerms));
        Assert.Equal(manager, Actions(l, Other, ManagerPerms));
        Assert.DoesNotContain(Actions(l, Other, [Permissions.Correspondence.Read]), _ => true);   // a plain reader does nothing
    }

    [Fact]
    public void Archived_letters_and_letters_of_archived_items_are_read_only()
    {
        var l = InState("incoming", S.Closed);
        Assert.True(l.Archive(Other, "Finished", Now).IsSuccess);
        Assert.Equal([A.Unarchive], Actions(l, Other, ManagerPerms));
        Assert.Equal(CorrespondenceErrors.Archived, l.Reopen("Again", null, Now).Error);
        var viewer = new WorkItemViewer(Other, ManagerPerms.ToHashSet());
        Assert.Empty(CorrespondencePolicy.AllowedActions(Facts(l, Other, itemArchived: true), viewer));
        Assert.Equal(CorrespondenceErrors.ArchiveNotAllowed, InState("incoming", S.InProgress).Archive(Other, "Finished", Now).Error);
    }

    // ── approval (CR9–CR11, V1, AP6) ──

    [Fact]
    public void Creator_responsible_and_submitter_cannot_approve()
    {
        var l = New("outgoing");
        Assert.Equal(CorrespondenceErrors.SelfDecision, l.Submit(Creator, Other, Now).Error);
        Assert.Equal(CorrespondenceErrors.SelfDecision, l.Submit(Responsible, Other, Now).Error);
        Assert.Equal(CorrespondenceErrors.SelfDecision, l.Submit(Other, Other, Now).Error);
        Assert.Equal(S.Draft, l.Status);

        Assert.True(l.Submit(Approver, Other, Now).IsSuccess);
        Assert.True(CorrespondencePolicy.CanDecide(Facts(l, Approver), new WorkItemViewer(Approver, new HashSet<string> { Permissions.Approvals.Perform })));
        Assert.False(CorrespondencePolicy.CanDecide(Facts(l, Other), new WorkItemViewer(Other, ManagerPerms.ToHashSet())));
        // Q4: the right is checked again at the decision; Q11: someone who changed the letter never approves it.
        Assert.False(CorrespondencePolicy.CanDecide(Facts(l, Approver), new WorkItemViewer(Approver, new HashSet<string>())));
        Assert.False(CorrespondencePolicy.CanDecide(Facts(l, Approver) with { ViewerChangedIt = true },
            new WorkItemViewer(Approver, new HashSet<string> { Permissions.Approvals.Perform })));
        Assert.Equal(CorrespondenceErrors.ResponsibleIsApprover, l.ChangeResponsible(Approver, Now).Error);
    }

    [Fact]
    public void Outgoing_needs_approval_before_sent_and_going_back_to_draft_clears_it()
    {
        var l = New("outgoing");
        Assert.Equal(CorrespondenceErrors.ApprovalRequired, l.MarkSent(Today, Now).Error);
        l.Submit(Approver, Responsible, Now);
        Assert.Equal(CorrespondenceErrors.ApprovalRequired, l.MarkSent(Today, Now).Error);
        l.Approve(Approver, Now);
        Assert.Equal(CorrespondenceErrors.InvalidState, l.UpdateDetails("New subject", "Party", null, Today, null, Now).Error);   // CR11
        Assert.True(l.BackToDraft(Now).IsSuccess);
        Assert.Null(l.ApproverId);
        Assert.Null(l.ApprovedAtUtc);
        Assert.Equal(CorrespondenceErrors.ApprovalRequired, l.MarkSent(Today, Now).Error);

        Assert.Equal(CorrespondenceErrors.ApprovalRequired, New("internal", "sent").MarkSent(Today, Now).Error);   // Q10: internal letters too
    }

    // ── replies (CR6, CR8) ──

    [Fact]
    public void Closing_without_the_required_reply_needs_a_reason()
    {
        var l = New("incoming", replyBy: Today.AddDays(7));
        Assert.Equal(CorrespondenceErrors.ReasonRequired, l.Close(" ", Now).Error);
        Assert.True(l.Close("Answered by phone", Now).IsSuccess);

        var answered = New("incoming", replyBy: Today.AddDays(7));
        Assert.True(answered.MarkAnswered(Now));
        Assert.False(answered.AwaitsReply);
        Assert.False(answered.MarkAnswered(Now));
        Assert.True(answered.Close(null, Now).IsSuccess);
        Assert.True(answered.Reopen("More questions", Today.AddDays(5), Now).IsSuccess);
        Assert.Null(answered.ClosedAtUtc);
        Assert.Equal(S.InProgress, answered.Status);
    }

    [Fact]
    public void A_letter_is_linked_to_a_work_item_once()
    {
        var l = New("incoming");
        Assert.True(l.Link(Guid.NewGuid(), null, Now).IsSuccess);
        Assert.Equal(CorrespondenceErrors.AlreadyLinked, l.Link(Guid.NewGuid(), null, Now).Error);
    }

    [Theory]
    [InlineData(RoutingPurposes.Action, true)]
    [InlineData(RoutingPurposes.Response, true)]
    [InlineData(RoutingPurposes.Information, true)]
    [InlineData(RoutingPurposes.Coordination, false)]
    [InlineData(RoutingPurposes.Delegation, false)]
    [InlineData(RoutingPurposes.Transfer, false)]
    public void Letters_are_forwarded_for_three_purposes(string purpose, bool allowed) =>
        Assert.Equal(allowed, RoutingPolicy.CanSend(purpose, new RoutingSenderFacts(RoutingSubjectKinds.Correspondence, WorkItemRoles.Owner, true, false, true),
            new WorkItemViewer(Other, new HashSet<string> { Permissions.Inbox.Read, Permissions.WorkItems.Transfer, Permissions.WorkItems.Manage })));

    [Fact]
    public void Someone_without_a_role_on_the_letter_forwards_nothing() =>
        Assert.False(RoutingPolicy.CanSend(RoutingPurposes.Information, new RoutingSenderFacts(RoutingSubjectKinds.Correspondence, WorkItemRoles.Owner, true, false),
            new WorkItemViewer(Other, new HashSet<string> { Permissions.Inbox.Read, Permissions.WorkItems.Transfer, Permissions.WorkItems.Manage })));

    [Fact]
    public void Default_roles_hold_the_new_permissions()
    {
        static bool Holds(string role, string p) => DefaultRoles.All.Single(r => r.Name == role).Permissions.Contains(p);
        foreach (var role in DefaultRoles.All.Select(r => r.Name))
        {
            Assert.Equal(role is DefaultRoles.Manager or DefaultRoles.Leader or DefaultRoles.Employee, Holds(role, Permissions.Correspondence.Create));
            Assert.Equal(role is DefaultRoles.Manager or DefaultRoles.Leader, Holds(role, Permissions.Correspondence.Manage));
        }
    }
}
