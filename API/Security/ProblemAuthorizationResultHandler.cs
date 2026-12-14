using Domain.Errors;
using Infrastructure.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace API.Security;

/// <summary>Turns a 403 into ProblemDetails with a code: <c>Auth.PasswordChangeRequired</c> or <c>Permission.Missing</c>.</summary>
internal sealed class ProblemAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(
        RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden && context.User.Identity?.IsAuthenticated == true)
        {
            var passwordPending = authorizeResult.AuthorizationFailure?.FailedRequirements
                .OfType<PasswordChangeRequiredRequirement>().Any() == true;
            var error = passwordPending ? AuthErrors.PasswordChangeRequired : PermissionErrors.MissingPermission;
            await Result.Failure(error).ToProblem().ExecuteAsync(context);
            return;
        }

        await _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
