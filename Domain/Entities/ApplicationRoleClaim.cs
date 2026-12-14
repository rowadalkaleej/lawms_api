using System.Globalization;

namespace Domain.Entities;

/// <summary>A permission granted to a role (claim type is always <c>permissions</c>).</summary>
public sealed class ApplicationRoleClaim : IdentityRoleClaim<Guid>
{
    public string Group { get; private set; } = string.Empty;
    public string DisplayName { get; private set; } = string.Empty;
    public string? Description { get; private set; }

    public static ApplicationRoleClaim ForPermission(Guid roleId, string permission)
    {
        var definition = PermissionCatalog.ByKey.TryGetValue(permission, out var d) ? d : null;
        var displayName = definition?.NameEn
            ?? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(permission.Replace('.', ' ').Replace('_', ' '));

        return new ApplicationRoleClaim
        {
            RoleId = roleId,
            ClaimType = Permissions.ClaimType,
            ClaimValue = permission,
            Group = definition?.Group ?? permission.Split('.')[0],
            DisplayName = displayName,
            Description = $"Allows the user to perform the '{displayName}' action.",
        };
    }
}
