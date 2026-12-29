using System.Data.Common;
using Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace LAWMS.IntegrationTests.Infrastructure;

/// <summary>
/// Hosts the API against a real PostgreSQL. Uses LAWMS_TEST_CONNECTION when set (e.g. a local
/// server), otherwise starts a Testcontainers PostgreSQL. A fresh database is created per run.
/// </summary>
public class LawmsApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string FrontendOrigin = "https://lawms.test";

    private PostgreSqlContainer? _container;
    public string ConnectionString { get; private set; } = string.Empty;
    public LogCollector Logs { get; } = new();
    public CapturingEmailSender Emails { get; } = new();

    public async ValueTask InitializeAsync()
    {
        var external = Environment.GetEnvironmentVariable("LAWMS_TEST_CONNECTION");
        string serverConnection;
        if (!string.IsNullOrWhiteSpace(external))
        {
            serverConnection = external;
        }
        else
        {
            _container = new PostgreSqlBuilder("postgres:17-alpine").Build();
            await _container.StartAsync();
            serverConnection = _container.GetConnectionString();
        }

        var dbName = "lawms_test_" + Guid.NewGuid().ToString("N")[..12];
        await using (var conn = new NpgsqlConnection(serverConnection))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE {dbName}", conn);
            await cmd.ExecuteNonQueryAsync();
        }

        ConnectionString = new NpgsqlConnectionStringBuilder(serverConnection) { Database = dbName }.ConnectionString;

        // Building the host applies migrations (no seeding).
        _ = Services;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        foreach (var (key, value) in TestSettings(ConnectionString))
            builder.UseSetting(key, value);

        builder.ConfigureServices(services =>
        {
            services.AddSingleton<Serilog.Core.ILogEventSink>(Logs);
            services.RemoveAll<Application.Abstractions.Email.IEmailSender>();
            services.AddSingleton<Application.Abstractions.Email.IEmailSender>(Emails);
            services.RemoveAll<Application.Abstractions.Files.IVirusScanner>();
            services.AddSingleton<Application.Abstractions.Files.IVirusScanner>(Scanner);
            // Registered last, so it is asked after every real guard: what happens here is too late for them (feature 11, 07 §1).
            foreach (var kind in new[] { "work_item", "task", "report" })
                services.AddSingleton<Application.Interfaces.IDeleteGuard>(new LateGuard(kind, () => AfterDeleteGuards));
            services.ConfigureDbContext<ApplicationDbContext>(o => o.AddInterceptors(new LostCommitAnswer(this)));
            ConfigureTestServices(services);
        });
    }

    /// <summary>Test-only: runs between the delete guards of a record and its delete transaction. Reset it to null afterwards.</summary>
    public Func<Guid, Task>? AfterDeleteGuards { get; set; }

    private sealed class LateGuard(string kind, Func<Func<Guid, Task>?> action) : Application.Interfaces.IDeleteGuard
    {
        public string RecordKind => kind;

        public async Task<IReadOnlyList<string>> BlockersAsync(Guid recordId, CancellationToken ct = default)
        {
            if (action() is { } run) await run(recordId);
            return [];
        }
    }

    /// <summary>Test-only: the connection "drops" right after PostgreSQL committed a new document version. Reset it to false afterwards.</summary>
    public volatile bool LoseVersionCommitAnswer;

    /// <summary>Whether the last commit of a new document version could be cancelled by the request.</summary>
    public volatile bool VersionCommitCanBeCancelled;

    private sealed class LostCommitAnswer(LawmsApiFactory factory) : DbTransactionInterceptor
    {
        private static bool SavesVersion(TransactionEventData data) => data.Context?.ChangeTracker.Entries<Domain.Entities.DocumentVersion>().Any() == true;

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            if (SavesVersion(eventData)) factory.VersionCommitCanBeCancelled = cancellationToken.CanBeCanceled;
            return ValueTask.FromResult(result);
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
            factory.LoseVersionCommitAnswer && SavesVersion(eventData) ? throw new NpgsqlException("The connection was lost.") : Task.CompletedTask;
    }

    /// <summary>Extra test-only services (the performance tests add a query-plan recorder).</summary>
    protected virtual void ConfigureTestServices(IServiceCollection services)
    {
    }

    public static IEnumerable<(string Key, string Value)> TestSettings(string connectionString) =>
    [
        ("ConnectionStrings:DefaultConnection", connectionString),
        ("Cors:AllowedOrigins:0", FrontendOrigin),
        ("JwtSettings:Key", JwtKey),
        ("RefreshTokens:HashKey", "test-refresh-pepper-0123456789-abcdefghijklmnop"),
        ("Security:RequireHttps", "false"),
        ("Email:Provider", "LogOnly"),
        ("Frontend:ResetPasswordUrl", FrontendOrigin + "/reset-password"),
        ("RateLimits:LoginPerIpPerMinute", "10000"),
        ("RateLimits:RefreshPerIpPerMinute", "10000"),
        ("RateLimits:WorkItemWritesPerUserPerMinute", "10000"),
        ("RateLimits:TaskWritesPerUserPerMinute", "10000"),
        ("RateLimits:RoutingWritesPerUserPerMinute", "10000"),
        ("RateLimits:KpiWritesPerUserPerMinute", "10000"),
        ("RateLimits:ReportWritesPerUserPerMinute", "10000"),
        ("RateLimits:CorrespondenceWritesPerUserPerMinute", "10000"),
        ("RateLimits:DocumentWritesPerUserPerMinute", "10000"),
        ("RateLimits:KpiExportsPerUserPerMinute", "10000"),
        ("RateLimits:WorkItemDeletesPerUserPerHour", "10000"),
        // Tests build their own roles; DefaultRoleSeederTests cover the startup seed.
        ("Database:SeedDefaultRoles", "false"),
        ("Audit:MaintenanceEnabled", "false"),   // tests call the purge / cleanup directly
        ("Notifications:DispatcherPollMs", "200"),
        ("Notifications:ReminderIntervalMinutes", "1440"),   // tests run the reminder job directly
        // All test classes share one app and the send cap is per process: 60/min starved later classes (CI, routing emails).
        ("Notifications:Email:MaxPerMinute", "100000"),
        ("Storage:PhotosPath", PhotosPath),
        ("Storage:AttachmentsPath", AttachmentsPath),
        ("Storage:AttachmentsMinFreeGb", "0"),
        ("Storage:AttachmentsMinFreePercent", "0"),
        ("Antivirus:Mode", "Required"),           // tests swap in FakeVirusScanner
        ("Attachments:MaintenanceEnabled", "false"),
        ("Tasks:JobEnabled", "false"),   // tests call ITaskJobRunner directly
        ("Routing:JobEnabled", "false"), // tests call IRoutingJobRunner directly
        ("Kpi:BackfillEnabled", "false"), // tests call IKpiBackfill directly
        ("Kpi:JobsEnabled", "false"),     // tests call IKpiJobRunner directly
        ("Report:JobEnabled", "false"),   // tests call IReportJobRunner directly
        ("Correspondence:JobEnabled", "false"), // tests call ICorrespondenceJobRunner directly
        ("Kpi:CacheEnabled", "false"),    // tests read their own writes at once (A8 cache: 60 s / 5 min)
    ];

    /// <summary>Attachment files of this test run (feature 05); a fresh temp folder per run.</summary>
    public static readonly string AttachmentsPath =
        Path.Combine(Path.GetTempPath(), "lawms-test-attachments-" + Guid.NewGuid().ToString("N")[..12]);

    /// <summary>The scanner the API uses in tests: clean unless the file holds the EICAR marker or <see cref="FakeVirusScanner.Down"/> is set.</summary>
    public FakeVirusScanner Scanner { get; } = new();

    /// <summary>Picture files of this test run (feature 02 revision 1); a fresh temp folder per run.</summary>
    public static readonly string PhotosPath =
        Path.Combine(Path.GetTempPath(), "lawms-test-photos-" + Guid.NewGuid().ToString("N")[..12]);

    /// <summary>Test-only signing key (≥ 256 bit). Real keys come from secrets.</summary>
    public const string JwtKey = "test-jwt-signing-key-0123456789-abcdefghijklmnop";

    /// <summary>A client that does not store cookies: tests send the refresh cookie explicitly.</summary>
    public HttpClient CreateApiClient() =>
        CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });

    public TestDataBuilder Data => new(Services);

    /// <summary>Runs the attachment purge job once (the hosted job is off in tests).</summary>
    public async Task<int> RunAttachmentPurgeAsync()
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<global::Infrastructure.WorkItems.AttachmentMaintenance>().PurgeRemovedAsync(CancellationToken.None);
    }

    /// <summary>Runs the orphan file cleanup once (the hosted job is off in tests).</summary>
    public async Task<int> RunAttachmentOrphanCleanupAsync()
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<global::Infrastructure.WorkItems.AttachmentMaintenance>().DeleteOrphansAsync(CancellationToken.None);
    }

    public async Task ResetDatabaseAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        // TRUNCATE locks many tables one by one while the notification dispatcher (polling every 200 ms) may hold one of
        // them and wait for another: PostgreSQL then aborts one side with a deadlock (CI 2026-12-15). Reset is idempotent,
        // so it simply runs again.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await TruncateAsync(db);
                break;
            }
            catch (Npgsql.PostgresException e) when (e.SqlState == Npgsql.PostgresErrorCodes.DeadlockDetected && attempt < 5)
            {
                await Task.Delay(100 * attempt);
            }
        }
        Services.GetRequiredService<global::Infrastructure.Services.AuditSettingsCache>().Invalidate();
        Services.GetRequiredService<global::Infrastructure.Notifications.NotificationSettingsCache>().Invalidate();
        Services.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>().Remove("reports:settings");
    }

    private static async Task TruncateAsync(ApplicationDbContext db)
    {
        await db.Database.ExecuteSqlRawAsync("""
            TRUNCATE lawms.refresh_tokens, lawms.user_sessions, lawms.user_permission_overrides,
                     lawms.user_roles, lawms.role_claims, lawms.user_claims, lawms.user_logins,
                     lawms.user_tokens, lawms.audit_logs, lawms.users, lawms.roles,
                     lawms.job_titles, lawms.job_title_roles, lawms.user_availability, lawms.lookup_items,
                     lawms.audit_event_settings, lawms.audit_event_recipients, lawms.audit_retention,
                     lawms.audit_supervisions, lawms.notification_events, lawms.notifications,
                     lawms.email_deliveries, lawms.notification_type_settings, lawms.user_notification_preferences,
                     lawms.user_notification_settings, lawms.pending_actions, lawms.action_reminder_policies,
                     lawms.working_time_settings, lawms.non_working_days,
                     lawms.document_activities, lawms.document_people, lawms.document_versions, lawms.documents, lawms.document_counters,
                     lawms.work_items, lawms.work_item_people, lawms.work_item_activities, lawms.work_item_updates,
                     lawms.work_item_update_requests, lawms.work_item_comments, lawms.work_item_closure_requests,
                     lawms.work_item_settings, lawms.work_item_attachments, lawms.work_item_counters,
                     lawms.deleted_records CASCADE;
            INSERT INTO lawms.work_item_settings (id) VALUES (1);
            INSERT INTO lawms.inbox_settings (id) VALUES (1) ON CONFLICT (id) DO NOTHING;
            TRUNCATE lawms.report_counters, lawms.report_settings;
            INSERT INTO lawms.report_settings (id) VALUES (1) ON CONFLICT (id) DO NOTHING;
            TRUNCATE lawms.kpi_settings, lawms.kpi_targets;
            INSERT INTO lawms.kpi_settings (id, capacity_points, weight_simple, weight_moderate, weight_complex, light_below_percent,
                high_above_percent, due_soon_days, min_records, good_rate_percent, warn_rate_percent, default_period, evaluation_edit_days,
                overdue_alert_count, digest_enabled, backfilled_at_utc)
            VALUES (1, 20, 1, 2, 3, 60, 100, 7, 5, 85, 70, 'last_90', 7, 5, true, now());
            """);
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (_container is not null)
            await _container.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<LawmsApiFactory>
{
    public const string Name = "api";
}
