namespace Domain.Errors;

/// <summary>
/// Routing errors (feature 07, 03-design §17). Codes follow the built convention (<c>Routing.X</c>); rule errors are 400,
/// missing or not visible 404, state conflicts 409, visible but not allowed 403.
/// </summary>
public static class RoutingErrors
{
    public static readonly Error NotFound = Error.NotFound("Routing.NotFound", "This routing doesn't exist or you don't have access to it.");
    public static readonly Error SubjectNotFound = Error.NotFound("Routing.SubjectNotFound", "The work item or task doesn't exist or you don't have access to it.");
    public static readonly Error SubjectNotOpen = Error.Conflict("Routing.SubjectNotOpen",
        "Only open, not archived records can be sent. A task hidden until its start date can be sent once it appears.");
    public static readonly Error Concurrency = Error.Conflict("Routing.Concurrency", "Someone else changed this routing. Reload and try again.");
    public static readonly Error InvalidTransition = Error.Conflict("Routing.InvalidTransition", "This action is not allowed in the routing's current status.");
    public static readonly Error NotAllowed = Error.Forbidden("Routing.NotAllowed", "You can't do this on this routing or record.");
    public static readonly Error PurposeInvalid = Error.BadRequest("Routing.PurposeInvalid", "Choose a purpose: action, response, coordination, information, delegation or transfer.");
    public static readonly Error SubjectKindInvalid = Error.BadRequest("Routing.SubjectKindInvalid", "Choose a work item or a task.");
    public static readonly Error PriorityInvalid = Error.BadRequest("Routing.PriorityInvalid", "Choose low, medium, high or urgent.");
    public static readonly Error RecipientRequired = Error.BadRequest("Routing.RecipientRequired", "Choose at least one recipient.");
    public static readonly Error ResponseRequired = Error.BadRequest("Routing.ResponseRequired", "Write your response (3 to 4,000 characters).");
    public static readonly Error ReasonRequired = Error.BadRequest("Routing.ReasonRequired", "Give a reason (3 to 1,000 characters).");
    public static readonly Error InstructionsRequired = Error.BadRequest("Routing.InstructionsRequired",
        "Write instructions (3 to 2,000 characters). Transfer, delegation and coordination need them.");
    public static readonly Error InstructionsTooLong = Error.BadRequest("Routing.InstructionsTooLong", "Instructions can be at most 2,000 characters.");
    public static readonly Error DueNotAllowed = Error.BadRequest("Routing.DueNotAllowed",
        "Information and transfer have no deadline, and a deadline can't be in the past.");
    public static readonly Error DelegationActive = Error.Conflict("Routing.DelegationActive",
        "This record already has an active delegation. End it before delegating again.");
    public static readonly Error ForwardDisabled = Error.Conflict("Routing.ForwardDisabled", "Forwarding is turned off.");
    public static readonly Error ForwardPurposeInvalid = Error.BadRequest("Routing.ForwardPurposeInvalid",
        "A forward can be for action, response, coordination or information. Transfer and delegation start from the record.");
    public static readonly Error ChainTooDeep = Error.BadRequest("Routing.ChainTooDeep", $"A routing can be forwarded at most {RoutingLimits.MaxChainDepth} times in a chain.");
    public static readonly Error SettingsInvalid = Error.BadRequest("Routing.SettingsInvalid", "One or more settings are out of range.");

    public static Error TooManyRecipients(int max) =>
        Error.BadRequest("Routing.TooManyRecipients", max == 1
                ? "Transfer and delegation go to exactly one person."
                : $"Send to at most {max} people at a time.")
            with { Metadata = new Dictionary<string, object?> { ["max"] = max } };

    public static Error RecipientInvalid(IReadOnlyList<object> refused) =>
        Error.BadRequest("Routing.RecipientInvalid", "Some recipients can't receive routings: inactive, without inbox access, duplicated or yourself.")
            with { Metadata = new Dictionary<string, object?> { ["refused"] = refused } };

    /// <summary>Some recipients can't see the record and can't be added (or adding was not confirmed).</summary>
    public static Error RecipientNoAccess(IReadOnlyList<object> refused, IReadOnlyList<Guid> willBeAdded) =>
        Error.BadRequest("Routing.RecipientNoAccess", willBeAdded.Count > 0 && refused.Count == 0
                ? "Some recipients are not on this confidential work item. Confirm to add them as members."
                : "Some recipients can't open this record, and you can't add them.")
            with { Metadata = new Dictionary<string, object?> { ["refused"] = refused, ["willBeAdded"] = willBeAdded } };
}
