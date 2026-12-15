using Application.DTOs.Admin;
using Application.DTOs.Auths;

namespace Application.DTOs.Notifications;

// ── my notifications (05-api §1) ──
public sealed record NotificationItem(
    Guid Id, string Type, string Category, string Title, string? Body, string? Link,
    bool IsHighPriority, bool IsRead, DateTime CreatedAtUtc, DateTime? ReadAtUtc, UserReference? Actor);

public sealed record NotificationListQuery(bool UnreadOnly = false, string? Category = null, int Page = 1, int PageSize = 20);

public sealed record UnreadCountResponse(int Count, int ActionCount);

public sealed record ReadAllRequest(string? Category);

public sealed record ReadByLinkRequest(string Link);

public sealed record ReadByLinkResponse(int Marked);

// ── preferences (05-api §2, §4) ──
public sealed record ChannelState(bool Enabled, string Reason, bool Editable, bool DefaultEnabled);

public sealed record PreferenceTypeView(
    string Type, string LabelEn, string LabelAr, string DescriptionEn, string DescriptionAr,
    ChannelState? InApp, ChannelState? Email);

public sealed record PreferenceCategoryView(string Key, string LabelEn, string LabelAr, IReadOnlyList<PreferenceTypeView> Types);

public sealed record PreferencesView(bool EmailPaused, bool HasEmail, IReadOnlyList<PreferenceCategoryView> Categories);

public sealed record PreferenceChange(string Type, string Channel, bool Enabled);

public sealed record EmailPauseRequest(bool Paused);

// ── organisation defaults (05-api §3) ──
public sealed record AdminChannel(bool Enabled, bool Locked, bool Mandatory, bool CatalogDefault);

public sealed record OverrideCounts(int InApp, int Email);

public sealed record TypeSettingsView(
    string Type, string Category, string CategoryLabelEn, string CategoryLabelAr,
    string LabelEn, string LabelAr, string DescriptionEn, string DescriptionAr,
    AdminChannel? InApp, AdminChannel? Email, OverrideCounts UsersOverriding);

public sealed record AdminChannelChange(bool Enabled, bool Locked);

public sealed record TypeSettingsRequest(AdminChannelChange? InApp, AdminChannelChange? Email);

// ── catalog (05-api §6) ──
public sealed record CatalogCategory(string Key, string LabelEn, string LabelAr, int Order);

public sealed record CatalogType(
    string Type, string Category, string LabelEn, string LabelAr, string DescriptionEn, string DescriptionAr,
    IReadOnlyList<string> Channels, bool IsHighPriority);

public sealed record NotificationCatalogResponse(IReadOnlyList<CatalogCategory> Categories, IReadOnlyList<CatalogType> Types);

// ── email delivery log (05-api §5) ──
public sealed record EmailDeliveryQuery(
    string? Status = null, string? Type = null, Guid? RecipientId = null, DateTime? From = null, DateTime? To = null,
    int Page = 1, int PageSize = 50);

public sealed record EmailDeliveryItem(
    Guid Id, string Type, string TypeLabelEn, string TypeLabelAr, UserReference? Recipient, string ToAddress, string Subject,
    string Status, int Attempts, DateTime CreatedAtUtc, DateTime? SentAtUtc, DateTime? NextAttemptAtUtc, string? LastError);

public sealed record EmailDeliverySummary(int Queued, int Retrying, int FailedLast7Days, int SentLast24Hours);

// ── action required (09 §8) ──
public sealed record PendingActionItem(
    Guid Id, string Kind, string Reference, string Title, string Link, string Priority, DateOnly? DueDate,
    DateTime OpenedAtUtc, int WaitingMinutes, bool Escalated, UserReference? AssignedBy);

public sealed record AdminPendingActionItem(
    Guid Id, string Kind, string Reference, string TitleEn, string TitleAr, string Link, string Priority, DateOnly? DueDate,
    DateTime OpenedAtUtc, int WaitingMinutes, int ReminderCount, int EscalationLevel, UserReference Assignee);

public sealed record ActionPolicyView(
    string Priority, bool Enabled, string Timing, int FirstAfterMinutes, int RepeatEveryMinutes, int? EscalateAfterMinutes,
    IReadOnlyList<RoleSummary> EscalationRoles, IReadOnlyList<RoleSummary> SecondEscalationRoles, bool NotifyAssigner, bool IsDefault);

public sealed record ActionPolicyRequest(
    bool Enabled, string Timing, int FirstAfterMinutes, int RepeatEveryMinutes, int? EscalateAfterMinutes,
    IReadOnlyList<Guid> EscalationRoleIds, IReadOnlyList<Guid> SecondEscalationRoleIds, bool NotifyAssigner);

public sealed record WorkingDayDto(int Day, bool On, string Start, string End);

public sealed record NonWorkingDayDto(DateOnly Date, string LabelEn, string LabelAr);

public sealed record WorkingTimeView(
    string TimeZone, IReadOnlyList<WorkingDayDto> Week, IReadOnlyList<NonWorkingDayDto> NonWorkingDays,
    bool IsOpenNow, DateTime? NextOpenAtUtc, bool IsDefault);

public sealed record WorkingTimeRequest(string TimeZone, IReadOnlyList<WorkingDayDto> Week);

public sealed record NonWorkingDayRequest(DateOnly Date, string LabelEn, string LabelAr);
