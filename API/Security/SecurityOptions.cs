namespace API.Security;

public sealed class SecurityOptions
{
    public const string SectionName = "Security";

    /// <summary>Reject plain-HTTP requests to <c>/api/auth/*</c> (R15). Off only in Development / Testing.</summary>
    public bool RequireHttps { get; init; } = true;
}

public static class CsrfHeader
{
    public const string Name = "X-LAWMS-CSRF";
    public const string Value = "1";
}
