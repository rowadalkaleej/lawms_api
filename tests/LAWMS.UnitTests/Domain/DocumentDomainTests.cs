using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using Domain.Errors;
using Domain.Services;
using Infrastructure.Notifications;
using SharedKernel;
using A = Domain.Constants.DocumentActions;

namespace LAWMS.UnitTests.Domain;

/// <summary>Feature 11 phase 1 gate: who sees a document (03-design §4), who may do what (§3), and the pure rules around them.</summary>
public class DocumentDomainTests
{
    private const string Internal = "internal", Restricted = "restricted", ForRecord = "record", ForNamed = "named";
    private static readonly DateTime Now = new(2026, 12, 28, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Me = Guid.NewGuid(), Uploader = Guid.NewGuid(), Other = Guid.NewGuid(), Category = Guid.NewGuid();

    private static WorkItemViewer Viewer(params string[] permissions) => new(Me, permissions.ToHashSet());

    // ── visibility: the table of 03-design §4 ──

    [Theory]
    // internal document on an internal record
    [InlineData(Internal, ForRecord, Internal, "on_record", true)]
    [InlineData(Internal, ForRecord, Internal, "on_record_without_read", true)]
    [InlineData(Internal, ForRecord, Internal, "named", true)]
    [InlineData(Internal, ForRecord, Internal, "named_without_read", true)]
    [InlineData(Internal, ForRecord, Internal, "role_only", true)]
    [InlineData(Internal, ForRecord, Internal, "no_read", false)]
    [InlineData(Internal, ForRecord, Internal, "manager", true)]
    // restricted for the record's people: by its own level, by the record's level, by both
    [InlineData(Restricted, ForRecord, Internal, "on_record", true)]
    [InlineData(Restricted, ForRecord, Internal, "on_record_without_read", true)]
    [InlineData(Restricted, ForRecord, Internal, "named", true)]
    [InlineData(Restricted, ForRecord, Internal, "named_without_read", true)]
    [InlineData(Restricted, ForRecord, Internal, "role_only", false)]
    [InlineData(Restricted, ForRecord, Internal, "no_read", false)]
    [InlineData(Restricted, ForRecord, Internal, "manager", true)]
    [InlineData(Internal, ForRecord, Restricted, "on_record", true)]
    [InlineData(Internal, ForRecord, Restricted, "on_record_without_read", true)]
    [InlineData(Internal, ForRecord, Restricted, "named", true)]
    [InlineData(Internal, ForRecord, Restricted, "named_without_read", true)]
    [InlineData(Internal, ForRecord, Restricted, "role_only", false)]
    [InlineData(Internal, ForRecord, Restricted, "manager", true)]
    [InlineData(Restricted, ForRecord, Restricted, "on_record", true)]
    [InlineData(Restricted, ForRecord, Restricted, "named", true)]
    [InlineData(Restricted, ForRecord, Restricted, "role_only", false)]
    [InlineData(Restricted, ForRecord, Restricted, "manager", true)]
    // restricted, named people only
    [InlineData(Restricted, ForNamed, Internal, "on_record", false)]
    [InlineData(Restricted, ForNamed, Internal, "on_record_without_read", false)]
    [InlineData(Restricted, ForNamed, Internal, "named", true)]
    [InlineData(Restricted, ForNamed, Internal, "named_without_read", true)]
    [InlineData(Restricted, ForNamed, Internal, "role_only", false)]
    [InlineData(Restricted, ForNamed, Internal, "manager", true)]
    [InlineData(Restricted, ForNamed, Restricted, "on_record", false)]
    [InlineData(Restricted, ForNamed, Restricted, "named", true)]
    [InlineData(Restricted, ForNamed, Restricted, "role_only", false)]
    [InlineData(Restricted, ForNamed, Restricted, "manager", true)]
    // without a link
    [InlineData(Internal, ForRecord, null, "role_only", true)]
    [InlineData(Internal, ForRecord, null, "named_without_read", true)]
    [InlineData(Internal, ForRecord, null, "no_read", false)]
    [InlineData(Internal, ForRecord, null, "manager", true)]
    [InlineData(Restricted, ForNamed, null, "named", true)]
    [InlineData(Restricted, ForNamed, null, "named_without_read", true)]
    [InlineData(Restricted, ForNamed, null, "role_only", false)]
    [InlineData(Restricted, ForNamed, null, "manager", true)]
    // an internal document on a record the viewer can't see
    [InlineData(Internal, ForRecord, Internal, "record_hidden", false)]
    [InlineData(Internal, ForRecord, Internal, "record_hidden_but_named", true)]
    // an explicit denial wins over everything, full access included (OD1)
    [InlineData(Internal, ForRecord, Internal, "denied_role", false)]
    [InlineData(Internal, ForRecord, Internal, "denied_on_record", false)]
    [InlineData(Internal, ForRecord, Internal, "denied_named", false)]
    [InlineData(Internal, ForRecord, Internal, "denied_manager", false)]
    [InlineData(Restricted, ForRecord, Restricted, "denied_on_record", false)]
    [InlineData(Restricted, ForNamed, null, "denied_named", false)]
    [InlineData(Restricted, ForNamed, null, "denied_manager", false)]
    public void Who_sees_a_document(string ownLevel, string audience, string? recordLevel, string who, bool sees)
    {
        var a = new DocumentAccess(ownLevel, audience, recordLevel,
            ViewerIsNamed: who is "named" or "named_without_read" or "record_hidden_but_named" or "denied_named",
            ViewerIsOnRecord: who is "on_record" or "on_record_without_read" or "denied_on_record",
            ViewerSeesRecord: recordLevel is not null && (who is "on_record" or "on_record_without_read" or "manager" or "denied_manager" or "denied_on_record"
                || (recordLevel == Internal && who is not ("record_hidden" or "record_hidden_but_named"))),
            ViewerIsDenied: who.StartsWith("denied", StringComparison.Ordinal));
        string[] permissions = who switch
        {
            "manager" or "denied_manager" => ["records.full_access", "documents.read"],
            "no_read" or "named_without_read" or "on_record_without_read" => ["work_items.read"],
            _ => ["documents.read", "work_items.read"],
        };
        Assert.Equal(sees, DocumentPolicy.CanSee(a, Viewer(permissions)));
    }

    [Fact]
    public void Every_permission_except_full_access_opens_no_restricted_document()
    {
        var viewer = Viewer([.. Permissions.All.Where(p => p != "records.full_access")]);
        Assert.False(DocumentPolicy.CanSee(new DocumentAccess(Restricted, ForNamed, null, false, false, false, false), viewer));
        Assert.False(DocumentPolicy.CanSee(new DocumentAccess(Restricted, ForRecord, Internal, false, false, true, false), viewer));
        Assert.False(DocumentPolicy.CanSee(new DocumentAccess(Internal, ForRecord, Restricted, false, false, false, false), viewer));
    }

    [Theory]
    [InlineData(Internal, null, Internal)]
    [InlineData(Restricted, null, Restricted)]
    [InlineData(Internal, Internal, Internal)]
    [InlineData(Internal, Restricted, Restricted)]
    [InlineData(Restricted, Internal, Restricted)]
    [InlineData(Restricted, Restricted, Restricted)]
    public void The_stricter_level_counts(string own, string? record, string expected) =>
        Assert.Equal(expected, DocumentPolicy.EffectiveLevel(own, record));

    [Theory]
    [InlineData("work_item", Internal, true, "work_items.read", true)]
    [InlineData("work_item", Internal, true, "tasks.read", false)]
    [InlineData("task", Internal, true, "tasks.read", true)]
    [InlineData("task", Internal, true, "work_items.read", false)]
    [InlineData("report", Internal, true, "reports.read", true)]
    [InlineData("report", Internal, true, "work_items.read", false)]
    [InlineData("correspondence", Internal, true, "correspondence.read", true)]
    [InlineData("correspondence", Internal, true, "documents.read", false)]
    [InlineData("work_item", Internal, false, "work_items.read", false)]
    [InlineData("work_item", Restricted, true, "documents.read", true)]   // assigned to a restricted record: no module permission needed
    [InlineData("correspondence", Restricted, true, "documents.read", true)]
    [InlineData("report", Restricted, false, "reports.read", false)]
    [InlineData("task", Internal, true, "records.full_access", true)]
    public void Seeing_an_internal_record_needs_the_permission_of_its_module(string kind, string level, bool open, string permission, bool sees) =>
        Assert.Equal(sees, DocumentPolicy.SeesRecord(kind, level, open, Viewer(permission)));

    // ── actions: the table of 03-design §3 ──

    /// <summary>Permissions, added it, role on the work item, named, sees it.</summary>
    private static (WorkItemViewer Viewer, DocumentFacts Facts) Actor(string who, string state)
    {
        const string read = "documents.read", item = "work_items.read", inbox = "inbox.read";
        var permissions = who switch
        {
            "uploader" => [read, item, inbox, "documents.create"],
            "uploader_without_create" => [read, item, inbox],
            "item_owner" or "item_member" or "item_viewer" => [read, item, inbox, "documents.create"],
            "item_member_without_create" => [read, item, inbox],
            "documents_manager" => [read, item, inbox, "documents.create", "documents.manage"],
            "approver" => [read, item, inbox, "approvals.perform"],
            "hold_officer" => [read, item, inbox, "documents.legal_hold"],
            "deleter" => [read, item, inbox, "documents.delete"],
            "department_manager" => [read, item, inbox, "records.full_access", "documents.create", "documents.manage", "documents.delete",
                "documents.legal_hold", "approvals.perform"],
            "assigned_reader" => [inbox],
            "reader" => [read, item, inbox],
            "reader_without_inbox" => [read, item],
            // everything except full access, on a restricted document
            "outsider" => Permissions.All.Where(p => p != "records.full_access").ToArray(),
            _ => throw new ArgumentOutOfRangeException(nameof(who)),
        };
        var linked = !state.StartsWith("unlinked", StringComparison.Ordinal);
        var outsider = who == "outsider";
        var access = new DocumentAccess(outsider ? Restricted : Internal, outsider ? ForNamed : ForRecord, linked ? Internal : null,
            ViewerIsNamed: who is "uploader" or "uploader_without_create" or "assigned_reader",
            ViewerIsOnRecord: linked && who.StartsWith("item_", StringComparison.Ordinal), ViewerSeesRecord: linked && who != "assigned_reader", ViewerIsDenied: false);
        return (Viewer(permissions), new DocumentFacts(access,
            IsArchived: state.Contains("archived", StringComparison.Ordinal) && state != "on_archived_record",
            RecordArchived: state.EndsWith("on_archived_record", StringComparison.Ordinal),
            IsOnHold: state.Contains("held", StringComparison.Ordinal),
            ViewerAddedIt: who.StartsWith("uploader", StringComparison.Ordinal),
            ViewerItemRole: who switch { "item_owner" => "owner", "item_viewer" => "viewer", _ when who.StartsWith("item_", StringComparison.Ordinal) => "member", _ => null }));
    }

    public static TheoryData<string, string, string[]> ActionTable => new()
    {
        // active, on an open or closed record
        { "uploader", "active", [A.Edit, A.AddVersion, A.ChangePeople, A.ChangeLevel, A.Send] },
        { "uploader_without_create", "active", [A.ChangePeople, A.ChangeLevel, A.Send] },
        { "item_owner", "active", [A.Edit, A.AddVersion, A.Send] },
        { "item_member", "active", [A.Edit, A.AddVersion, A.Send] },
        { "item_viewer", "active", [A.Send] },
        { "item_member_without_create", "active", [A.Send] },
        { "documents_manager", "active", [A.Edit, A.AddVersion, A.ChangePeople, A.ChangeLevel, A.Send, A.Archive] },
        { "approver", "active", [A.Send] },
        { "hold_officer", "active", [A.Send, A.PlaceHold] },
        { "deleter", "active", [A.Send] },
        { "department_manager", "active", [A.Edit, A.AddVersion, A.ChangePeople, A.ChangeLevel, A.Send, A.PlaceHold, A.Archive] },
        { "assigned_reader", "active", [A.Send] },
        { "reader", "active", [A.Send] },
        { "reader_without_inbox", "active", [] },
        { "outsider", "active", [] },

        // active, without a link: the same plus "link" for editors
        { "uploader", "unlinked", [A.Edit, A.AddVersion, A.ChangePeople, A.ChangeLevel, A.Link, A.Send] },
        { "documents_manager", "unlinked", [A.Edit, A.AddVersion, A.ChangePeople, A.ChangeLevel, A.Link, A.Send, A.Archive] },
        { "department_manager", "unlinked", [A.Edit, A.AddVersion, A.ChangePeople, A.ChangeLevel, A.Link, A.Send, A.PlaceHold, A.Archive] },
        { "approver", "unlinked", [A.Send] },
        { "hold_officer", "unlinked", [A.Send, A.PlaceHold] },
        { "deleter", "unlinked", [A.Send] },
        { "assigned_reader", "unlinked", [A.Send] },
        { "outsider", "unlinked", [] },

        // archived
        { "uploader", "archived", [] },
        { "uploader", "unlinked_archived", [] },
        { "item_owner", "archived", [] },
        { "item_member", "archived", [] },
        { "documents_manager", "archived", [A.Unarchive] },
        { "approver", "archived", [] },
        { "hold_officer", "archived", [A.PlaceHold] },
        { "deleter", "archived", [A.Delete] },
        { "department_manager", "archived", [A.PlaceHold, A.Unarchive, A.Delete] },
        { "assigned_reader", "archived", [] },
        { "outsider", "archived", [] },

        // on hold: only the delete is stopped (LH5)
        { "uploader", "held", [A.Edit, A.AddVersion, A.ChangePeople, A.ChangeLevel, A.Send] },
        { "item_owner", "held", [A.Edit, A.AddVersion, A.Send] },
        { "item_member", "held", [A.Edit, A.AddVersion, A.Send] },
        { "documents_manager", "held", [A.Edit, A.AddVersion, A.ChangePeople, A.ChangeLevel, A.Send, A.Archive] },
        { "approver", "held", [A.Send] },
        { "hold_officer", "held", [A.Send, A.ReleaseHold] },
        { "deleter", "held", [A.Send] },
        { "department_manager", "held", [A.Edit, A.AddVersion, A.ChangePeople, A.ChangeLevel, A.Send, A.ReleaseHold, A.Archive] },
        { "assigned_reader", "held", [A.Send] },
        { "outsider", "held", [] },

        // archived and on hold: the delete button stays and says why (LH3); CheckDelete refuses
        { "documents_manager", "held_archived", [A.Unarchive] },
        { "hold_officer", "held_archived", [A.ReleaseHold] },
        { "deleter", "held_archived", [A.Delete] },
        { "department_manager", "held_archived", [A.ReleaseHold, A.Unarchive, A.Delete] },
        { "outsider", "held_archived", [] },

        // active, on an archived record: read-only except legal hold (DR15)
        { "uploader", "on_archived_record", [] },
        { "item_owner", "on_archived_record", [] },
        { "item_member", "on_archived_record", [] },
        { "documents_manager", "on_archived_record", [] },
        { "approver", "on_archived_record", [] },
        { "hold_officer", "on_archived_record", [A.PlaceHold] },
        { "deleter", "on_archived_record", [] },
        { "department_manager", "on_archived_record", [A.PlaceHold] },
        { "assigned_reader", "on_archived_record", [] },
        { "outsider", "on_archived_record", [] },

        // archived itself, on an archived record: restore and delete only ask for an archived document (§3, §9)
        { "documents_manager", "archived_on_archived_record", [A.Unarchive] },
        { "hold_officer", "archived_on_archived_record", [A.PlaceHold] },
        { "deleter", "archived_on_archived_record", [A.Delete] },
        { "department_manager", "archived_on_archived_record", [A.PlaceHold, A.Unarchive, A.Delete] },
    };

    [Theory, MemberData(nameof(ActionTable))]
    public void Allowed_actions_follow_the_table(string who, string state, string[] expected)
    {
        var (viewer, facts) = Actor(who, state);
        Assert.Equal(expected, DocumentPolicy.AllowedActions(facts, viewer));
    }

    /// <summary>DR8: never less strict than the record, so a restricted document on a restricted record has no other level to go to.</summary>
    [Theory]
    [InlineData(Internal, null, true)]
    [InlineData(Internal, Internal, true)]
    [InlineData(Internal, Restricted, true)]   // it can still be limited to its own people
    [InlineData(Restricted, null, true)]
    [InlineData(Restricted, Internal, true)]
    [InlineData(Restricted, Restricted, false)]
    public void The_level_is_offered_only_when_it_can_change(string own, string? record, bool offered)
    {
        var access = new DocumentAccess(own, own == Restricted ? ForNamed : ForRecord, record, ViewerIsNamed: true, ViewerIsOnRecord: false, ViewerSeesRecord: record is not null, ViewerIsDenied: false);
        var facts = new DocumentFacts(access, false, false, false, ViewerAddedIt: true, null);
        var actions = DocumentPolicy.AllowedActions(facts, Viewer("documents.read", "documents.create"));
        Assert.Equal(offered, actions.Contains(A.ChangeLevel));
        Assert.Contains(A.ChangePeople, actions);
    }

    private static string Flags(DocumentFacts f, DocumentVersionFacts x, WorkItemViewer v) => string.Join(' ', new[]
    {
        DocumentPolicy.CanApprove(f, x, v) ? "approve" : null, DocumentPolicy.CanUnapprove(f, x, v) ? "unapprove" : null,
        DocumentPolicy.CanWithdraw(f, x, v) ? "withdraw" : null,
        DocumentPolicy.CanPreview(f, x, v) ? "preview" : null, DocumentPolicy.CanDownload(f, x, v) ? "download" : null,
    }.OfType<string>());

    [Theory]
    // a version without a mark, uploaded by the uploader
    [InlineData("uploader", "active", "plain", "withdraw preview download")]
    [InlineData("item_owner", "active", "plain", "preview download")]
    [InlineData("item_member", "active", "plain", "preview download")]
    [InlineData("documents_manager", "active", "plain", "withdraw preview download")]
    [InlineData("approver", "active", "plain", "approve preview download")]
    [InlineData("hold_officer", "active", "plain", "preview download")]
    [InlineData("deleter", "active", "plain", "preview download")]
    [InlineData("department_manager", "active", "plain", "approve withdraw preview download")]
    [InlineData("assigned_reader", "active", "plain", "preview download")]
    [InlineData("outsider", "active", "plain", "")]
    // the same on hold: nothing changes
    [InlineData("uploader", "held", "plain", "withdraw preview download")]
    [InlineData("documents_manager", "held", "plain", "withdraw preview download")]
    [InlineData("approver", "held", "plain", "approve preview download")]
    [InlineData("hold_officer", "held", "plain", "preview download")]
    [InlineData("deleter", "held", "plain", "preview download")]
    [InlineData("department_manager", "held", "plain", "approve withdraw preview download")]
    [InlineData("assigned_reader", "held", "plain", "preview download")]
    [InlineData("outsider", "held", "plain", "")]
    // archived: reading only
    [InlineData("uploader", "archived", "plain", "preview download")]
    [InlineData("documents_manager", "archived", "plain", "preview download")]
    [InlineData("approver", "archived", "plain", "preview download")]
    [InlineData("hold_officer", "archived", "plain", "preview download")]
    [InlineData("deleter", "archived", "plain", "preview download")]
    [InlineData("department_manager", "archived", "plain", "preview download")]
    [InlineData("assigned_reader", "archived", "plain", "preview download")]
    [InlineData("outsider", "archived", "plain", "")]
    // on an archived record: reading only
    [InlineData("uploader", "on_archived_record", "plain", "preview download")]
    [InlineData("documents_manager", "on_archived_record", "plain", "preview download")]
    [InlineData("approver", "on_archived_record", "plain", "preview download")]
    [InlineData("hold_officer", "on_archived_record", "plain", "preview download")]
    [InlineData("deleter", "on_archived_record", "plain", "preview download")]
    [InlineData("department_manager", "on_archived_record", "plain", "preview download")]
    [InlineData("assigned_reader", "on_archived_record", "plain", "preview download")]
    [InlineData("outsider", "on_archived_record", "plain", "")]
    // approved: can't be withdrawn; the mark is removed by whoever could set it
    [InlineData("uploader", "active", "approved", "preview download")]
    [InlineData("documents_manager", "active", "approved", "preview download")]
    [InlineData("approver", "active", "approved", "unapprove preview download")]
    [InlineData("department_manager", "active", "approved", "unapprove preview download")]
    [InlineData("assigned_reader", "active", "approved", "preview download")]
    [InlineData("approver", "archived", "approved", "preview download")]
    [InlineData("department_manager", "archived", "approved", "preview download")]
    [InlineData("approver", "on_archived_record", "approved", "preview download")]
    [InlineData("department_manager", "on_archived_record", "approved", "preview download")]
    // withdrawn: the file only for documents.manage holders who see the document (§5)
    [InlineData("uploader", "active", "withdrawn", "")]
    [InlineData("item_member", "active", "withdrawn", "")]
    [InlineData("documents_manager", "active", "withdrawn", "preview download")]
    [InlineData("approver", "active", "withdrawn", "")]
    [InlineData("department_manager", "active", "withdrawn", "preview download")]
    [InlineData("assigned_reader", "active", "withdrawn", "")]
    [InlineData("outsider", "active", "withdrawn", "")]
    // one's own upload: only the department manager may approve it (DR9)
    [InlineData("approver", "active", "own", "withdraw preview download")]
    [InlineData("approver", "active", "own_approved", "preview download")]
    [InlineData("department_manager", "active", "own", "approve withdraw preview download")]
    [InlineData("department_manager", "active", "own_approved", "unapprove preview download")]
    // Word files are downloaded, not previewed; so are text files (PDF and images only, §5)
    [InlineData("reader", "active", "word", "download")]
    [InlineData("reader", "active", "text", "download")]
    [InlineData("reader", "active", "image", "preview download")]
    // waiting for the virus scan: only its uploader opens it; found infected: nobody
    [InlineData("reader", "active", "pending", "")]
    // a file nobody can read yet, or that is gone, can't be approved
    [InlineData("department_manager", "active", "pending", "withdraw")]
    [InlineData("department_manager", "active", "purged", "withdraw")]
    [InlineData("approver", "active", "purged", "")]
    [InlineData("uploader", "active", "pending", "withdraw preview download")]
    [InlineData("uploader", "active", "purged", "withdraw")]
    [InlineData("reader", "active", "purged", "")]
    public void Version_flags_follow_the_table(string who, string state, string version, string expected)
    {
        var (viewer, facts) = Actor(who, state);
        var x = new DocumentVersionFacts(
            IsApproved: version is "approved" or "own_approved", IsWithdrawn: version == "withdrawn",
            ViewerUploadedIt: who == "uploader" || version.StartsWith("own", StringComparison.Ordinal),
            Kind: version is "word" or "text" or "image" ? version : "pdf", ScanStatus: version == "pending" ? "pending" : "clean", IsPurged: version == "purged");
        Assert.Equal(expected, Flags(facts, x, viewer));
    }

    [Fact]
    public void A_denied_person_does_nothing_even_with_every_permission()
    {
        var facts = new DocumentFacts(new DocumentAccess(Internal, ForRecord, null, true, false, false, ViewerIsDenied: true), false, false, false, true, "owner");
        var viewer = Viewer([.. Permissions.All]);
        Assert.Empty(DocumentPolicy.AllowedActions(facts, viewer));
        Assert.Equal("", Flags(facts, new DocumentVersionFacts(false, false, true, "pdf", "clean", false), viewer));
    }

    [Theory]
    [InlineData("documents.legal_hold", true)]   // LH9: by reference, without seeing the document
    [InlineData("documents.manage", false)]
    [InlineData("records.full_access", false)]
    public void Only_a_hold_officer_places_a_hold_by_reference(string permission, bool may) =>
        Assert.Equal(may, DocumentPolicy.HoldsByReference(Viewer(permission)));

    // ── links (03-design §7) ──

    [Theory]
    [InlineData("work_item", "open", false, false, true)]
    [InlineData("work_item", "in_review", false, false, true)]
    [InlineData("work_item", "on_hold", false, false, true)]
    [InlineData("work_item", "closed", false, false, false)]
    [InlineData("work_item", "cancelled", false, false, false)]
    [InlineData("work_item", "open", true, true, false)]
    [InlineData("task", "scheduled", false, false, false)]
    [InlineData("task", "todo", false, false, true)]
    [InlineData("task", "in_progress", false, false, true)]
    [InlineData("task", "in_review", false, false, true)]
    [InlineData("task", "on_hold", false, false, true)]
    [InlineData("task", "done", false, false, false)]
    [InlineData("task", "cancelled", false, false, false)]
    [InlineData("task", "todo", true, false, false)]
    [InlineData("task", "todo", false, true, false)]
    [InlineData("report", "draft", false, false, true)]
    [InlineData("report", "issued", false, false, true)]
    [InlineData("report", "cancelled", false, false, false)]
    [InlineData("report", "issued", true, false, false)]
    [InlineData("report", "issued", false, true, false)]
    [InlineData("correspondence", "registered", false, false, true)]
    [InlineData("correspondence", "closed", false, false, true)]
    [InlineData("correspondence", "sent", false, false, true)]
    [InlineData("correspondence", "cancelled", false, false, false)]
    [InlineData("correspondence", "closed", true, false, false)]
    [InlineData("correspondence", "closed", false, true, false)]
    [InlineData("event", "open", false, false, false)]
    public void New_documents_need_an_open_record(string kind, string status, bool archived, bool itemArchived, bool open) =>
        Assert.Equal(open, DocumentPolicy.IsRecordOpen(kind, status, archived, itemArchived));

    [Theory]
    [InlineData("in_progress", true, true)]
    [InlineData("in_progress", false, false)]
    [InlineData("closed", true, false)]
    public void Adding_a_document_is_offered_on_an_open_record_to_who_may_create_one(string status, bool creates, bool offered) =>
        Assert.Equal(offered, DocumentPolicy.CanAddTo(DocumentLinkKinds.WorkItem, status, false, false,
            new WorkItemViewer(Guid.NewGuid(), creates ? new HashSet<string> { Permissions.Documents.Create } : [])));

    [Theory]
    [InlineData(false, true, true, null)]
    [InlineData(true, true, true, "Document.AlreadyLinked")]
    [InlineData(false, false, true, "Document.LinkInvalid")]
    [InlineData(false, false, false, "Document.LinkInvalid")]   // a hidden record never says that it is closed
    [InlineData(false, true, false, "Document.RecordNotOpen")]
    public void Linking_checks(bool hasLink, bool sees, bool open, string? code) =>
        AssertCode(code, DocumentPolicy.CheckLink(hasLink, sees, open));

    // ── level, audience, people (03-design §2, §4; DR19, DR20) ──

    [Theory]
    // without a link: the level must be chosen, and a restricted document is for named people only
    [InlineData(null, null, null, false, false, false, null, "Document.LevelRequired")]
    [InlineData("confidential", null, null, false, false, false, null, "Document.LevelRequired")]
    [InlineData(Internal, null, null, false, false, false, ForRecord, null)]
    [InlineData(Restricted, null, null, false, false, false, null, "Document.PeopleRequired")]
    [InlineData(Restricted, ForRecord, null, false, true, false, null, "Document.PeopleRequired")]
    [InlineData(Restricted, ForNamed, null, false, false, false, null, "Document.PeopleRequired")]
    [InlineData(Restricted, ForNamed, null, false, true, false, ForNamed, null)]
    [InlineData(Restricted, ForNamed, null, false, false, true, ForNamed, null)]
    // on an internal record
    [InlineData(Internal, null, Internal, true, false, false, ForRecord, null)]
    [InlineData(Internal, ForNamed, Internal, true, true, false, ForRecord, null)]   // "named only" exists only on restricted documents
    [InlineData(Restricted, ForRecord, Internal, true, false, false, ForRecord, null)]
    [InlineData(Restricted, ForNamed, Internal, true, true, false, ForNamed, null)]
    [InlineData(Restricted, null, Internal, true, true, false, null, "Document.PeopleRequired")]
    // on a restricted record: never internal
    [InlineData(Internal, null, Restricted, true, false, false, null, "Document.LevelBelowRecord")]
    [InlineData(Restricted, ForRecord, Restricted, true, false, false, ForRecord, null)]
    [InlineData(Restricted, ForNamed, Restricted, true, false, true, ForNamed, null)]
    // on a task without a work item: named people only
    [InlineData(Restricted, ForRecord, Internal, false, true, false, null, "Document.PeopleRequired")]
    [InlineData(Restricted, ForNamed, Internal, false, true, false, ForNamed, null)]
    public void Level_and_who_it_is_for(string? level, string? audience, string? recordLevel, bool recordHasPeople, bool names, bool onlyMe,
        string? expected, string? code)
    {
        var result = DocumentPolicy.ResolveAudience(level, audience, recordLevel, recordHasPeople, names, onlyMe);
        AssertCode(code, result);
        if (code is null) Assert.Equal(expected, result.Value);
    }

    [Theory]
    [InlineData(Internal, Restricted, Internal, null, null)]
    [InlineData(Restricted, Internal, Internal, null, "Document.ReasonRequired")]
    [InlineData(Restricted, Internal, Internal, "No longer secret", null)]
    [InlineData(Restricted, Internal, null, "No longer secret", null)]
    [InlineData(Restricted, Internal, Restricted, "No longer secret", "Document.LevelBelowRecord")]
    [InlineData(Internal, "secret", null, "Reason", "Document.LevelRequired")]
    public void Lowering_the_level_needs_a_reason_and_an_internal_record(string from, string to, string? recordLevel, string? reason, string? code) =>
        AssertCode(code, DocumentPolicy.CheckLevelChange(from, to, recordLevel, reason));

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void Only_active_people_without_a_denial_can_be_named(bool active, bool denied, bool may) =>
        Assert.Equal(may, DocumentPolicy.CanBeNamed(active, denied));

    [Theory]
    [InlineData(false, 1, null, "documents.manage", null)]
    [InlineData(false, 0, null, "documents.manage", "Document.LastPerson")]
    [InlineData(true, 1, "Moved to another team", "documents.manage", "Document.NotAllowed")]
    [InlineData(true, 1, null, "records.full_access", "Document.ReasonRequired")]
    [InlineData(true, 1, "Moved to another team", "records.full_access", null)]
    [InlineData(true, 0, "Moved to another team", "records.full_access", "Document.LastPerson")]
    public void Removing_people(bool removesWhoAddedIt, int activeLeft, string? reason, string permission, string? code) =>
        AssertCode(code, DocumentPolicy.CheckPeopleChange(removesWhoAddedIt, activeLeft, reason, Viewer(permission)));

    // ── delete (03-design §8, §9) ──

    [Theory]
    [InlineData(null, false, "Document.NotArchived")]
    [InlineData(null, true, "Document.NotArchived")]
    [InlineData(0, false, "Document.DeleteTooEarly")]
    [InlineData(29, false, "Document.DeleteTooEarly")]
    [InlineData(30, false, null)]
    [InlineData(30, true, "Document.OnHold")]
    [InlineData(5, true, "Document.OnHold")]
    [InlineData(400, true, "Document.OnHold")]
    public void Delete_waits_thirty_days_after_archiving_and_for_the_release(int? daysArchived, bool held, string? code) =>
        AssertCode(code, DocumentPolicy.CheckDelete(daysArchived is { } d ? Now.AddDays(-d) : null, held, 30, Now));

    [Fact]
    public void Too_early_says_from_which_day() =>
        Assert.Equal("2027-01-27", DocumentPolicy.CheckDelete(Now, false, 30, Now).Error.Metadata!["availableFrom"]);

    private static void AssertCode(string? code, Result result) => Assert.Equal(code, result.IsSuccess ? null : result.Error.Code);

    // ── the entity ──

    private static Document New(DocumentLink? link = null, string level = Internal, string audience = ForRecord, params Guid[] people) =>
        Document.Create(2026, 1, new DocumentDraft("  Example agreement ", Category, "  ", level, audience, link, people), Uploader, Now);

    private static DocumentVersion Version(int number, Guid by, bool manager = false, string scan = "clean") =>
        DocumentVersion.Create(Guid.NewGuid(), Guid.NewGuid(), number, "example.pdf", ".pdf", "pdf", "application/pdf", 10, new string('a', 64),
            $"key-{number}", " First draft ", scan, "test", by, manager, Now);

    [Theory]
    [InlineData(2026, 1, "DOC-2026-0001")]
    [InlineData(2027, 9999, "DOC-2027-9999")]
    [InlineData(2027, 12345, "DOC-2027-12345")]
    public void Reference_format(int year, int number, string expected) => Assert.Equal(expected, Document.FormatReference(year, number));

    [Fact]
    public void A_new_document_has_version_one_and_names_the_person_who_added_it()
    {
        var d = New(people: [Other, Uploader, Other]);
        Assert.Equal("DOC-2026-0001", d.Reference);
        Assert.Equal("Example agreement", d.Title);
        Assert.Null(d.Description);
        Assert.Equal((1, 1), (d.LastVersion, d.CurrentVersion));
        Assert.Equal([Uploader, Other], d.People.Select(p => p.UserId));
        Assert.Null(d.Link);
        Assert.Equal(Now, d.UpdatedAtUtc);
    }

    [Fact]
    public void One_link_is_kept_with_the_work_item_of_the_record()
    {
        Guid item = Guid.NewGuid(), record = Guid.NewGuid();
        var onItem = New(DocumentLink.ToWorkItem(item));
        Assert.Equal((item, null, null, null), (onItem.WorkItemId, onItem.TaskId, onItem.ReportId, onItem.CorrespondenceId));
        Assert.Equal(new DocumentLink("work_item", item, item), onItem.Link);

        foreach (var kind in new[] { "task", "report", "correspondence" })
        {
            var d = New(new DocumentLink(kind, record, item));
            Assert.Equal(item, d.WorkItemId);
            Assert.Equal(kind == "task" ? record : null, d.TaskId);
            Assert.Equal(kind == "report" ? record : null, d.ReportId);
            Assert.Equal(kind == "correspondence" ? record : null, d.CorrespondenceId);
            Assert.Equal(new DocumentLink(kind, record, item), d.Link);
        }
        Assert.False(new DocumentLink("task", record, null).RecordHasPeople);
        Assert.True(new DocumentLink("task", record, item).RecordHasPeople);
        Assert.True(new DocumentLink("report", record, null).RecordHasPeople);
    }

    [Fact]
    public void Linking_later_works_once()
    {
        var d = New();
        Assert.True(d.LinkTo(new DocumentLink("report", Guid.NewGuid(), null), Restricted, ForRecord).IsSuccess);
        Assert.Equal((Restricted, ForRecord), (d.Confidentiality, d.Audience));
        Assert.Equal(DocumentErrors.AlreadyLinked, d.LinkTo(DocumentLink.ToWorkItem(Guid.NewGuid()), Internal, ForRecord).Error);
    }

    [Fact]
    public void A_version_based_on_an_older_one_is_refused_with_the_number_and_name()
    {
        var d = New();
        Assert.Equal(2, d.TakeNextVersion(1, "bbb", "aaa", null, Now.AddDays(1)).Value);
        Assert.Equal((2, 2), (d.LastVersion, d.CurrentVersion));
        Assert.Equal(Now.AddDays(1), d.UpdatedAtUtc);

        var late = d.TakeNextVersion(1, "ccc", "bbb", "Test Employee", Now);
        Assert.Equal("Document.VersionOutdated", late.Error.Code);
        Assert.Equal(2, late.Error.Metadata!["number"]);
        Assert.Equal("Test Employee", late.Error.Metadata["name"]);
        Assert.Equal(DocumentErrors.SameFile, d.TakeNextVersion(2, "BBB", "bbb", null, Now).Error);
        Assert.Equal(2, d.LastVersion);
    }

    [Fact]
    public void A_document_stops_at_fifty_versions()
    {
        var d = New();
        for (var n = 1; n < 50; n++) Assert.Equal(n + 1, d.TakeNextVersion(n, $"f{n}", $"f{n - 1}", null, Now).Value);
        Assert.Equal(DocumentErrors.VersionLimit, d.TakeNextVersion(50, "x", "y", null, Now).Error);
    }

    [Fact]
    public void Withdrawing_picks_the_newest_version_left_and_never_reuses_a_number()
    {
        var d = New();
        d.TakeNextVersion(1, "b", "a", null, Now);
        DocumentVersion one = Version(1, Uploader), two = Version(2, Uploader);
        Assert.Equal(DocumentErrors.ReasonRequired, two.Withdraw(" ", Uploader, Now).Error);
        Assert.True(two.Withdraw("Wrong file", Uploader, Now).IsSuccess);
        Assert.Equal(DocumentErrors.VersionWithdrawn, two.Withdraw("Again", Uploader, Now).Error);
        d.PickCurrentVersion([one, two]);
        Assert.Equal((2, 1), (d.LastVersion, d.CurrentVersion));

        one.Withdraw("Wrong too", Uploader, Now);
        d.PickCurrentVersion([one, two]);
        Assert.Null(d.CurrentVersion);
        Assert.Equal(3, d.TakeNextVersion(2, "a", null, null, Now).Value);   // basedOn counts withdrawn versions; no current file to compare with
        Assert.Equal(3, d.CurrentVersion);
    }

    [Fact]
    public void A_version_whose_file_was_infected_is_never_the_current_one()
    {
        var d = New();
        d.TakeNextVersion(1, "b", "a", null, Now);
        DocumentVersion one = Version(1, Uploader), two = Version(2, Uploader);
        two.MarkPurged(Now);
        d.PickCurrentVersion([one, two]);
        Assert.Equal((2, 1), (d.LastVersion, d.CurrentVersion));
        one.MarkPurged(Now);
        d.PickCurrentVersion([one, two]);
        Assert.Null(d.CurrentVersion);
    }

    [Fact]
    public void The_department_managers_upload_is_approved_at_once_and_nobody_elses()
    {
        var own = Version(1, Me, manager: true);
        Assert.Equal((Me, true), (own.ApprovedById!.Value, own.ApprovedByDefault));
        Assert.Equal(DocumentErrors.VersionApproved, own.Withdraw("Wrong file", Me, Now).Error);
        Assert.Equal(DocumentErrors.ReasonRequired, own.RemoveApproval("").Error);
        Assert.True(own.RemoveApproval("Marked too early").IsSuccess);
        Assert.Equal((null, null, false), (own.ApprovedAtUtc, own.ApprovedById, own.ApprovedByDefault));
        Assert.True(own.Approve(Me, true, Now).IsSuccess);   // set again
        Assert.True(own.ApprovedByDefault);

        var other = Version(2, Uploader);
        Assert.False(other.IsApproved);
        Assert.Equal(DocumentErrors.OwnVersion, other.Approve(Uploader, false, Now).Error);
        Assert.True(other.Approve(Me, true, Now).IsSuccess);
        Assert.False(other.ApprovedByDefault);   // a second person looked at it
        Assert.Equal(DocumentErrors.VersionApproved, other.Approve(Me, true, Now).Error);

        var withdrawn = Version(3, Uploader);
        withdrawn.Withdraw("Wrong file", Uploader, Now);
        Assert.Equal(DocumentErrors.VersionWithdrawn, withdrawn.Approve(Me, true, Now).Error);
        Assert.Equal(DocumentErrors.Concurrency, withdrawn.RemoveApproval("Not marked").Error);
    }

    [Fact]
    public void One_hold_at_a_time_with_a_reason_also_when_archived_and_not_while_a_scan_waits()
    {
        var d = New();
        Assert.True(d.Archive("Finished", Me, Now).IsSuccess);
        Assert.Equal(DocumentErrors.ReasonRequired, d.PlaceHold("x", false, Me, Now).Error);
        Assert.Equal(DocumentErrors.ReasonRequired, d.PlaceHold(new string('x', 1001), false, Me, Now).Error);
        Assert.Equal(DocumentErrors.ScanPending, d.PlaceHold("Dispute", true, Me, Now).Error);
        Assert.Equal(DocumentErrors.NotOnHold, d.ReleaseHold("Dispute over").Error);
        Assert.True(d.PlaceHold(" Dispute ", false, Me, Now).IsSuccess);
        Assert.Equal((Now, Me, "Dispute"), (d.LegalHoldAtUtc, d.LegalHoldById, d.LegalHoldReason));
        Assert.Equal(DocumentErrors.OnHold, d.PlaceHold("Another dispute", false, Me, Now).Error);
        Assert.True(d.Unarchive("Needed again").IsSuccess);   // LH5
        Assert.Equal(DocumentErrors.ReasonRequired, d.ReleaseHold("").Error);
        Assert.True(d.ReleaseHold("Dispute over").IsSuccess);
        Assert.Equal((null, null, null), (d.LegalHoldAtUtc, d.LegalHoldById, d.LegalHoldReason));
    }

    [Fact]
    public void An_archived_document_is_read_only_until_it_is_restored()
    {
        var d = New();
        Assert.Equal(DocumentErrors.ReasonRequired, d.Archive(" ", Me, Now).Error);
        Assert.Equal(DocumentErrors.NotArchived, d.Unarchive("Why not").Error);
        Assert.True(d.Archive("Finished", Me, Now).IsSuccess);
        Assert.Equal(DocumentErrors.Archived, d.Archive("Again", Me, Now).Error);
        Assert.Equal(DocumentErrors.Archived, d.UpdateDetails("New title", Category, null, Now).Error);
        Assert.Equal(DocumentErrors.Archived, d.TakeNextVersion(1, "b", "a", null, Now).Error);
        Assert.Equal(DocumentErrors.Archived, d.LinkTo(DocumentLink.ToWorkItem(Guid.NewGuid()), Internal, ForRecord).Error);
        Assert.Equal(DocumentErrors.Archived, d.ChangeLevel(Restricted, ForNamed).Error);
        Assert.Equal(DocumentErrors.Archived, d.SetPeople([Other], Me, Now).Error);
        Assert.True(d.Unarchive("Needed again").IsSuccess);
        Assert.Equal((null, null, null), (d.ArchivedAtUtc, d.ArchivedById, d.ArchiveReason));
        Assert.True(d.UpdateDetails("New title", Category, " Text ", Now).IsSuccess);
        Assert.Equal("Text", d.Description);
    }

    [Fact]
    public void Replacing_people_tells_who_came_and_who_left()
    {
        var third = Guid.NewGuid();
        var d = New(people: [Other]);
        var (added, removed) = d.SetPeople([Uploader, third, third], Me, Now).Value;
        Assert.Equal([third], added);
        Assert.Equal([Other], removed);
        Assert.Equal(Me, d.People.Single(p => p.UserId == third).AddedById);
        Assert.False(d.AddPerson(third, Me, Now));
        Assert.True(d.AddPerson(Other, Me, Now));
        Assert.Equal(DocumentErrors.LastPerson, d.SetPeople([], Me, Now).Error);
    }

    // ── errors (03-design §13) ──

    [Fact]
    public void Every_error_has_the_status_of_the_plan()
    {
        var expected = new Dictionary<string, int>
        {
            ["Document.NotFound"] = 404, ["Document.NotAllowed"] = 403,
            ["Document.Concurrency"] = 409, ["Document.Archived"] = 409, ["Document.NotArchived"] = 409, ["Document.RecordArchived"] = 409,
            ["Document.VersionOutdated"] = 409, ["Document.SameFile"] = 409, ["Document.VersionLimit"] = 409,
            ["Document.CategoryInvalid"] = 400, ["Document.LinkInvalid"] = 400, ["Document.RecordNotOpen"] = 409, ["Document.AlreadyLinked"] = 409,
            ["Document.OwnVersion"] = 403,
            ["Document.LevelRequired"] = 400, ["Document.PeopleRequired"] = 400, ["Document.PersonNotAllowed"] = 400, ["Document.LevelBelowRecord"] = 400,
            ["Document.LastPerson"] = 409, ["Document.VersionWithdrawn"] = 409, ["Document.VersionApproved"] = 409, ["Document.HasHiddenDocuments"] = 409,
            ["Document.ReasonRequired"] = 400, ["Document.FileRequired"] = 400, ["Document.ConfirmMismatch"] = 400, ["Document.PasswordIncorrect"] = 400,
            ["Document.OnHold"] = 409, ["Document.NotOnHold"] = 409, ["Document.ScanPending"] = 409, ["Document.DeleteTooEarly"] = 409,
        };
        var actual = typeof(DocumentErrors).GetFields().Select(f => (Error)f.GetValue(null)!)
            .Append(DocumentErrors.VersionOutdated(3, "Test Employee")).Append(DocumentErrors.DeleteTooEarly(new DateOnly(2027, 1, 27)))
            .ToDictionary(e => e.Code, e => e.Status!.Value);
        Assert.Equal(expected.OrderBy(e => e.Key), actual.OrderBy(e => e.Key));
    }

    // ── catalogs: permissions, roles, audit, notifications ──

    [Theory]
    [InlineData("documents.create", "Add documents", "إضافة المستندات", "manager,leader,employee")]
    [InlineData("documents.manage", "Manage any document", "إدارة أي مستند", "manager,leader")]
    [InlineData("documents.delete", "Delete archived documents", "حذف المستندات المؤرشفة", "manager")]
    [InlineData("documents.legal_hold", "Place / release legal hold", "وضع الحجز النظامي ورفعه", "manager")]
    public void Permissions_have_their_labels_and_default_roles(string permission, string en, string ar, string roles)
    {
        var p = PermissionCatalog.ByKey[permission];
        Assert.Equal(("documents", en, ar), (p.Group, p.NameEn, p.NameAr));
        Assert.Equal(roles, string.Join(',', DefaultRoles.All.Where(r => r.Permissions.Contains(permission)).Select(r => r.Name)));
    }

    [Theory]
    [InlineData(AuditAction.DocumentAdded, false, false)]
    [InlineData(AuditAction.DocumentDetailsChanged, false, false)]
    [InlineData(AuditAction.DocumentVersionAdded, false, false)]
    [InlineData(AuditAction.DocumentVersionWithdrawn, false, false)]
    [InlineData(AuditAction.DocumentVersionApproved, false, false)]
    [InlineData(AuditAction.DocumentApprovalRemoved, false, false)]
    [InlineData(AuditAction.DocumentLinked, true, false)]
    [InlineData(AuditAction.DocumentHoldPlaced, true, false)]
    [InlineData(AuditAction.DocumentHoldReleased, true, false)]
    [InlineData(AuditAction.DocumentPeopleChanged, true, false)]
    [InlineData(AuditAction.DocumentLevelRaised, false, false)]
    [InlineData(AuditAction.DocumentLevelLowered, true, false)]
    [InlineData(AuditAction.DocumentSent, false, false)]
    [InlineData(AuditAction.DocumentArchived, false, false)]
    [InlineData(AuditAction.DocumentUnarchived, false, false)]
    [InlineData(AuditAction.DocumentHandedOver, true, true)]
    [InlineData(AuditAction.DocumentDeleted, true, true)]
    [InlineData(AuditAction.DocumentDeleteRejected, true, false)]
    [InlineData(AuditAction.DocumentViewed, true, false)]
    [InlineData(AuditAction.DocumentFileOpened, true, false)]
    public void Audit_events_are_in_the_documents_module(AuditAction action, bool security, bool critical)
    {
        var e = AuditEventCatalog.Get(action);
        Assert.Equal(("Documents", security, critical), (e.Module, e.IsSecurity, e.IsCritical));
        Assert.Contains("Documents", AuditModules.All);
        Assert.Equal(("Documents", "المستندات"), (AuditModules.LabelEn("Documents"), AuditModules.LabelAr("Documents")));
        Assert.Equal(20, AuditEventCatalog.All.Count(x => x.Module == "Documents"));
    }

    [Fact]
    public void The_new_audit_events_come_after_every_older_one() =>
        Assert.Equal((int)AuditAction.FullAccessGiven + 1, (int)AuditAction.DocumentAdded);

    [Theory]
    [InlineData("document.version_added", NotificationChannel.InApp)]
    [InlineData("document.approved", NotificationChannel.InApp)]
    [InlineData("document.hold_placed", NotificationChannel.InApp)]
    [InlineData("document.hold_released", NotificationChannel.InApp)]
    [InlineData("document.person_added", NotificationChannel.InApp | NotificationChannel.Email)]
    public void Notification_types_and_their_default_channels(string key, NotificationChannel defaultOn)
    {
        var category = NotificationCategories.Get("documents");
        Assert.Equal(("Documents", "المستندات"), (category.NameEn, category.NameAr));
        Assert.Equal(5, NotificationCatalog.All.Count(t => t.Category == "documents"));
        var t = NotificationCatalog.Get(key);
        Assert.Equal("documents", t.Category);
        Assert.Equal(defaultOn, t.DefaultOn);
        Assert.Equal(NotificationChannel.InApp | NotificationChannel.Email, t.Channels);
        Assert.Equal(NotificationChannel.None, t.Mandatory);
        Assert.False(t.NotifyActor);   // nobody is told about their own action
    }

    private static RenderedNotification Render(string type, bool arabic, string? conf) =>
        NotificationTemplates.Render(new TemplateContext(NotificationCatalog.Get(type), arabic,
            new Dictionary<string, string> { ["ref"] = "DOC-2026-0001", ["title"] = "Example agreement", ["number"] = "2" }
                .Concat(conf is null ? [] : [new KeyValuePair<string, string>("conf", conf)]).ToDictionary(),
            "Test Employee", "موظف تجريبي", "/documents/DOC-2026-0001", "DOC-2026-0001", Now, "https://legal.example"));

    [Theory]
    [InlineData("document.version_added", "Version 2 was added to document DOC-2026-0001 · Example agreement", "أُضيف الإصدار 2 إلى المستند DOC-2026-0001 · Example agreement")]
    [InlineData("document.approved", "Version 2 of document DOC-2026-0001 · Example agreement was approved", "اعتُمد الإصدار 2 من المستند DOC-2026-0001 · Example agreement")]
    [InlineData("document.hold_placed", "Document DOC-2026-0001 · Example agreement is under legal hold", "وُضع الحجز النظامي على المستند DOC-2026-0001 · Example agreement")]
    [InlineData("document.hold_released", "Legal hold released on document DOC-2026-0001 · Example agreement", "رُفع الحجز النظامي عن المستند DOC-2026-0001 · Example agreement")]
    [InlineData("document.person_added", "You were given access to document DOC-2026-0001", "مُنحت حق الاطلاع على المستند DOC-2026-0001")]
    public void Notices_of_internal_documents(string type, string en, string ar)
    {
        Assert.Equal(en, Render(type, false, Internal).Title);
        Assert.Equal(ar, Render(type, true, Internal).Title);
        Assert.Equal("/documents/DOC-2026-0001", Render(type, false, Internal).Link);
        Assert.Contains("Test Employee", Render(type, false, Internal).Body);
        Assert.Contains("موظف تجريبي", Render(type, true, Internal).Body);
    }

    /// <summary>One Arabic word for a version everywhere, the one the screens use: "إصدار" (owner, 2026-12-29).</summary>
    [Fact]
    public void Arabic_uses_one_word_for_a_version()
    {
        string[] texts =
        [
            .. AuditEventCatalog.All.Where(e => e.Module == "Documents").Select(e => e.NameAr),
            .. NotificationCatalog.All.Where(t => t.Category == "documents").SelectMany(t => new[] { t.NameAr, t.DescriptionAr }),
            .. new[] { "document.version_added", "document.approved" }.SelectMany(t => new[] { Render(t, true, Internal).Title, Render(t, true, Internal).Body ?? "" }),
        ];
        Assert.DoesNotContain(texts, t => t.Contains("نسخة"));
        Assert.Equal(12, texts.Count(t => t.Contains("إصدار")));
    }

    [Theory]
    [InlineData("document.version_added", "restricted")]
    [InlineData("document.approved", "restricted")]
    [InlineData("document.hold_placed", "restricted")]
    [InlineData("document.hold_released", "restricted")]
    [InlineData("document.person_added", "restricted")]
    [InlineData("document.version_added", null)]   // without a level the title stays hidden
    [InlineData("document.person_added", null)]
    public void A_restricted_title_never_appears_in_a_notice(string type, string? conf)
    {
        foreach (var arabic in new[] { false, true })
        {
            var r = Render(type, arabic, conf);
            Assert.DoesNotContain("Example agreement", r.Title + r.Body + r.EmailSubject + r.EmailHtml);
            Assert.Contains(arabic ? "مستند مقيد (DOC-2026-0001)" : "restricted document (DOC-2026-0001)", r.Title);
        }
    }
}
