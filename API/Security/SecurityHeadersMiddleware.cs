using Microsoft.Extensions.Options;

namespace API.Security;

/// <summary>
/// R14, R15, R18: security headers on every response, <c>no-store</c> on auth responses, and
/// plain HTTP refused (not redirected) on <c>/api/auth/*</c>.
/// </summary>
internal sealed class SecurityHeadersMiddleware(RequestDelegate next, IOptions<SecurityOptions> options)
{
    private static readonly PathString AuthPath = new("/api/auth");

    /// <summary>Set by an endpoint whose answer may be shown in a same-origin frame (inline attachment preview, 09 §6).</summary>
    public const string AllowSameOriginFrame = "lawms.frame-same-origin";

    public async Task InvokeAsync(HttpContext context)
    {
        var isAuth = context.Request.Path.StartsWithSegments(AuthPath, StringComparison.OrdinalIgnoreCase);

        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = context.Items.ContainsKey(AllowSameOriginFrame) ? "SAMEORIGIN" : "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            if (isAuth)
            {
                headers.CacheControl = "no-store";
                headers.Pragma = "no-cache";
            }
            return Task.CompletedTask;
        });

        if (isAuth && options.Value.RequireHttps && !context.Request.IsHttps)
        {
            await Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "HTTPS is required.",
                extensions: new Dictionary<string, object?> { ["code"] = "Auth.HttpsRequired" }).ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}
