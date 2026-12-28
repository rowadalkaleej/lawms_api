namespace Domain.Constants;

/// <summary>
/// One routing purpose and its rules (feature 07, 03-design §2). <c>SingleRecipient</c>: transfer and delegation go to one
/// person. <c>AllowsDue</c>: information and transfer never carry a deadline. <c>OpensPending</c>: the recipient gets a
/// <c>routing.act</c> item in "Needs your action".
/// </summary>
public sealed record RoutingPurposeRule(
    string Key, string NameEn, string NameAr, int Order, bool SingleRecipient, bool AllowsDue, bool AckDefault, bool AckFixed,
    bool OpensPending, bool NeedsInstructions);

/// <summary>Routing purposes (Q2): six, fixed in code. Review and approval stay in their modules.</summary>
public static class RoutingPurposes
{
    public const string Action = "action";
    public const string Response = "response";
    public const string Coordination = "coordination";
    public const string Information = "information";
    public const string Delegation = "delegation";
    public const string Transfer = "transfer";

    public static IReadOnlyList<RoutingPurposeRule> All { get; } =
    [
        new(Action, "For action", "للإجراء", 1, SingleRecipient: false, AllowsDue: true, AckDefault: true, AckFixed: false, OpensPending: true, NeedsInstructions: false),
        new(Response, "For response", "لطلب الرد", 2, false, true, true, false, true, false),
        new(Coordination, "For coordination", "للتنسيق", 3, false, true, true, false, true, NeedsInstructions: true),
        new(Information, "For information", "للعلم", 4, false, AllowsDue: false, AckDefault: false, AckFixed: false, OpensPending: false, NeedsInstructions: false),
        new(Delegation, "Delegation", "تفويض", 5, SingleRecipient: true, AllowsDue: true, AckDefault: true, AckFixed: false, OpensPending: true, NeedsInstructions: true),
        new(Transfer, "Transfer ownership", "نقل الملكية", 6, SingleRecipient: true, AllowsDue: false, AckDefault: true, AckFixed: true, OpensPending: false, NeedsInstructions: true),
    ];

    /// <summary>Purposes a forward may use (03-design §8): transfer and delegation start from the record.</summary>
    public static IReadOnlyList<string> Forwardable { get; } = [Action, Response, Coordination, Information];

    /// <summary>Cancelled when the record is closed / done (V5); response and information stay answerable.</summary>
    public static IReadOnlyList<string> EndWithRecord { get; } = [Action, Coordination, Delegation];

    public static bool IsValid(string? value) => All.Any(p => p.Key == value);

    public static RoutingPurposeRule Get(string key) => All.First(p => p.Key == key);
}

/// <summary>Routing status (03-design §5).</summary>
public static class RoutingStatuses
{
    public const string Received = "received";
    public const string InAction = "in_action";
    public const string Completed = "completed";
    public const string Returned = "returned";
    public const string Cancelled = "cancelled";

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(Received, "Received", "مستلمة"),
        new(InAction, "In action", "قيد الإجراء"),
        new(Completed, "Completed", "مكتملة"),
        new(Returned, "Returned", "معادة"),
        new(Cancelled, "Cancelled", "ملغاة"),
    ];

    public static IReadOnlyList<string> Open { get; } = [Received, InAction];

    public static bool IsOpen(string status) => status is Received or InAction;

    public static bool IsValid(string? value) => All.Any(v => v.Key == value);
}

/// <summary>Why a routing was cancelled (03-design §2).</summary>
public static class RoutingCancelCauses
{
    public const string Sender = "sender";
    public const string RecordClosed = "record_closed";
    public const string RecordCancelled = "record_cancelled";
    public const string AccessRemoved = "access_removed";
    public const string RecordReassigned = "record_reassigned";
    /// <summary>The record was archived: its open routings (e.g. response kept open after close, V5) end (review RS1).</summary>
    public const string RecordArchived = "record_archived";

    public static bool IsValid(string? value) =>
        value is Sender or RecordClosed or RecordCancelled or AccessRemoved or RecordReassigned or RecordArchived;
}

/// <summary>What a routing is about (03-design §2).</summary>
public static class RoutingSubjectKinds
{
    public const string WorkItem = "work_item";
    public const string Task = "task";
    public const string Report = "report";
    public const string Correspondence = "correspondence";
    public const string Document = "document";   // feature 11: allowed by the database; IsValid follows with the sending rules

    public static bool IsValid(string? value) => value is WorkItem or Task or Report or Correspondence;
}

/// <summary>Action keys returned with each routing (03-design §9).</summary>
public static class RoutingActions
{
    public const string Acknowledge = "acknowledge";
    public const string Start = "start";
    public const string Complete = "complete";
    public const string MarkRead = "mark_read";
    public const string Return = "return";
    public const string Forward = "forward";
    public const string Cancel = "cancel";
    public const string Resend = "resend";
    public const string OpenRecord = "open_record";
}

/// <summary>Inbox tabs (05-api §2).</summary>
public static class InboxTabs
{
    public const string Pending = "pending";
    public const string Information = "information";
    public const string Awaiting = "awaiting";
    public const string Returned = "returned";
    public const string Completed = "completed";
    public const string Received = "received";

    public static bool IsValid(string? value) => value is Pending or Information or Awaiting or Returned or Completed or Received;
}

/// <summary>Where a recipient stands for a record (03-design §4).</summary>
public static class RecipientAccessStates
{
    public const string Ok = "ok";
    public const string WillBeAdded = "will_be_added";
    public const string Refused = "refused";
}

/// <summary>Reasons a recipient is refused (preview and 400 body).</summary>
public static class RecipientRefusals
{
    public const string NotFound = "not_found";
    public const string Inactive = "inactive";
    public const string NoInboxAccess = "no_inbox_access";
    public const string Self = "self";
    public const string NoRecordAccess = "no_record_access";
    public const string CannotAdd = "cannot_add";
}

/// <summary>Activity kinds written on the routed record (03-design §14).</summary>
public static class RoutingActivityKinds
{
    public const string Sent = "routing_sent";
    public const string Delegated = "routing_delegated";
    public const string Completed = "routing_completed";
    public const string Returned = "routing_returned";
    public const string Cancelled = "routing_cancelled";
}

public static class RoutingPendingKinds
{
    public const string Act = "routing.act";
}

public static class RoutingLimits
{
    public const int InstructionsMax = 2000;
    public const int InstructionsMin = 3;
    public const int ResponseMin = 3;
    public const int ResponseMax = 4000;
    public const int ReasonMin = 3;
    public const int ReasonMax = 1000;
    public const int MaxChainDepth = 10;
    public const int AbsoluteMaxRecipients = 50;
    public const int PreviewLength = 140;
}
