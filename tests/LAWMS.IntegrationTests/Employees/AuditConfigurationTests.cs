using System.Net;
using System.Net.Http.Json;
using Application.Abstractions.Pagination;
using Application.DTOs.Employees;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Services;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Employees;

/// <summary>Feature 03 phase 5 gate: audit settings, alerts, supervisors, log, export and purge (05-api §5).</summary>
[Collection(ApiCollection.Name)]
public sealed class AuditConfigurationTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = CreateClient(factory);
    private readonly TestDataBuilder _data = factory.Data;

    private static HttpClient CreateClient(LawmsApiFactory factory)
    {
        var client = factory.CreateApiClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("lawms-tests/1.0");
        return client;
    }

    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Riyadh")).DateTime);

    private static string Range => $"from={DateTime.UtcNow.AddDays(-1):O}&to={DateTime.UtcNow.AddDays(1):O}";

    private async Task<string> TokenFor(ApplicationUser user) => (await _client.LoginAsync(user.Email!)).AccessToken;

    private async Task<(ApplicationUser User, string Token)> AuditAdminAsync()
    {
        var user = await _data.CreateUserWithPermissionsAsync(P.Audit.Read, P.Audit.ViewOwn, P.Audit.Configure, P.Audit.Export, P.Users.Read);
        return (user, await TokenFor(user));
    }

    private async Task<T> GetAsync<T>(string url, string token)
    {
        var response = await _client.SendAsBearerAsync(HttpMethod.Get, url, token);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>(AuthApi.Json))!;
    }

    private Task<HttpResponseMessage> MarkAwayAsync(string token) =>
        _client.SendAsBearerAsync(HttpMethod.Put, "/api/me/availability", token, new SetAvailabilityRequest(false, Today.AddDays(2)));

    [Fact]
    public async Task Settings_list_every_event_and_security_events_cannot_be_turned_off()
    {
        var (_, token) = await AuditAdminAsync();
        var settings = await GetAsync<AuditSettingsDto>("/api/audit/settings", token);
        settings.Events.Should().HaveCount(AuditEventCatalog.All.Count);
        settings.Retention.Select(r => r.Module).Should().BeEquivalentTo(AuditModules.All);
        settings.Events.Single(e => e.Action == "LockedOut").Should().Match<AuditEventSettingDto>(e => e.IsSecurity && e.IsCritical && e.IsEnabled);

        var locked = await _client.SendAsBearerAsync(HttpMethod.Put, "/api/audit/settings/events/LoginFailed", token, new SetEventEnabledRequest(false));
        locked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await locked.ErrorCodeAsync()).Should().Be("Audit.EventLocked");
        (await (await _client.SendAsBearerAsync(HttpMethod.Put, "/api/audit/settings/events/Nope", token, new SetEventEnabledRequest(false)))
            .ErrorCodeAsync()).Should().Be("Audit.UnknownEvent");

        var plain = await TokenFor(await _data.CreateUserAsync());
        (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/audit/settings", plain)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_disabled_event_writes_nothing_and_the_change_itself_is_audited()
    {
        var (_, token) = await AuditAdminAsync();
        var user = await _data.CreateUserAsync();
        var userToken = await TokenFor(user);
        try
        {
            (await _client.SendAsBearerAsync(HttpMethod.Put, "/api/audit/settings/events/AvailabilityChanged", token, new SetEventEnabledRequest(false)))
                .StatusCode.Should().Be(HttpStatusCode.NoContent);
            (await MarkAwayAsync(userToken)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            (await _data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.Action == AuditAction.AvailabilityChanged && a.EntityId == user.Id.ToString())))
                .Should().BeFalse();
            (await _data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.Action == AuditAction.AuditSettingsChanged && a.EntityId == "AvailabilityChanged")))
                .Should().BeTrue();
        }
        finally
        {
            await _client.SendAsBearerAsync(HttpMethod.Put, "/api/audit/settings/events/AvailabilityChanged", token, new SetEventEnabledRequest(true));
        }
    }

    [Fact]
    public async Task Alerts_reach_recipients_and_actor_supervisors_once_per_ten_minutes()
    {
        var (_, token) = await AuditAdminAsync();
        var recipient = await _data.CreateUserAsync();
        var supervisor = await _data.CreateUserAsync();
        var actor = await _data.CreateUserAsync();
        try
        {
            (await _client.SendAsBearerAsync(HttpMethod.Put, "/api/audit/settings/events/AvailabilityChanged/recipients", token,
                new SetEventRecipientsRequest([], [recipient.Id], ActorSupervisors: true))).StatusCode.Should().Be(HttpStatusCode.NoContent);
            (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/audit/settings/supervisions/{supervisor.Id}", token,
                new SetSupervisionRequest([actor.Id]))).StatusCode.Should().Be(HttpStatusCode.NoContent);

            var actorToken = await TokenFor(actor);
            await MarkAwayAsync(actorToken);
            var mail = await factory.Emails.WaitForAsync(recipient.Email!);
            mail.Should().ContainSingle();
            mail[0].Subject.Should().Contain("Availability changed");
            mail[0].HtmlBody.Should().Contain(actor.Email!).And.Contain("/admin/audit/").And.NotContain("AvailableFrom");
            (await factory.Emails.WaitForAsync(supervisor.Email!)).Should().ContainSingle();

            // Same event, same record, same person within 10 minutes: throttled.
            await _client.SendAsBearerAsync(HttpMethod.Put, "/api/me/availability", actorToken, new SetAvailabilityRequest(true, null));
            await Task.Delay(500);
            factory.Emails.To(recipient.Email!).Should().ContainSingle();
            (await _data.QueryAsync(db => db.EmailDeliveries.CountAsync(a => a.RecipientUserId == recipient.Id && a.Type == NotificationTypes.AuditAlert && a.Status == EmailDelivery.Sent))).Should().Be(1);

            var tooMany = await _client.SendAsBearerAsync(HttpMethod.Put, "/api/audit/settings/events/AvailabilityChanged/recipients", token,
                new SetEventRecipientsRequest([], [.. Enumerable.Range(0, 21).Select(_ => Guid.NewGuid())], false));
            (await tooMany.ErrorCodeAsync()).Should().Be("Audit.TooManyRecipients");
        }
        finally
        {
            await _client.SendAsBearerAsync(HttpMethod.Put, "/api/audit/settings/events/AvailabilityChanged/recipients", token,
                new SetEventRecipientsRequest([], [], false));
        }
    }

    [Fact]
    public async Task Supervisors_see_only_their_employees_with_sensitive_fields_hidden()
    {
        var (_, adminToken) = await AuditAdminAsync();
        var supervisor = await _data.CreateUserAsync();
        var employee = await _data.CreateUserAsync();
        var stranger = await _data.CreateUserAsync();

        var self = await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/audit/settings/supervisions/{supervisor.Id}", adminToken,
            new SetSupervisionRequest([supervisor.Id]));
        (await self.ErrorCodeAsync()).Should().Be("Audit.SupervisionInvalid");
        await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/audit/settings/supervisions/{supervisor.Id}", adminToken,
            new SetSupervisionRequest([employee.Id]));

        await MarkAwayAsync(await TokenFor(employee));    // also writes LoginSucceeded (Identity)
        await MarkAwayAsync(await TokenFor(stranger));

        var supToken = await TokenFor(supervisor);
        (await GetAsync<List<Application.DTOs.Admin.UserReference>>("/api/audit/supervised/employees", supToken))
            .Should().ContainSingle(u => u.Id == employee.Id);
        var page = await GetAsync<PagedResult<AuditLogItem>>($"/api/audit/supervised?{Range}&pageSize=100", supToken);
        page.Items.Should().NotBeEmpty().And.OnlyContain(i => i.User!.Id == employee.Id && i.IpAddress == null);

        var login = page.Items.First(i => i.Action == "LoginSucceeded");
        var detail = await GetAsync<AuditLogDetail>($"/api/audit/logs/{login.Id}", supToken);
        detail.UserAgent.Should().BeNull();
        detail.Changes.Should().BeEmpty();

        var strangerRow = await _data.QueryAsync(db => db.AuditLogs.Where(a => a.UserId == stranger.Id).Select(a => a.Id).FirstAsync());
        (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/audit/logs/{strangerRow}", supToken)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/audit/logs?{Range}", supToken)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // The admin sees the full row.
        (await GetAsync<AuditLogDetail>($"/api/audit/logs/{login.Id}", adminToken)).UserAgent.Should().Be("lawms-tests/1.0");
        (await _client.LoginAsync(supervisor.Email!)).Body!.User.SupervisesCount.Should().Be(1);

        // Removing the assignment removes access at once.
        await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/audit/settings/supervisions/{supervisor.Id}", adminToken, new SetSupervisionRequest([]));
        (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/audit/logs/{login.Id}", supToken)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Log_query_needs_a_range_of_at_most_92_days_and_my_activity_is_mine_only()
    {
        var (admin, token) = await AuditAdminAsync();
        (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/audit/logs", token)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var wide = await _client.SendAsBearerAsync(HttpMethod.Get,
            $"/api/audit/logs?from={DateTime.UtcNow.AddDays(-100):O}&to={DateTime.UtcNow:O}", token);
        (await wide.ErrorCodeAsync()).Should().Be("Audit.RangeTooLarge");

        var all = await GetAsync<PagedResult<AuditLogItem>>($"/api/audit/logs?{Range}&action=LoginSucceeded&pageSize=5", token);
        all.Items.Should().OnlyContain(i => i.Action == "LoginSucceeded" && i.ActionLabelAr.Length > 0);

        var mine = await GetAsync<PagedResult<AuditLogItem>>($"/api/audit/me?{Range}&pageSize=100", token);
        mine.Items.Should().NotBeEmpty().And.OnlyContain(i => i.User!.Id == admin.Id);

        var detail = await GetAsync<AuditLogDetail>($"/api/audit/logs/{mine.Items[0].Id}", token);
        detail.Id.Should().Be(mine.Items[0].Id);
    }

    [Fact]
    public async Task Export_streams_csv_and_is_audited()
    {
        var (admin, token) = await AuditAdminAsync();
        var response = await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/audit/logs/export?{Range}&userId={admin.Id}", token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        var csv = await response.Content.ReadAsStringAsync();
        csv.TrimStart((char)0xFEFF).Should().StartWith("timestamp_utc,user_email");
        csv.Should().Contain(admin.Email!);
        (await _data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.Action == AuditAction.AuditExported && a.UserId == admin.Id))).Should().BeTrue();

        var reader = await TokenFor(await _data.CreateUserWithPermissionsAsync(P.Audit.Read));
        (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/audit/logs/export?{Range}", reader)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Retention_has_minimums_and_the_purge_respects_them()
    {
        var (_, token) = await AuditAdminAsync();
        var tooShort = await _client.SendAsBearerAsync(HttpMethod.Put, "/api/audit/settings/retention/Identity", token, new SetRetentionRequest(365));
        (await tooShort.ErrorCodeAsync()).Should().Be("Audit.RetentionTooShort");
        (await _client.SendAsBearerAsync(HttpMethod.Put, "/api/audit/settings/retention/Availability", token, new SetRetentionRequest(365)))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // An old Availability row goes; an Identity row of the same age stays even if the database says 365 days (minimum 730 in code).
        var old = DateTime.UtcNow.AddDays(-400);
        var marker = Guid.NewGuid().ToString("N");
        await _data.ExecuteAsync(async db =>
        {
            db.AuditLogs.Add(AuditLog.Create(AuditAction.AvailabilityChanged, AuditOutcome.Success, "User", marker, AuditModules.Availability,
                "old", null, null, null, null, null, null, null));
            db.AuditLogs.Add(AuditLog.Create(AuditAction.UserUpdated, AuditOutcome.Success, "User", marker, AuditModules.Identity,
                "old", null, null, null, null, null, null, null));
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlAsync($"UPDATE lawms.audit_logs SET timestamp_utc = {old} WHERE entity_id = {marker}");
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO lawms.audit_retention (module, retention_days, updated_by_id, updated_at_utc)
                SELECT 'Identity', 365, updated_by_id, now() FROM lawms.audit_retention WHERE module = 'Availability'
                ON CONFLICT (module) DO UPDATE SET retention_days = 365
                """);
        });

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var counts = await scope.ServiceProvider.GetRequiredService<AuditPurger>().PurgeAsync();
            counts.Should().ContainKey(AuditModules.Availability);
        }
        var left = await _data.QueryAsync(db => db.AuditLogs.Where(a => a.EntityId == marker).Select(a => a.Module).ToListAsync());
        left.Should().Equal(AuditModules.Identity);
        (await _data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.Action == AuditAction.AuditPurged))).Should().BeTrue();

        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"DELETE FROM lawms.audit_retention WHERE module IN ('Identity', 'Availability')"));
    }

    [Fact]
    public async Task Test_alert_goes_to_the_caller()
    {
        var (admin, token) = await AuditAdminAsync();
        (await _client.SendAsBearerAsync(HttpMethod.Post, "/api/audit/settings/test-alert", token)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        factory.Emails.To(admin.Email!).Should().ContainSingle(m => m.Subject.Contains("Test alert"));
    }
}
