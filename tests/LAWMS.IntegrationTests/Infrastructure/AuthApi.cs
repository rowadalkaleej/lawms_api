using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Application.DTOs.Auths;
using Infrastructure.Authentication;

namespace LAWMS.IntegrationTests.Infrastructure;

public sealed record SignIn(HttpResponseMessage Response, AuthResponse? Body, string? RefreshToken, string? SetCookie)
{
    public string AccessToken => Body?.AccessToken ?? throw new InvalidOperationException($"No access token: {Response.StatusCode}");
}

/// <summary>Calls the auth endpoints the way the SPA does (cookie + Origin + CSRF header).</summary>
public static class AuthApi
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<SignIn> LoginAsync(this HttpClient client, string email, string password = TestDataBuilder.Password)
    {
        var response = await client.PostAsJsonAsync("/api/auth/login", new { email, password });
        return await ReadSignInAsync(response);
    }

    public static async Task<SignIn> RefreshAsync(
        this HttpClient client, string? refreshToken, string? origin = LawmsApiFactory.FrontendOrigin, bool csrfHeader = true)
    {
        using var request = CookieRequest(HttpMethod.Post, "/api/auth/refresh-token", refreshToken, origin, csrfHeader);
        var response = await client.SendAsync(request);
        return await ReadSignInAsync(response);
    }

    public static HttpRequestMessage CookieRequest(
        HttpMethod method, string url, string? refreshToken, string? origin = LawmsApiFactory.FrontendOrigin,
        bool csrfHeader = true, string? accessToken = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (refreshToken is not null)
            request.Headers.Add("Cookie", $"{RefreshTokenOptions.CookieName}={refreshToken}");
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        if (csrfHeader)
            request.Headers.Add("X-LAWMS-CSRF", "1");
        if (accessToken is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return request;
    }

    public static HttpRequestMessage Bearer(HttpMethod method, string url, string accessToken, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (body is not null)
            request.Content = JsonContent.Create(body, options: Json);
        return request;
    }

    public static Task<HttpResponseMessage> SendAsBearerAsync(
        this HttpClient client, HttpMethod method, string url, string accessToken, object? body = null) =>
        client.SendAsync(Bearer(method, url, accessToken, body));

    public static async Task<string?> ErrorCodeAsync(this HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(text))
            return null;
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    public static string? SetCookieHeader(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.FirstOrDefault(v => v.StartsWith(RefreshTokenOptions.CookieName + "=", StringComparison.Ordinal))
            : null;

    private static async Task<SignIn> ReadSignInAsync(HttpResponseMessage response)
    {
        var setCookie = SetCookieHeader(response);
        string? token = null;
        if (setCookie is not null)
        {
            var value = setCookie.Split(';')[0][(RefreshTokenOptions.CookieName.Length + 1)..];
            token = value.Length > 0 ? value : null;
        }

        AuthResponse? body = null;
        if (response.IsSuccessStatusCode)
            body = await response.Content.ReadFromJsonAsync<AuthResponse>(Json);
        return new SignIn(response, body, token, setCookie);
    }
}
