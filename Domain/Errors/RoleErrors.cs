namespace Domain.Errors;

public static class RoleErrors
{
    public static readonly Error NotFound = Error.NotFound("Role.NotFound", "The role was not found.");
    public static readonly Error NameTaken = Error.Conflict("Role.NameTaken", "Another role already uses this key.");
    public static readonly Error SystemRoleProtected =
        Error.Conflict("Role.SystemRoleProtected", "System roles cannot be deleted or renamed.");
    public static readonly Error UsedByJobTitle =
        Error.Conflict("Role.UsedByJobTitle", "A role that a job title gives cannot be deleted.");
    public static readonly Error HasMembers = Error.Conflict("Role.HasMembers", "A role that has users cannot be deleted.");
}
