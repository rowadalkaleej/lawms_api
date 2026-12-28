using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Errors;
using Domain.Services;
using Infrastructure.Notifications;
using SharedKernel;

namespace LAWMS.UnitTests.Domain;

/// <summary>Feature 05 phase 1 gate: lifecycle, people, visibility, allowed actions, catalogs (03-design §4–§8, 11).</summary>
public sealed class WorkItemDomainTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Creator = Guid.NewGuid();
    private static readonly Guid Owner = Guid.NewGuid();

    private static WorkItem NewItem(Guid? owner = null, string conf = Confidentiality.Internal) =>
        WorkItem.Create(2026, 41, "  Supplier agreement review ", null, Guid.NewGuid(), Priorities.High, conf,
            owner ?? Owner, Creator, new DateOnly(2026, 12, 15), new DateOnly(2027, 1, 14), Now);

    [Theory]
    [InlineData(1, "WI-2026-0001")]
    [InlineData(41, "WI-2026-0041")]
    [InlineData(9999, "WI-2026-9999")]
    [InlineData(10000, "WI-2026-10000")]
    public void Reference_format(int number, string expected) => WorkItem.FormatReference(2026, number).Should().Be(expected);

    [Fact]
    public void Create_puts_owner_and_creator_on_the_item_and_trims_the_title()
    {
        var item = NewItem();
        item.Title.Should().Be("Supplier agreement review");
        item.Status.Should().Be(WorkItemStatuses.Open);
        item.RoleOf(Owner).Should().Be(WorkItemRoles.Owner);
        item.RoleOf(Creator).Should().Be(WorkItemRoles.Creator);
    }

    [Fact]
    public void Creator_who_owns_has_one_row_with_the_stronger_role()
    {
        var item = NewItem(owner: Creator);
        item.People.Should().ContainSingle().Which.Role.Should().Be(WorkItemRoles.Owner);
    }

    public static TheoryData<string, string, string?> Transitions => new()
    {
        // action, from, expected status (null = refused)
        { "start", WorkItemStatuses.Open, WorkItemStatuses.InProgress },
        { "start", WorkItemStatuses.InProgress, null },
        { "hold", WorkItemStatuses.Open, WorkItemStatuses.OnHold },
        { "hold", WorkItemStatuses.InProgress, WorkItemStatuses.OnHold },
        { "hold", WorkItemStatuses.OnHold, null },
        { "resume", WorkItemStatuses.OnHold, WorkItemStatuses.InProgress },
        { "resume", WorkItemStatuses.Open, null },
        { "cancel", WorkItemStatuses.OnHold, WorkItemStatuses.Cancelled },
        { "cancel", WorkItemStatuses.Closed, null },
        { "close", WorkItemStatuses.Open, WorkItemStatuses.Closed },
        { "close", WorkItemStatuses.OnHold, null },
        { "review", WorkItemStatuses.InProgress, WorkItemStatuses.InReview },
        { "review", WorkItemStatuses.OnHold, null },
        { "back", WorkItemStatuses.InReview, WorkItemStatuses.InProgress },
        { "reopen", WorkItemStatuses.Closed, WorkItemStatuses.InProgress },
        { "reopen", WorkItemStatuses.Cancelled, null },
    };

    [Theory]
    [MemberData(nameof(Transitions))]
    public void State_machine(string action, string from, string? expected)
    {
        var item = InStatus(from);
        var result = Apply(item, action);
        if (expected is null)
        {
            result.IsFailure.Should().BeTrue();
            result.Error.Should().Be(WorkItemErrors.InvalidTransition);
            item.Status.Should().Be(from);
        }
        else
        {
            result.IsSuccess.Should().BeTrue();
            item.Status.Should().Be(expected);
        }
    }

    [Fact]
    public void Close_records_outcome_and_reopen_clears_it()
    {
        var item = NewItem();
        item.Close("Signed with changes", "Task waived", Owner, Now).IsSuccess.Should().BeTrue();
        item.ClosedAtUtc.Should().Be(Now);
        item.ExceptionReason.Should().Be("Task waived");
        item.Reopen("New facts", Now).IsSuccess.Should().BeTrue();
        item.Outcome.Should().BeNull();
        item.ClosedAtUtc.Should().BeNull();
        item.StatusReason.Should().Be("New facts");
    }

    [Fact]
    public void Transfer_keeps_the_old_owner_as_member()
    {
        var item = NewItem();
        var next = Guid.NewGuid();
        item.TransferTo(next, Creator, Now).IsSuccess.Should().BeTrue();
        item.OwnerId.Should().Be(next);
        item.RoleOf(Owner).Should().Be(WorkItemRoles.Member);
        item.RoleOf(next).Should().Be(WorkItemRoles.Owner);
        item.TransferTo(next, Creator, Now).Error.Should().Be(WorkItemErrors.SameOwner);
    }

    [Fact]
    public void SetPeople_adds_removes_and_never_touches_the_owner()
    {
        var item = NewItem();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var (added, removed) = item.SetPeople([a, Owner], [b, a], Creator, Now);
        added.Should().BeEquivalentTo([a, b]);
        removed.Should().BeEmpty();
        item.RoleOf(a).Should().Be(WorkItemRoles.Member);   // listed in both: member wins
        item.RoleOf(b).Should().Be(WorkItemRoles.Viewer);
        item.RoleOf(Owner).Should().Be(WorkItemRoles.Owner);

        (added, removed) = item.SetPeople([], [b], Creator, Now);
        added.Should().BeEmpty();
        removed.Should().BeEquivalentTo([a]);
        item.IsOnItem(a).Should().BeFalse();
    }

    [Fact]
    public void Removing_the_creator_as_member_keeps_creator_access()
    {
        var item = NewItem();
        item.SetPeople([Creator], [], Owner, Now);
        item.RoleOf(Creator).Should().Be(WorkItemRoles.Member);
        item.SetPeople([], [], Owner, Now);
        item.RoleOf(Creator).Should().Be(WorkItemRoles.Creator);
        item.RemoveCreatorAccess(Now).Should().BeTrue();
        item.IsOnItem(Creator).Should().BeFalse();
    }

    [Fact]
    public void Archive_only_finished_items_and_archived_items_are_read_only()
    {
        var item = NewItem();
        item.Archive("Old", Owner, Now).Error.Should().Be(WorkItemErrors.ArchiveNotAllowed);
        item.Cancel("Duplicate", Now);
        item.Archive("Old", Owner, Now).IsSuccess.Should().BeTrue();
        item.Reopen("x", Now).Error.Should().Be(WorkItemErrors.Archived);
        item.ChangeConfidentiality(Confidentiality.Restricted, Now).Error.Should().Be(WorkItemErrors.Archived);
        item.DeleteAvailableFrom(30).Should().Be(new DateOnly(2027, 1, 14));
        item.Unarchive(Now).IsSuccess.Should().BeTrue();
        item.Status.Should().Be(WorkItemStatuses.Cancelled);
    }

    [Theory]
    [InlineData(Confidentiality.Internal, false, true)]
    [InlineData(Confidentiality.Restricted, false, false)]
    [InlineData(Confidentiality.Restricted, true, true)]
    public void Visibility_truth_table(string level, bool isAssigned, bool visible) =>
        Confidentiality.CanSee(level, isAssigned).Should().Be(visible);

    private static WorkItemViewer Viewer(params string[] permissions) =>
        new(Guid.NewGuid(), new HashSet<string>(permissions) { Permissions.WorkItems.Read });

    private static WorkItemState State(string status, Guid owner, string? role, string conf = Confidentiality.Internal,
        bool archived = false, Guid? approver = null) =>
        new(status, conf, archived, owner, role, approver, false, AttachmentsEnabled: true);

    [Fact]
    public void Owner_gets_lifecycle_actions_member_does_not()
    {
        var owner = Viewer();
        var asOwner = WorkItemPolicy.AllowedActions(State(WorkItemStatuses.Open, owner.UserId, WorkItemRoles.Owner), owner);
        asOwner.Should().Contain([WorkItemActions.Edit, WorkItemActions.Start, WorkItemActions.Close, WorkItemActions.PostUpdate, WorkItemActions.Attach]);
        asOwner.Should().NotContain([WorkItemActions.Transfer, WorkItemActions.RequestUpdate, WorkItemActions.Archive]);

        var member = Viewer();
        var asMember = WorkItemPolicy.AllowedActions(State(WorkItemStatuses.Open, owner.UserId, WorkItemRoles.Member), member);
        asMember.Should().BeEquivalentTo([WorkItemActions.PostUpdate, WorkItemActions.Comment, WorkItemActions.Attach]);

        var viewer = Viewer();
        WorkItemPolicy.AllowedActions(State(WorkItemStatuses.Open, owner.UserId, WorkItemRoles.Viewer), viewer)
            .Should().BeEquivalentTo([WorkItemActions.Comment]);
    }

    [Fact]
    public void Manager_acts_as_owner_requests_updates_and_archives_finished_items()
    {
        var manager = Viewer(Permissions.WorkItems.Manage, Permissions.WorkItems.Transfer, Permissions.WorkItems.Archive,
            Permissions.WorkItems.Delete);
        var open = WorkItemPolicy.AllowedActions(State(WorkItemStatuses.InProgress, Guid.NewGuid(), null), manager);
        open.Should().Contain([WorkItemActions.Edit, WorkItemActions.Transfer, WorkItemActions.RequestUpdate, WorkItemActions.Close]);
        open.Should().NotContain(WorkItemActions.Archive);

        WorkItemPolicy.AllowedActions(State(WorkItemStatuses.Closed, Guid.NewGuid(), null), manager)
            .Should().Contain([WorkItemActions.Reopen, WorkItemActions.Archive]);

        WorkItemPolicy.AllowedActions(State(WorkItemStatuses.Closed, Guid.NewGuid(), null, archived: true), manager)
            .Should().BeEquivalentTo([WorkItemActions.Unarchive, WorkItemActions.Delete]);
    }

    [Fact]
    public void Restricted_items_give_nothing_to_someone_who_is_not_on_them_except_with_full_access()
    {
        var state = State(WorkItemStatuses.Open, Guid.NewGuid(), null, Confidentiality.Restricted);
        WorkItemPolicy.AllowedActions(state, Viewer(Permissions.WorkItems.Manage, Permissions.WorkItems.Delete)).Should().BeEmpty();
        WorkItemPolicy.AllowedActions(state, Viewer(Permissions.WorkItems.Manage, Permissions.Records.FullAccess)).Should().Contain(WorkItemActions.Edit);
    }

    [Fact]
    public void Full_access_decides_a_closure_someone_else_was_asked_for()
    {
        var state = State(WorkItemStatuses.InReview, Guid.NewGuid(), null, Confidentiality.Restricted, approver: Guid.NewGuid());
        WorkItemPolicy.AllowedActions(state, Viewer(Permissions.Approvals.Perform, Permissions.Records.FullAccess))
            .Should().Contain([WorkItemActions.ApproveClosure, WorkItemActions.RejectClosure]);
    }

    [Fact]
    public void Full_access_belongs_to_the_manager_role_only()
    {
        DefaultRoles.All.Where(r => r.Permissions.Contains(Permissions.Records.FullAccess)).Select(r => r.Name).Should().Equal(DefaultRoles.Manager);
        Permissions.IsProtected(Permissions.Records.FullAccess).Should().BeTrue();
        Permissions.IsProtected(Permissions.WorkItems.Read).Should().BeFalse();
        Confidentiality.All.Select(l => l.Key).Should().Equal(Confidentiality.Internal, Confidentiality.Restricted);
    }

    [Fact]
    public void Only_the_chosen_approver_decides_closure()
    {
        var approver = Viewer(Permissions.Approvals.Perform);
        WorkItemPolicy.AllowedActions(State(WorkItemStatuses.InReview, Guid.NewGuid(), null, approver: approver.UserId), approver)
            .Should().Contain([WorkItemActions.ApproveClosure, WorkItemActions.RejectClosure]);
        var other = Viewer(Permissions.Approvals.Perform);
        WorkItemPolicy.AllowedActions(State(WorkItemStatuses.InReview, Guid.NewGuid(), null, approver: approver.UserId), other)
            .Should().NotContain(WorkItemActions.ApproveClosure);
    }

    [Fact]
    public void New_permissions_are_in_the_catalog_and_default_roles()
    {
        PermissionCatalog.ByKey.Should().ContainKeys(Permissions.WorkItems.Manage, Permissions.WorkItems.Archive, Permissions.WorkItems.Delete);
        DefaultRoles.All.Single(r => r.Name == DefaultRoles.Manager).Permissions
            .Should().Contain([Permissions.WorkItems.Manage, Permissions.WorkItems.Archive, Permissions.WorkItems.Delete]);
        var leader = DefaultRoles.All.Single(r => r.Name == DefaultRoles.Leader).Permissions;
        leader.Should().Contain([Permissions.WorkItems.Manage, Permissions.WorkItems.Archive]);
        leader.Should().NotContain(Permissions.WorkItems.Delete);
    }

    [Fact]
    public void Every_work_item_notification_type_renders_without_the_title_of_a_confidential_item()
    {
        var types = NotificationCatalog.All.Where(t => t.Category == NotificationCategories.WorkItems).ToList();
        types.Should().HaveCount(13);
        foreach (var type in types)
        foreach (var arabic in new[] { false, true })
        {
            var p = new Dictionary<string, string> { ["ref"] = "WI-2026-0041", ["title"] = "Secret merger", ["conf"] = Confidentiality.Restricted };
            var rendered = NotificationTemplates.Render(new TemplateContext(type, arabic, p, "Test User", "مستخدم", "/work-items/WI-2026-0041",
                "WI-2026-0041", Now, "https://legal.example"));
            rendered.Title.Should().NotContain("Secret merger");
            (rendered.Body ?? "").Should().NotContain("Secret merger");
            rendered.EmailHtml.Should().NotContain("Secret merger");
            rendered.Title.Should().Contain("WI-2026-0041");
        }
    }

    private static WorkItem InStatus(string status)
    {
        var item = NewItem();
        switch (status)
        {
            case WorkItemStatuses.InProgress: item.Start(Now); break;
            case WorkItemStatuses.OnHold: item.Hold("Waiting", Now); break;
            case WorkItemStatuses.InReview: item.SendForClosureApproval(Now); break;
            case WorkItemStatuses.Closed: item.Close("Done", null, Owner, Now); break;
            case WorkItemStatuses.Cancelled: item.Cancel("Duplicate", Now); break;
        }
        item.Status.Should().Be(status);
        return item;
    }

    private static Result Apply(WorkItem item, string action) => action switch
    {
        "start" => item.Start(Now),
        "hold" => item.Hold("Waiting for documents", Now),
        "resume" => item.Resume(Now),
        "cancel" => item.Cancel("Registered twice", Now),
        "close" => item.Status is WorkItemStatuses.Open or WorkItemStatuses.InProgress ? item.Close("Done", null, Owner, Now) : WorkItemErrors.InvalidTransition,
        "review" => item.SendForClosureApproval(Now),
        "back" => item.BackFromReview(Now),
        "reopen" => item.Reopen("New facts", Now),
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };
}
