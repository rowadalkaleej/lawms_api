namespace Domain.Errors;

/// <summary>Work item errors (feature 05, 03-design §13). Not visible and missing give the same 404 (W10).</summary>
public static class WorkItemErrors
{
    public static readonly Error NotFound = Error.NotFound("WorkItem.NotFound", "This work item doesn't exist or you don't have access to it.");
    public static readonly Error InvalidTransition = Error.Conflict("WorkItem.InvalidTransition", "This action is not allowed in the work item's current status.");
    public static readonly Error Concurrency = Error.Conflict("WorkItem.Concurrency", "Someone else changed this work item. Reload and try again.");
    public static readonly Error NotOwner = Error.Forbidden("WorkItem.NotOwner", "Only the owner or a person who manages work items can do this.");
    public static readonly Error CategoryInvalid = Error.BadRequest("WorkItem.CategoryInvalid", "Choose an active category.");
    public static readonly Error OwnerInvalid = Error.BadRequest("WorkItem.OwnerInvalid", "The owner must be an active user who can open work items.");
    public static readonly Error PersonInvalid = Error.BadRequest("WorkItem.PersonInvalid", "Every person must be an active user who can open work items.");
    /// <summary>Feature 11, 09 RR1: a restricted record names its people when it is made restricted.</summary>
    public static readonly Error PeopleRequired = Error.BadRequest("WorkItem.PeopleRequired", "Choose who can open this restricted work item, or confirm that it is only you.");
    public static readonly Error TooManyPeople = Error.BadRequest("WorkItem.TooManyPeople", $"A work item can have at most {WorkItemLimits.MaxPeople} people.");
    public static readonly Error SameOwner = Error.BadRequest("WorkItem.SameOwner", "This person already owns the work item.");
    public static readonly Error ApproverRequired = Error.BadRequest("WorkItem.ApproverRequired", "Choose who approves closing this work item.");
    public static readonly Error ApproverInvalid = Error.BadRequest("WorkItem.ApproverInvalid",
        "The approver must be an active user who can approve, can open this work item, and is not you.");
    /// <summary>Feature 06 Q6: people with open tasks can't leave a restricted item.</summary>
    public static Error PersonHasOpenTasks(IReadOnlyList<string> tasks) =>
        Error.Conflict("WorkItem.PersonHasOpenTasks", "Some people still have open tasks on this work item. Reassign or finish them first.")
            with { Metadata = new Dictionary<string, object?> { ["tasks"] = tasks } };

    /// <summary>Open work remains (feature 06): the references travel in <c>blocking</c>.</summary>
    public static Error ExceptionRequiredFor(IReadOnlyList<string> blocking) =>
        ExceptionRequired with { Metadata = new Dictionary<string, object?> { ["blocking"] = blocking } };

    public static readonly Error ExceptionRequired = Error.BadRequest("WorkItem.ExceptionRequired",
        "Open work remains. Give the reason for closing anyway.");
    public static readonly Error ClosurePending = Error.Conflict("WorkItem.ClosurePending", "A closure request is already waiting for a decision.");
    public static readonly Error NoPendingClosure = Error.Conflict("WorkItem.NoPendingClosure", "There is no closure request waiting.");
    public static readonly Error NotApprover = Error.Forbidden("WorkItem.NotApprover", "Only the chosen approver can decide this closure request.");
    public static readonly Error ReasonRequired = Error.BadRequest("WorkItem.ReasonRequired", "Give a reason.");
    public static readonly Error OwnerCannotBeRemoved = Error.Conflict("WorkItem.OwnerCannotBeRemoved", "The owner cannot be removed. Transfer ownership instead.");
    public static readonly Error UpdateRequestOpen = Error.Conflict("WorkItem.UpdateRequestOpen", "You already asked for an update that hasn't been answered.");
    public static readonly Error CannotRequestOwnUpdate = Error.BadRequest("WorkItem.CannotRequestOwnUpdate", "You own this work item.");
    public static readonly Error CommentNotFound = Error.NotFound("WorkItem.CommentNotFound", "The comment was not found.");
    public static readonly Error CommentNotEditable = Error.Forbidden("WorkItem.CommentNotEditable", "Only the author can change this comment.");
    public static readonly Error MentionInvalid = Error.BadRequest("WorkItem.MentionInvalid", "You can only mention people who can open this work item.");
    public static readonly Error SettingsInvalid = Error.BadRequest("WorkItem.SettingsInvalid", "One or more settings are out of range.");

    // archive and delete (11)
    public static readonly Error Archived = Error.Conflict("WorkItem.Archived", "This work item is archived and read-only. Restore it first.");
    public static Error ArchiveBlocked(IReadOnlyList<string> blocking) =>
        Error.Conflict("WorkItem.ArchiveBlocked", "Some reports on this work item are not finished. Finish, issue or cancel them first.")
            with { Metadata = new Dictionary<string, object?> { ["blocking"] = blocking } };
    public static readonly Error ArchiveNotAllowed = Error.Conflict("WorkItem.ArchiveNotAllowed", "Only closed or cancelled work items can be archived.");
    public static readonly Error NotArchived = Error.Conflict("WorkItem.NotArchived", "Archive the work item before deleting it.");
    public static readonly Error ConfirmMismatch = Error.BadRequest("WorkItem.ConfirmMismatch", "Type the work item's reference exactly to confirm.");
    public static readonly Error PasswordIncorrect = Error.BadRequest("WorkItem.PasswordIncorrect", "The password is not correct.");

    public static Error DeleteTooEarly(DateOnly availableFrom) =>
        Error.Conflict("WorkItem.DeleteTooEarly", $"This work item can be deleted from {availableFrom:yyyy-MM-dd}.")
            with { Metadata = new Dictionary<string, object?> { ["availableFrom"] = availableFrom.ToString("yyyy-MM-dd") } };

    public static Error DeleteBlocked(IReadOnlyList<string> reasons) =>
        Error.Conflict("WorkItem.DeleteBlocked", "Something linked to this work item prevents deleting it.")
            with { Metadata = new Dictionary<string, object?> { ["reasons"] = reasons } };
}

/// <summary>Attachment errors (09 §4). Each refused file carries one of these codes.</summary>
public static class AttachmentErrors
{
    public static readonly Error Disabled = Error.Conflict("Attachment.Disabled", "Attachments are turned off.");
    public static readonly Error NotFound = Error.NotFound("Attachment.NotFound", "The file was not found.");
    public static readonly Error RequestTooLarge = new("Attachment.RequestTooLarge", "The upload is too large.", 413);
    public static readonly Error NoFiles = Error.BadRequest("Attachment.NoFiles", "Choose at least one file.");
    public static readonly Error TooManyFiles = Error.BadRequest("Attachment.TooManyFiles", "Too many files in one upload.");
    public static readonly Error FileTooLarge = Error.BadRequest("Attachment.FileTooLarge", "The file is larger than allowed.");
    public static readonly Error EmptyFile = Error.BadRequest("Attachment.EmptyFile", "The file is empty.");
    public static readonly Error ItemFileLimit = Error.Conflict("Attachment.ItemFileLimit", "This work item has the most files allowed.");
    public static readonly Error ItemQuotaExceeded = Error.Conflict("Attachment.ItemQuotaExceeded", "This work item has no space left for this file.");
    public static readonly Error StorageFull = new("Attachment.StorageFull", "The server is low on storage. An administrator has been told.", 507);
    public static readonly Error InvalidName = Error.BadRequest("Attachment.InvalidName", "The file name is not allowed.");
    public static readonly Error TypeNotAllowed = Error.BadRequest("Attachment.TypeNotAllowed", "This type of file is not allowed.");
    public static readonly Error TypeMismatch = Error.BadRequest("Attachment.TypeMismatch", "The file's content does not match its extension.");
    public static readonly Error InvalidText = Error.BadRequest("Attachment.InvalidText", "The text file must be UTF-8 text.");
    public static readonly Error UnsafeOffice = Error.BadRequest("Attachment.UnsafeOfficeContent", "The document contains macros, embedded programs or remote content.");
    public static readonly Error UnsafePdf = Error.BadRequest("Attachment.UnsafePdf", "The PDF contains scripts, attachments or other active content.");
    public static readonly Error EncryptedPdf = Error.BadRequest("Attachment.EncryptedPdf", "Password-protected PDFs are not allowed.");
    public static readonly Error InvalidImage = Error.BadRequest("Attachment.InvalidImage", "The image cannot be read or is too large.");
    public static readonly Error Infected = Error.BadRequest("Attachment.Infected", "The file was refused by the virus scanner.");
    public static readonly Error ScannerUnavailable = new("Attachment.ScannerUnavailable", "Files can't be checked for viruses right now. Try again later.", 503);
    public static readonly Error Duplicate = Error.Conflict("Attachment.Duplicate", "This file is already attached to the work item.");
    public static readonly Error InvalidDescription = Error.BadRequest("Attachment.InvalidDescription", "The description can be at most 500 characters.");
    public static readonly Error NotRemovable = Error.Forbidden("Attachment.NotRemovable", "You can't remove this file.");
    public static readonly Error NotRenamable = Error.Forbidden("Attachment.NotRenamable", "You can't rename this file.");
    public static readonly Error RestoreExpired = Error.Conflict("Attachment.RestoreExpired", "The file was removed too long ago to restore.");
    public static readonly Error ScanPending = Error.Conflict("Attachment.ScanPending", "The file is still being checked for viruses.");
}
