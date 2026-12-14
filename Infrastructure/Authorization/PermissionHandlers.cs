using Microsoft.AspNetCore.Authorization;

namespace Infrastructure.Authorization;

internal sealed class PermissionAuthorizationHandler : AuthorizationHandler<HasPermissionAttribute>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, HasPermissionAttribute requirement)
    {
        if (context.User.Identity is { IsAuthenticated: true }
            && context.User.HasClaim(Permissions.ClaimType, requirement.Permission))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

internal sealed class AnyPermissionAuthorizationHandler : AuthorizationHandler<HasAnyPermissionAttribute>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, HasAnyPermissionAttribute requirement)
    {
        if (context.User.Identity is { IsAuthenticated: true }
            && context.User.Claims.Any(c => c.Type == Permissions.ClaimType && requirement.Permissions.Contains(c.Value)))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

internal sealed class PasswordChangeRequiredHandler : AuthorizationHandler<PasswordChangeRequiredRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PasswordChangeRequiredRequirement requirement)
    {
        var pending = context.User.FindFirst(CustomClaimTypes.PasswordChangeRequired)?.Value;
        if (context.User.Identity is { IsAuthenticated: true } && !string.Equals(pending, "true", StringComparison.OrdinalIgnoreCase))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
