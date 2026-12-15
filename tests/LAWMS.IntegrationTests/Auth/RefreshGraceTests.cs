using System.Net;
using AwesomeAssertions;
using Domain.Enums;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace LAWMS.IntegrationTests.Auth;

/// <summary>R10a, 09-revision-refresh-grace §5: a refresh whose answer was lost may be retried once within the window.</summary>
[Collection(ApiCollection.Name)]
public sealed class RefreshGraceTests(LawmsApiFactory factory)
{
    private const string Browser = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/150.0 Safari/537.36";
    private readonly TestDataBuilder _data = factory.Data;

    private static HttpClient WithAgent(HttpClient client, string agent = Browser)
    {
        client.DefaultRequestHeaders.UserAgent.ParseAdd(agent);
        return client;
    }

    private HttpClient NewClient(string agent = Browser) => WithAgent(factory.CreateApiClient(), agent);

    /// <summary>Sign in, then rotate once: returns the old (lost-answer) token and the undelivered successor.</summary>
    private async Task<(Guid UserId, SignIn Other, string Old, SignIn Lost)> RotatedAsync(HttpClient client)
    {
        var user = await _data.CreateUserAsync();
        var other = await client.LoginAsync(user.Email!);
        var signIn = await client.LoginAsync(user.Email!);
        var lost = await client.RefreshAsync(signIn.RefreshToken);
        lost.Response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (user.Id, other, signIn.RefreshToken!, lost);
    }

    private Task<List<Domain.Entities.RefreshToken>> TokensAsync(Guid userId) =>
        _data.QueryAsync(db => db.RefreshTokens.AsNoTracking()
            .Where(t => db.UserSessions.Any(s => s.Id == t.SessionId && s.UserId == userId)).ToListAsync());

    [Fact]
    public async Task A_lost_answer_is_retried_once_within_the_window_and_the_session_continues()
    {
        var client = NewClient();
        var (userId, other, old, lost) = await RotatedAsync(client);

        var retry = await client.RefreshAsync(old);

        retry.Response.StatusCode.Should().Be(HttpStatusCode.OK);
        retry.RefreshToken.Should().NotBe(lost.RefreshToken);
        (await client.SendAsBearerAsync(HttpMethod.Get, "/api/auth/me", retry.AccessToken)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.RefreshAsync(other.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.OK, "other sessions are untouched");

        var tokens = await TokensAsync(userId);
        tokens.Should().ContainSingle(t => t.RevokeReason == SessionRevokeReason.Superseded);
        tokens.Should().ContainSingle(t => t.GraceUsedAtUtc != null);
        var audit = await _data.QueryAsync(db => db.AuditLogs.Where(a => a.UserId == userId && a.Action == AuditAction.TokenRefreshedGrace).ToListAsync());
        audit.Should().ContainSingle();
    }

    [Fact]
    public async Task The_superseded_token_arriving_later_is_reuse()
    {
        var client = NewClient();
        var (_, other, old, lost) = await RotatedAsync(client);
        (await client.RefreshAsync(old)).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var late = await client.RefreshAsync(lost.RefreshToken);

        (await late.Response.ErrorCodeAsync()).Should().Be("Auth.RefreshTokenReused");
        (await client.RefreshAsync(other.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Grace_is_used_once_per_token()
    {
        var client = NewClient();
        var (_, _, old, _) = await RotatedAsync(client);
        (await client.RefreshAsync(old)).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        (await (await client.RefreshAsync(old)).Response.ErrorCodeAsync()).Should().Be("Auth.RefreshTokenReused");
    }

    [Fact]
    public async Task After_the_window_it_is_reuse()
    {
        var client = NewClient();
        var (userId, other, old, _) = await RotatedAsync(client);
        await _data.ExecuteAsync(db => db.RefreshTokens
            .Where(t => t.RevokeReason == SessionRevokeReason.Rotated && db.UserSessions.Any(s => s.Id == t.SessionId && s.UserId == userId))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, DateTime.UtcNow.AddSeconds(-11))));

        (await (await client.RefreshAsync(old)).Response.ErrorCodeAsync()).Should().Be("Auth.RefreshTokenReused");
        (await client.RefreshAsync(other.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task When_the_successor_was_used_it_is_reuse()
    {
        var client = NewClient();
        var (_, _, old, lost) = await RotatedAsync(client);
        (await client.RefreshAsync(lost.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        (await (await client.RefreshAsync(old)).Response.ErrorCodeAsync()).Should().Be("Auth.RefreshTokenReused");
    }

    [Fact]
    public async Task Another_browser_gets_no_grace()
    {
        var client = NewClient();
        var (_, _, old, _) = await RotatedAsync(client);

        var thief = NewClient("curl/8.12.0");
        (await (await thief.RefreshAsync(old)).Response.ErrorCodeAsync()).Should().Be("Auth.RefreshTokenReused");
    }

    [Fact]
    public async Task A_token_ended_by_logout_stays_invalid()
    {
        var client = NewClient();
        var user = await _data.CreateUserAsync();
        var signIn = await client.LoginAsync(user.Email!);
        using (var logout = AuthApi.CookieRequest(HttpMethod.Post, "/api/auth/logout", signIn.RefreshToken, accessToken: signIn.AccessToken))
            (await client.SendAsync(logout)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await (await client.RefreshAsync(signIn.RefreshToken)).Response.ErrorCodeAsync()).Should().Be("Auth.InvalidRefreshToken");
    }

    [Fact]
    public async Task Two_refreshes_racing_with_one_token_both_succeed_and_only_the_last_token_lives()
    {
        var client = NewClient();
        var user = await _data.CreateUserAsync();
        var signIn = await client.LoginAsync(user.Email!);

        var results = await Task.WhenAll(client.RefreshAsync(signIn.RefreshToken), client.RefreshAsync(signIn.RefreshToken));

        results.Should().OnlyContain(r => r.Response.StatusCode == HttpStatusCode.OK);
        var tokens = await TokensAsync(user.Id);
        tokens.Count(t => t.RevokedAtUtc == null).Should().Be(1);
        tokens.Should().ContainSingle(t => t.RevokeReason == SessionRevokeReason.Superseded);
    }

    [Fact]
    public async Task A_window_of_zero_turns_grace_off()
    {
        await using var off = factory.WithWebHostBuilder(b => b.UseSetting("RefreshTokens:GraceSeconds", "0"));
        var client = WithAgent(off.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false }));
        var user = await _data.CreateUserAsync();
        var signIn = await client.LoginAsync(user.Email!);
        (await client.RefreshAsync(signIn.RefreshToken)).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        (await (await client.RefreshAsync(signIn.RefreshToken)).Response.ErrorCodeAsync()).Should().Be("Auth.RefreshTokenReused");
    }
}
