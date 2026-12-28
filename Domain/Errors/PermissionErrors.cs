namespace Domain.Errors;

public static class PermissionErrors
{
    public static Error Unknown(string permission) =>
        Error.BadRequest("Permission.Unknown", $"'{permission}' is not a known permission.");

    public static readonly Error Protected =
        Error.BadRequest("Permission.Protected", "This permission belongs to the department manager role. It can't be given to or taken from a role or a person.");

    public static readonly Error OverrideNotFound =
        Error.NotFound("Permission.OverrideNotFound", "The permission override was not found.");

    public static readonly Error MissingPermission =
        Error.Forbidden("Permission.Missing", "You do not have permission to perform this action.");
}
