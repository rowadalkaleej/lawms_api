namespace Domain.Errors;

/// <summary>Handover errors (feature 10, 09 §5). They never say more about the record than its reference.</summary>
public static class HandoverErrors
{
    public static readonly Error NotFound = Error.NotFound("Handover.NotFound", "There is no record with this reference that needs a new owner.");
    public static readonly Error NotYourself = Error.BadRequest("Handover.NotYourself", "Choose someone else. You can't hand a record over to yourself.");
    public static readonly Error ReasonRequired = Error.BadRequest("Handover.ReasonRequired", "Give a reason (3 to 1,000 characters).");
    public static readonly Error NewOwnerInvalid = Error.BadRequest("Handover.NewOwnerInvalid",
        "Choose an active user who can own this kind of record. For a letter or report on a confidential work item, choose someone who is already on it.");
}
