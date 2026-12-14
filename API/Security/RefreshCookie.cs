using Infrastructure.Authentication;

namespace API.Security;

/// <summary>Writes the refresh cookie with fixed attributes (R8). The value never appears anywhere else.</summary>
internal static class RefreshCookie
{
    public static string? Read(HttpRequest request) =>
        request.Cookies.TryGetValue(RefreshTokenOptions.CookieName, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : null;

    public static void Write(HttpResponse response, string rawToken, DateTime expiresAtUtc, TimeProvider time)
    {
        var maxAge = expiresAtUtc - time.GetUtcNow().UtcDateTime;
        response.Cookies.Append(RefreshTokenOptions.CookieName, rawToken, Options(maxAge > TimeSpan.Zero ? maxAge : TimeSpan.Zero));
    }

    public static void Clear(HttpResponse response) =>
        response.Cookies.Append(RefreshTokenOptions.CookieName, string.Empty, Options(TimeSpan.Zero));

    private static CookieOptions Options(TimeSpan maxAge) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = RefreshTokenOptions.CookiePath,
        MaxAge = maxAge,
        IsEssential = true,
        // No Domain: host-only cookie.
    };
}
