using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using Domain.Enums;
using Infrastructure.Authentication;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace LAWMS.IntegrationTests.Auth;

/// <summary>One test (or more) per mandatory rule R1–R22 of 03-design §3.6.</summary>
[Collection(ApiCollection.Name)]
public sealed class SecurityRuleTests(LawmsApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateApiClient();
    private readonly TestDataBuilder _data = factory.Data;

    // ── R1: signing key from secrets, ≥ 256 bit ──
    [Fact]
    public void R1_startup_fails_without_a_strong_signing_key()
    {
        var error = Record.Exception(() => WithSetting("JwtSettings:Key", "too-short").CreateClient());
        error.Should().NotBeNull();
        error!.ToString().Should().Contain("JwtSettings:Key");
    }

    [Fact]
    public void R1_appsettings_hold_no_secrets()
    {
        var api = Path.Combine(FindRepoRoot(), "API");
        foreach (var file in Directory.GetFiles(api, "appsettings*.json"))
        {
            var text = File.ReadAllText(file);
            text.Should().NotContain("\"Key\"", $"{file} must not contain a signing key");
            text.Should().NotContain("HashKey", $"{file} must not contain the refresh pepper");
        }
    }

    // ── R2: algorithm pinned, strict validation ──
    [Fact]
    public async Task R2_unsigned_token_with_alg_none_is_rejected()
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);
        var parts = signIn.AccessToken.Split('.');
        var header = Base64UrlEncoder.Encode("""{"alg":"none","typ":"JWT"}""");
        var forged = $"{header}.{parts[1]}.";

        (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/me", forged)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("wrong-audience")]
    [InlineData("wrong-issuer")]
    [InlineData("wrong-key")]
    [InlineData("expired")]
    [InlineData("hs512")]
    public async Task R2_tokens_with_bad_audience_issuer_key_lifetime_or_algorithm_are_rejected(string variant)
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);
        var claims = new JsonWebToken(signIn.AccessToken).Claims.ToList();

        var key = variant == "wrong-key" ? "another-key-that-is-long-enough-0123456789abcdef" : LawmsApiFactory.JwtKey;
        var now = DateTime.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = variant == "wrong-issuer" ? "evil" : "lawms-api",
            Audience = variant == "wrong-audience" ? "evil" : "lawms-web",
            IssuedAt = variant == "expired" ? now.AddMinutes(-20) : now,
            NotBefore = variant == "expired" ? now.AddMinutes(-20) : now,
            Expires = variant == "expired" ? now.AddSeconds(-1) : now.AddMinutes(5),
            Subject = new System.Security.Claims.ClaimsIdentity(claims.Where(c => c.Type is not ("aud" or "iss" or "exp" or "nbf" or "iat"))),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(variant == "hs512" ? key + key : key)) { KeyId = "k1" },
                variant == "hs512" ? SecurityAlgorithms.HmacSha512 : SecurityAlgorithms.HmacSha256),
        };
        var token = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);

        (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/me", token)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── R3: kid header, current + previous key ──
    [Fact]
    public async Task R3_tokens_carry_a_kid_and_the_previous_key_is_still_accepted_during_rotation()
    {
        var user = await _data.CreateUserAsync();
        var oldToken = (await _client.LoginAsync(user.Email!)).AccessToken;
        new JsonWebToken(oldToken).Kid.Should().Be("k1");

        using var rotated = factory.WithWebHostBuilder(b => b
            .UseSetting("JwtSettings:Key", "rotated-signing-key-0123456789-abcdefghijklmnopq")
            .UseSetting("JwtSettings:KeyId", "k2")
            .UseSetting("JwtSettings:PreviousKey", LawmsApiFactory.JwtKey)
            .UseSetting("JwtSettings:PreviousKeyId", "k1"));
        var client = rotated.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        (await client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/me", oldToken)).StatusCode.Should().Be(HttpStatusCode.OK);
        var newToken = (await client.LoginAsync(user.Email!)).AccessToken;
        new JsonWebToken(newToken).Kid.Should().Be("k2");
    }

    // ── R4: 10 minutes ──
    [Fact]
    public async Task R4_access_token_lives_ten_minutes()
    {
        var user = await _data.CreateUserAsync();
        var token = new JsonWebToken((await _client.LoginAsync(user.Email!)).AccessToken);
        (token.ValidTo - token.IssuedAt).Should().Be(TimeSpan.FromMinutes(10));
    }

    [Fact]
    public void R4_startup_fails_when_lifetime_is_above_fifteen_minutes()
    {
        var act = () => WithSetting("JwtSettings:AccessTokenMinutes", "30").CreateClient();
        act.Should().Throw<Exception>();
    }

    // R5 (SPA keeps the token in memory) is a frontend rule, tested in lawms_web.

    // ── R6: no token in any log line ──
    [Fact]
    public async Task R6_no_token_appears_in_any_log_line()
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);
        var refreshed = await _client.RefreshAsync(signIn.RefreshToken);
        await _client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/me", refreshed.AccessToken);
        await _client.PostAsJsonAsync("/api/auth/forgot-password", new { email = user.Email });

        var secrets = new[] { signIn.AccessToken, signIn.RefreshToken!, refreshed.AccessToken, refreshed.RefreshToken! };
        foreach (var line in factory.Logs.Lines)
            foreach (var secret in secrets)
                line.Should().NotContain(secret);
        factory.Logs.Lines.Should().NotContain(l => l.Contains("token=", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void R6_masking_enricher_hides_bearer_tokens_jwts_and_the_refresh_cookie()
    {
        var masked = API.Security.SensitiveDataMaskingEnricher.MaskText(
            "Authorization: Bearer abc.def.ghi; Cookie: __Secure-lawms_rt=SECRETVALUE; eyJhbGciOi.eyJzdWIi.c2lnbmF0dXJl");
        masked.Should().NotContain("abc.def.ghi").And.NotContain("SECRETVALUE").And.NotContain("eyJhbGciOi");
    }

    [Fact]
    public void Masking_enricher_hides_the_signalr_access_token_query()
    {
        var masked = API.Security.SensitiveDataMaskingEnricher.MaskText("GET /hubs/notifications?id=abc&access_token=SECRETTOKEN&x=1");
        masked.Should().NotContain("SECRETTOKEN").And.Contain("access_token=***");
    }

    // ── R7: CSRF on cookie endpoints ──
    [Theory]
    [InlineData("https://evil.example", true)]
    [InlineData(null, true)]
    [InlineData(LawmsApiFactory.FrontendOrigin, false)]
    public async Task R7_refresh_needs_an_allowed_origin_and_the_csrf_header(string? origin, bool csrfHeader)
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);

        var refreshed = await _client.RefreshAsync(signIn.RefreshToken, origin, csrfHeader);

        refreshed.Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await refreshed.Response.ErrorCodeAsync()).Should().Be("Auth.CsrfRejected");
        (await _client.RefreshAsync(signIn.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.OK, "a rejected call must not consume the token");
    }

    [Fact]
    public async Task R7_logout_needs_the_csrf_checks()
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);

        using var request = AuthApi.CookieRequest(HttpMethod.Post, "/api/auth/logout", signIn.RefreshToken,
            origin: "https://evil.example", accessToken: signIn.AccessToken);
        (await _client.SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ── R8: cookie attributes, never in a body ──
    [Fact]
    public async Task R8_refresh_cookie_has_exact_attributes_and_never_appears_in_a_body()
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);

        var cookie = signIn.SetCookie!.ToLowerInvariant();
        signIn.SetCookie.Should().StartWith("__Secure-lawms_rt=");
        cookie.Should().Contain("httponly").And.Contain("secure").And.Contain("samesite=strict").And.Contain("path=/api/auth");
        cookie.Should().NotContain("domain=");
        var maxAge = int.Parse(System.Text.RegularExpressions.Regex.Match(cookie, @"max-age=(\d+)").Groups[1].Value);
        maxAge.Should().BeInRange(8 * 3600 - 10, 8 * 3600, "idle lifetime is 8 hours");

        var body = await signIn.Response.Content.ReadAsStringAsync();
        body.Should().NotContain(signIn.RefreshToken!);
        body.Should().NotContainEquivalentOf("refreshToken");
    }

    // ── R9: stored as HMAC with a separate pepper ──
    [Fact]
    public async Task R9_refresh_token_is_stored_only_as_hmac()
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);

        var stored = await _data.QueryAsync(db => db.RefreshTokens
            .Where(t => db.UserSessions.Any(s => s.Id == t.SessionId && s.UserId == user.Id))
            .Select(t => t.TokenHash).SingleAsync());

        stored.Should().NotBe(signIn.RefreshToken);
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes("test-refresh-pepper-0123456789-abcdefghijklmnop"), Encoding.UTF8.GetBytes(signIn.RefreshToken!)));
        stored.Should().Be(expected);
    }

    [Fact]
    public void R9_startup_fails_when_the_pepper_equals_the_jwt_key()
    {
        var act = () => WithSetting("RefreshTokens:HashKey", LawmsApiFactory.JwtKey).CreateClient();
        act.Should().Throw<Exception>();
    }

    // ── R10 + R12 + R22: reuse detection ──
    [Fact]
    public async Task R10_reusing_a_rotated_token_revokes_every_session_kills_access_tokens_and_is_audited_as_critical()
    {
        var user = await _data.CreateUserAsync();
        var other = await _client.LoginAsync(user.Email!);
        var signIn = await _client.LoginAsync(user.Email!);
        var rotated = await _client.RefreshAsync(signIn.RefreshToken);
        rotated.Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var reuse = await _client.RefreshAsync(signIn.RefreshToken);

        (await reuse.Response.ErrorCodeAsync()).Should().Be("Auth.RefreshTokenReused");
        (await _client.RefreshAsync(rotated.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.RefreshAsync(other.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var me = await _client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/me", rotated.AccessToken);
        me.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        me.Headers.WwwAuthenticate.ToString().Should().Contain("permissions_changed");

        var audit = await _data.QueryAsync(db => db.AuditLogs
            .Where(a => a.UserId == user.Id && a.Action == AuditAction.RefreshTokenReused).SingleAsync());
        audit.Description.Should().StartWith("[Critical]");
    }

    [Fact]
    public async Task R10_two_concurrent_refreshes_with_one_token_give_one_success_and_one_reuse()
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);

        var results = await Task.WhenAll(_client.RefreshAsync(signIn.RefreshToken), _client.RefreshAsync(signIn.RefreshToken));

        results.Count(r => r.Response.StatusCode == HttpStatusCode.OK).Should().Be(1);
        var failed = results.Single(r => r.Response.StatusCode != HttpStatusCode.OK);
        (await failed.Response.ErrorCodeAsync()).Should().Be("Auth.RefreshTokenReused");
    }

    [Fact]
    public async Task R10_only_one_active_token_per_session()
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);
        var r1 = await _client.RefreshAsync(signIn.RefreshToken);
        await _client.RefreshAsync(r1.RefreshToken);

        var active = await _data.QueryAsync(db => db.RefreshTokens
            .CountAsync(t => t.RevokedAtUtc == null && db.UserSessions.Any(s => s.Id == t.SessionId && s.UserId == user.Id)));
        active.Should().Be(1);
    }

    // ── R11: session limit ──
    [Fact]
    public async Task R11_a_sixth_sign_in_ends_the_oldest_session()
    {
        var user = await _data.CreateUserAsync();
        var first = await _client.LoginAsync(user.Email!);
        // The per-account login limit is 5/min per host, so the other sign-ins come from a second host.
        using var other = factory.WithWebHostBuilder(_ => { });
        var otherClient = other.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        SignIn last = first;
        for (var i = 0; i < 5; i++)
        {
            await Task.Delay(5);
            last = await otherClient.LoginAsync(user.Email!);
            last.Response.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await _client.RefreshAsync(first.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var sessions = await _client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/sessions", last.AccessToken);
        (await sessions.Content.ReadFromJsonAsync<object[]>()).Should().HaveCount(5);
    }

    // ── R12: password change ends the other sessions only ──
    [Fact]
    public async Task R12_password_change_revokes_the_other_sessions_but_keeps_this_one()
    {
        var user = await _data.CreateUserAsync();
        var other = await _client.LoginAsync(user.Email!);
        var current = await _client.LoginAsync(user.Email!);

        (await _client.SendAsBearerAsync(HttpMethod.Post, "/api/auth/change-password", current.AccessToken,
            new { currentPassword = TestDataBuilder.Password, newPassword = "Brand!New1234" })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await _client.RefreshAsync(other.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.RefreshAsync(current.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── R13: logout ──
    [Fact]
    public async Task R13_logout_revokes_the_session_and_expires_the_cookie()
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);

        using var request = AuthApi.CookieRequest(HttpMethod.Post, "/api/auth/logout", signIn.RefreshToken, accessToken: signIn.AccessToken);
        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        AuthApi.SetCookieHeader(response)!.ToLowerInvariant().Should().Contain("max-age=0");
        (await _client.RefreshAsync(signIn.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task R13_logout_everywhere_revokes_all_sessions_and_live_access_tokens()
    {
        var user = await _data.CreateUserAsync();
        var other = await _client.LoginAsync(user.Email!);
        var signIn = await _client.LoginAsync(user.Email!);

        using var request = AuthApi.CookieRequest(HttpMethod.Post, "/api/auth/logout-everywhere", signIn.RefreshToken, accessToken: signIn.AccessToken);
        (await _client.SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await _client.RefreshAsync(other.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/me", other.AccessToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── R14: no-store ──
    [Fact]
    public async Task R14_auth_responses_are_not_cached()
    {
        var user = await _data.CreateUserAsync();
        var signIn = await _client.LoginAsync(user.Email!);
        var refreshed = await _client.RefreshAsync(signIn.RefreshToken);
        var failed = await _client.LoginAsync(user.Email!, "Wrong!Passw0rd1");

        foreach (var response in new[] { signIn.Response, refreshed.Response, failed.Response })
        {
            response.Headers.CacheControl!.NoStore.Should().BeTrue();
            response.Headers.Pragma.ToString().Should().Be("no-cache");
        }
    }

    // ── R15: HTTPS only on /api/auth ──
    [Fact]
    public async Task R15_plain_http_is_refused_on_auth_endpoints_when_https_is_required()
    {
        using var strict = factory.WithWebHostBuilder(b => b.UseSetting("Security:RequireHttps", "true"));
        var client = strict.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var response = await client.PostAsJsonAsync("/api/auth/login", new { email = "a@b.c", password = "x" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.ErrorCodeAsync()).Should().Be("Auth.HttpsRequired");
    }

    // R16 (same-site deployment) is a deployment rule, documented in the README.

    // ── R17: CORS explicit origins ──
    [Fact]
    public async Task R17_cors_allows_only_listed_origins()
    {
        async Task<HttpResponseMessage> Preflight(string origin)
        {
            using var request = new HttpRequestMessage(HttpMethod.Options, "/api/auth/refresh-token");
            request.Headers.Add("Origin", origin);
            request.Headers.Add("Access-Control-Request-Method", "POST");
            request.Headers.Add("Access-Control-Request-Headers", "x-lawms-csrf");
            return await _client.SendAsync(request);
        }

        var allowed = await Preflight(LawmsApiFactory.FrontendOrigin);
        var foreign = await Preflight("https://evil.example");

        allowed.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(LawmsApiFactory.FrontendOrigin);
        allowed.Headers.GetValues("Access-Control-Allow-Credentials").Should().Equal("true");
        foreign.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
    }

    // ── R18: security headers ──
    [Fact]
    public async Task R18_security_headers_are_on_every_response()
    {
        foreach (var response in new[] { await _client.GetAsync("/health"), await _client.GetAsync("/api/auth/me") })
        {
            response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
            response.Headers.GetValues("X-Frame-Options").Should().Equal("DENY");
            response.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
        }
    }

    // ── R19: rate limits ──
    [Fact]
    public async Task R19_login_is_limited_per_account()
    {
        var user = await _data.CreateUserAsync();
        for (var i = 0; i < 5; i++)
            await _client.LoginAsync(user.Email!);

        var limited = await _client.LoginAsync(user.Email!);

        limited.Response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        limited.Response.Headers.RetryAfter.Should().NotBeNull();
    }

    [Fact]
    public async Task R19_forgot_password_is_limited_per_account()
    {
        var email = TestDataBuilder.UniqueEmail("limit");
        for (var i = 0; i < 3; i++)
            (await _client.PostAsJsonAsync("/api/auth/forgot-password", new { email })).StatusCode.Should().Be(HttpStatusCode.OK);

        var limited = await _client.PostAsJsonAsync("/api/auth/forgot-password", new { email });
        limited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter.Should().NotBeNull();
    }

    [Fact]
    public async Task R19_login_is_limited_per_ip()
    {
        using var limited = factory.WithWebHostBuilder(b => b.UseSetting("RateLimits:LoginPerIpPerMinute", "2"));
        var client = limited.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        await client.LoginAsync(TestDataBuilder.UniqueEmail(), "x");
        await client.LoginAsync(TestDataBuilder.UniqueEmail(), "x");
        var third = await client.LoginAsync(TestDataBuilder.UniqueEmail(), "x");

        third.Response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        third.Response.Headers.RetryAfter.Should().NotBeNull();
    }

    // ── R20: lockout ──
    [Fact]
    public async Task R20_five_failures_lock_the_account_for_fifteen_minutes_and_end_its_sessions()
    {
        var user = await _data.CreateUserAsync();
        var session = await _client.LoginAsync(user.Email!);

        // A second host has its own per-account limiter window, so all five failures reach Identity.
        using var other = factory.WithWebHostBuilder(_ => { });
        var otherClient = other.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        for (var i = 0; i < 5; i++)
            (await otherClient.LoginAsync(user.Email!, "Wrong!Passw0rd1")).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var locked = await _client.LoginAsync(user.Email!);
        locked.Response.StatusCode.Should().Be((HttpStatusCode)423);
        (await locked.Response.ErrorCodeAsync()).Should().Be("Auth.LockedOut");

        var lockoutEnd = await _data.QueryAsync(db => db.Users.Where(u => u.Id == user.Id).Select(u => u.LockoutEnd).SingleAsync());
        lockoutEnd.Should().BeCloseTo(DateTimeOffset.UtcNow.AddMinutes(15), TimeSpan.FromMinutes(1));
        (await _client.RefreshAsync(session.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.UserId == user.Id && a.Action == AuditAction.LockedOut
            && a.Description!.StartsWith("[Critical]")))).Should().BeTrue();
    }

    // ── R21: no enumeration on forgot-password ──
    [Fact]
    public async Task R21_forgot_password_answers_the_same_for_known_and_unknown_emails()
    {
        var user = await _data.CreateUserAsync();
        var known = await _client.PostAsJsonAsync("/api/auth/forgot-password", new { email = user.Email });
        var unknown = await _client.PostAsJsonAsync("/api/auth/forgot-password", new { email = TestDataBuilder.UniqueEmail("ghost") });

        known.StatusCode.Should().Be(unknown.StatusCode);
        (await known.Content.ReadAsStringAsync()).Should().Be(await unknown.Content.ReadAsStringAsync());
    }

    // ── R22: audit ──
    [Fact]
    public async Task R22_security_events_are_audited_with_client_details()
    {
        var user = await _data.CreateUserAsync();
        await _client.LoginAsync(user.Email!, "Wrong!Passw0rd1");
        await _client.LoginAsync(user.Email!);

        var rows = await _data.QueryAsync(db => db.AuditLogs.Where(a => a.UserId == user.Id).ToListAsync());
        rows.Select(r => r.Action).Should().Contain([AuditAction.LoginFailed, AuditAction.LoginSucceeded]);
        rows.Should().OnlyContain(r => r.RequestPath == "/api/auth/login" && r.Module == "Identity");
    }

    private WebApplicationFactory<Program> WithSetting(string key, string value) =>
        factory.WithWebHostBuilder(b => b.UseSetting(key, value));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LAWMS.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
