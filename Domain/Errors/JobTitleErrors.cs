namespace Domain.Errors;

public static class JobTitleErrors
{
    public static readonly Error NotFound = Error.NotFound("JobTitle.NotFound", "The job title was not found.");
    public static readonly Error CodeTaken = Error.Conflict("JobTitle.CodeTaken", "Another job title already uses this code.");
    public static readonly Error NameTaken = Error.Conflict("JobTitle.NameTaken", "Another job title already uses this name.");
    public static readonly Error Inactive = Error.Conflict("JobTitle.Inactive", "This job title is inactive and cannot be given to anyone.");
    public static readonly Error RoleInvalid = Error.BadRequest("JobTitle.RoleInvalid", "One or more roles do not exist or are inactive.");
    public static readonly Error OrderMismatch = Error.BadRequest("JobTitle.OrderMismatch", "The order must list every job title exactly once.");

    public static Error HasHolders(int count) =>
        Error.Conflict("JobTitle.HasHolders", $"{count} employee(s) hold this job title. Move them to another title first.")
            with { Metadata = new Dictionary<string, object?> { ["holderCount"] = count } };
}

public static class AvailabilityErrors
{
    public static readonly Error UserNotFound = Error.NotFound("Availability.UserNotFound", "The user was not found.");
    public static readonly Error UserInactive = Error.Conflict("Availability.UserInactive", "The user is deactivated.");
    public static readonly Error DateInvalid = Error.BadRequest("Availability.DateInvalid",
        "The return date must be after today and at most one year ahead.");
}

public static class LookupErrors
{
    public static readonly Error UnknownList = Error.NotFound("Lookup.UnknownList", "There is no such configuration list.");
    public static readonly Error NotFound = Error.NotFound("Lookup.NotFound", "The list value was not found.");
    public static readonly Error CodeTaken = Error.Conflict("Lookup.CodeTaken", "Another value in this list already uses this code.");
    public static readonly Error NameTaken = Error.Conflict("Lookup.NameTaken", "Another value in this list already uses this name.");
    public static readonly Error OrderMismatch = Error.BadRequest("Lookup.OrderMismatch", "The order must list every value of the list exactly once.");
}

public static class AuditErrors
{
    public static readonly Error UnknownEvent = Error.NotFound("Audit.UnknownEvent", "There is no such audit event.");
    public static readonly Error UnknownModule = Error.NotFound("Audit.UnknownModule", "There is no such audit module.");
    public static readonly Error EventLocked = Error.Conflict("Audit.EventLocked", "Security events are always recorded and cannot be turned off.");
    public static readonly Error TooManyRecipients = Error.BadRequest("Audit.TooManyRecipients", "An event can have at most 20 alert recipients.");
    public static readonly Error RecipientInvalid = Error.BadRequest("Audit.RecipientInvalid", "Recipients must be existing roles and active users.");
    public static readonly Error SupervisionInvalid = Error.BadRequest("Audit.SupervisionInvalid",
        "Supervisor and employees must be active users, nobody can supervise themselves, and at most 200 employees per supervisor.");
    public static readonly Error RangeTooLarge = Error.BadRequest("Audit.RangeTooLarge", "The date range can be at most 92 days.");
    public static readonly Error ExportTooLarge = Error.BadRequest("Audit.ExportTooLarge", "The export is limited to 50,000 rows; narrow the filter.");
    public static readonly Error NotFound = Error.NotFound("Audit.NotFound", "The audit entry was not found.");

    public static Error RetentionTooShort(int minimum) =>
        Error.BadRequest("Audit.RetentionTooShort", $"Retention for this module must be at least {minimum} days.");
}
