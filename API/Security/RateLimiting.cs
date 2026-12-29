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
    public int NotificationReadsPerUserPerMinute { get; init; } = 120; // feature 04, 05-api §8
    public int NotificationWritesPerUserPerMinute { get; init; } = 60;
    public int EmailResendsPerUserPerMinute { get; init; } = 10;
    public int WorkItemWritesPerUserPerMinute { get; init; } = 30;        // feature 05, 05-api §1 (comments, updates, other writes)
    public int AttachmentUploadsPerUserPer10Minutes { get; init; } = 30;  // feature 05, 09 F15
    public int AttachmentDownloadsPerUserPerMinute { get; init; } = 60;   // feature 05, 09 F15
    public int WorkItemDeletesPerUserPerHour { get; init; } = 10;         // feature 05, 11 §5
    public int TaskWritesPerUserPerMinute { get; init; } = 60;            // feature 06: board drags, checklist ticks
    public int RoutingWritesPerUserPerMinute { get; init; } = 60;         // feature 07, 05-api §4 (a send counts once)
    public int KpiWritesPerUserPerMinute { get; init; } = 30;             // feature 08, 05-api: evaluation, excuses, time, settings
    public int KpiExportsPerUserPerMinute { get; init; } = 10;            // feature 08 X6 (only ?format=xlsx counts)
    public int ReportWritesPerUserPerMinute { get; init; } = 60;          // feature 09: section saves, approval, comments
    public int CorrespondenceWritesPerUserPerMinute { get; init; } = 60;  // feature 10: every write on a letter
    public int DocumentWritesPerUserPerMinute { get; init; } = 60;        // feature 11: every write on a document except its files
}

public static class RateLimitPolicies
{
    public const string Login = "auth-login";
    public const string Refresh = "auth-refresh";
    public const string PhotoUpload = "photo-upload";
    public const string AuditExport = "audit-export";
    public const string NotificationRead = "notification-read";
    public const string NotificationWrite = "notification-write";
    public const string EmailResend = "email-resend";
    public const string WorkItemWrite = "work-item-write";
    public const string AttachmentUpload = "attachment-upload";
    public const string AttachmentDownload = "attachment-download";
    public const string WorkItemDelete = "work-item-delete";
    public const string TaskWrite = "task-write";
    public const string RoutingWrite = "routing-write";
    public const string KpiWrite = "kpi-write";
    public const string KpiExport = "kpi-export";
    public const string ReportWrite = "report-write";
    public const string CorrespondenceWrite = "correspondence-write";
    public const string DocumentWrite = "document-write";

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
            options.AddPolicy(NotificationRead, http => PerUser(http, "notif-read", limits.NotificationReadsPerUserPerMinute));
            options.AddPolicy(NotificationWrite, http => PerUser(http, "notif-write", limits.NotificationWritesPerUserPerMinute));
            options.AddPolicy(EmailResend, http => PerUser(http, "email-resend", limits.EmailResendsPerUserPerMinute));
            options.AddPolicy(WorkItemWrite, http => PerUser(http, "wi-write", limits.WorkItemWritesPerUserPerMinute));
            options.AddPolicy(AttachmentUpload, http => PerUser(http, "att-upload", limits.AttachmentUploadsPerUserPer10Minutes, 10));
            options.AddPolicy(AttachmentDownload, http => PerUser(http, "att-download", limits.AttachmentDownloadsPerUserPerMinute));
            options.AddPolicy(WorkItemDelete, http => PerUser(http, "wi-delete", limits.WorkItemDeletesPerUserPerHour, 60));
            options.AddPolicy(TaskWrite, http => PerUser(http, "task-write", limits.TaskWritesPerUserPerMinute));
            options.AddPolicy(RoutingWrite, http => PerUser(http, "routing-write", limits.RoutingWritesPerUserPerMinute));
            options.AddPolicy(KpiWrite, http => PerUser(http, "kpi-write", limits.KpiWritesPerUserPerMinute));
            options.AddPolicy(ReportWrite, http => PerUser(http, "report-write", limits.ReportWritesPerUserPerMinute));
            options.AddPolicy(CorrespondenceWrite, http => PerUser(http, "correspondence-write", limits.CorrespondenceWritesPerUserPerMinute));
            options.AddPolicy(DocumentWrite, http => PerUser(http, "document-write", limits.DocumentWritesPerUserPerMinute));
            // Same KPI endpoints serve JSON and Excel (X6): only the Excel requests are limited.
            options.AddPolicy(KpiExport, http => string.Equals(http.Request.Query["format"], "xlsx", StringComparison.OrdinalIgnoreCase)
                ? PerUser(http, "kpi-export", limits.KpiExportsPerUserPerMinute)
                : RateLimitPartition.GetNoLimiter("kpi-read"));
        });
        return services;
    }

    private static RateLimitPartition<string> PerUser(HttpContext http, string prefix, int permits, int windowMinutes = 1) =>
        RateLimitPartition.GetFixedWindowLimiter(
            prefix + ":" + (http.User.FindFirst("sub")?.Value ?? http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits,
                Window = TimeSpan.FromMinutes(windowMinutes),
                QueueLimit = 0,
            });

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
