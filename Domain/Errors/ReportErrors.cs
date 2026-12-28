namespace Domain.Errors;

/// <summary>
/// Report errors (feature 09, 03-design §21). Codes follow the built convention (<c>Report.NotFound</c>, like
/// <c>Task.NotFound</c>); concurrency is 409 like F05 / F06. Not visible and missing give the same 404.
/// </summary>
public static class ReportErrors
{
    public static readonly Error NotFound = Error.NotFound("Report.NotFound", "This report doesn't exist or you don't have access to it.");
    public static readonly Error Concurrency = Error.Conflict("Report.Concurrency", "Someone else changed this report. Reload and try again.");
    public static readonly Error InvalidState = Error.Conflict("Report.InvalidState", "This action is not allowed in the report's current status.");
    public static readonly Error NotAllowed = Error.Forbidden("Report.NotAllowed", "You can't do this on this report.");
    public static readonly Error Archived = Error.Conflict("Report.Archived", "This report is archived and read-only.");
    public static readonly Error CreateNotAllowed = Error.Forbidden("Report.CreateNotAllowed", "You can't add a report to this record.");
    public static readonly Error TemplateNotFound = Error.BadRequest("Report.TemplateNotFound", "Choose an active template.");
    public static readonly Error TemplateInactive = Error.BadRequest("Report.TemplateInactive", "This template is no longer active. Choose another one.");
    public static readonly Error TypeInactive = Error.BadRequest("Report.TypeInactive", "Choose an active report type.");
    public static readonly Error WorkItemNotFound = Error.BadRequest("Report.WorkItemNotFound", "The work item doesn't exist or you don't have access to it.");
    public static readonly Error WorkItemNotOpen = Error.Conflict("Report.WorkItemNotOpen", "Reports can only be added to an open work item.");
    public static readonly Error TaskNotFound = Error.BadRequest("Report.TaskNotFound", "The task doesn't exist or you don't have access to it.");
    public static readonly Error TitleInvalid = Error.BadRequest("Report.TitleInvalid", "The title must be 3 to 200 characters.");
    public static readonly Error DueInPast = Error.BadRequest("Report.DueInPast", "The due date can't be before today.");
    public static readonly Error LevelInvalid = Error.BadRequest("Report.LevelInvalid", "Choose internal or restricted.");
    /// <summary>Feature 11, 09 RR1: a restricted record names its people when it is made restricted.</summary>
    public static readonly Error PeopleRequired = Error.BadRequest("Report.PeopleRequired", "Choose who can open this restricted report, or confirm that it is only you.");
    public static readonly Error LevelLower = Error.BadRequest("Report.LevelLower",
        "A report can't be less strict than its work item, and its level can only be raised.");
    public static readonly Error SectionNotFound = Error.NotFound("Report.SectionNotFound", "This section was not found.");
    public static readonly Error SectionTooLong = Error.BadRequest("Report.SectionTooLong", $"A section can have at most {ReportLimits.SectionBodyMax:N0} characters.");
    public static readonly Error ReportTooLong = Error.BadRequest("Report.ReportTooLong", $"A report can have at most {ReportLimits.ReportBodyMax:N0} characters in all.");
    public static readonly Error NoRecommendationsSection = Error.BadRequest("Report.NoRecommendationsSection", "This report has no recommendations section.");
    public static readonly Error RecommendationsInvalid = Error.BadRequest("Report.RecommendationsInvalid",
        $"Give at most {ReportLimits.MaxRecommendations} recommendations of 1 to {ReportLimits.RecommendationMax:N0} characters.");
    public static readonly Error RecommendationNotFound = Error.NotFound("Report.RecommendationNotFound", "This recommendation was not found.");
    public static readonly Error PeopleInvalid = Error.BadRequest("Report.PeopleInvalid",
        $"Contributors must be active users who can open reports (at most {ReportLimits.MaxContributors}), and not the author.");
    public static readonly Error SameAuthor = Error.BadRequest("Report.SameAuthor", "This person is already the author.");
    public static readonly Error AuthorInvalid = Error.BadRequest("Report.AuthorInvalid", "The author must be an active user who can create reports.");
    public static readonly Error ReasonRequired = Error.BadRequest("Report.ReasonRequired", "Give a reason (3 to 1,000 characters).");
    public static readonly Error NoteRequired = Error.BadRequest("Report.NoteRequired", "Say what needs to change (2 to 2,000 characters).");
    public static readonly Error NoteTooLong = Error.BadRequest("Report.NoteTooLong", "The note can be at most 2,000 characters.");
    public static readonly Error NoSteps = Error.Conflict("Report.NoSteps", "This report has no approval steps. Finalise it instead.");
    public static readonly Error HasSteps = Error.Conflict("Report.HasSteps", "This report needs approval. Submit it instead.");
    public static readonly Error ApproverRequired = Error.BadRequest("Report.ApproverRequired", "Choose an approver for every step.");
    public static readonly Error ApproverInvalid = Error.BadRequest("Report.ApproverInvalid",
        "The approver must be an active user who holds the step's role, can see the report, and doesn't write it.");
    public static readonly Error SameApprover = Error.BadRequest("Report.SameApprover", "This person is already the approver.");
    public static readonly Error SelfDecision = Error.Forbidden("Report.SelfDecision", "The author and contributors can't approve their own report.");
    public static readonly Error NotApprover = Error.Forbidden("Report.NotApprover", "Only the current step's approver can decide.");
    public static readonly Error DecisionInvalid = Error.BadRequest("Report.DecisionInvalid", "Choose approve or return.");
    public static readonly Error VersionLocked = Error.Conflict("Report.VersionLocked", "An approved version can't be changed.");
    public static readonly Error UseDiscardRevision = Error.Conflict("Report.UseDiscardRevision", "This report has an approved version. Discard the revision instead.");
    public static readonly Error IssueDateInvalid = Error.BadRequest("Report.IssueDateInvalid", "The issue date can't be in the future or before the approval.");
    public static readonly Error VersionNotFound = Error.NotFound("Report.VersionNotFound", "This version doesn't exist.");
    public static readonly Error FollowUpExists = Error.Conflict("Report.FollowUpExists", "This recommendation already has a follow-up task.");
    public static readonly Error FollowUpNeedsItem = Error.BadRequest("Report.FollowUpNeedsItem",
        "A follow-up of a restricted report must go on its work item, or another work item at least as strict.");
    public static readonly Error MentionInvalid = Error.BadRequest("Report.MentionInvalid", "You can only mention people who can see this report.");
    public static readonly Error CommentNotFound = Error.NotFound("Report.CommentNotFound", "The comment was not found.");
    public static readonly Error CommentNotEditable = Error.Forbidden("Report.CommentNotEditable", "Only the author can change this comment.");
    public static readonly Error SettingsInvalid = Error.BadRequest("Report.SettingsInvalid", "One or more settings are out of range.");
    public static readonly Error DistributionInvalid = Error.BadRequest("Report.DistributionInvalid",
        $"Send to at most {ReportLimits.MaxDistribution} active people, with a message of at most {ReportLimits.MessageMax:N0} characters.");
    public static readonly Error ArchiveNotAllowed = Error.Conflict("Report.ArchiveNotAllowed", "Only issued or cancelled reports can be archived.");
    public static readonly Error NotArchived = Error.Conflict("Report.NotArchived", "Archive the report before deleting it.");
    public static readonly Error ConfirmMismatch = Error.BadRequest("Report.ConfirmMismatch", "Type the report's reference exactly to confirm.");
    public static readonly Error PasswordIncorrect = Error.BadRequest("Report.PasswordIncorrect", "The password is not correct.");

    public static Error SectionConflict(string? theirBody, string? updatedBy, uint version) =>
        Error.Conflict("Report.SectionConflict", "Someone else saved this section. Compare and choose which text to keep.")
            with { Metadata = new Dictionary<string, object?> { ["body"] = theirBody, ["updatedBy"] = updatedBy, ["version"] = version } };

    public static Error RequiredSectionsEmpty(IReadOnlyList<string> sections) =>
        Error.BadRequest("Report.RequiredSectionEmpty", "Fill in the required sections first.")
            with { Metadata = new Dictionary<string, object?> { ["sections"] = sections } };

    public static Error DeleteTooEarly(DateOnly availableFrom) =>
        Error.Conflict("Report.DeleteTooEarly", $"This report can be deleted from {availableFrom:yyyy-MM-dd}.")
            with { Metadata = new Dictionary<string, object?> { ["availableFrom"] = availableFrom.ToString("yyyy-MM-dd") } };

    public static Error DeleteBlocked(IReadOnlyList<string> reasons) =>
        Error.Conflict("Report.DeleteBlocked", "Something linked to this report prevents deleting it.")
            with { Metadata = new Dictionary<string, object?> { ["reasons"] = reasons } };

    /// <summary>RP14 (F06 T4): people on a report of a restricted item must be on the item.</summary>
    public static Error PersonNotOnItem(IReadOnlyList<Guid> people, bool canAdd) =>
        Error.BadRequest("Report.PersonNotOnItem", canAdd
                ? "Some people are not on this restricted work item. Confirm to add them as members."
                : "Some people are not on this restricted work item, and you can't add them. Ask the item's owner.")
            with { Metadata = new Dictionary<string, object?> { ["people"] = people, ["canAdd"] = canAdd } };
}

/// <summary>Report template errors.</summary>
public static class ReportTemplateErrors
{
    public static readonly Error NotFound = Error.NotFound("ReportTemplate.NotFound", "This template doesn't exist.");
    public static readonly Error Concurrency = Error.Conflict("ReportTemplate.Concurrency", "Someone else changed this template. Reload and try again.");
    public static readonly Error NameTaken = Error.Conflict("ReportTemplate.NameTaken", "An active template already has this name.");
    public static readonly Error NameInvalid = Error.BadRequest("ReportTemplate.NameInvalid", "The name must be 3 to 100 characters in each language.");
    public static readonly Error TypeInvalid = Error.BadRequest("ReportTemplate.TypeInvalid", "Choose an active report type.");
    public static readonly Error SectionsInvalid = Error.BadRequest("ReportTemplate.SectionsInvalid",
        $"Give 1 to {ReportLimits.MaxSections} sections with unique keys (a–z, 0–9, _), titles in both languages, and at most one recommendations section.");
    public static readonly Error StepsInvalid = Error.BadRequest("ReportTemplate.StepsInvalid",
        $"Give at most {ReportLimits.MaxSteps} approval steps, each with names in both languages and either a role or an active user.");
    public static readonly Error AttachmentsInvalid = Error.BadRequest("ReportTemplate.AttachmentsInvalid",
        $"List at most {ReportLimits.MaxRequiredAttachments} required attachments of 1 to {ReportLimits.RequiredAttachmentNameMax} characters.");
}
