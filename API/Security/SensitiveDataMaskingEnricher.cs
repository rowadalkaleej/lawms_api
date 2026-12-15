using System.Text.RegularExpressions;
using Serilog.Core;
using Serilog.Events;

namespace API.Security;

/// <summary>
/// R6: masks bearer tokens, JWTs and the refresh cookie in any string log property (e.g. a header
/// value that ends up in a log line). The code never logs them on purpose; this is the safety net.
/// </summary>
internal sealed partial class SensitiveDataMaskingEnricher : ILogEventEnricher
{
    private const string Mask = "***";

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        foreach (var (key, value) in logEvent.Properties.ToList())
        {
            if (value is ScalarValue { Value: string text } && MaskText(text) is { } masked)
                logEvent.AddOrUpdateProperty(new LogEventProperty(key, new ScalarValue(masked)));
        }
    }

    internal static string? MaskText(string text)
    {
        var masked = Bearer().Replace(text, "Bearer " + Mask);
        masked = Jwt().Replace(masked, Mask);
        masked = RefreshCookieValue().Replace(masked, "$1" + Mask);
        masked = AccessTokenQuery().Replace(masked, "$1" + Mask);   // SignalR negotiate / connect URLs (feature 04)
        return ReferenceEquals(masked, text) || masked == text ? null : masked;
    }

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-_\.=]+", RegexOptions.IgnoreCase)]
    private static partial Regex Bearer();

    [GeneratedRegex(@"eyJ[A-Za-z0-9\-_]+\.[A-Za-z0-9\-_]+\.[A-Za-z0-9\-_]+")]
    private static partial Regex Jwt();

    [GeneratedRegex(@"(__Secure-lawms_rt=)[^;\s]+")]
    private static partial Regex RefreshCookieValue();

    [GeneratedRegex(@"([?&]access_token=)[^&\s]+", RegexOptions.IgnoreCase)]
    private static partial Regex AccessTokenQuery();
}
