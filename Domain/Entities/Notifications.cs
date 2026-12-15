namespace Domain.Entities;

/// <summary>Outbox row (feature 04, 04-schema §2): saved in the same transaction as the business change.</summary>
public sealed class NotificationEvent
{
    public const int MaxAttempts = 5;

    public Guid Id { get; private set; }
    public string Type { get; private set; } = string.Empty;
    public Guid? ActorUserId { get; private set; }
    public string Payload { get; private set; } = "{}";
    public string? DedupeKey { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? ProcessedAtUtc { get; private set; }
    public int? RecipientCount { get; private set; }
    public short Attempts { get; private set; }
    public string? LastError { get; private set; }

    private NotificationEvent() { }

    public static NotificationEvent Create(string type, Guid? actorUserId, string payload, string? dedupeKey, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(),
        Type = type,
        ActorUserId = actorUserId,
        Payload = payload,
        DedupeKey = dedupeKey,
        CreatedAtUtc = nowUtc,
    };

    public void MarkProcessed(int recipientCount, DateTime nowUtc)
    {
        ProcessedAtUtc = nowUtc;
        RecipientCount = recipientCount;
        LastError = null;
    }

    public void MarkFailed(string error, DateTime nowUtc)
    {
        Attempts++;
        LastError = error.Length > 500 ? error[..500] : error;
        if (Attempts >= MaxAttempts)
            ProcessedAtUtc = nowUtc;   // give up: never claimed again (logged as an error)
    }
}

/// <summary>One in-app notification for one person (04-schema §3). Text is rendered in their language when created.</summary>
public sealed class Notification
{
    public Guid Id { get; private set; }
    public Guid RecipientUserId { get; private set; }
    public Guid? EventId { get; private set; }
    public string Type { get; private set; } = string.Empty;
    public string Category { get; private set; } = string.Empty;
    public string Title { get; private set; } = string.Empty;
    public string? Body { get; private set; }
    public string? Link { get; private set; }
    public string? SubjectKind { get; private set; }
    public string? SubjectId { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public bool IsHighPriority { get; private set; }
    public string? DedupeKey { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? ReadAtUtc { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }

    private Notification() { }

    public static Notification Create(
        Guid recipientUserId, Guid? eventId, NotificationTypeDefinition type, string title, string? body, string? link,
        string? subjectKind, string? subjectId, Guid? actorUserId, string? dedupeKey, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(),
        RecipientUserId = recipientUserId,
        EventId = eventId,
        Type = type.Key,
        Category = type.Category,
        Title = Clip(title, 200)!,
        Body = Clip(body, 1000),
        Link = IsInAppPath(link) ? Clip(link, 300) : null,
        SubjectKind = subjectKind,
        SubjectId = subjectId,
        ActorUserId = actorUserId,
        IsHighPriority = type.IsHighPriority,
        DedupeKey = dedupeKey,
        CreatedAtUtc = nowUtc,
    };

    public bool IsRead => ReadAtUtc is not null;

    /// <summary>Idempotent: keeps the first read time.</summary>
    public void MarkRead(DateTime nowUtc) => ReadAtUtc ??= nowUtc;

    public void MarkUnread() => ReadAtUtc = null;

    public void Delete(DateTime nowUtc) => DeletedAtUtc ??= nowUtc;

    /// <summary>Only paths inside the app: no scheme, no protocol-relative "//host" or "/\\host", no control characters.</summary>
    public static bool IsInAppPath(string? link) =>
        link is { Length: > 0 } && link[0] == '/' && (link.Length == 1 || (link[1] != '/' && link[1] != '\\'))
        && !link.Any(char.IsControl);

    private static string? Clip(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}

/// <summary>One email to one person with its sending state (04-schema §4).</summary>
public sealed class EmailDelivery
{
    public const string Queued = "queued";
    public const string Sending = "sending";
    public const string Retrying = "retrying";
    public const string Sent = "sent";
    public const string Failed = "failed";

    public static IReadOnlyList<string> Statuses { get; } = [Queued, Sending, Retrying, Sent, Failed];

    /// <summary>Wait after attempt n (1-based) before the next one (03-design §7.2).</summary>
    public static IReadOnlyList<TimeSpan> Backoff { get; } =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1)];

    public Guid Id { get; private set; }
    public Guid? RecipientUserId { get; private set; }
    public Guid? EventId { get; private set; }
    public string Type { get; private set; } = string.Empty;
    public string ToAddress { get; private set; } = string.Empty;
    public string Language { get; private set; } = Languages.Arabic;
    public string Subject { get; private set; } = string.Empty;
    public string? HtmlBody { get; private set; }
    public string Status { get; private set; } = Queued;
    public short Attempts { get; private set; }
    public DateTime NextAttemptAtUtc { get; private set; }
    public DateTime? ClaimedAtUtc { get; private set; }
    public string? LastError { get; private set; }
    public string? DedupeKey { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? SentAtUtc { get; private set; }
    public Guid? ResentById { get; private set; }

    private EmailDelivery() { }

    public static EmailDelivery Create(
        Guid? recipientUserId, Guid? eventId, string type, string toAddress, string language, string subject, string htmlBody,
        string? dedupeKey, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(),
        RecipientUserId = recipientUserId,
        EventId = eventId,
        Type = type,
        ToAddress = toAddress,
        Language = language,
        Subject = subject.Length > 300 ? subject[..300] : subject,
        HtmlBody = htmlBody,
        DedupeKey = dedupeKey,
        CreatedAtUtc = nowUtc,
        NextAttemptAtUtc = nowUtc,
    };

    /// <summary>The recipient changed their email after this was queued: send to the current address only (R6).</summary>
    public void Readdress(string toAddress) => ToAddress = toAddress;

    public void MarkSent(DateTime nowUtc)
    {
        Attempts++;
        Status = Sent;
        SentAtUtc = nowUtc;
        ClaimedAtUtc = null;
        LastError = null;
    }

    public void MarkFailedAttempt(string error, int maxAttempts, DateTime nowUtc)
    {
        Attempts++;
        ClaimedAtUtc = null;
        LastError = error.Length > 500 ? error[..500] : error;
        if (Attempts >= maxAttempts)
        {
            Status = Failed;
            return;
        }
        Status = Retrying;
        NextAttemptAtUtc = nowUtc + Backoff[Math.Min(Attempts, Backoff.Count) - 1];
    }

    /// <summary>The recipient became inactive or lost their address before sending (R6).</summary>
    public void Cancel(string reason)
    {
        Status = Failed;
        ClaimedAtUtc = null;
        LastError = reason;
    }

    public void Resend(Guid byUserId, DateTime nowUtc)
    {
        Status = Queued;
        Attempts = 0;
        NextAttemptAtUtc = nowUtc;
        LastError = null;
        ResentById = byUserId;
    }
}

/// <summary>Organisation default and lock of one type and channel (04-schema §5.1). No row = catalog default.</summary>
public sealed class NotificationTypeSetting
{
    public string Type { get; private set; } = string.Empty;
    public string Channel { get; private set; } = string.Empty;
    public bool IsEnabled { get; private set; }
    public bool IsLocked { get; private set; }
    public Guid UpdatedById { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private NotificationTypeSetting() { }

    public static NotificationTypeSetting Create(string type, NotificationChannel channel, bool enabled, bool locked, Guid by, DateTime nowUtc) =>
        new() { Type = type, Channel = NotificationChannels.ToCode(channel), IsEnabled = enabled, IsLocked = locked, UpdatedById = by, UpdatedAtUtc = nowUtc };

    public void Set(bool enabled, bool locked, Guid by, DateTime nowUtc)
    {
        IsEnabled = enabled;
        IsLocked = locked;
        UpdatedById = by;
        UpdatedAtUtc = nowUtc;
    }
}

/// <summary>A user's own choice for one type and channel (04-schema §5.2). Stored only when it differs from the default.</summary>
public sealed class UserNotificationPreference
{
    public Guid UserId { get; private set; }
    public string Type { get; private set; } = string.Empty;
    public string Channel { get; private set; } = string.Empty;
    public bool IsEnabled { get; private set; }
    public Guid UpdatedById { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private UserNotificationPreference() { }

    public static UserNotificationPreference Create(Guid userId, string type, NotificationChannel channel, bool enabled, Guid by, DateTime nowUtc) =>
        new() { UserId = userId, Type = type, Channel = NotificationChannels.ToCode(channel), IsEnabled = enabled, UpdatedById = by, UpdatedAtUtc = nowUtc };

    public void Set(bool enabled, Guid by, DateTime nowUtc)
    {
        IsEnabled = enabled;
        UpdatedById = by;
        UpdatedAtUtc = nowUtc;
    }
}

/// <summary>Per-user switches (04-schema §5.3).</summary>
public sealed class UserNotificationSettings
{
    public Guid UserId { get; private set; }
    public bool PauseAllEmail { get; private set; }
    public Guid UpdatedById { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private UserNotificationSettings() { }

    public static UserNotificationSettings Create(Guid userId, bool pause, Guid by, DateTime nowUtc) =>
        new() { UserId = userId, PauseAllEmail = pause, UpdatedById = by, UpdatedAtUtc = nowUtc };

    public void SetPause(bool pause, Guid by, DateTime nowUtc)
    {
        PauseAllEmail = pause;
        UpdatedById = by;
        UpdatedAtUtc = nowUtc;
    }
}
