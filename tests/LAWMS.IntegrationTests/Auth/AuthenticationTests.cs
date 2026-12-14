using System.Net;
using System.Net.Http.Json;
using Application.DTOs.Auths;
using AwesomeAssertions;
using Domain.Constants;
using Domain.Enums;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace LAWMS.IntegrationTests.Auth;

/// <summary>Phase 3 gate: login branches, forced password change, refresh, sessions, password flows.</summary>
[Collection(ApiCollection.Name)]
public sealed class AuthenticationTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    [Fact]
    public async Task Login_returns_access_token_and_user_and_sets_refresh_cookie()
    {
        var user = await _data.CreateUserWithPermissionsAsync(Permissions.Users.Read);

        var signIn = await _client.LoginAsync(user.Email!);

        signIn.Response.StatusCode.Should().Be(HttpStatusCode.OK);
        signIn.Body!.AccessToken.Should().NotBeNullOrEmpty();
        signIn.Body.User.Email.Should().Be(user.Email);
        signIn.Body.User.Permissions.Should().Equal(Permissions.Users.Read);
        signIn.Body.MustChangePassword.Should().BeFalse();
        signIn.RefreshToken.Should().NotBeNullOrEmpty();
        (await _data.QueryAsync(db => db.Users.Where(u => u.Id == user.Id).Select(u => u.LastLoginAtUtc).SingleAsync()))
            .Should().NotBeNull();
    }

    [Fact]
    public async Task Wrong_password_and_unknown_email_get_the_same_generic_answer()
    {
        var user = await _data.CreateUserAsync();

        var wrong = await _client.LoginAsync(user.Email!, "Wrong!Passw0rd1");
        var unknown = await _client.LoginAsync(TestDataBuilder.UniqueEmail("nobody"), "Wrong!Passw0rd1");

        wrong.Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        unknown.Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var wrongBody = await wrong.Response.Content.ReadAsStringAsync();
        var unknownBody = await unknown.Response.Content.ReadAsStringAsync();
        wrongBody.Should().Contain("Auth.InvalidCredentials");
        unknownBody.Replace("\"traceId\"", "").Should().Contain("Auth.InvalidCredentials");
        wrong.SetCookie.Should().BeNull();
    }

    [Fact]
    public async Task Inactive_user_is_refused_only_after_a_correct_password()
    {
        var user = await _data.CreateUserAsync(isActive: false);

        var wrong = await _client.LoginAsync(user.Email!, "Wrong!Passw0rd1");
        var right = await _client.LoginAsync(user.Email!);

        (await wrong.Response.ErrorCodeAsync()).Should().Be("Auth.InvalidCredentials");
        right.Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await right.Response.ErrorCodeAsync()).Should().Be("Auth.UserInactive");
    }

    [Fact]
    public async Task Pending_password_change_allows_only_me_change_password_and_logout()
    {
        var role = await _data.CreateRoleAsync(permissions: Permissions.Users.Read);
        var user = await _data.CreateUserAsync(mustChangePassword: true, roles: role);

        var signIn = await _client.LoginAsync(user.Email!);
        signIn.Body!.MustChangePassword.Should().BeTrue();

        (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/me", signIn.AccessToken))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var blocked = await _client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/me/permissions", signIn.AccessToken);
        blocked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await blocked.ErrorCodeAsync()).Should().Be("Auth.PasswordChangeRequired");

        var changed = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/auth/change-password", signIn.AccessToken,
            new ChangePasswordRequest(TestDataBuilder.Password, "N3w!Password22"));
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await changed.Content.ReadFromJsonAsync<AuthResponse>(AuthApi.Json);
        body!.MustChangePassword.Should().BeFalse();

        var permissions = await _client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/me/permissions", body.AccessToken);
        permissions.StatusCode.Should().Be(HttpStatusCode.OK);
        (await permissions.Content.ReadFromJsonAsync<string[]>()).Should().Equal(Permissions.Users.Read);
    }

    [Fact]
    public async Task Change_password_rejects_a_wrong_current_password_and_a_weak_new_one()
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);

        var wrong = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/auth/change-password", signIn.AccessToken,
            new ChangePasswordRequest("Not!TheRight1", "N3w!Password22"));
        var weak = await _client.SendAsBearerAsync(HttpMethod.Post, "/api/auth/change-password", signIn.AccessToken,
            new ChangePasswordRequest(TestDataBuilder.Password, "short"));

        (await wrong.ErrorCodeAsync()).Should().Be("Auth.WrongCurrentPassword");
        weak.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Refresh_rotates_the_cookie_and_returns_a_new_access_token()
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);

        var refreshed = await _client.RefreshAsync(signIn.RefreshToken);

        refreshed.Response.StatusCode.Should().Be(HttpStatusCode.OK);
        refreshed.RefreshToken.Should().NotBeNull().And.NotBe(signIn.RefreshToken);
        refreshed.Body!.AccessToken.Should().NotBe(signIn.AccessToken);
        refreshed.Body.SessionExpiresAt.Should().BeCloseTo(signIn.Body!.SessionExpiresAt, TimeSpan.FromSeconds(1));

        var next = await _client.RefreshAsync(refreshed.RefreshToken);
        next.Response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Refresh_without_cookie_or_with_unknown_cookie_is_rejected()
    {
        var none = await _client.RefreshAsync(null);
        var unknown = await _client.RefreshAsync("not-a-real-token");

        (await none.Response.ErrorCodeAsync()).Should().Be("Auth.InvalidRefreshToken");
        (await unknown.Response.ErrorCodeAsync()).Should().Be("Auth.InvalidRefreshToken");
        unknown.SetCookie.Should().Contain("max-age=0");
    }

    [Fact]
    public async Task Idle_expired_refresh_token_ends_the_session()
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE lawms.refresh_tokens SET issued_at_utc = now() - interval '9 hours', expires_at_utc = now() - interval '1 hour'
            WHERE session_id IN (SELECT id FROM lawms.user_sessions WHERE user_id = {user.Id})
            """));

        var refreshed = await _client.RefreshAsync(signIn.RefreshToken);

        refreshed.Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await refreshed.Response.ErrorCodeAsync()).Should().Be("Auth.SessionExpired");
    }

    [Fact]
    public async Task Absolute_expired_session_cannot_be_refreshed()
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);
        await _data.ExecuteAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE lawms.user_sessions SET created_at_utc = now() - interval '8 days', absolute_expires_at_utc = now() - interval '1 day'
            WHERE user_id = {user.Id}
            """));

        var refreshed = await _client.RefreshAsync(signIn.RefreshToken);

        (await refreshed.Response.ErrorCodeAsync()).Should().Be("Auth.SessionExpired");
    }

    [Fact]
    public async Task Sessions_lists_own_sessions_and_can_revoke_one()
    {
        var user = await _data.CreateUserAsync();
        var first = await _client.LoginAsync(user.Email!);
        var second = await _client.LoginAsync(user.Email!);

        var list = await _client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/sessions", second.AccessToken);
        var sessions = await list.Content.ReadFromJsonAsync<SessionItem[]>(AuthApi.Json);
        sessions.Should().HaveCount(2);
        sessions!.Count(s => s.IsCurrent).Should().Be(1);

        var other = sessions.Single(s => !s.IsCurrent);
        (await _client.SendAsBearerAsync(HttpMethod.Delete, $"/api/auth/sessions/{other.FamilyId}", second.AccessToken))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _client.RefreshAsync(first.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.SendAsBearerAsync(HttpMethod.Delete, $"/api/auth/sessions/{Guid.NewGuid()}", second.AccessToken))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Forgot_and_reset_password_flow()
    {
        var user = await _data.CreateUserAsync();
        var oldSession = await _client.LoginAsync(user.Email!);

        (await _client.PostAsJsonAsync("/api/auth/forgot-password", new { email = TestDataBuilder.UniqueEmail("ghost") }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await _client.PostAsJsonAsync("/api/auth/forgot-password", new { email = user.Email }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var mail = factory.Emails.To(user.Email!).Should().ContainSingle().Subject;
        var token = ExtractToken(mail.HtmlBody);

        var bad = await _client.PostAsJsonAsync("/api/auth/reset-password",
            new ResetPasswordRequest(user.Email!, "bad-token", "An0ther!Password"));
        (await bad.ErrorCodeAsync()).Should().Be("Auth.InvalidResetToken");

        var reset = await _client.PostAsJsonAsync("/api/auth/reset-password",
            new ResetPasswordRequest(user.Email!, token, "An0ther!Password"));
        reset.StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await _client.RefreshAsync(oldSession.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.LoginAsync(user.Email!, "An0ther!Password")).Response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Update_my_profile_changes_names_language_and_phone()
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);

        var put = await _client.SendAsBearerAsync(HttpMethod.Put, "/api/auth/me", signIn.AccessToken,
            new UpdateMyProfileRequest("Updated", "User", "مستخدم", "محدث", "ar", "+966500000000"));
        put.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var me = await (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/me", signIn.AccessToken))
            .Content.ReadFromJsonAsync<MeResponse>(AuthApi.Json);
        me!.FirstNameEn.Should().Be("Updated");
        me.PreferredLanguage.Should().Be("ar");
        me.PhoneNumber.Should().Be("+966500000000"); // returned, so the client can send it back unchanged on the next PUT
        (await _data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.UserId == user.Id && a.Action == AuditAction.UserUpdated)))
            .Should().BeTrue();
    }

    internal static string ExtractToken(string html)
    {
        var href = html[(html.IndexOf("href=\"", StringComparison.Ordinal) + 6)..];
        href = WebUtility.HtmlDecode(href[..href.IndexOf('"')]);
        var query = new Uri(href).Query.TrimStart('?').Split('&')
            .Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        return query["token"];
    }
}
