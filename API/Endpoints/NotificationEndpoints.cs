using API.Security;
using Application.Abstractions.Pagination;
using Application.DTOs.Notifications;
using Application.Features.Notifications;
using Domain.Constants;
using Infrastructure.Authorization;

namespace API.Endpoints;

/// <summary>
/// Feature 04 (05-api §1–§6, 09 §8): my notifications, my preferences, catalog, my open actions; another user's
/// preferences; organisation defaults, reminder policies, working time and the email delivery log.
/// </summary>
internal sealed class NotificationEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var self = new SelfScopedAttribute();

        // ── §1 my notifications ──
        var mine = app.MapGroup("/api/notifications").WithTags("Notifications").RequireAuthorization();
        mine.MapGet("/", ListAsync).WithMetadata(self).RequireRateLimiting(RateLimitPolicies.NotificationRead)
            .WithSummary("My notifications, newest first.").Produces<PagedResult<NotificationItem>>().ProducesProblem(400);
        mine.MapGet("/unread-count", UnreadCountAsync).WithMetadata(self).RequireRateLimiting(RateLimitPolicies.NotificationRead)
            .WithSummary("Unread notifications and open actions.").Produces<UnreadCountResponse>();
        mine.MapPost("/{id:guid}/read", (Guid id, ICommandHandler<MarkNotificationReadCommand> h, CancellationToken ct) => MarkAsync(id, true, h, ct))
            .WithMetadata(self).RequireRateLimiting(RateLimitPolicies.NotificationWrite)
            .WithSummary("Mark one as read.").Produces(204).ProducesProblem(404);
        mine.MapPost("/{id:guid}/unread", (Guid id, ICommandHandler<MarkNotificationReadCommand> h, CancellationToken ct) => MarkAsync(id, false, h, ct))
            .WithMetadata(self).RequireRateLimiting(RateLimitPolicies.NotificationWrite)
            .WithSummary("Mark one as unread.").Produces(204).ProducesProblem(404);
        mine.MapPost("/read-all", ReadAllAsync).WithMetadata(self).RequireRateLimiting(RateLimitPolicies.NotificationWrite)
            .WithSummary("Mark all (or one category) as read.").Produces(204).ProducesProblem(400);
        mine.MapPost("/read-by-link", ReadByLinkAsync).WithMetadata(self).RequireRateLimiting(RateLimitPolicies.NotificationWrite)
            .WithSummary("Mark as read every notification about the record just opened.").Produces<ReadByLinkResponse>().ProducesProblem(400);
        mine.MapDelete("/{id:guid}", DeleteAsync).WithMetadata(self).RequireRateLimiting(RateLimitPolicies.NotificationWrite)
            .WithSummary("Remove one from my list.").Produces(204).ProducesProblem(404);
        mine.MapGet("/actions", MyActionsAsync).WithMetadata(self).RequireRateLimiting(RateLimitPolicies.NotificationRead)
            .WithSummary("Items waiting for my action, most urgent first.").Produces<IReadOnlyList<PendingActionItem>>();
        mine.MapGet("/catalog", CatalogAsync).WithMetadata(new AnyAuthenticatedUserAttribute())
            .WithSummary("Notification types, categories and channels.").Produces<NotificationCatalogResponse>();

        // ── §2 my preferences ──
        var prefs = app.MapGroup("/api/notifications/preferences").WithTags("Notifications").RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicies.NotificationWrite);
        prefs.MapGet("/", (IQueryHandler<GetNotificationPreferencesQuery, PreferencesView> h, CancellationToken ct) => GetPrefsAsync(null, h, ct))
            .WithMetadata(self).WithSummary("My notification preferences.").Produces<PreferencesView>();
        prefs.MapPut("/", ([FromBody] IReadOnlyList<PreferenceChange> changes, ICommandHandler<SetNotificationPreferencesCommand, PreferencesView> h, CancellationToken ct) =>
                SetPrefsAsync(null, changes, h, ct))
            .WithMetadata(self).WithSummary("Change one or more of my preferences.")
            .Produces<PreferencesView>().ProducesProblem(400).ProducesProblem(409);
        prefs.MapPut("/email-pause", ([FromBody] EmailPauseRequest request, ICommandHandler<SetEmailPauseCommand, PreferencesView> h, CancellationToken ct) =>
                PauseAsync(null, request, h, ct))
            .WithMetadata(self).WithSummary("Pause / resume optional emails.").Produces<PreferencesView>();
        prefs.MapPost("/reset", (ICommandHandler<ResetNotificationPreferencesCommand, PreferencesView> h, CancellationToken ct) => ResetPrefsAsync(null, h, ct))
            .WithMetadata(self).WithSummary("Back to the defaults.").Produces<PreferencesView>();

        // ── §4 another user's preferences ──
        var manage = new HasPermissionAttribute(Permissions.Notifications.ManageUserPreferences);
        var other = app.MapGroup("/api/users/{id:guid}/notification-preferences").WithTags("Notifications").RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicies.NotificationWrite);
        other.MapGet("/", (Guid id, IQueryHandler<GetNotificationPreferencesQuery, PreferencesView> h, CancellationToken ct) => GetPrefsAsync(id, h, ct))
            .WithMetadata(manage).WithSummary("Preferences of a person, as they see them.").Produces<PreferencesView>().ProducesProblem(404);
        other.MapPut("/", (Guid id, [FromBody] IReadOnlyList<PreferenceChange> changes, ICommandHandler<SetNotificationPreferencesCommand, PreferencesView> h, CancellationToken ct) =>
                SetPrefsAsync(id, changes, h, ct))
            .WithMetadata(manage).WithSummary("Change a person's preferences.")
            .Produces<PreferencesView>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        other.MapPut("/email-pause", (Guid id, [FromBody] EmailPauseRequest request, ICommandHandler<SetEmailPauseCommand, PreferencesView> h, CancellationToken ct) =>
                PauseAsync(id, request, h, ct))
            .WithMetadata(manage).WithSummary("Pause / resume a person's optional emails.").Produces<PreferencesView>().ProducesProblem(404);
        other.MapPost("/reset", (Guid id, ICommandHandler<ResetNotificationPreferencesCommand, PreferencesView> h, CancellationToken ct) => ResetPrefsAsync(id, h, ct))
            .WithMetadata(manage).WithSummary("Reset a person's preferences to the defaults.").Produces<PreferencesView>().ProducesProblem(404);

        // ── §3 organisation defaults, 09 §8 policies + working time ──
        var configure = new HasPermissionAttribute(Permissions.Notifications.Configure);
        var admin = app.MapGroup("/api/admin/notifications").WithTags("Notification settings").RequireAuthorization();
        admin.MapGet("/types", TypesAsync).WithMetadata(configure)
            .WithSummary("Every type with its organisation default and lock.").Produces<IReadOnlyList<TypeSettingsView>>();
        admin.MapPut("/types/{type}", SetTypeAsync).WithMetadata(configure)
            .WithSummary("Set the organisation default / lock of a type.").Produces<TypeSettingsView>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        admin.MapPost("/types/{type}/reset", ResetTypeAsync).WithMetadata(configure)
            .WithSummary("Back to the catalog default, unlocked.").Produces<TypeSettingsView>().ProducesProblem(404);
        admin.MapGet("/action-policies", PoliciesAsync).WithMetadata(configure)
            .WithSummary("Reminder policy per priority.").Produces<IReadOnlyList<ActionPolicyView>>();
        admin.MapPut("/action-policies/{priority}", SetPolicyAsync).WithMetadata(configure)
            .WithSummary("Change the reminder policy of a priority.").Produces<ActionPolicyView>().ProducesProblem(400).ProducesProblem(404);
        admin.MapGet("/actions", OpenActionsAsync).WithMetadata(configure)
            .WithSummary("Open actions of everyone (who is late).").Produces<IReadOnlyList<AdminPendingActionItem>>();
        admin.MapGet("/working-time", WorkingTimeAsync).WithMetadata(configure)
            .WithSummary("Working days, hours, time zone and non-working dates.").Produces<WorkingTimeView>();
        admin.MapPut("/working-time", SetWorkingTimeAsync).WithMetadata(configure)
            .WithSummary("Change the working week and time zone.").Produces<WorkingTimeView>().ProducesProblem(400);
        admin.MapPost("/working-time/non-working-days", AddDayAsync).WithMetadata(configure)
            .WithSummary("Add a non-working date.").Produces<WorkingTimeView>(201).ProducesProblem(400).ProducesProblem(409);
        admin.MapDelete("/working-time/non-working-days/{date}", RemoveDayAsync).WithMetadata(configure)
            .WithSummary("Remove a non-working date.").Produces(204).ProducesProblem(404);

        // ── §5 email delivery log ──
        var view = new HasPermissionAttribute(Permissions.Notifications.ViewDeliveries);
        admin.MapGet("/deliveries", DeliveriesAsync).WithMetadata(view)
            .WithSummary("Email delivery log (range ≤ 92 days).").Produces<PagedResult<EmailDeliveryItem>>().ProducesProblem(400);
        admin.MapGet("/deliveries/summary", SummaryAsync).WithMetadata(view)
            .WithSummary("Queued / retrying / failed / sent counts.").Produces<EmailDeliverySummary>();
        admin.MapPost("/deliveries/{id:guid}/resend", ResendAsync).WithMetadata(view).RequireRateLimiting(RateLimitPolicies.EmailResend)
            .WithSummary("Queue a failed email again.").Produces(202).ProducesProblem(404).ProducesProblem(409);
    }

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();
    private static IResult NoContent(Result r) => r.IsSuccess ? Results.NoContent() : r.ToProblem();

    private static async Task<IResult> ListAsync([AsParameters] NotificationListQuery query,
        IQueryHandler<GetMyNotificationsQuery, PagedResult<NotificationItem>> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new GetMyNotificationsQuery(query), ct));

    private static async Task<IResult> UnreadCountAsync(IQueryHandler<GetUnreadCountQuery, UnreadCountResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new GetUnreadCountQuery(), ct));

    private static async Task<IResult> MarkAsync(Guid id, bool read, ICommandHandler<MarkNotificationReadCommand> h, CancellationToken ct) =>
        NoContent(await h.HandleAsync(new MarkNotificationReadCommand(id, read), ct));

    private static async Task<IResult> ReadAllAsync([FromBody] ReadAllRequest? request, ICommandHandler<MarkAllNotificationsReadCommand> h, CancellationToken ct) =>
        NoContent(await h.HandleAsync(new MarkAllNotificationsReadCommand(request?.Category), ct));

    private static async Task<IResult> ReadByLinkAsync([FromBody] ReadByLinkRequest request,
        ICommandHandler<ReadNotificationsByLinkCommand, ReadByLinkResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new ReadNotificationsByLinkCommand(request.Link), ct));

    private static async Task<IResult> DeleteAsync(Guid id, ICommandHandler<DeleteNotificationCommand> h, CancellationToken ct) =>
        NoContent(await h.HandleAsync(new DeleteNotificationCommand(id), ct));

    private static async Task<IResult> MyActionsAsync(IQueryHandler<GetMyActionsQuery, IReadOnlyList<PendingActionItem>> h, string? kinds, CancellationToken ct) =>
        Ok(await h.HandleAsync(new GetMyActionsQuery(string.IsNullOrWhiteSpace(kinds)
            ? null : [.. kinds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(20)]), ct));

    private static async Task<IResult> CatalogAsync(IQueryHandler<GetNotificationCatalogQuery, NotificationCatalogResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new GetNotificationCatalogQuery(), ct));

    private static async Task<IResult> GetPrefsAsync(Guid? userId, IQueryHandler<GetNotificationPreferencesQuery, PreferencesView> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new GetNotificationPreferencesQuery(userId), ct));

    private static async Task<IResult> SetPrefsAsync(Guid? userId, IReadOnlyList<PreferenceChange> changes,
        ICommandHandler<SetNotificationPreferencesCommand, PreferencesView> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new SetNotificationPreferencesCommand(userId, changes), ct));

    private static async Task<IResult> PauseAsync(Guid? userId, EmailPauseRequest request, ICommandHandler<SetEmailPauseCommand, PreferencesView> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new SetEmailPauseCommand(userId, request.Paused), ct));

    private static async Task<IResult> ResetPrefsAsync(Guid? userId, ICommandHandler<ResetNotificationPreferencesCommand, PreferencesView> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new ResetNotificationPreferencesCommand(userId), ct));

    private static async Task<IResult> TypesAsync(IQueryHandler<GetNotificationTypeSettingsQuery, IReadOnlyList<TypeSettingsView>> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new GetNotificationTypeSettingsQuery(), ct));

    private static async Task<IResult> SetTypeAsync(string type, [FromBody] TypeSettingsRequest request,
        ICommandHandler<SetNotificationTypeSettingsCommand, TypeSettingsView> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new SetNotificationTypeSettingsCommand(type, request), ct));

    private static async Task<IResult> ResetTypeAsync(string type, ICommandHandler<ResetNotificationTypeSettingsCommand, TypeSettingsView> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new ResetNotificationTypeSettingsCommand(type), ct));

    private static async Task<IResult> PoliciesAsync(IQueryHandler<GetActionPoliciesQuery, IReadOnlyList<ActionPolicyView>> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new GetActionPoliciesQuery(), ct));

    private static async Task<IResult> SetPolicyAsync(string priority, [FromBody] ActionPolicyRequest request,
        ICommandHandler<SetActionPolicyCommand, ActionPolicyView> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new SetActionPolicyCommand(priority, request), ct));

    private static async Task<IResult> OpenActionsAsync(string? priority, bool? escalated, Guid? assigneeId,
        IQueryHandler<GetOpenActionsQuery, IReadOnlyList<AdminPendingActionItem>> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new GetOpenActionsQuery(priority, escalated, assigneeId), ct));

    private static async Task<IResult> WorkingTimeAsync(IQueryHandler<GetWorkingTimeQuery, WorkingTimeView> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new GetWorkingTimeQuery(), ct));

    private static async Task<IResult> SetWorkingTimeAsync([FromBody] WorkingTimeRequest request,
        ICommandHandler<SetWorkingTimeCommand, WorkingTimeView> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new SetWorkingTimeCommand(request), ct));

    private static async Task<IResult> AddDayAsync([FromBody] NonWorkingDayRequest request,
        ICommandHandler<AddNonWorkingDayCommand, WorkingTimeView> h, CancellationToken ct)
    {
        var result = await h.HandleAsync(new AddNonWorkingDayCommand(request), ct);
        return result.IsSuccess ? Results.Created("/api/admin/notifications/working-time", result.Value) : result.ToProblem();
    }

    private static async Task<IResult> RemoveDayAsync(DateOnly date, ICommandHandler<RemoveNonWorkingDayCommand, WorkingTimeView> h, CancellationToken ct)
    {
        var result = await h.HandleAsync(new RemoveNonWorkingDayCommand(date), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> DeliveriesAsync([AsParameters] EmailDeliveryQuery query,
        IQueryHandler<GetEmailDeliveriesQuery, PagedResult<EmailDeliveryItem>> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new GetEmailDeliveriesQuery(query), ct));

    private static async Task<IResult> SummaryAsync(IQueryHandler<GetEmailDeliverySummaryQuery, EmailDeliverySummary> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new GetEmailDeliverySummaryQuery(), ct));

    private static async Task<IResult> ResendAsync(Guid id, ICommandHandler<ResendEmailDeliveryCommand> h, CancellationToken ct)
    {
        var result = await h.HandleAsync(new ResendEmailDeliveryCommand(id), ct);
        return result.IsSuccess ? Results.Accepted() : result.ToProblem();
    }
}
