namespace Domain.Constants;

/// <summary>Whether we got the letter or send it (feature 10, 03-design §2). Drives the allowed states.</summary>
public static class CorrespondenceDirections
{
    public const string Received = "received";
    public const string Sent = "sent";

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(Received, "Received", "واردة إلينا"),
        new(Sent, "Sent", "صادرة منا"),
    ];

    public static bool IsValid(string? value) => value is Received or Sent;
}

/// <summary>Type of a letter (03-design §2). Incoming is always received, outgoing always sent, internal is chosen (Q5).</summary>
public static class CorrespondenceTypes
{
    public const string Incoming = "incoming";
    public const string Outgoing = "outgoing";
    public const string Internal = "internal";

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(Incoming, "Incoming", "وارد"),
        new(Outgoing, "Outgoing", "صادر"),
        new(Internal, "Internal", "داخلي"),
    ];

    public static bool IsValid(string? value) => value is Incoming or Outgoing or Internal;

    /// <summary>The direction that goes with a type, or null when the pair is not allowed.</summary>
    public static string? Direction(string? type, string? chosen) => type switch
    {
        Incoming => chosen is null or CorrespondenceDirections.Received ? CorrespondenceDirections.Received : null,
        Outgoing => chosen is null or CorrespondenceDirections.Sent ? CorrespondenceDirections.Sent : null,
        Internal => CorrespondenceDirections.IsValid(chosen) ? chosen : null,
        _ => null,
    };
}

/// <summary>Status of a letter (Q3). One column; the allowed values depend on the direction (A2).</summary>
public static class CorrespondenceStatuses
{
    // received
    public const string Registered = "registered";
    public const string InProgress = "in_progress";
    public const string Responded = "responded";
    public const string Closed = "closed";

    // sent
    public const string Draft = "draft";
    public const string InApproval = "in_approval";
    public const string Approved = "approved";
    public const string Sent = "sent";

    // both
    public const string Cancelled = "cancelled";

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(Registered, "Registered", "مسجّلة"),
        new(InProgress, "In progress", "قيد المعالجة"),
        new(Responded, "Answered", "تم الرد"),
        new(Closed, "Closed", "مغلقة"),
        new(Draft, "Draft", "مسودة"),
        new(InApproval, "In approval", "قيد الاعتماد"),
        new(Approved, "Approved", "معتمدة"),
        new(Sent, "Sent", "مرسلة"),
        new(Cancelled, "Cancelled", "ملغاة"),
    ];

    /// <summary>Open work (03-design §5): blocks archiving the work item and counts when closing it.</summary>
    public static IReadOnlyList<string> Open { get; } = [Registered, InProgress, Draft, InApproval, Approved];

    /// <summary>A received letter that may still wait for our reply.</summary>
    public static IReadOnlyList<string> AwaitingReply { get; } = [Registered, InProgress];

    public static bool IsOpen(string status) => status is Registered or InProgress or Draft or InApproval or Approved;

    public static bool IsAwaitingReply(string status) => status is Registered or InProgress;

    /// <summary>Finished letters can be archived (Q20).</summary>
    public static bool IsArchivable(string status) => status is Closed or Sent or Cancelled;

    public static bool IsValid(string? value) => All.Any(v => v.Key == value);
}

/// <summary>The approver's two decisions (Q11).</summary>
public static class CorrespondenceDecisions
{
    public const string Approve = "approve";
    public const string Return = "return";

    public static bool IsValid(string? value) => value is Approve or Return;
}

/// <summary>Action keys the server returns with a letter (03-design §5).</summary>
public static class CorrespondenceActions
{
    public const string Edit = "edit";
    public const string ChangeDeadline = "change_deadline";
    public const string Start = "start";
    public const string Reply = "reply";
    public const string Close = "close";
    public const string Reopen = "reopen";
    public const string Submit = "submit";
    public const string Decide = "decide";
    public const string Recall = "recall";
    public const string MarkSent = "mark_sent";
    public const string Cancel = "cancel";
    public const string ChangeResponsible = "change_responsible";
    public const string Link = "link";
    public const string Forward = "forward";
    public const string Attach = "attach";
    public const string AddDocument = "add_document";
    public const string ManageFiles = "manage_files";
    public const string CreateFollowUp = "create_follow_up";
    public const string Archive = "archive";
    public const string Unarchive = "unarchive";
}

/// <summary>Activity kinds shown on a letter (03-design §12).</summary>
public static class CorrespondenceActivityKinds
{
    public const string Registered = "registered";
    public const string DetailsChanged = "details_changed";
    public const string Started = "started";
    public const string Replied = "replied";
    public const string Submitted = "submitted";
    public const string Approved = "approved";
    public const string Returned = "returned";
    public const string Recalled = "recalled";
    public const string Sent = "sent";
    public const string Answered = "answered";
    public const string Closed = "closed";
    public const string Reopened = "reopened";
    public const string Cancelled = "cancelled";
    public const string ResponsibleChanged = "responsible_changed";
    public const string DeadlineChanged = "deadline_changed";
    public const string Linked = "linked";
    public const string AttachmentAdded = "attachment_added";
    public const string AttachmentRenamed = "attachment_renamed";
    public const string AttachmentRemoved = "attachment_removed";
    public const string AttachmentRestored = "attachment_restored";
    public const string DocumentAdded = "document_added";   // feature 11
    public const string FollowUpCreated = "follow_up_created";
    public const string Archived = "archived";
    public const string Unarchived = "unarchived";
}

/// <summary>Pending action kinds (03-design §6, §7).</summary>
public static class CorrespondencePendingKinds
{
    /// <summary>Opened by the job only when the reply is overdue: reminder clocks start when an action is opened.</summary>
    public const string Overdue = "correspondence.overdue";
    public const string Approval = "correspondence.approval";
    public const string Revise = "correspondence.revise";

    public static IReadOnlyList<string> All { get; } = [Overdue, Approval, Revise];
}

/// <summary>List tabs (03-design §11).</summary>
public static class CorrespondenceTabs
{
    public const string Mine = "mine";
    public const string Reply = "reply";
    public const string All = "all";

    public static bool IsValid(string? value) => value is Mine or Reply or All;
}

/// <summary>Limits fixed in code (03-design §2, A8): there is no settings page.</summary>
public static class CorrespondenceLimits
{
    public const int SubjectMin = 3;
    public const int SubjectMax = 200;
    public const int PartyMin = 2;
    public const int PartyMax = 200;
    public const int PartyReferenceMax = 100;
    public const int SummaryMax = 5000;
    public const int NoteMin = 2;
    public const int NoteMax = 2000;
    public const int ReasonMin = 3;
    public const int ReasonMax = 1000;

    /// <summary>Default reply time in working days (Q18).</summary>
    public const int ReplyDays = 5;

    /// <summary>The "due soon" notice goes out this many working days before the reply date.</summary>
    public const int DueSoonDays = 2;

    /// <summary>The approver should decide within this many working days.</summary>
    public const int ApprovalDays = 2;

    public const int MaxAttachments = 30;
    public const int MaxCandidates = 200;
    public const int FollowUpTitleMax = 200;
}
