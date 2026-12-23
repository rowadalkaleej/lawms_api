namespace Domain.Errors;

/// <summary>
/// Correspondence errors (feature 10, 03-design §14). Not visible and missing give the same 404; concurrency is 409 as in
/// every module.
/// </summary>
public static class CorrespondenceErrors
{
    public static readonly Error NotFound = Error.NotFound("Correspondence.NotFound", "This letter doesn't exist or you don't have access to it.");
    public static readonly Error NotAllowed = Error.Forbidden("Correspondence.NotAllowed", "You can't do this on this letter.");
    public static readonly Error InvalidState = Error.Conflict("Correspondence.InvalidState", "This action is not allowed in the letter's current status.");
    public static readonly Error Concurrency = Error.Conflict("Correspondence.Concurrency", "Someone else changed this letter. Reload and try again.");
    public static readonly Error Archived = Error.Conflict("Correspondence.Archived", "This letter is archived and read-only.");
    public static readonly Error ArchiveNotAllowed = Error.Conflict("Correspondence.ArchiveNotAllowed", "Only closed, sent or cancelled letters can be archived.");

    public static readonly Error TypeDirectionInvalid = Error.BadRequest("Correspondence.TypeDirectionInvalid",
        "Choose incoming, outgoing or internal, and for an internal letter whether it was received or sent.");
    public static readonly Error SubjectInvalid = Error.BadRequest("Correspondence.SubjectInvalid",
        $"The subject must be {CorrespondenceLimits.SubjectMin} to {CorrespondenceLimits.SubjectMax} characters.");
    public static readonly Error PartyInvalid = Error.BadRequest("Correspondence.PartyInvalid",
        $"The other party must be {CorrespondenceLimits.PartyMin} to {CorrespondenceLimits.PartyMax} characters.");
    public static readonly Error LetterDateInFuture = Error.BadRequest("Correspondence.DateInvalid",
        "The date of a received letter can't be in the future.");
    public static readonly Error ReplyDateInvalid = Error.BadRequest("Correspondence.DateInvalid",
        "Give a reply date on or after the letter's date, only for a received letter that needs a reply.");
    public static readonly Error SentDateInvalid = Error.BadRequest("Correspondence.DateInvalid",
        "The sent date can't be in the future or before the approval.");
    public static readonly Error LinkInvalid = Error.BadRequest("Correspondence.LinkInvalid",
        "The work item or task doesn't exist, you don't have access to it, or they don't belong together.");

    public static readonly Error ReplyInvalid = Error.BadRequest("Correspondence.ReplyInvalid",
        "A reply must answer a letter of the other direction that you can see and that is not cancelled.");
    public static readonly Error ReplyTakesLinks = Error.BadRequest("Correspondence.LinkInvalid",
        "A reply is always on the same work item as its original. Leave the work item and task empty.");
    public static readonly Error ResponsibleInvalid = Error.BadRequest("Correspondence.ResponsibleInvalid",
        "The responsible person must be an active user who can register correspondence. On a confidential work item, add them to it first.");
    public static readonly Error SameResponsible = Error.BadRequest("Correspondence.ResponsibleInvalid", "This person is already responsible.");
    public static readonly Error ResponsibleIsApprover = Error.BadRequest("Correspondence.ResponsibleInvalid",
        "This person is approving the letter now. Take the letter back first.");
    public static readonly Error ApproverInvalid = Error.BadRequest("Correspondence.ApproverInvalid",
        "The approver must be an active user who can approve. On a confidential work item, add them to it first.");
    public static readonly Error SelfDecision = Error.BadRequest("Correspondence.SelfDecision",
        "Whoever registered the letter, is responsible for it, submits it or changed it or its files can't approve it.");
    public static readonly Error DecisionInvalid = Error.BadRequest("Correspondence.DecisionInvalid", "Choose approve or return.");

    public static readonly Error ReasonRequired = Error.BadRequest("Correspondence.ReasonRequired",
        $"Give a reason ({CorrespondenceLimits.ReasonMin} to {CorrespondenceLimits.ReasonMax:N0} characters).");
    public static readonly Error NoteRequired = Error.BadRequest("Correspondence.NoteRequired",
        $"Say what needs to change ({CorrespondenceLimits.NoteMin} to {CorrespondenceLimits.NoteMax:N0} characters).");
    public static readonly Error FileRequired = Error.BadRequest("Correspondence.FileRequired", "Add the letter's file first.");
    public static readonly Error ApprovalRequired = Error.Conflict("Correspondence.ApprovalRequired", "A letter must be approved before it is marked as sent.");

    public static readonly Error WorkItemNotOpen = Error.Conflict("Correspondence.WorkItemNotOpen", "Choose an open work item.");
    public static readonly Error ThreadNotVisible = Error.Forbidden("Correspondence.ThreadNotVisible",
        "This letter has replies you are not assigned to. Someone assigned to all of them must link it.");
    public static readonly Error ReopenNeedsReplyChoice = Error.BadRequest("Correspondence.ReopenNeedsReplyChoice",
        "Give a new reply date, or say that no reply is needed.");
    public static readonly Error AlreadyLinked = Error.Conflict("Correspondence.AlreadyLinked", "This letter is already on a work item, and that can't be changed.");
    public static readonly Error FollowUpNeedsItem = Error.BadRequest("Correspondence.FollowUpNeedsItem",
        "Choose an open confidential work item, at least as strict as the letter.");

    /// <summary>Linking to a confidential / restricted item: the people who handle the letters must join it (03-design §10).</summary>
    public static Error PeopleNeedItem(IReadOnlyList<Guid> people, bool canAdd) =>
        Error.BadRequest("Correspondence.PeopleNeedItem", canAdd
                ? "Some people who handle these letters are not on this confidential work item. Confirm to add them as members."
                : "Some people who handle these letters are not on this confidential work item, and you can't add them. Ask the item's owner.")
            with { Metadata = new Dictionary<string, object?> { ["people"] = people, ["canAdd"] = canAdd } };
}
