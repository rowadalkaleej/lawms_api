using Application.DTOs.Admin;

namespace Application.DTOs.Routings;

// Feature 07 inbox and routing (05-api §1–§3). Person fields are UserReference (avatar everywhere, F03 D9).

public sealed record SendRoutingRequest(
    string SubjectKind, Guid SubjectId, string Purpose, IReadOnlyList<Guid> RecipientIds, string? Instructions, string? Priority,
    DateOnly? DueDate, bool? RequiresAck, bool AddAsMembers, Guid? ResendOf = null);

/// <summary>Forward: the subject comes from the routing being forwarded (03-design §8).</summary>
public sealed record ForwardRoutingRequest(
    string Purpose, IReadOnlyList<Guid> RecipientIds, string? Instructions, string? Priority, DateOnly? DueDate, bool? RequiresAck, bool AddAsMembers);

public sealed record PreviewRoutingRequest(string SubjectKind, Guid SubjectId, string Purpose, IReadOnlyList<Guid> RecipientIds);

public sealed record RecipientRefusal(Guid UserId, string Reason);

public sealed record RoutingPreview(
    IReadOnlyList<UserReference> Ok, IReadOnlyList<UserReference> WillBeAdded, IReadOnlyList<RecipientRefusal> Refused,
    IReadOnlyList<string> Warnings, DateOnly? PrefilledDueDate);

public sealed record SentRouting(Guid Id, string Reference, UserReference Recipient);

public sealed record SendRoutingResponse(Guid SendId, IReadOnlyList<SentRouting> Routings, IReadOnlyList<UserReference> AddedToWorkItem,
    IReadOnlyList<string> Warnings);

public sealed record RoutingVersionRequest(uint Version);

public sealed record CompleteRoutingRequest(string? Response, uint Version);

public sealed record ReturnRoutingRequest(string? Reason, uint Version);

public sealed record CancelRoutingRequest(string? Reason, uint Version);

public sealed record RoutingVersionResponse(uint Version);

/// <summary>The routed record as the viewer may see it: <c>Title</c> is null when hidden (Q27).</summary>
public sealed record RoutingSubjectDto(string Kind, Guid Id, string Reference, string? Title, string Confidentiality, string Link);

public sealed record InboxRow(
    Guid Id, string Reference, string Purpose, string Status, string Priority, RoutingSubjectDto Subject, string Direction,
    UserReference? OtherParty, string? InstructionsPreview, DateOnly? DueDate, bool Overdue, bool RequiresAck, DateTime? AcknowledgedAt,
    DateTime CreatedAt, DateTime? FinishedAt, bool HasParent, int ChildCount, IReadOnlyList<string> AllowedActions, uint Version);

public sealed record RoutingLink(Guid Id, string Reference, string Purpose, UserReference? From, UserReference? To, string Status);

public sealed record RoutingDetail(
    Guid Id, string Reference, string Purpose, string Status, string Priority, RoutingSubjectDto Subject, string Direction,
    UserReference? From, UserReference? To, string? Instructions, string? Response, string? ReturnReason, string? CancelReason,
    string? CancelCause, DateOnly? DueDate, bool Overdue, bool RequiresAck, DateTime CreatedAt, DateTime? AcknowledgedAt,
    DateTime? StartedAt, DateTime? FinishedAt, UserReference? FinishedBy, RoutingLink? Parent, IReadOnlyList<RoutingLink> Children,
    RoutingLink? ResentFrom, IReadOnlyList<string> AllowedActions, uint Version);

public sealed record RoutingChain(RoutingLink? Parent, IReadOnlyList<RoutingLink> Children);

public sealed record SentRecipient(Guid RoutingId, string Reference, UserReference? Person, string Status);

public sealed record SentRow(
    Guid SendId, string Purpose, RoutingSubjectDto Subject, DateTime CreatedAt, IReadOnlyList<SentRecipient> Recipients,
    int OpenCount, int CompletedCount, int ReturnedCount);

public sealed record RoutingHistoryRow(
    Guid Id, string Reference, string Purpose, UserReference? From, UserReference? To, string Status, DateTime CreatedAt,
    DateTime? AcknowledgedAt, DateTime? FinishedAt, DateOnly? DueDate, bool Overdue, string? SubjectKind, string? SubjectReference,
    string? Instructions, string? Response, string? Reason, bool TextHidden, string? ParentReference);

public sealed record InboxCounts(int Pending, int Information, int ReviewsApprovals, int Awaiting, int Returned, int Overdue, int Badge);

public sealed record InboxQuery(
    string? Tab, IReadOnlyList<string>? Purpose, string? Kind, IReadOnlyList<string>? Priority, bool? Overdue, Guid? Other, string? Q,
    string? Sort, int Page = 1, int PageSize = 25);

public sealed record SentQuery(string? Purpose, string? Kind, string? Q, int Page = 1, int PageSize = 25);

public sealed record PurposeMeta(
    string Key, string NameEn, string NameAr, bool SingleRecipient, bool AllowsDue, bool AckDefault, bool AckFixed, bool OpensPending,
    bool NeedsInstructions);

public sealed record LabeledDto(string Key, string NameEn, string NameAr);

public sealed record InboxMeta(
    IReadOnlyList<PurposeMeta> Purposes, IReadOnlyList<LabeledDto> Statuses, IReadOnlyList<string> Priorities,
    int DefaultResponseWorkingDays, int MaxRecipients, bool AllowForward, int CompletedTabDays, DateOnly? PrefilledDueDate,
    IReadOnlyList<string> ReviewKinds);

public sealed record InboxSettingsDto(int DefaultResponseWorkingDays, int MaxRecipients, bool AllowForward, int CompletedTabDays,
    DateTime? UpdatedAt, UserReference? UpdatedBy);

public sealed record UpdateInboxSettingsRequest(int DefaultResponseWorkingDays, int MaxRecipients, bool AllowForward, int CompletedTabDays);

public sealed record ActiveDelegationDto(Guid RoutingId, string RoutingReference, UserReference? Delegate, UserReference? DelegatedBy,
    DateOnly? DueDate);

/// <summary>What the caller may send on a record (replaces new keys on the record DTOs, see docs deviation).</summary>
public sealed record RoutingOptions(IReadOnlyList<string> Purposes, ActiveDelegationDto? ActiveDelegation, bool CanRoute);
