using Application.Interfaces;
using Domain.Enums;
using Domain.Errors;
using Microsoft.Extensions.Options;

namespace API.Security;

/// <summary>
/// R7: on cookie-authenticated endpoints the request must come from an allowed <c>Origin</c> (exact
/// match) <b>and</b> carry <c>X-LAWMS-CSRF: 1</c>. Missing either → 403 <c>Auth.CsrfRejected</c>.
/// </summary>
internal sealed class CsrfOriginFilter(IOptions<FrontendCorsOptions> cors, IAuditService audit) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.HttpContext.Request;
        var origin = request.Headers.Origin.ToString();
        var originAllowed = origin.Length > 0 && cors.Value.AllowedOrigins.Contains(origin, StringComparer.Ordinal);
        var headerPresent = request.Headers.TryGetValue(CsrfHeader.Name, out var value) && value == CsrfHeader.Value;

        if (originAllowed && headerPresent)
            return await next(context);

        await audit.LogAsync(AuditAction.CsrfRejected, AuditOutcome.Failure, "Request", null,
            $"Cookie endpoint called without a valid {(originAllowed ? "CSRF header" : "Origin")}.",
            failureReason: AuthErrors.CsrfRejected.Code, ct: context.HttpContext.RequestAborted);
        return Result.Failure(AuthErrors.CsrfRejected).ToProblem();
    }
}
