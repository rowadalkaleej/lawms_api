using Application.Abstractions.Pagination;
using Application.DTOs.Routings;

namespace Application.Interfaces;

/// <summary>
/// Routing writes (feature 07, 03-design §5–§8). One commit per call: change → activity → publish → track → audit last.
/// </summary>
public interface IRoutingService
{
    Task<Result<RoutingPreview>> PreviewAsync(PreviewRoutingRequest request, CancellationToken ct = default);
    Task<Result<SendRoutingResponse>> SendAsync(SendRoutingRequest request, CancellationToken ct = default);
    Task<Result<SendRoutingResponse>> ForwardAsync(Guid id, ForwardRoutingRequest request, CancellationToken ct = default);
    Task<Result<RoutingVersionResponse>> AcknowledgeAsync(Guid id, uint version, CancellationToken ct = default);
    Task<Result<RoutingVersionResponse>> StartAsync(Guid id, uint version, CancellationToken ct = default);
    Task<Result<RoutingVersionResponse>> MarkReadAsync(Guid id, uint version, CancellationToken ct = default);
    Task<Result<RoutingVersionResponse>> CompleteAsync(Guid id, CompleteRoutingRequest request, CancellationToken ct = default);
    Task<Result<RoutingVersionResponse>> ReturnAsync(Guid id, ReturnRoutingRequest request, CancellationToken ct = default);
    Task<Result<RoutingVersionResponse>> CancelAsync(Guid id, CancelRoutingRequest request, CancellationToken ct = default);
}

/// <summary>Routing reads (05-api §1–§3). Every query is limited to the caller's routings on records they can see.</summary>
public interface IRoutingQueryService
{
    Task<InboxMeta> MetaAsync(CancellationToken ct = default);
    Task<Result<PagedResult<InboxRow>>> InboxAsync(InboxQuery query, CancellationToken ct = default);
    Task<PagedResult<SentRow>> SentAsync(SentQuery query, CancellationToken ct = default);
    Task<InboxCounts> CountsAsync(CancellationToken ct = default);
    Task<Result<RoutingDetail>> GetAsync(string reference, CancellationToken ct = default);
    Task<Result<RoutingChain>> ChainAsync(Guid id, CancellationToken ct = default);
    Task<Result<PagedResult<RoutingHistoryRow>>> HistoryAsync(string subjectKind, Guid subjectId, bool includeTasks, int page, int pageSize,
        CancellationToken ct = default);
    Task<Result<RoutingOptions>> OptionsAsync(string subjectKind, Guid subjectId, CancellationToken ct = default);
}

public interface IRoutingSettingsService
{
    Task<InboxSettingsDto> GetAsync(CancellationToken ct = default);
    Task<Result<InboxSettingsDto>> UpdateAsync(UpdateInboxSettingsRequest request, CancellationToken ct = default);
}

/// <summary>The overdue job's step (02-architecture), callable from tests.</summary>
public interface IRoutingJobRunner
{
    Task<int> OverdueAsync(CancellationToken ct = default);
}
