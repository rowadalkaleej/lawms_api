namespace Domain.Services;

/// <summary>Effective on / off of one channel for one user, with the reason shown in the UI.</summary>
public readonly record struct ChannelDecision(bool Enabled, PreferenceReason Reason)
{
    public bool Editable => Reason is PreferenceReason.Mine or PreferenceReason.OrganisationDefault or PreferenceReason.CatalogDefault
        or PreferenceReason.EmailPaused;
}

/// <summary>The admin's row for one type and channel, if any.</summary>
public readonly record struct OrganisationSetting(bool Enabled, bool Locked);

/// <summary>
/// The single rule for "does this person get this type on this channel" (feature 04, 03-design §3, N3 / N4).
/// Pure: the dispatcher, the preferences screen and the admin screen all use it.
/// </summary>
public static class PreferenceResolver
{
    public static ChannelDecision Resolve(
        NotificationTypeDefinition type,
        NotificationChannel channel,
        OrganisationSetting? organisation,
        bool? userChoice,
        bool emailPaused)
    {
        if (!type.Supports(channel))
            return new(false, PreferenceReason.NotSupported);
        if (type.IsMandatory(channel))
            return new(true, PreferenceReason.Mandatory);
        if (organisation is { Locked: true } locked)
            return new(locked.Enabled, PreferenceReason.Locked);
        if (channel == NotificationChannel.Email && emailPaused)
            return new(false, PreferenceReason.EmailPaused);
        if (userChoice is { } mine)
            return new(mine, PreferenceReason.Mine);
        if (organisation is { } org)
            return new(org.Enabled, PreferenceReason.OrganisationDefault);
        return new(type.IsDefaultOn(channel), PreferenceReason.CatalogDefault);
    }

    /// <summary>What the user would get without their own choice (used to store choices sparsely, A8).</summary>
    public static bool DefaultFor(NotificationTypeDefinition type, NotificationChannel channel, OrganisationSetting? organisation) =>
        organisation is { } org ? org.Enabled : type.IsDefaultOn(channel);
}
