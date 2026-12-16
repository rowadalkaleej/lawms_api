using Application.Abstractions.Pagination;
using Application.DTOs.Notifications;
using Application.Interfaces;

namespace Application.Features.Notifications;

// ── my notifications (05-api §1) ──
public sealed record GetMyNotificationsQuery(NotificationListQuery Query) : IQuery<PagedResult<NotificationItem>>;

internal sealed class GetMyNotificationsQueryValidator : AbstractValidator<GetMyNotificationsQuery>
{
    public GetMyNotificationsQueryValidator()
    {
        RuleFor(x => x.Query.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Query.PageSize).InclusiveBetween(1, 50);
        RuleFor(x => x.Query.Category).MaximumLength(40);
    }
}

internal sealed class GetMyNotificationsQueryHandler(INotificationInbox inbox) : IQueryHandler<GetMyNotificationsQuery, PagedResult<NotificationItem>>
{
    public async Task<Result<PagedResult<NotificationItem>>> HandleAsync(GetMyNotificationsQuery query, CancellationToken ct = default) =>
        Result.Success(await inbox.ListAsync(query.Query, ct));
}

public sealed record GetUnreadCountQuery : IQuery<UnreadCountResponse>;

internal sealed class GetUnreadCountQueryHandler(INotificationInbox inbox) : IQueryHandler<GetUnreadCountQuery, UnreadCountResponse>
{
    public async Task<Result<UnreadCountResponse>> HandleAsync(GetUnreadCountQuery query, CancellationToken ct = default) =>
        Result.Success(await inbox.UnreadCountAsync(ct));
}

public sealed record MarkNotificationReadCommand(Guid Id, bool Read) : ICommand;

internal sealed class MarkNotificationReadCommandHandler(INotificationInbox inbox) : ICommandHandler<MarkNotificationReadCommand>
{
    public Task<Result> HandleAsync(MarkNotificationReadCommand command, CancellationToken ct = default) => inbox.MarkReadAsync(command.Id, command.Read, ct);
}

public sealed record MarkAllNotificationsReadCommand(string? Category) : ICommand;

internal sealed class MarkAllNotificationsReadCommandHandler(INotificationInbox inbox) : ICommandHandler<MarkAllNotificationsReadCommand>
{
    public Task<Result> HandleAsync(MarkAllNotificationsReadCommand command, CancellationToken ct = default) => inbox.MarkAllReadAsync(command.Category, ct);
}

public sealed record ReadNotificationsByLinkCommand(string Link) : ICommand<ReadByLinkResponse>;

internal sealed class ReadNotificationsByLinkCommandValidator : AbstractValidator<ReadNotificationsByLinkCommand>
{
    public ReadNotificationsByLinkCommandValidator() =>
        RuleFor(x => x.Link).NotEmpty().MaximumLength(300).Must(l => l.StartsWith('/')).WithErrorCode("Notification.LinkInvalid");
}

internal sealed class ReadNotificationsByLinkCommandHandler(INotificationInbox inbox) : ICommandHandler<ReadNotificationsByLinkCommand, ReadByLinkResponse>
{
    public async Task<Result<ReadByLinkResponse>> HandleAsync(ReadNotificationsByLinkCommand command, CancellationToken ct = default) =>
        Result.Success(await inbox.ReadByLinkAsync(command.Link, ct));
}

public sealed record DeleteNotificationCommand(Guid Id) : ICommand;

internal sealed class DeleteNotificationCommandHandler(INotificationInbox inbox) : ICommandHandler<DeleteNotificationCommand>
{
    public Task<Result> HandleAsync(DeleteNotificationCommand command, CancellationToken ct = default) => inbox.DeleteAsync(command.Id, ct);
}

public sealed record GetMyActionsQuery(IReadOnlyList<string>? Kinds = null) : IQuery<IReadOnlyList<PendingActionItem>>;

internal sealed class GetMyActionsQueryHandler(INotificationInbox inbox) : IQueryHandler<GetMyActionsQuery, IReadOnlyList<PendingActionItem>>
{
    public async Task<Result<IReadOnlyList<PendingActionItem>>> HandleAsync(GetMyActionsQuery query, CancellationToken ct = default) =>
        Result.Success(await inbox.MyActionsAsync(query.Kinds, ct));
}

public sealed record GetNotificationCatalogQuery : IQuery<NotificationCatalogResponse>;

internal sealed class GetNotificationCatalogQueryHandler(INotificationSettingsService settings) : IQueryHandler<GetNotificationCatalogQuery, NotificationCatalogResponse>
{
    public Task<Result<NotificationCatalogResponse>> HandleAsync(GetNotificationCatalogQuery query, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(settings.Catalog()));
}

// ── preferences: own (UserId null) or another user's (05-api §2, §4) ──
public sealed record GetNotificationPreferencesQuery(Guid? UserId) : IQuery<PreferencesView>;

internal sealed class GetNotificationPreferencesQueryHandler(INotificationPreferenceService preferences) : IQueryHandler<GetNotificationPreferencesQuery, PreferencesView>
{
    public Task<Result<PreferencesView>> HandleAsync(GetNotificationPreferencesQuery query, CancellationToken ct = default) =>
        preferences.GetAsync(query.UserId, ct);
}

public sealed record SetNotificationPreferencesCommand(Guid? UserId, IReadOnlyList<PreferenceChange> Changes) : ICommand<PreferencesView>;

internal sealed class SetNotificationPreferencesCommandValidator : AbstractValidator<SetNotificationPreferencesCommand>
{
    public SetNotificationPreferencesCommandValidator()
    {
        RuleFor(x => x.Changes).NotNull().Must(c => c.Count is > 0 and <= 100).WithMessage("Send between 1 and 100 changes.");
        RuleForEach(x => x.Changes).ChildRules(c =>
        {
            c.RuleFor(x => x.Type).NotEmpty().MaximumLength(80);
            c.RuleFor(x => x.Channel).NotEmpty().MaximumLength(10);
        });
    }
}

internal sealed class SetNotificationPreferencesCommandHandler(INotificationPreferenceService preferences) : ICommandHandler<SetNotificationPreferencesCommand, PreferencesView>
{
    public Task<Result<PreferencesView>> HandleAsync(SetNotificationPreferencesCommand command, CancellationToken ct = default) =>
        preferences.SetAsync(command.UserId, command.Changes, ct);
}

public sealed record SetEmailPauseCommand(Guid? UserId, bool Paused) : ICommand<PreferencesView>;

internal sealed class SetEmailPauseCommandHandler(INotificationPreferenceService preferences) : ICommandHandler<SetEmailPauseCommand, PreferencesView>
{
    public Task<Result<PreferencesView>> HandleAsync(SetEmailPauseCommand command, CancellationToken ct = default) =>
        preferences.SetEmailPauseAsync(command.UserId, command.Paused, ct);
}

public sealed record ResetNotificationPreferencesCommand(Guid? UserId) : ICommand<PreferencesView>;

internal sealed class ResetNotificationPreferencesCommandHandler(INotificationPreferenceService preferences) : ICommandHandler<ResetNotificationPreferencesCommand, PreferencesView>
{
    public Task<Result<PreferencesView>> HandleAsync(ResetNotificationPreferencesCommand command, CancellationToken ct = default) =>
        preferences.ResetAsync(command.UserId, ct);
}

// ── organisation defaults (05-api §3) ──
public sealed record GetNotificationTypeSettingsQuery : IQuery<IReadOnlyList<TypeSettingsView>>;

internal sealed class GetNotificationTypeSettingsQueryHandler(INotificationSettingsService settings) : IQueryHandler<GetNotificationTypeSettingsQuery, IReadOnlyList<TypeSettingsView>>
{
    public async Task<Result<IReadOnlyList<TypeSettingsView>>> HandleAsync(GetNotificationTypeSettingsQuery query, CancellationToken ct = default) =>
        Result.Success(await settings.GetTypesAsync(ct));
}

public sealed record SetNotificationTypeSettingsCommand(string Type, TypeSettingsRequest Request) : ICommand<TypeSettingsView>;

internal sealed class SetNotificationTypeSettingsCommandHandler(INotificationSettingsService settings) : ICommandHandler<SetNotificationTypeSettingsCommand, TypeSettingsView>
{
    public Task<Result<TypeSettingsView>> HandleAsync(SetNotificationTypeSettingsCommand command, CancellationToken ct = default) =>
        settings.SetTypeAsync(command.Type, command.Request, ct);
}

public sealed record ResetNotificationTypeSettingsCommand(string Type) : ICommand<TypeSettingsView>;

internal sealed class ResetNotificationTypeSettingsCommandHandler(INotificationSettingsService settings) : ICommandHandler<ResetNotificationTypeSettingsCommand, TypeSettingsView>
{
    public Task<Result<TypeSettingsView>> HandleAsync(ResetNotificationTypeSettingsCommand command, CancellationToken ct = default) =>
        settings.ResetTypeAsync(command.Type, ct);
}

// ── action required (09 §8) ──
public sealed record GetActionPoliciesQuery : IQuery<IReadOnlyList<ActionPolicyView>>;

internal sealed class GetActionPoliciesQueryHandler(INotificationSettingsService settings) : IQueryHandler<GetActionPoliciesQuery, IReadOnlyList<ActionPolicyView>>
{
    public async Task<Result<IReadOnlyList<ActionPolicyView>>> HandleAsync(GetActionPoliciesQuery query, CancellationToken ct = default) =>
        Result.Success(await settings.GetPoliciesAsync(ct));
}

public sealed record SetActionPolicyCommand(string Priority, ActionPolicyRequest Request) : ICommand<ActionPolicyView>;

internal sealed class SetActionPolicyCommandValidator : AbstractValidator<SetActionPolicyCommand>
{
    public SetActionPolicyCommandValidator()
    {
        RuleFor(x => x.Request.EscalationRoleIds).NotNull().Must(r => r.Count <= 10);
        RuleFor(x => x.Request.SecondEscalationRoleIds).NotNull().Must(r => r.Count <= 10);
        RuleFor(x => x.Request.FirstAfterMinutes).LessThanOrEqualTo(60 * 24 * 60);
        RuleFor(x => x.Request.RepeatEveryMinutes).LessThanOrEqualTo(60 * 24 * 60);
        RuleFor(x => x.Request.EscalateAfterMinutes).LessThanOrEqualTo(60 * 24 * 60);
    }
}

internal sealed class SetActionPolicyCommandHandler(INotificationSettingsService settings) : ICommandHandler<SetActionPolicyCommand, ActionPolicyView>
{
    public Task<Result<ActionPolicyView>> HandleAsync(SetActionPolicyCommand command, CancellationToken ct = default) =>
        settings.SetPolicyAsync(command.Priority, command.Request, ct);
}

public sealed record GetOpenActionsQuery(string? Priority, bool? Escalated, Guid? AssigneeId) : IQuery<IReadOnlyList<AdminPendingActionItem>>;

internal sealed class GetOpenActionsQueryHandler(INotificationSettingsService settings) : IQueryHandler<GetOpenActionsQuery, IReadOnlyList<AdminPendingActionItem>>
{
    public async Task<Result<IReadOnlyList<AdminPendingActionItem>>> HandleAsync(GetOpenActionsQuery query, CancellationToken ct = default) =>
        Result.Success(await settings.OpenActionsAsync(query.Priority, query.Escalated, query.AssigneeId, ct));
}

public sealed record GetWorkingTimeQuery : IQuery<WorkingTimeView>;

internal sealed class GetWorkingTimeQueryHandler(INotificationSettingsService settings) : IQueryHandler<GetWorkingTimeQuery, WorkingTimeView>
{
    public async Task<Result<WorkingTimeView>> HandleAsync(GetWorkingTimeQuery query, CancellationToken ct = default) =>
        Result.Success(await settings.GetWorkingTimeAsync(ct));
}

public sealed record SetWorkingTimeCommand(WorkingTimeRequest Request) : ICommand<WorkingTimeView>;

internal sealed class SetWorkingTimeCommandValidator : AbstractValidator<SetWorkingTimeCommand>
{
    public SetWorkingTimeCommandValidator()
    {
        RuleFor(x => x.Request.TimeZone).NotEmpty().MaximumLength(60);
        RuleFor(x => x.Request.Week).NotNull();
    }
}

internal sealed class SetWorkingTimeCommandHandler(INotificationSettingsService settings) : ICommandHandler<SetWorkingTimeCommand, WorkingTimeView>
{
    public Task<Result<WorkingTimeView>> HandleAsync(SetWorkingTimeCommand command, CancellationToken ct = default) =>
        settings.SetWorkingTimeAsync(command.Request, ct);
}

public sealed record AddNonWorkingDayCommand(NonWorkingDayRequest Request) : ICommand<WorkingTimeView>;

internal sealed class AddNonWorkingDayCommandValidator : AbstractValidator<AddNonWorkingDayCommand>
{
    public AddNonWorkingDayCommandValidator()
    {
        RuleFor(x => x.Request.LabelEn).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Request.LabelAr).NotEmpty().MaximumLength(100);
    }
}

internal sealed class AddNonWorkingDayCommandHandler(INotificationSettingsService settings) : ICommandHandler<AddNonWorkingDayCommand, WorkingTimeView>
{
    public Task<Result<WorkingTimeView>> HandleAsync(AddNonWorkingDayCommand command, CancellationToken ct = default) =>
        settings.AddNonWorkingDayAsync(command.Request, ct);
}

public sealed record RemoveNonWorkingDayCommand(DateOnly Date) : ICommand<WorkingTimeView>;

internal sealed class RemoveNonWorkingDayCommandHandler(INotificationSettingsService settings) : ICommandHandler<RemoveNonWorkingDayCommand, WorkingTimeView>
{
    public Task<Result<WorkingTimeView>> HandleAsync(RemoveNonWorkingDayCommand command, CancellationToken ct = default) =>
        settings.RemoveNonWorkingDayAsync(command.Date, ct);
}

// ── email delivery log (05-api §5) ──
public sealed record GetEmailDeliveriesQuery(EmailDeliveryQuery Query) : IQuery<PagedResult<EmailDeliveryItem>>;

internal sealed class GetEmailDeliveriesQueryValidator : AbstractValidator<GetEmailDeliveriesQuery>
{
    public GetEmailDeliveriesQueryValidator()
    {
        RuleFor(x => x.Query.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Query.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.Query.Type).MaximumLength(80);
        RuleFor(x => x.Query.Status).MaximumLength(12);
    }
}

internal sealed class GetEmailDeliveriesQueryHandler(IEmailDeliveryService deliveries) : IQueryHandler<GetEmailDeliveriesQuery, PagedResult<EmailDeliveryItem>>
{
    public Task<Result<PagedResult<EmailDeliveryItem>>> HandleAsync(GetEmailDeliveriesQuery query, CancellationToken ct = default) =>
        deliveries.ListAsync(query.Query, ct);
}

public sealed record GetEmailDeliverySummaryQuery : IQuery<EmailDeliverySummary>;

internal sealed class GetEmailDeliverySummaryQueryHandler(IEmailDeliveryService deliveries) : IQueryHandler<GetEmailDeliverySummaryQuery, EmailDeliverySummary>
{
    public async Task<Result<EmailDeliverySummary>> HandleAsync(GetEmailDeliverySummaryQuery query, CancellationToken ct = default) =>
        Result.Success(await deliveries.SummaryAsync(ct));
}

public sealed record ResendEmailDeliveryCommand(Guid Id) : ICommand;

internal sealed class ResendEmailDeliveryCommandHandler(IEmailDeliveryService deliveries) : ICommandHandler<ResendEmailDeliveryCommand>
{
    public Task<Result> HandleAsync(ResendEmailDeliveryCommand command, CancellationToken ct = default) => deliveries.ResendAsync(command.Id, ct);
}
