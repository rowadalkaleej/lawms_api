using System.ComponentModel.DataAnnotations;

namespace Infrastructure.Email;

public sealed class EmailOptions : IValidatableObject
{
    public const string SectionName = "Email";
    public const string ProviderSmtp = "Smtp";
    public const string ProviderLogOnly = "LogOnly";

    /// <summary><c>Smtp</c> or <c>LogOnly</c> (Development: logs recipient and subject only, never the body).</summary>
    [Required] public string Provider { get; init; } = ProviderSmtp;
    public SmtpSettings Smtp { get; init; } = new();

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Provider is not (ProviderSmtp or ProviderLogOnly))
            yield return new ValidationResult($"{SectionName}:Provider must be '{ProviderSmtp}' or '{ProviderLogOnly}'.", [nameof(Provider)]);
        if (Provider == ProviderSmtp && (string.IsNullOrWhiteSpace(Smtp.Host) || string.IsNullOrWhiteSpace(Smtp.From)))
            yield return new ValidationResult($"{SectionName}:Smtp:Host and From are required when Provider is Smtp.", [nameof(Smtp)]);
    }
}

public sealed class SmtpSettings
{
    public string Host { get; init; } = string.Empty;
    public int Port { get; init; } = 587;
    public bool EnableSsl { get; init; } = true;
    public string From { get; init; } = string.Empty;
    public string? UserName { get; init; }
    /// <summary>From secrets only.</summary>
    public string? Password { get; init; }
}

public sealed class FrontendOptions
{
    public const string SectionName = "Frontend";

    /// <summary>Absolute URL of the SPA reset page; the API appends <c>?email=…&amp;token=…</c>.</summary>
    [Required, Url] public string ResetPasswordUrl { get; init; } = string.Empty;

    /// <summary>Absolute origin of the SPA for links in notification emails (feature 04). Empty = origin of ResetPasswordUrl.</summary>
    public string? AppUrl { get; init; }

    public string Origin => (string.IsNullOrWhiteSpace(AppUrl) ? new Uri(ResetPasswordUrl).GetLeftPart(UriPartial.Authority) : AppUrl).TrimEnd('/');
}
