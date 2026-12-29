using Application.DTOs.Admin;

namespace Application.DTOs.Kpis;

/// <summary>A person on a KPI screen: name, photo, job title, availability today.</summary>
public sealed record KpiPerson(UserReference User, string? JobTitleEn, string? JobTitleAr, bool Available, DateOnly? AwayUntil, bool Inactive);

public sealed record KpiPeriod(DateOnly From, DateOnly To, string Preset);

/// <summary>A rate (03-design §6): <c>Value</c> null ⇒ N/A; <c>FewRecords</c> when the base is under the minimum (Q19).</summary>
public sealed record KpiRate(int? Value, int Base, bool FewRecords);

public sealed record KpiMedian(double? Median, double? Average, int Base);

// ── workload (§6.1) ──

public sealed record OpenTaskCounts(int Total, int Simple, int Moderate, int Complex, int Todo, int InProgress, int InReview);

public sealed record WorkloadRow(
    KpiPerson Person, OpenTaskCounts OpenTasks, int OnHold, int Scheduled, int Overdue, int DueSoon, int OwnedItems, int PendingReviews,
    int PendingRoutings, decimal RemainingHours, int WithoutEstimate, int LoadPoints, int Capacity, int LoadPercent, string LoadLevel);

public sealed record WorkloadTeam(DateTime AsOf, int CapacityPoints, IReadOnlyList<WorkloadRow> Rows);

public sealed record WorkloadTask(
    Guid Id, string Reference, string Title, string Status, string Priority, string Complexity, DateOnly? DueDate, bool Overdue,
    string? WorkItemReference, decimal? EstimatedHours, decimal? ActualHours, uint Version);

public sealed record WorkloadItem(Guid Id, string Reference, string Title, string Status, string Priority, DateOnly? DueDate);

public sealed record WorkloadReview(string Kind, string Reference, string TitleEn, string TitleAr, string Link, DateTime OpenedAtUtc);

public sealed record PersonWorkload(
    WorkloadRow Summary, IReadOnlyList<WorkloadTask> OpenTasks, IReadOnlyList<WorkloadTask> OnHold, IReadOnlyList<WorkloadItem> OwnedItems,
    IReadOnlyList<WorkloadReview> Reviews, bool CanRedistribute);

public sealed record RedistributeChange(Guid TaskId, Guid? AssigneeId, uint Version, bool ConfirmAddToWorkItem = false);

public sealed record RedistributeRequest(IReadOnlyList<RedistributeChange>? Changes);

public sealed record RedistributeRefusal(Guid TaskId, string Reason);

public sealed record RedistributeResult(int Reassigned, IReadOnlyList<RedistributeRefusal> Refused);

// ── performance (§6.2) ──

public sealed record PerformanceKpis(
    int Assigned, int Completed, KpiRate CompletionRate, KpiRate OnTimeRate, int Extended, int WithoutDeadline, int Excused, int OverdueNow,
    KpiMedian CompletionDays, KpiMedian ReviewTurnaroundHours, int PendingReviewsNow, double? OldestPendingReviewHours,
    KpiRate FirstPassRate, double? AvgRework, KpiMedian RoutingResponseHours, KpiRate RoutingOnTimeRate, int ItemsClosed,
    KpiRate ItemsOnTimeRate, KpiRate EffortAccuracy, decimal HoursLogged, KpiMedian Quality, double? SelfGap,
    int ReportsSubmitted = 0, int ReportsApproved = 0, KpiRate? ReportFirstPassRate = null);

public sealed record PerformanceRow(KpiPerson Person, PerformanceKpis Kpis);

/// <summary><c>TeamMedians</c>: X15 benchmark per KPI code, only where at least 3 people have a value (Q42).</summary>
public sealed record PerformanceTeam(KpiPeriod Period, IReadOnlyList<PerformanceRow> Rows, IReadOnlyDictionary<string, double> TeamMedians);

public sealed record PersonPerformance(KpiPeriod Period, KpiPerson Person, PerformanceKpis Kpis, bool IsSelf, IReadOnlyDictionary<string, double> TeamMedians);

public sealed record TrendPoint(string Month, int Assigned, int Completed, int? OnTimeRate, double? CompletionDaysMedian,
    double? ReviewHoursMedian, double? Quality);

public sealed record PerformanceTrend(IReadOnlyList<TrendPoint> Months);

public sealed record PerformanceRecord(string Kind, string? Reference, string? Title, string? Link, DateOnly OccurredOn, string? Outcome,
    bool? OnTime, DateOnly? DueDate, double? Value);

public sealed record KpiDefinitionDto(string Code, string Group, string NameEn, string NameAr, string DefinitionEn, string DefinitionAr,
    string Direction, string Unit, bool Available, decimal? Target, decimal? WarnMargin);

public sealed record KpiOption(string Value, string LabelEn, string LabelAr);

public sealed record KpiDefinitions(
    IReadOnlyList<KpiDefinitionDto> Kpis, IReadOnlyList<KpiOption> Periods, string DefaultPeriod, int MinRecords, int GoodRatePercent,
    int WarnRatePercent, int CapacityPoints, int LightBelowPercent, int HighAbovePercent, int DueSoonDays, IReadOnlyList<KpiOption> LoadLevels,
    IReadOnlyList<KpiOption> EvaluationCriteria, IReadOnlyList<KpiOption> DelayReasons, bool CanViewTeam, bool CanViewWorkload,
    bool CanViewDashboard, bool CanEvaluate);

// ── dashboard (§6.3) ──

public sealed record DashboardTile(string Code, int? Value, string Tone, string? Link);

public sealed record DashboardTrendPoint(string Month, int Assigned, int Completed);

public sealed record DashboardCategory(Guid? CategoryId, string LabelEn, string LabelAr, int Active);

public sealed record DashboardOverdue(Guid TaskId, string Reference, string Title, UserReference? Assignee, DateOnly DueDate, int DaysLate,
    int EscalationLevel, string? DelayReason);

public sealed record Dashboard(KpiPeriod Period, IReadOnlyList<DashboardTile> Tiles, IReadOnlyList<DashboardTrendPoint> Trend,
    IReadOnlyList<DashboardCategory> ByCategory, IReadOnlyList<DashboardOverdue> Overdue, int OverdueTotal);

// ── settings (§10) ──

public sealed record KpiSettingsDto(
    int CapacityPoints, int WeightSimple, int WeightModerate, int WeightComplex, int LightBelowPercent, int HighAbovePercent, int DueSoonDays,
    int MinRecords, int GoodRatePercent, int WarnRatePercent, string DefaultPeriod, int EvaluationEditDays, int OverdueAlertCount,
    bool DigestEnabled, DateTime? BackfilledAtUtc, DateTime? UpdatedAtUtc);

/// <summary><c>UpdatedAtUtc</c> as read: a save over someone else's newer change is refused (Kpi.Concurrency).</summary>
public sealed record KpiSettingsRequest(
    int CapacityPoints, int WeightSimple, int WeightModerate, int WeightComplex, int LightBelowPercent, int HighAbovePercent, int DueSoonDays,
    int MinRecords, int GoodRatePercent, int WarnRatePercent, string DefaultPeriod, int EvaluationEditDays, int OverdueAlertCount,
    bool DigestEnabled, DateTime? UpdatedAtUtc);

/// <summary>Q8: KPI records a delete would keep or remove (delete dialog).</summary>
public sealed record KpiHistoryCount(int Facts, int People);

// ── added features (09-added-features) ──

/// <summary>X2: a person's own capacity; <c>ValidUntil</c> null = until removed.</summary>
public sealed record CapacityRequest(int CapacityPoints, string? Reason, DateOnly? ValidUntil);

public sealed record PersonCapacity(Guid UserId, int CapacityPoints, string Reason, DateOnly? ValidUntil, int SharedCapacity);

public sealed record KpiTargetDto(string KpiCode, decimal Target, string Direction, decimal WarnMargin, DateTime UpdatedAtUtc);

/// <summary>X3: <c>Target</c> null removes the KPI's target.</summary>
public sealed record KpiTargetInput(string KpiCode, decimal? Target, decimal WarnMargin);

public sealed record KpiTargetsRequest(IReadOnlyList<KpiTargetInput>? Targets);

public sealed record ForecastCell(DateOnly WeekStart, int Points, int Capacity, string Level);

public sealed record ForecastRow(KpiPerson Person, IReadOnlyList<ForecastCell> Weeks, int UndatedPoints, int OverduePoints);

public sealed record WorkloadForecast(IReadOnlyList<DateOnly> WeekStarts, IReadOnlyList<ForecastRow> Rows);

public sealed record AssignCandidate(KpiPerson Person, int LoadPercent, string LoadLevel, bool OnItem);

public sealed record CategoryKpiRow(string Kind, Guid? Id, string LabelEn, string LabelAr, int Completed, KpiRate OnTimeRate,
    double? CompletionDaysMedian, double? ReviewHoursMedian, int OpenNow);

public sealed record CategoryKpis(KpiPeriod Period, IReadOnlyList<CategoryKpiRow> Categories, IReadOnlyList<CategoryKpiRow> TaskTypes);

public sealed record RoutingReportRow(KpiPerson Person, int Answered, int Returned, KpiMedian AcknowledgeHours, KpiMedian ResponseHours,
    KpiRate OnTimeRate, KpiRate ReturnedRate, int OpenNow, int OverdueNow, IReadOnlyDictionary<string, int> ByPurpose);

public sealed record RoutingReport(KpiPeriod Period, IReadOnlyList<RoutingReportRow> Rows);

/// <summary>Letter steps of one person, or of the team (<c>Person</c> null). Hours are working hours. Never names a letter.</summary>
public sealed record LetterReportRow(KpiPerson? Person, int Started, KpiMedian StartHours, int Answered, KpiMedian AnswerHours, KpiRate OnTimeRate,
    int Decisions, KpiMedian DecisionHours, int Approved, int Returns, int Sent, KpiMedian SendHours, int DeadlineChanges, int Reopened, int OverdueNow);

public sealed record LetterReport(KpiPeriod Period, LetterReportRow Team, IReadOnlyList<LetterReportRow> Rows);

public sealed record OverviewTeam(int Overloaded, int OverdueTotal, int ReviewsWaiting);

/// <param name="DueSoonDays">The KPI setting that <c>DueSoon</c> was counted with.</param>
public sealed record OverviewKpis(WorkloadRow Load, int DueSoon, int DueSoonDays, KpiRate OnTimeRate, decimal? OnTimeTarget, int ReviewsWaiting,
    OverviewTeam? Team)
{
    /// <summary>Feature 09 (Q27): open reports (draft / in approval) where I am author or contributor; null without reports.read.</summary>
    public int? MyReportsInPreparation { get; init; }
}

public sealed record SummaryGeneratedRequest(DateOnly From, DateOnly To);

// ── X6 export ──

public sealed record KpiFile(byte[] Content, string FileName)
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
}
