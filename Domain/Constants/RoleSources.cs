namespace Domain.Constants;

/// <summary>Where a row in <c>user_roles</c> comes from (feature 03, 03-design §3.3).</summary>
public static class RoleSources
{
    /// <summary>Given by hand by an administrator.</summary>
    public const string Direct = "direct";

    /// <summary>Comes from the user's job title; follows the title.</summary>
    public const string JobTitle = "job_title";

    /// <summary>EF Core shadow property on <c>IdentityUserRole&lt;Guid&gt;</c>.</summary>
    public const string PropertyName = "Source";
}
