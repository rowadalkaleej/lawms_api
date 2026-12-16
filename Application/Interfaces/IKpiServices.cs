using Application.Abstractions.Pagination;
using Application.DTOs.Kpis;

namespace Application.Interfaces;

/// <summary>Live workload (feature 08, 03-design §6.1, §8).</summary>
public interface IWorkloadService
{
    Task<Result<WorkloadTeam>> TeamAsync(CancellationToken ct = default);
    Task<Result<WorkloadRow>> MeAsync(CancellationToken ct = default);
    Task<Result<PersonWorkload>> PersonAsync(Guid userId, CancellationToken ct = default);
    Task<Result<RedistributeResult>> RedistributeAsync(RedistributeRequest request, CancellationToken ct = default);
}

/// <summary>Performance KPIs for a period (03-design §6.2).</summary>
public interface IPerformanceService
{
    Task<KpiDefinitions> DefinitionsAsync(CancellationToken ct = default);
    Task<Result<PersonPerformance>> MeAsync(string? preset, DateOnly? from, DateOnly? to, CancellationToken ct = default);
    Task<Result<PersonPerformance>> PersonAsync(Guid userId, string? preset, DateOnly? from, DateOnly? to, CancellationToken ct = default);
    Task<Result<PerformanceTeam>> TeamAsync(string? preset, DateOnly? from, DateOnly? to, CancellationToken ct = default);
    Task<Result<PerformanceTrend>> TrendAsync(Guid userId, int months, CancellationToken ct = default);
    Task<Result<PagedResult<PerformanceRecord>>> RecordsAsync(Guid userId, string? kpi, string? preset, DateOnly? from, DateOnly? to, int page,
        CancellationToken ct = default);
}

/// <summary>Dashboard (03-design §6.3).</summary>
public interface IDashboardService
{
    Task<Result<Dashboard>> GetAsync(string? preset, DateOnly? from, DateOnly? to, Guid? categoryId, Guid? userId, CancellationToken ct = default);
}

/// <summary>KPI settings (03-design §10) and the Q8 delete count.</summary>
public interface IKpiSettingsService
{
    Task<KpiSettingsDto> GetAsync(CancellationToken ct = default);
    Task<Result<KpiSettingsDto>> UpdateAsync(KpiSettingsRequest request, CancellationToken ct = default);
    Task<Result<KpiHistoryCount>> HistoryCountAsync(Guid? workItemId, Guid? taskId, CancellationToken ct = default);
}
