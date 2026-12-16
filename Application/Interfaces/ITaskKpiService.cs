using Application.DTOs.Kpis;
using SharedKernel;

namespace Application.Interfaces;

/// <summary>Per-task KPI inputs (feature 08): delay excuses (X11), time entries and timer (X12), evaluation (Q22), self-assessment (X13).</summary>
public interface ITaskKpiService
{
    Task<Result<DelayExcuseState>> GetExcuseAsync(Guid taskId, CancellationToken ct = default);
    Task<Result<DelayExcuseState>> RequestExcuseAsync(Guid taskId, DelayExcuseRequest request, CancellationToken ct = default);
    Task<Result<DelayExcuseState>> DecideExcuseAsync(Guid taskId, DelayExcuseDecisionRequest request, CancellationToken ct = default);

    Task<Result<TimeEntryList>> ListTimeAsync(Guid taskId, CancellationToken ct = default);
    Task<Result<TimeEntryDto>> AddTimeAsync(Guid taskId, TimeEntryRequest request, CancellationToken ct = default);
    Task<Result<TimeEntryDto>> EditTimeAsync(Guid taskId, Guid entryId, TimeEntryRequest request, CancellationToken ct = default);
    Task<Result> RemoveTimeAsync(Guid taskId, Guid entryId, CancellationToken ct = default);
    Task<Result<TimeEntryDto>> StartTimerAsync(Guid taskId, CancellationToken ct = default);
    Task<Result<TimeEntryDto>> StopTimerAsync(Guid taskId, CancellationToken ct = default);
    Task<RunningTimer?> MyTimerAsync(CancellationToken ct = default);

    Task<Result<TaskEvaluationDto>> GetEvaluationAsync(Guid taskId, CancellationToken ct = default);
    Task<Result<TaskEvaluationDto>> EvaluateAsync(Guid taskId, EvaluationRequest request, CancellationToken ct = default);
    Task<Result> RemoveEvaluationAsync(Guid taskId, EvaluationRemoveRequest request, CancellationToken ct = default);
    Task<Result<TaskEvaluationDto>> AssessSelfAsync(Guid taskId, EvaluationRequest request, CancellationToken ct = default);
}
