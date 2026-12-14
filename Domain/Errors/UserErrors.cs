namespace Domain.Errors;

public static class UserErrors
{
    public static readonly Error NotFound = Error.NotFound("User.NotFound", "The user was not found.");
    public static readonly Error EmailTaken = Error.Conflict("User.EmailTaken", "Another user already uses this email.");
    public static readonly Error CannotModifySelf =
        Error.Forbidden("User.CannotModifySelf", "You cannot change your own roles, permissions or status.");
    public static readonly Error LastAdministrator =
        Error.Conflict("User.LastAdministrator", "This change would leave nobody able to manage permissions.");
    public static readonly Error RoleFromJobTitle = Error.Conflict("User.RoleFromJobTitle",
        "This role comes from the user's job title. Change the job title or the title's roles instead.");
    public static readonly Error JobTitleRequired = Error.BadRequest("User.JobTitleRequired", "Job title is required.");
    public static readonly Error GenderRequired = Error.BadRequest("User.GenderRequired", "Gender is required.");
}
