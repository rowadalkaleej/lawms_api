using Application.Abstractions.Pagination;
using Application.DTOs.Notifications;

namespace Application.Interfaces;

/// <summary>The caller's own notifications (feature 04, 05-api §1). Every query is filtered by the caller's id.</summary>
public interface INotificationInbox
{
    Task<PagedResult<NotificationItem>> ListAsync(NotificationListQuery query, CancellationToken ct = default);
    Task<UnreadCountResponse> UnreadCountAsync(CancellationToken ct = default);
    Task<Result> MarkReadAsync(Guid id, bool read, CancellationToken ct = default);
    Task<Result> MarkAllReadAsync(string? category, CancellationToken ct = default);
    Task<ReadByLinkResponse> ReadByLinkAsync(string link, CancellationToken ct = default);
    Task<Result> DeleteAsync(Guid id, CancellationToken ct = default);
    /// <param name="kinds">Optional filter (feature 07 C7: the inbox reviews tab asks for task.review and work_item.closure_approval).</param>
    Task<IReadOnlyList<PendingActionItem>> MyActionsAsync(IReadOnlyList<string>? kinds = null, CancellationToken ct = default);
}

/// <summary>Preferences of the caller (userId null) or of another user (admin, Q9) (05-api §2, §4).</summary>
public interface INotificationPreferenceService
{
    Task<Result<PreferencesView>> GetAsync(Guid? userId, CancellationToken ct = default);
    Task<Result<PreferencesView>> SetAsync(Guid? userId, IReadOnlyList<PreferenceChange> changes, CancellationToken ct = default);
    Task<Result<PreferencesView>> SetEmailPauseAsync(Guid? userId, bool paused, CancellationToken ct = default);
    Task<Result<PreferencesView>> ResetAsync(Guid? userId, CancellationToken ct = default);
}

/// <summary>Organisation defaults, locks, action-required policies and working time (05-api §3, 09 §8).</summary>
public interface INotificationSettingsService
{
    NotificationCatalogResponse Catalog();
    Task<IReadOnlyList<TypeSettingsView>> GetTypesAsync(CancellationToken ct = default);
    Task<Result<TypeSettingsView>> SetTypeAsync(string type, TypeSettingsRequest request, CancellationToken ct = default);
    Task<Result<TypeSettingsView>> ResetTypeAsync(string type, CancellationToken ct = default);

    Task<IReadOnlyList<ActionPolicyView>> GetPoliciesAsync(CancellationToken ct = default);
    Task<Result<ActionPolicyView>> SetPolicyAsync(string priority, ActionPolicyRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<AdminPendingActionItem>> OpenActionsAsync(string? priority, bool? escalated, Guid? assigneeId, CancellationToken ct = default);

    Task<WorkingTimeView> GetWorkingTimeAsync(CancellationToken ct = default);
    Task<Result<WorkingTimeView>> SetWorkingTimeAsync(WorkingTimeRequest request, CancellationToken ct = default);
    Task<Result<WorkingTimeView>> AddNonWorkingDayAsync(NonWorkingDayRequest request, CancellationToken ct = default);
    Task<Result<WorkingTimeView>> RemoveNonWorkingDayAsync(DateOnly date, CancellationToken ct = default);
}

/// <summary>Email delivery log for administrators (05-api §5).</summary>
public interface IEmailDeliveryService
{
    Task<Result<PagedResult<EmailDeliveryItem>>> ListAsync(EmailDeliveryQuery query, CancellationToken ct = default);
    Task<EmailDeliverySummary> SummaryAsync(CancellationToken ct = default);
    Task<Result> ResendAsync(Guid id, CancellationToken ct = default);
}
