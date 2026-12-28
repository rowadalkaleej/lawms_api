namespace Domain.Errors;

/// <summary>Document errors (feature 11, 03-design §13). Not visible and missing give the same 404 (DR7).</summary>
public static class DocumentErrors
{
    public static readonly Error NotFound = Error.NotFound("Document.NotFound", "This document doesn't exist or you don't have access to it.");
    public static readonly Error NotAllowed = Error.Forbidden("Document.NotAllowed", "You can't do this on this document.");
    public static readonly Error Concurrency = Error.Conflict("Document.Concurrency", "Someone else changed this document. Reload and try again.");
    public static readonly Error Archived = Error.Conflict("Document.Archived", "This document is archived and read-only. Restore it first.");
    public static readonly Error NotArchived = Error.Conflict("Document.NotArchived", "This document is not archived.");
    public static readonly Error RecordArchived = Error.Conflict("Document.RecordArchived", "The record of this document is archived, so the document is read-only.");

    // versions and files
    public static readonly Error SameFile = Error.Conflict("Document.SameFile", "This file is identical to the current version.");
    public static readonly Error VersionLimit = Error.Conflict("Document.VersionLimit", $"A document can have at most {DocumentLimits.MaxVersions} versions.");
    public static readonly Error VersionWithdrawn = Error.Conflict("Document.VersionWithdrawn", "This version was withdrawn.");
    public static readonly Error VersionApproved = Error.Conflict("Document.VersionApproved", "This version is marked as approved. Remove the mark first.");
    public static readonly Error OwnVersion = Error.Forbidden("Document.OwnVersion", "You can't approve a version you uploaded.");
    public static readonly Error FileRequired = Error.BadRequest("Document.FileRequired", "Choose one file.");

    // details, link, level and people
    public static readonly Error CategoryInvalid = Error.BadRequest("Document.CategoryInvalid", "Choose an active category.");
    public static readonly Error LinkInvalid = Error.BadRequest("Document.LinkInvalid",
        "Choose one work item, task, report or letter that exists and that you have access to.");
    public static readonly Error RecordNotOpen = Error.Conflict("Document.RecordNotOpen", "Documents can only be added to an open record.");
    public static readonly Error AlreadyLinked = Error.Conflict("Document.AlreadyLinked", "This document is already linked to a record, and that can't be changed.");
    public static readonly Error LevelRequired = Error.BadRequest("Document.LevelRequired", "Choose whether the document is internal or restricted.");
    public static readonly Error LevelBelowRecord = Error.BadRequest("Document.LevelBelowRecord", "A document on a restricted record is always restricted.");
    public static readonly Error PeopleRequired = Error.BadRequest("Document.PeopleRequired",
        "Choose who can open this restricted document, or confirm that it is only you.");
    /// <summary>Inactive or denied: the message never says which (03-design §4).</summary>
    public static readonly Error PersonNotAllowed = Error.BadRequest("Document.PersonNotAllowed", "One of these people can't be added.");
    public static readonly Error LastPerson = Error.Conflict("Document.LastPerson", "At least one active person must keep access to this document.");
    public static readonly Error ReasonRequired = Error.BadRequest("Document.ReasonRequired",
        $"Give a reason ({DocumentLimits.ReasonMin} to {DocumentLimits.ReasonMax:N0} characters).");

    // legal hold and delete
    public static readonly Error OnHold = Error.Conflict("Document.OnHold", "This document is under legal hold.");
    public static readonly Error NotOnHold = Error.Conflict("Document.NotOnHold", "This document is not under legal hold.");
    public static readonly Error ScanPending = Error.Conflict("Document.ScanPending", "A version of this document is still being checked for viruses. Try again later.");
    public static readonly Error ConfirmMismatch = Error.BadRequest("Document.ConfirmMismatch", "Type the document's reference exactly to confirm.");
    public static readonly Error PasswordIncorrect = Error.BadRequest("Document.PasswordIncorrect", "The password is not correct.");

    /// <summary>DR14: deleting a record. Without a number or a reference, so nothing is given away.</summary>
    public static readonly Error HasHiddenDocuments = Error.Conflict("Document.HasHiddenDocuments", "This record has restricted documents you can't open.");

    /// <summary>DR5: someone added a version in the meantime. Carries its number and who added it.</summary>
    public static Error VersionOutdated(int number, string? addedBy) =>
        Error.Conflict("Document.VersionOutdated", "Someone added a version in the meantime. Look at it before you add yours.")
            with { Metadata = new Dictionary<string, object?> { ["number"] = number, ["name"] = addedBy } };

    public static Error DeleteTooEarly(DateOnly availableFrom) =>
        Error.Conflict("Document.DeleteTooEarly", $"This document can be deleted from {availableFrom:yyyy-MM-dd}.")
            with { Metadata = new Dictionary<string, object?> { ["availableFrom"] = availableFrom.ToString("yyyy-MM-dd") } };
}
