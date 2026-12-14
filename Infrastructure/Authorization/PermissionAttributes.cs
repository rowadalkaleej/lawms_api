using Microsoft.AspNetCore.Authorization;

namespace Infrastructure.Authorization;

/// <summary>Endpoint gate: the caller must hold this permission. Several on one endpoint = AND.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = true)]
public sealed class HasPermissionAttribute(string permission)
    : Attribute, IAuthorizationRequirement, IAuthorizationRequirementData
{
    public string Permission { get; } = permission;

    public IEnumerable<IAuthorizationRequirement> GetRequirements()
    {
        yield return this;
    }
}

/// <summary>Endpoint gate: the caller must hold at least one of these permissions (OR).</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = true)]
public sealed class HasAnyPermissionAttribute(params string[] permissions)
    : Attribute, IAuthorizationRequirement, IAuthorizationRequirementData
{
    public IReadOnlyList<string> Permissions { get; } = permissions;

    public IEnumerable<IAuthorizationRequirement> GetRequirements()
    {
        yield return this;
    }
}

/// <summary>
/// Marks a signed-in endpoint that acts only on the caller's own data (e.g. <c>/api/auth/me</c>) and so
/// needs no permission. Lets the startup check tell it apart from a forgotten gate.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class SelfScopedAttribute : Attribute;

/// <summary>Part of the default policy: blocks a token with <c>pwd_change=true</c> (03-design §3.5).</summary>
public sealed class PasswordChangeRequiredRequirement : IAuthorizationRequirement;

public static class AuthorizationPolicies
{
    /// <summary>Signed in, even while a password change is pending (change-password, GET me, logout).</summary>
    public const string AllowPendingPasswordChange = "AllowPendingPasswordChange";
}
