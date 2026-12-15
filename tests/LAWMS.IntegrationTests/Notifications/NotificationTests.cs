using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Application.Abstractions.Notifications;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Auths;
using Application.DTOs.Employees;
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
using Microsoft.Extensions.DependencyInjection;
using P = Domain.Constants.Permissions;

namespace LAWMS.IntegrationTests.Notifications;

/// <summary>Feature 04 phase 6 gate: pipeline, preferences, admin defaults, reminders, delivery log and hub (05-api, 09 §8).</summary>
[Collection(ApiCollection.Name)]
public sealed class NotificationTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    private async Task<string> TokenFor(ApplicationUser user) => (await _client.LoginAsync(user.Email!)).AccessToken;

    private async Task<T> GetAsync<T>(string url, string token)
    {
        var response = await _client.SendAsBearerAsync(HttpMethod.Get, url, token);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>(AuthApi.Json))!;
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string url, string token, object? body = null)
    {
        var response = await _client.SendAsBearerAsync(method, url, token, body);
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>(AuthApi.Json))!;
    }

    /// <summary>The dispatcher runs in the background: wait until the user has <paramref name="count"/> notifications of the type.</summary>
    private async Task<List<Notification>> WaitForNotificationsAsync(Guid userId, string type, int count = 1, int timeoutMs = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (true)
        {
            var rows = await _data.QueryAsync(db => db.Notifications.AsNoTracking()
                .Where(n => n.RecipientUserId == userId && n.Type == type).ToListAsync());
            if (rows.Count >= count || DateTime.UtcNow > until)
                return rows;
            await Task.Delay(50);
        }
    }

    private async Task WaitForEventsProcessedAsync(int timeoutMs = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (await _data.QueryAsync(db => db.NotificationEvents.AnyAsync(e => e.ProcessedAtUtc == null)) && DateTime.UtcNow < until)
            await Task.Delay(50);
    }

    private async Task<(ApplicationUser User, string Token)> AdminAsync(params string[] extra)
    {
        var user = await _data.CreateUserWithPermissionsAsync([P.Users.Read, P.Users.ResetPassword, P.Roles.Read, P.Roles.AssignToUser,
            P.Roles.RemoveFromUser, P.Availability.Manage, .. extra]);
        return (user, await TokenFor(user));
    }

    [Fact]
    public async Task Password_reset_by_an_admin_reaches_the_bell_and_the_mandatory_email()
    {
        var (_, adminToken) = await AdminAsync();
        var user = await _data.CreateUserAsync();
        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{user.Id}/reset-password", adminToken,
            new AdminResetPasswordRequest(null))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await WaitForNotificationsAsync(user.Id, NotificationTypes.PasswordResetByAdmin)).Should().ContainSingle();
        var mail = await factory.Emails.WaitForAsync(user.Email!);
        mail.Should().ContainSingle(m => m.Subject.Contains("reset by an administrator"));
        mail[0].HtmlBody.Should().Contain("Test User").And.NotContain("Manage your notification settings");   // mandatory footer

        (await _data.QueryAsync(db => db.EmailDeliveries.SingleAsync(d => d.RecipientUserId == user.Id))).Status
            .Should().Be(EmailDelivery.Sent);
    }

    [Fact]
    public async Task Inbox_lists_counts_reads_and_deletes_my_notifications_only()
    {
        var (_, adminToken) = await AdminAsync();
        var user = await _data.CreateUserAsync();
        var other = await _data.CreateUserAsync();
        foreach (var target in new[] { user, other })
            (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{target.Id}/availability", adminToken,
                new SetAvailabilityRequest(false, null))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await WaitForNotificationsAsync(user.Id, NotificationTypes.AvailabilityChangedByOther);
        await WaitForNotificationsAsync(other.Id, NotificationTypes.AvailabilityChangedByOther);

        var token = await TokenFor(user);
        var page = await GetAsync<PagedResult<NotificationItem>>("/api/notifications", token);
        page.Items.Should().ContainSingle();
        var item = page.Items[0];
        item.Type.Should().Be(NotificationTypes.AvailabilityChangedByOther);
        item.Title.Should().Be("Your availability was changed");
        item.Actor.Should().NotBeNull();
        item.IsRead.Should().BeFalse();

        (await GetAsync<UnreadCountResponse>("/api/notifications/unread-count", token)).Count.Should().Be(1);
        (await GetAsync<MeResponse>("/api/auth/me", token)).UnreadNotifications.Should().Be(1);

        // Someone else's notification is not found for me.
        var othersId = (await WaitForNotificationsAsync(other.Id, NotificationTypes.AvailabilityChangedByOther))[0].Id;
        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/notifications/{othersId}/read", token)).StatusCode
            .Should().Be(HttpStatusCode.NotFound);

        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/notifications/{item.Id}/read", token)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await GetAsync<UnreadCountResponse>("/api/notifications/unread-count", token)).Count.Should().Be(0);
        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/notifications/{item.Id}/unread", token)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SendAsync<ReadByLinkResponse>(HttpMethod.Post, "/api/notifications/read-by-link", token, new ReadByLinkRequest(item.Link!)))
            .Marked.Should().Be(1);
        (await _client.SendAsBearerAsync(HttpMethod.Delete, $"/api/notifications/{item.Id}", token)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await GetAsync<PagedResult<NotificationItem>>("/api/notifications", token)).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Preferences_respect_mandatory_channels_and_store_only_differences()
    {
        var user = await _data.CreateUserAsync();
        var token = await TokenFor(user);
        var view = await GetAsync<PreferencesView>("/api/notifications/preferences", token);
        view.HasEmail.Should().BeTrue();
        var password = view.Categories.SelectMany(c => c.Types).Single(t => t.Type == NotificationTypes.PasswordChanged);
        password.Email.Should().Be(new ChannelState(true, "mandatory", false, true));

        var mandatory = await _client.SendAsBearerAsync(HttpMethod.Put, "/api/notifications/preferences", token,
            new[] { new PreferenceChange(NotificationTypes.PasswordChanged, "email", false) });
        mandatory.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await mandatory.ErrorCodeAsync()).Should().Be("Notification.ChannelMandatory");

        var after = await SendAsync<PreferencesView>(HttpMethod.Put, "/api/notifications/preferences", token,
            new[] { new PreferenceChange(NotificationTypes.RolesChanged, "email", true) });
        after.Categories.SelectMany(c => c.Types).Single(t => t.Type == NotificationTypes.RolesChanged).Email
            .Should().Be(new ChannelState(true, "mine", true, false));
        (await _data.QueryAsync(db => db.UserNotificationPreferences.CountAsync(p => p.UserId == user.Id))).Should().Be(1);

        // Back to the default value deletes the row (sparse).
        await SendAsync<PreferencesView>(HttpMethod.Put, "/api/notifications/preferences", token,
            new[] { new PreferenceChange(NotificationTypes.RolesChanged, "email", false) });
        (await _data.QueryAsync(db => db.UserNotificationPreferences.CountAsync(p => p.UserId == user.Id))).Should().Be(0);

        var paused = await SendAsync<PreferencesView>(HttpMethod.Put, "/api/notifications/preferences/email-pause", token, new EmailPauseRequest(true));
        paused.EmailPaused.Should().BeTrue();
        paused.Categories.SelectMany(c => c.Types).Single(t => t.Type == NotificationTypes.JobTitleChanged).Email!.Reason.Should().Be("email_paused");
        paused.Categories.SelectMany(c => c.Types).Single(t => t.Type == NotificationTypes.PasswordChanged).Email!.Enabled.Should().BeTrue();
        (await SendAsync<PreferencesView>(HttpMethod.Post, "/api/notifications/preferences/reset", token)).EmailPaused.Should().BeFalse();
    }

    [Fact]
    public async Task An_admin_lock_wins_over_the_users_choice_and_stops_delivery()
    {
        var (_, adminToken) = await AdminAsync(P.Notifications.Configure);
        var user = await _data.CreateUserAsync();
        var role = await _data.CreateRoleAsync();
        try
        {
            var locked = await SendAsync<TypeSettingsView>(HttpMethod.Put, $"/api/admin/notifications/types/{NotificationTypes.RolesChanged}", adminToken,
                new TypeSettingsRequest(new AdminChannelChange(false, true), null));
            locked.InApp.Should().Be(new AdminChannel(false, true, false, true));

            var userToken = await TokenFor(user);
            var refused = await _client.SendAsBearerAsync(HttpMethod.Put, "/api/notifications/preferences", userToken,
                new[] { new PreferenceChange(NotificationTypes.RolesChanged, "in_app", true) });
            (await refused.ErrorCodeAsync()).Should().Be("Notification.ChannelLocked");

            (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{user.Id}/roles", adminToken, new SetUserRolesRequest([role.Id])))
                .StatusCode.Should().Be(HttpStatusCode.NoContent);
            await WaitForEventsProcessedAsync();
            (await _data.QueryAsync(db => db.Notifications.CountAsync(n => n.RecipientUserId == user.Id))).Should().Be(0);

            var mandatory = await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/admin/notifications/types/{NotificationTypes.PasswordChanged}", adminToken,
                new TypeSettingsRequest(null, new AdminChannelChange(false, true)));
            (await mandatory.ErrorCodeAsync()).Should().Be("Notification.ChannelMandatory");
        }
        finally
        {
            await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/admin/notifications/types/{NotificationTypes.RolesChanged}/reset", adminToken);
        }
    }

    [Fact]
    public async Task Role_changes_notify_in_app_with_role_names_and_no_email_by_default()
    {
        var (_, adminToken) = await AdminAsync();
        var user = await _data.CreateUserAsync();
        var role = await _data.CreateRoleAsync();
        (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{user.Id}/roles", adminToken, new SetUserRolesRequest([role.Id])))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        var rows = await WaitForNotificationsAsync(user.Id, NotificationTypes.RolesChanged);
        rows.Should().ContainSingle();
        rows[0].Body.Should().Contain("Added:");
        await WaitForEventsProcessedAsync();
        (await _data.QueryAsync(db => db.EmailDeliveries.AnyAsync(d => d.RecipientUserId == user.Id))).Should().BeFalse();
    }

    [Fact]
    public async Task Unread_high_priority_items_are_emailed_until_acted_on_and_escalated()
    {
        var (admin, adminToken) = await AdminAsync(P.Notifications.Configure);
        var leaderRole = await _data.CreateRoleAsync();
        var leader = await _data.CreateUserAsync(roles: leaderRole);
        var assignee = await _data.CreateUserAsync();
        try
        {
            var policy = await SendAsync<ActionPolicyView>(HttpMethod.Put, $"/api/admin/notifications/action-policies/{Priorities.Urgent}", adminToken,
                new ActionPolicyRequest(true, ReminderTimings.AnyTime, 30, 60, 60, [leaderRole.Id], [], false));
            policy.IsDefault.Should().BeFalse();
            policy.EscalationRoles.Should().ContainSingle(r => r.Id == leaderRole.Id);

            // A producer (later: tasks / inbox) records the item; here it started 90 minutes ago.
            var subject = Guid.NewGuid().ToString();
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                db.PendingActions.Add(PendingAction.Open("task", subject, "TSK-1", "Review the contract", "مراجعة العقد", "/tasks/1",
                    assignee.Id, admin.Id, Priorities.Urgent, null, DateTime.UtcNow.AddMinutes(-90)));
                await db.SaveChangesAsync();
            }

            await RunRemindersAsync();
            var mail = await factory.Emails.WaitForAsync(assignee.Email!);
            mail.Should().ContainSingle();
            mail[0].HtmlBody.Should().Contain("Review the contract").And.Contain("/tasks/1");
            (await WaitForNotificationsAsync(assignee.Id, NotificationTypes.ActionReminder)).Should().ContainSingle();
            (await factory.Emails.WaitForAsync(leader.Email!)).Should().ContainSingle(m => m.HtmlBody.Contains("TSK-1"));

            var token = await TokenFor(assignee);
            var actions = await GetAsync<IReadOnlyList<PendingActionItem>>("/api/notifications/actions", token);
            actions.Should().ContainSingle(a => a.Reference == "TSK-1" && a.Escalated);
            (await GetAsync<UnreadCountResponse>("/api/notifications/unread-count", token)).ActionCount.Should().Be(1);
            (await GetAsync<IReadOnlyList<AdminPendingActionItem>>("/api/admin/notifications/actions?escalated=true", adminToken))
                .Should().Contain(a => a.Reference == "TSK-1" && a.EscalationLevel == 1);

            // Running again right away sends nothing new; acting resolves it and stops the reminders.
            await RunRemindersAsync();
            await Task.Delay(300);
            factory.Emails.To(assignee.Email!).Should().ContainSingle();

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var tracker = scope.ServiceProvider.GetRequiredService<IPendingActionTracker>();
                await tracker.ResolveAsync("task", subject, assignee.Id, PendingActionOutcome.Acted);
                await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().SaveChangesAsync();
            }
            (await GetAsync<IReadOnlyList<PendingActionItem>>("/api/notifications/actions", token)).Should().BeEmpty();
        }
        finally
        {
            await _data.ExecuteAsync(async db =>
            {
                await db.PendingActions.Where(a => a.AssigneeUserId == assignee.Id).ExecuteDeleteAsync();
                await db.ActionReminderPolicies.ExecuteDeleteAsync();
            });
        }
    }

    private async Task RunRemindersAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ActionReminderProcessor>().RunOnceAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Working_time_is_configurable_and_validated()
    {
        var (_, token) = await AdminAsync(P.Notifications.Configure);
        try
        {
            var view = await GetAsync<WorkingTimeView>("/api/admin/notifications/working-time", token);
            view.TimeZone.Should().Be("Asia/Riyadh");
            view.Week.Where(d => d.On).Select(d => d.Day).Should().BeEquivalentTo([0, 1, 2, 3, 4]);

            var bad = await _client.SendAsBearerAsync(HttpMethod.Put, "/api/admin/notifications/working-time", token,
                new WorkingTimeRequest("Asia/Riyadh", [.. view.Week.Select(d => d.Day == 0 ? d with { Start = "17:00", End = "09:00" } : d)]));
            bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);

            var changed = await SendAsync<WorkingTimeView>(HttpMethod.Put, "/api/admin/notifications/working-time", token,
                new WorkingTimeRequest("Asia/Dubai", [.. view.Week.Select(d => d.Day == 5 ? d with { On = true, Start = "09:00", End = "12:00" } : d)]));
            changed.TimeZone.Should().Be("Asia/Dubai");
            changed.IsDefault.Should().BeFalse();
            changed.Week.Single(d => d.Day == 5).Should().Be(new WorkingDayDto(5, true, "09:00", "12:00"));

            var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
            var added = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/admin/notifications/working-time/non-working-days", token,
                new NonWorkingDayRequest(date, "Holiday", "عطلة"));
            added.StatusCode.Should().Be(HttpStatusCode.Created);
            (await _client.SendAsBearerAsync(HttpMethod.Post, "/api/admin/notifications/working-time/non-working-days", token,
                new NonWorkingDayRequest(date, "Holiday", "عطلة"))).StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await _client.SendAsBearerAsync(HttpMethod.Delete, $"/api/admin/notifications/working-time/non-working-days/{date:yyyy-MM-dd}", token))
                .StatusCode.Should().Be(HttpStatusCode.NoContent);
        }
        finally
        {
            await _data.ExecuteAsync(async db =>
            {
                await db.WorkingTimeSettings.ExecuteDeleteAsync();
                await db.NonWorkingDays.ExecuteDeleteAsync();
            });
        }
    }

    [Fact]
    public async Task Delivery_log_needs_its_permission_and_failed_emails_can_be_resent()
    {
        var (_, adminToken) = await AdminAsync();
        var user = await _data.CreateUserAsync();
        await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/users/{user.Id}/reset-password", adminToken, new AdminResetPasswordRequest(null));
        await factory.Emails.WaitForAsync(user.Email!);

        (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/admin/notifications/deliveries", adminToken)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var viewer = await _data.CreateUserWithPermissionsAsync(P.Notifications.ViewDeliveries);
        var token = await TokenFor(viewer);
        var page = await GetAsync<PagedResult<EmailDeliveryItem>>($"/api/admin/notifications/deliveries?recipientId={user.Id}", token);
        var sent = page.Items.Should().ContainSingle().Subject;
        sent.Status.Should().Be(EmailDelivery.Sent);
        sent.Recipient!.Id.Should().Be(user.Id);
        (await GetAsync<EmailDeliverySummary>("/api/admin/notifications/deliveries/summary", token)).SentLast24Hours.Should().BeGreaterThan(0);

        var notFailed = await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/admin/notifications/deliveries/{sent.Id}/resend", token);
        (await notFailed.ErrorCodeAsync()).Should().Be("EmailDelivery.NotFailed");

        await _data.ExecuteAsync(db => db.EmailDeliveries.Where(d => d.Id == sent.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, EmailDelivery.Failed)));
        (await _client.SendAsBearerAsync(HttpMethod.Post, $"/api/admin/notifications/deliveries/{sent.Id}/resend", token))
            .StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await factory.Emails.WaitForAsync(user.Email!, 2)).Should().HaveCount(2);
    }

    [Fact]
    public async Task Hub_pushes_new_notifications_to_the_signed_in_user()
    {
        var (_, adminToken) = await AdminAsync();
        var user = await _data.CreateUserAsync();
        var token = await TokenFor(user);

        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, NotificationsHub.Route), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                o.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();
        var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.On<JsonElement>("notificationCreated", payload => received.TrySetResult(payload));
        await hub.StartAsync(TestContext.Current.CancellationToken);

        (await _client.SendAsBearerAsync(HttpMethod.Put, $"/api/users/{user.Id}/availability", adminToken,
            new SetAvailabilityRequest(false, null))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var payload = await received.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        payload.GetProperty("notification").GetProperty("type").GetString().Should().Be(NotificationTypes.AvailabilityChangedByOther);
        payload.GetProperty("unreadCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Hub_refuses_anonymous_connections()
    {
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, NotificationsHub.Route), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            })
            .Build();
        var act = () => hub.StartAsync(TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task Admin_endpoints_need_notifications_configure()
    {
        var user = await _data.CreateUserAsync();
        var token = await TokenFor(user);
        foreach (var url in new[] { "/api/admin/notifications/types", "/api/admin/notifications/action-policies", "/api/admin/notifications/working-time" })
            (await _client.SendAsBearerAsync(HttpMethod.Get, url, token)).StatusCode.Should().Be(HttpStatusCode.Forbidden, url);
        (await _client.SendAsBearerAsync(HttpMethod.Get, $"/api/users/{user.Id}/notification-preferences", token)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
        var catalog = await GetAsync<NotificationCatalogResponse>("/api/notifications/catalog", token);
        catalog.Types.Should().HaveCount(NotificationCatalog.All.Count);
    }

    [Fact]
    public async Task Lockout_emails_the_owner_and_a_new_browser_shows_in_the_bell()
    {
        var user = await _data.CreateUserAsync();
        for (var i = 0; i < 5; i++)
            await _client.PostAsJsonAsync("/api/auth/login", new { email = user.Email, password = "Wrong!Passw0rd1" });
        var mail = await factory.Emails.WaitForAsync(user.Email!);
        mail.Should().ContainSingle(m => m.Subject.Contains("locked"));
        (await _data.QueryAsync(db => db.Notifications.AnyAsync(n => n.RecipientUserId == user.Id))).Should().BeFalse();   // email only

        var other = await _data.CreateUserAsync();
        await TokenFor(other);   // first sign-in ever: no "new sign-in"
        var firefox = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { email = other.Email, password = TestDataBuilder.Password }),
        };
        firefox.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:140.0) Gecko/20100101 Firefox/140.0");
        (await _client.SendAsync(firefox)).StatusCode.Should().Be(HttpStatusCode.OK);
        var rows = await WaitForNotificationsAsync(other.Id, NotificationTypes.NewSignIn);
        rows.Should().ContainSingle();
        rows[0].Body.Should().Contain("Firefox on Windows");
    }
}
