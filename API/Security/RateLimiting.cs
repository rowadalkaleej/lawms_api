using System.Globalization;
using System.Threading.RateLimiting;
using Domain.Errors;
using Microsoft.AspNetCore.RateLimiting;

namespace API.Security;

public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimits";
    public int LoginPerIpPerMinute { get; init; } = 20;      // R19
    public int RefreshPerIpPerMinute { get; init; } = 30;    // R19
    public int PhotoUploadsPerUserPerHour { get; init; } = 10; // feature 02, P7
    public int AuditExportsPerUserPer10Minutes { get; init; } = 5; // feature 03, 05-api §6
}

public static class RateLimitPolicies
{
    public const string Login = "auth-login";
    public const string Refresh = "auth-refresh";
    public const string PhotoUpload = "photo-upload";
    public const string AuditExport = "audit-export";

    /// <summary>Per-IP limits (R19). Per-account limits live in the auth service, which knows the account.</summary>
    public static IServiceCollection AddAuthRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        var limits = configuration.GetSection(RateLimitOptions.SectionName).Get<RateLimitOptions>() ?? new();

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, ct) =>
            {
                var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : TimeSpan.FromMinutes(1);
                var seconds = (int)Math.Ceiling(retryAfter.TotalSeconds);
                context.HttpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
                var error = AuthErrors.TooManyAttempts with { Metadata = new Dictionary<string, object?> { ["retryAfter"] = seconds } };
                await Result.Failure(error).ToProblem().ExecuteAsync(context.HttpContext);
            };

            options.AddPolicy(Login, http => PerIp(http, limits.LoginPerIpPerMinute));
            options.AddPolicy(Refresh, http => PerIp(http, limits.RefreshPerIpPerMinute));
            options.AddPolicy(PhotoUpload, http => RateLimitPartition.GetFixedWindowLimiter(
                "photo:" + (http.User.FindFirst("sub")?.Value ?? http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = limits.PhotoUploadsPerUserPerHour,
                    Window = TimeSpan.FromHours(1),
                    QueueLimit = 0,
                }));
            options.AddPolicy(AuditExport, http => RateLimitPartition.GetFixedWindowLimiter(
                "audit-export:" + (http.User.FindFirst("sub")?.Value ?? http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = limits.AuditExportsPerUserPer10Minutes,
                    Window = TimeSpan.FromMinutes(10),
                    QueueLimit = 0,
                }));
        });
        return services;
    }

    private static RateLimitPartition<string> PerIp(HttpContext http, int permitsPerMinute) =>
        RateLimitPartition.GetFixedWindowLimiter(
            http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitsPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
}
