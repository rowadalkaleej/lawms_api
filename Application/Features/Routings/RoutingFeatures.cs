using Application.Abstractions.Pagination;
using Application.DTOs.Routings;
using Application.Interfaces;
using Domain.Constants;
using Domain.Entities;

namespace Application.Features.Routings;

// Feature 07 inbox and routing (05-api). Validators check shape (03-design §10); the routing service checks state, people,
// access and visibility.

// ── queries ──

public sealed record GetInboxMetaQuery : IQuery<InboxMeta>;

internal sealed class GetInboxMetaQueryHandler(IRoutingQueryService q) : IQueryHandler<GetInboxMetaQuery, InboxMeta>
{
    public async Task<Result<InboxMeta>> HandleAsync(GetInboxMetaQuery query, CancellationToken ct = default) => await q.MetaAsync(ct);
}

public sealed record ListInboxQuery(InboxQuery Query) : IQuery<PagedResult<InboxRow>>;

internal sealed class ListInboxQueryValidator : AbstractValidator<ListInboxQuery>
{
    public ListInboxQueryValidator()
    {
        RuleFor(x => x.Query.Tab).Must(t => t is null || InboxTabs.IsValid(t)).WithMessage("Unknown tab.");
        RuleFor(x => x.Query.Sort).Must(s => s is null or "due" or "newest" or "priority").WithMessage("Unknown sort.");
        RuleFor(x => x.Query.Kind).Must(k => k is null || RoutingSubjectKinds.IsValid(k)).WithMessage("Unknown kind.");
        RuleForEach(x => x.Query.Purpose).Must(RoutingPurposes.IsValid).WithMessage("Unknown purpose.");
        RuleForEach(x => x.Query.Priority).Must(Priorities.IsValid).WithMessage("Unknown priority.");
        RuleFor(x => x.Query.Q).MaximumLength(100);
        RuleFor(x => x.Query.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Query.PageSize).InclusiveBetween(1, 100);
    }
}

internal sealed class ListInboxQueryHandler(IRoutingQueryService q) : IQueryHandler<ListInboxQuery, PagedResult<InboxRow>>
{
    public Task<Result<PagedResult<InboxRow>>> HandleAsync(ListInboxQuery query, CancellationToken ct = default) => q.InboxAsync(query.Query, ct);
}

public sealed record ListSentQuery(SentQuery Query) : IQuery<PagedResult<SentRow>>;

internal sealed class ListSentQueryValidator : AbstractValidator<ListSentQuery>
{
    public ListSentQueryValidator()
    {
        RuleFor(x => x.Query.Purpose).Must(p => p is null || RoutingPurposes.IsValid(p)).WithMessage("Unknown purpose.");
        RuleFor(x => x.Query.Kind).Must(k => k is null || RoutingSubjectKinds.IsValid(k)).WithMessage("Unknown kind.");
        RuleFor(x => x.Query.Q).MaximumLength(100);
        RuleFor(x => x.Query.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Query.PageSize).InclusiveBetween(1, 100);
    }
}

internal sealed class ListSentQueryHandler(IRoutingQueryService q) : IQueryHandler<ListSentQuery, PagedResult<SentRow>>
{
    public async Task<Result<PagedResult<SentRow>>> HandleAsync(ListSentQuery query, CancellationToken ct = default) => await q.SentAsync(query.Query, ct);
}

public sealed record GetInboxCountsQuery : IQuery<InboxCounts>;

internal sealed class GetInboxCountsQueryHandler(IRoutingQueryService q) : IQueryHandler<GetInboxCountsQuery, InboxCounts>
{
    public async Task<Result<InboxCounts>> HandleAsync(GetInboxCountsQuery query, CancellationToken ct = default) => await q.CountsAsync(ct);
}

public sealed record GetRoutingQuery(string Reference) : IQuery<RoutingDetail>;

internal sealed class GetRoutingQueryHandler(IRoutingQueryService q) : IQueryHandler<GetRoutingQuery, RoutingDetail>
{
    public Task<Result<RoutingDetail>> HandleAsync(GetRoutingQuery query, CancellationToken ct = default) => q.GetAsync(query.Reference, ct);
}

public sealed record GetRoutingChainQuery(Guid Id) : IQuery<RoutingChain>;

internal sealed class GetRoutingChainQueryHandler(IRoutingQueryService q) : IQueryHandler<GetRoutingChainQuery, RoutingChain>
{
    public Task<Result<RoutingChain>> HandleAsync(GetRoutingChainQuery query, CancellationToken ct = default) => q.ChainAsync(query.Id, ct);
}

public sealed record GetRoutingHistoryQuery(string SubjectKind, Guid SubjectId, bool IncludeTasks, int Page, int PageSize)
    : IQuery<PagedResult<RoutingHistoryRow>>;

internal sealed class GetRoutingHistoryQueryHandler(IRoutingQueryService q) : IQueryHandler<GetRoutingHistoryQuery, PagedResult<RoutingHistoryRow>>
{
    public Task<Result<PagedResult<RoutingHistoryRow>>> HandleAsync(GetRoutingHistoryQuery query, CancellationToken ct = default) =>
        q.HistoryAsync(query.SubjectKind, query.SubjectId, query.IncludeTasks, query.Page, query.PageSize, ct);
}

public sealed record GetRoutingOptionsQuery(string SubjectKind, Guid SubjectId) : IQuery<RoutingOptions>;

internal sealed class GetRoutingOptionsQueryValidator : AbstractValidator<GetRoutingOptionsQuery>
{
    public GetRoutingOptionsQueryValidator() =>
        RuleFor(x => x.SubjectKind).Must(RoutingSubjectKinds.IsValid).WithMessage("Choose work_item, task, report, correspondence or document.");
}

internal sealed class GetRoutingOptionsQueryHandler(IRoutingQueryService q) : IQueryHandler<GetRoutingOptionsQuery, RoutingOptions>
{
    public Task<Result<RoutingOptions>> HandleAsync(GetRoutingOptionsQuery query, CancellationToken ct = default) =>
        q.OptionsAsync(query.SubjectKind, query.SubjectId, ct);
}

public sealed record GetInboxSettingsQuery : IQuery<InboxSettingsDto>;

internal sealed class GetInboxSettingsQueryHandler(IRoutingSettingsService s) : IQueryHandler<GetInboxSettingsQuery, InboxSettingsDto>
{
    public async Task<Result<InboxSettingsDto>> HandleAsync(GetInboxSettingsQuery query, CancellationToken ct = default) => await s.GetAsync(ct);
}

// ── commands ──

public sealed record PreviewRoutingCommand(PreviewRoutingRequest Request) : ICommand<RoutingPreview>;

internal sealed class PreviewRoutingCommandValidator : AbstractValidator<PreviewRoutingCommand>
{
    public PreviewRoutingCommandValidator()
    {
        RuleFor(x => x.Request.RecipientIds).NotNull().Must(r => r.Count <= RoutingLimits.AbsoluteMaxRecipients)
            .WithMessage($"At most {RoutingLimits.AbsoluteMaxRecipients} people.");
    }
}

internal sealed class PreviewRoutingCommandHandler(IRoutingService s) : ICommandHandler<PreviewRoutingCommand, RoutingPreview>
{
    public Task<Result<RoutingPreview>> HandleAsync(PreviewRoutingCommand command, CancellationToken ct = default) => s.PreviewAsync(command.Request, ct);
}

public sealed record SendRoutingCommand(SendRoutingRequest Request) : ICommand<SendRoutingResponse>;

internal sealed class SendRoutingCommandValidator : AbstractValidator<SendRoutingCommand>
{
    public SendRoutingCommandValidator()
    {
        RuleFor(x => x.Request.RecipientIds).NotNull().Must(r => r.Count <= RoutingLimits.AbsoluteMaxRecipients)
            .WithMessage($"At most {RoutingLimits.AbsoluteMaxRecipients} people.");
    }
}

internal sealed class SendRoutingCommandHandler(IRoutingService s) : ICommandHandler<SendRoutingCommand, SendRoutingResponse>
{
    public Task<Result<SendRoutingResponse>> HandleAsync(SendRoutingCommand command, CancellationToken ct = default) => s.SendAsync(command.Request, ct);
}

public sealed record ForwardRoutingCommand(Guid Id, ForwardRoutingRequest Request) : ICommand<SendRoutingResponse>;

internal sealed class ForwardRoutingCommandValidator : AbstractValidator<ForwardRoutingCommand>
{
    public ForwardRoutingCommandValidator()
    {
        RuleFor(x => x.Request.RecipientIds).NotNull().Must(r => r.Count <= RoutingLimits.AbsoluteMaxRecipients)
            .WithMessage($"At most {RoutingLimits.AbsoluteMaxRecipients} people.");
    }
}

internal sealed class ForwardRoutingCommandHandler(IRoutingService s) : ICommandHandler<ForwardRoutingCommand, SendRoutingResponse>
{
    public Task<Result<SendRoutingResponse>> HandleAsync(ForwardRoutingCommand command, CancellationToken ct = default) =>
        s.ForwardAsync(command.Id, command.Request, ct);
}

/// <summary>Recipient / sender actions. <c>Text</c> is the response (complete) or the reason (return, cancel).</summary>
public sealed record RoutingActionCommand(Guid Id, string Action, string? Text, uint Version) : ICommand<RoutingVersionResponse>;

internal sealed class RoutingActionCommandHandler(IRoutingService s) : ICommandHandler<RoutingActionCommand, RoutingVersionResponse>
{
    public Task<Result<RoutingVersionResponse>> HandleAsync(RoutingActionCommand c, CancellationToken ct = default) => c.Action switch
    {
        RoutingActions.Acknowledge => s.AcknowledgeAsync(c.Id, c.Version, ct),
        RoutingActions.Start => s.StartAsync(c.Id, c.Version, ct),
        RoutingActions.MarkRead => s.MarkReadAsync(c.Id, c.Version, ct),
        RoutingActions.Complete => s.CompleteAsync(c.Id, new CompleteRoutingRequest(c.Text, c.Version), ct),
        RoutingActions.Return => s.ReturnAsync(c.Id, new ReturnRoutingRequest(c.Text, c.Version), ct),
        RoutingActions.Cancel => s.CancelAsync(c.Id, new CancelRoutingRequest(c.Text, c.Version), ct),
        _ => Task.FromResult<Result<RoutingVersionResponse>>(Domain.Errors.RoutingErrors.InvalidTransition),
    };
}

public sealed record UpdateInboxSettingsCommand(UpdateInboxSettingsRequest Request) : ICommand<InboxSettingsDto>;

internal sealed class UpdateInboxSettingsCommandHandler(IRoutingSettingsService s) : ICommandHandler<UpdateInboxSettingsCommand, InboxSettingsDto>
{
    public Task<Result<InboxSettingsDto>> HandleAsync(UpdateInboxSettingsCommand command, CancellationToken ct = default) => s.UpdateAsync(command.Request, ct);
}
