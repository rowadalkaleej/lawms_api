namespace Domain.Enums;

/// <summary>Where a notification is delivered (feature 04, 03-design §1). Stored as 'in_app' / 'email'.</summary>
[Flags]
public enum NotificationChannel
{
    None = 0,
    InApp = 1,
    Email = 2,
}

public static class NotificationChannels
{
    public const string InAppCode = "in_app";
    public const string EmailCode = "email";

    public static IReadOnlyList<NotificationChannel> Each { get; } = [NotificationChannel.InApp, NotificationChannel.Email];

    public static string ToCode(NotificationChannel channel) => channel switch
    {
        NotificationChannel.InApp => InAppCode,
        NotificationChannel.Email => EmailCode,
        _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "A single channel is expected."),
    };

    public static bool TryParse(string? code, out NotificationChannel channel)
    {
        channel = code switch
        {
            InAppCode => NotificationChannel.InApp,
            EmailCode => NotificationChannel.Email,
            _ => NotificationChannel.None,
        };
        return channel != NotificationChannel.None;
    }
}

/// <summary>Why a channel is on or off for a user (03-design §3); shown next to every switch.</summary>
public enum PreferenceReason
{
    NotSupported,
    Mandatory,
    Locked,
    EmailPaused,
    Mine,
    OrganisationDefault,
    CatalogDefault,
}
