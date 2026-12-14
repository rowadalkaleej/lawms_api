using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace Infrastructure.Authentication;

/// <summary>
/// Runs in <c>JwtBearerEvents.OnTokenValidated</c>: a token whose <c>sstamp</c> no longer matches the
/// user's current stamp (roles / permissions / password / status changed) is rejected with
/// <c>error_description="permissions_changed"</c> so the SPA refreshes once and retries.
/// </summary>
internal static class PermissionStampValidator
{
    public const string FailureMessage = "permissions_changed";

    public static async Task ValidateAsync(TokenValidatedContext context)
    {
        var principal = context.Principal;
        var sub = principal?.FindFirst("sub")?.Value;
        var stampClaim = principal?.FindFirst(CustomClaimTypes.SecurityStamp)?.Value;

        if (!Guid.TryParse(sub, out var userId) || string.IsNullOrEmpty(stampClaim))
        {
            context.Fail("invalid_claims");
            return;
        }

        var cache = context.HttpContext.RequestServices.GetRequiredService<IPermissionStampCache>();
        var current = await cache.GetAsync(userId, context.HttpContext.RequestAborted);

        if (current is null || !current.IsActive || !string.Equals(current.SecurityStamp, stampClaim, StringComparison.Ordinal))
            context.Fail(FailureMessage);
    }
}
