using System.Net;
using Application.Abstractions.Notifications;
using Application.DTOs.Admin;
using Application.DTOs.Notifications;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Notifications;

/// <summary>Feature 04 phase 2–5 gates (07-implementation-plan §1): outbox atomicity, concurrency, retries, migration.</summary>
[Collection(ApiCollection.Name)]
public sealed class NotificationPipelineTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    private async Task<string> AdminTokenAsync()
    {
        var admin = await _data.CreateUserWithPermissionsAsync(P.Users.Read, P.Users.ResetPassword, P.Users.SetActive);
        return (await _client.LoginAsync(admin.Email!)).AccessToken;
    }

    private static NotificationRequest Personal(Guid userId, string key) =>
        new(NotificationTypes.AvailabilityChangedByOther, RecipientSpec.User(userId), null,
            new NotificationSubject("user", userId.ToString()), new Dictionary<string, string> { ["isAvailable"] = "true" }, key);

    private async Task WaitAsync(Func<ApplicationDbContext, Task<bool>> done, int timeoutMs = 8000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!await _data.QueryAsync(done) && DateTime.UtcNow < until)
            await Task.Delay(50);
    }

    [Fact]
    public async Task An_event_exists_only_when_the_business_change_commits()
    {
        var user = await _data.CreateUserAsync();
        var key = "rollback:" + Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync();
            scope.ServiceProvider.GetRequiredService<INotificationPublisher>().Publish(Personal(user.Id, key));
            await db.SaveChangesAsync();
            await tx.RollbackAsync();
        }
        (await _data.QueryAsync(db => db.NotificationEvents.AnyAsync(e => e.DedupeKey == key))).Should().BeFalse();
    }

    [Fact]
    public async Task Parallel_dispatchers_deliver_each_event_once()
    {
        var user = await _data.CreateUserAsync();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var publisher = scope.ServiceProvider.GetRequiredService<INotificationPublisher>();
            for (var i = 0; i < 10; i++)
                publisher.Publish(Personal(user.Id, $"parallel:{Guid.NewGuid()}"));
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().SaveChangesAsync();
        }

        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var scope = factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<NotificationDispatchProcessor>().RunOnceAsync(CancellationToken.None);
        }));
        await WaitAsync(db => db.NotificationEvents.AllAsync(e => e.ProcessedAtUtc != null));
        (await _data.QueryAsync(db => db.Notifications.CountAsync(n => n.RecipientUserId == user.Id))).Should().Be(10);
    }

    [Fact]
    public async Task Inactive_recipients_get_nothing_and_the_throttle_window_merges_repeats()
    {
        var inactive = await _data.CreateUserAsync(isActive: false);
        var active = await _data.CreateUserAsync();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var publisher = scope.ServiceProvider.GetRequiredService<INotificationPublisher>();
            publisher.Publish(Personal(inactive.Id, "inactive"));
            // roles_changed has a 10-minute throttle: the same key twice gives one notification.
            for (var i = 0; i < 2; i++)
                publisher.Publish(new NotificationRequest(NotificationTypes.RolesChanged, RecipientSpec.User(active.Id), null,
                    new NotificationSubject("user", active.Id.ToString()), null, "roles:same"));
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().SaveChangesAsync();
        }
        await WaitAsync(db => db.NotificationEvents.AllAsync(e => e.ProcessedAtUtc != null));
        (await _data.QueryAsync(db => db.Notifications.CountAsync(n => n.RecipientUserId == inactive.Id))).Should().Be(0);
        (await _data.QueryAsync(db => db.Notifications.CountAsync(n => n.RecipientUserId == active.Id))).Should().Be(1);
    }

    [Fact]
    public async Task Mandatory_email_ignores_the_pause_and_smtp_failures_retry_then_fail()
    {
        var adminToken = await AdminTokenAsync();
        var user = await _data.CreateUserAsync();
        var userToken = (await _client.LoginAsync(user.Email!)).AccessToken;
        (await _client.SendAsBearerAsync(HttpMethod.Put, "/api/notifications/preferences/email-pause", userToken, new EmailPauseRequest(true)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        factory.Emails.FailingAddresses[user.Email!] = true;
        try
        {
            await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{user.Id}/reset-password", adminToken, new AdminResetPasswordRequest(null));
            await WaitAsync(db => db.EmailDeliveries.AnyAsync(d => d.RecipientUserId == user.Id && d.Status == EmailDelivery.Retrying));
            var retrying = await _data.QueryAsync(db => db.EmailDeliveries.AsNoTracking().SingleAsync(d => d.RecipientUserId == user.Id));
            retrying.Status.Should().Be(EmailDelivery.Retrying);
            retrying.Attempts.Should().Be(1);
            retrying.LastError.Should().Contain("451");
            retrying.NextAttemptAtUtc.Should().BeAfter(DateTime.UtcNow.AddSeconds(30));

            // Fast-forward to the last attempt.
            await _data.ExecuteAsync(db => db.EmailDeliveries.Where(d => d.Id == retrying.Id).ExecuteUpdateAsync(s => s
                .SetProperty(d => d.Attempts, (short)4).SetProperty(d => d.NextAttemptAtUtc, DateTime.UtcNow.AddMinutes(-1))));
            await using (var scope = factory.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<EmailDeliveryProcessor>().RunOnceAsync(CancellationToken.None);
            await WaitAsync(db => db.EmailDeliveries.AnyAsync(d => d.Id == retrying.Id && d.Status == EmailDelivery.Failed));
            (await _data.QueryAsync(db => db.EmailDeliveries.SingleAsync(d => d.Id == retrying.Id))).Status.Should().Be(EmailDelivery.Failed);
        }
        finally
        {
            factory.Emails.FailingAddresses.TryRemove(user.Email!, out _);
        }

        // With the server back, the mail goes out (pause does not stop a mandatory type).
        await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{user.Id}/reset-password", adminToken, new AdminResetPasswordRequest(null));
        (await factory.Emails.WaitForAsync(user.Email!)).Should().ContainSingle();
    }

    [Fact]
    public async Task A_queued_email_goes_to_the_current_address_after_an_email_change()
    {
        var user = await _data.CreateUserAsync();
        var old = "old." + Guid.NewGuid().ToString("N")[..8] + "@example.test";
        var delivery = EmailDelivery.Create(user.Id, null, NotificationTypes.RolesChanged, old, "en", "Test subject", "<p>x</p>", null,
            DateTime.UtcNow.AddMinutes(-1));
        await _data.ExecuteAsync(async db => { db.EmailDeliveries.Add(delivery); await db.SaveChangesAsync(); });

        await using (var scope = factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<EmailDeliveryProcessor>().RunOnceAsync(CancellationToken.None);

        (await factory.Emails.WaitForAsync(user.Email!)).Should().ContainSingle(m => m.Subject == "Test subject");
        factory.Emails.To(old).Should().BeEmpty();
        (await _data.QueryAsync(db => db.EmailDeliveries.AsNoTracking().SingleAsync(d => d.Id == delivery.Id))).ToAddress.Should().Be(user.Email);
    }

    [Fact]
    public async Task Deactivating_a_user_closes_their_live_connection()
    {
        var adminToken = await AdminTokenAsync();
        var user = await _data.CreateUserAsync();
        var token = (await _client.LoginAsync(user.Email!)).AccessToken;
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, NotificationsHub.Route), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                o.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        await hub.StartAsync(TestContext.Current.CancellationToken);

        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{user.Id}/deactivate", adminToken)).StatusCode
            .Should().Be(HttpStatusCode.NoContent);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
        hub.State.Should().Be(HubConnectionState.Disconnected);
    }

    [Fact]
    public async Task Migration_copies_feature_03_alert_history_and_rolls_back()
    {
        var name = "lawms_mig_" + Guid.NewGuid().ToString("N")[..10];
        var server = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = "postgres" }.ConnectionString;
        var connection = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = name }.ConnectionString;
        await using (var admin = new NpgsqlConnection(server))
        {
            await admin.OpenAsync();
            await new NpgsqlCommand($"CREATE DATABASE {name}", admin).ExecuteNonQueryAsync();
        }
        try
        {
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(connection, o => o.MigrationsHistoryTable("__ef_migrations_history", ApplicationDbContext.Schema)).Options;
            await using var db = new ApplicationDbContext(options);
            var migrator = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
            var previous = db.Database.GetMigrations().Single(m => m.EndsWith("_MovePhotosToFiles", StringComparison.Ordinal));
            await migrator.MigrateAsync(previous);

            var userId = Guid.NewGuid();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO lawms.users (id, user_name, normalized_user_name, email, normalized_email, email_confirmed, phone_number_confirmed,
                    two_factor_enabled, lockout_enabled, access_failed_count, first_name_en, last_name_en, first_name_ar, last_name_ar,
                    preferred_language, is_active, must_change_password, created_at_utc, security_stamp, concurrency_stamp)
                VALUES ({userId}, 'old@lawms.test', 'OLD@LAWMS.TEST', 'old@lawms.test', 'OLD@LAWMS.TEST', true, false, false, true, 0,
                    'Test', 'User', 'مستخدم', 'اختبار', 'ar', true, false, now(), 'x', 'y');
                INSERT INTO lawms.audit_alerts (id, audit_log_id, recipient_user_id, status, attempts, created_at_utc, sent_at_utc)
                VALUES (gen_random_uuid(), gen_random_uuid(), {userId}, 'sent', 1, now(), now()),
                       (gen_random_uuid(), gen_random_uuid(), {userId}, 'failed', 3, now(), null);
                """);

            await migrator.MigrateAsync();
            var rows = await db.EmailDeliveries.AsNoTracking().Where(d => d.RecipientUserId == userId).ToListAsync();
            rows.Select(r => r.Status).Should().BeEquivalentTo([EmailDelivery.Sent, EmailDelivery.Failed]);
            rows.Should().OnlyContain(r => r.Type == NotificationTypes.AuditAlert && r.Language == "ar" && r.ToAddress == "old@lawms.test");

            await migrator.MigrateAsync(previous);   // Down works
            await migrator.MigrateAsync();
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlConnection(server);
            await admin.OpenAsync();
            await new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", admin).ExecuteNonQueryAsync();
        }
    }
}
