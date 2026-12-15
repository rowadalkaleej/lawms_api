namespace Domain.Errors;

public static class NotificationErrors
{
    public static readonly Error NotFound = Error.NotFound("Notification.NotFound", "The notification was not found.");
    public static readonly Error UnknownType = Error.BadRequest("Notification.UnknownType", "The notification type does not exist.");
    public static readonly Error UnknownChannel = Error.BadRequest("Notification.UnknownChannel", "The channel must be 'in_app' or 'email'.");
    public static readonly Error ChannelNotSupported = Error.BadRequest("Notification.ChannelNotSupported", "This notification type is not sent on that channel.");
    public static readonly Error ChannelMandatory = Error.Conflict("Notification.ChannelMandatory", "This channel is always on for this notification type.");
    public static readonly Error ChannelLocked = Error.Conflict("Notification.ChannelLocked", "Your administrator has locked this setting.");
    public static readonly Error UserNotFound = Error.NotFound("Notification.UserNotFound", "The user was not found.");
    public static readonly Error LinkInvalid = Error.BadRequest("Notification.LinkInvalid", "The link must be an app route starting with '/'.");
}

public static class EmailDeliveryErrors
{
    public static readonly Error NotFound = Error.NotFound("EmailDelivery.NotFound", "The email was not found.");
    public static readonly Error NotFailed = Error.Conflict("EmailDelivery.NotFailed", "Only a failed email can be sent again.");
    public static readonly Error RecipientInactive = Error.Conflict("EmailDelivery.RecipientInactive", "The recipient is deactivated or has no email address.");
}

public static class ActionPolicyErrors
{
    public static readonly Error UnknownPriority = Error.NotFound("ActionPolicy.UnknownPriority", "The priority does not exist.");
    public static readonly Error TimingInvalid = Error.BadRequest("ActionPolicy.TimingInvalid", "Timing must be 'working_time' or 'any_time'.");
    public static readonly Error TimesInvalid = Error.BadRequest("ActionPolicy.TimesInvalid",
        "First reminder must be at least 30 minutes, repeats at least 1 hour, and escalation not before the first reminder.");
    public static readonly Error RoleInvalid = Error.BadRequest("ActionPolicy.RoleInvalid", "One or more escalation roles do not exist.");
}

public static class WorkingTimeErrors
{
    public static readonly Error TimeZoneInvalid = Error.BadRequest("WorkingTime.TimeZoneInvalid", "The time zone is not a known IANA time zone.");
    public static readonly Error WeekInvalid = Error.BadRequest("WorkingTime.WeekInvalid",
        "The week must list the 7 days once, with at least one working day, and each working day must start before it ends with at least one hour.");
    public static readonly Error DateInvalid = Error.BadRequest("WorkingTime.DateInvalid", "The date must be from today up to two years ahead.");
    public static readonly Error DateExists = Error.Conflict("WorkingTime.DateExists", "This date is already a non-working day.");
    public static readonly Error DateNotFound = Error.NotFound("WorkingTime.DateNotFound", "This date is not a non-working day.");
}
