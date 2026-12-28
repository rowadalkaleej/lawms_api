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
        CancellationToken ct = default, int pageSize = 50);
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

/// <summary>Added KPI features (09-added-features X2, X3, X7, X8, X9, X10, X14, X16).</summary>
public interface IKpiExtrasService
{
    Task<Result<PersonCapacity>> SetCapacityAsync(Guid userId, CapacityRequest request, CancellationToken ct = default);
    Task<Result> ClearCapacityAsync(Guid userId, CancellationToken ct = default);
    Task<PersonCapacity?> CapacityAsync(Guid userId, CancellationToken ct = default);
    Task<IReadOnlyList<KpiTargetDto>> TargetsAsync(CancellationToken ct = default);
    Task<Result<IReadOnlyList<KpiTargetDto>>> SetTargetsAsync(KpiTargetsRequest request, CancellationToken ct = default);
    Task<Result<WorkloadForecast>> ForecastAsync(int weeks, CancellationToken ct = default);
    Task<Result<IReadOnlyList<AssignCandidate>>> CandidatesAsync(Guid? taskId, Guid? workItemId, CancellationToken ct = default);
    Task<Result<CategoryKpis>> CategoriesAsync(string? preset, DateOnly? from, DateOnly? to, CancellationToken ct = default);
    Task<Result<RoutingReport>> RoutingReportAsync(string? preset, DateOnly? from, DateOnly? to, Guid? onlyUser, CancellationToken ct = default);

    /// <summary>Feature 10 (09 §4): letter steps per person and for the team, as totals and times only.</summary>
    Task<Result<LetterReport>> LetterReportAsync(string? preset, DateOnly? from, DateOnly? to, Guid? onlyUser, CancellationToken ct = default);
    Task<OverviewKpis> OverviewAsync(CancellationToken ct = default);
    Task<Result> SummaryGeneratedAsync(Guid userId, SummaryGeneratedRequest request, CancellationToken ct = default);
}

/// <summary>Excel copies of the KPI pages (09-added-features X6): same rules as the screens (rule V), at most 10 000 rows, audited.</summary>
public interface IKpiExportService
{
    Task<Result<KpiFile>> WorkloadAsync(string? lang, CancellationToken ct = default);
    Task<Result<KpiFile>> TeamPerformanceAsync(string? preset, DateOnly? from, DateOnly? to, string? lang, CancellationToken ct = default);
    Task<Result<KpiFile>> PersonRecordsAsync(Guid userId, string? kpi, string? preset, DateOnly? from, DateOnly? to, string? lang,
        CancellationToken ct = default);
    Task<Result<KpiFile>> DashboardAsync(string? preset, DateOnly? from, DateOnly? to, Guid? categoryId, Guid? userId, string? lang,
        CancellationToken ct = default);
}

/// <summary>Runs the KPI jobs once (X4 digest, X5 alerts); the hosted jobs call these on a timer, tests call them directly.</summary>
public interface IKpiJobRunner
{
    /// <summary>
    /// Sends the weekly digest when it is due (first working day of the week, from the digest hour). <paramref name="force"/> skips the
    /// day / hour check; <paramref name="only"/> limits the recipients (tests).
    /// </summary>
    Task<int> DigestAsync(bool force = false, IReadOnlyCollection<Guid>? only = null, CancellationToken ct = default);

    /// <summary>Load and overdue alerts, once per person per day.</summary>
    Task<int> AlertsAsync(CancellationToken ct = default);
}
