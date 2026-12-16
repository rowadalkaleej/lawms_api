using Application.DTOs.Admin;

namespace Application.DTOs.Kpis;

// ── X11 excused delays ──

public sealed record DelayExcuseRequest(string? ReasonKind, string? Reason);

public sealed record DelayExcuseDecisionRequest(bool Approve, string? Note);

public sealed record DelayExcuseDto(
    string ReasonKind, string Reason, UserReference? RequestedBy, DateTime RequestedAtUtc, string? Decision, UserReference? DecidedBy,
    DateTime? DecidedAtUtc, string? Note, bool CanDecide);

/// <summary>The task's delay state: late or not, the request if any, and whether the caller may ask.</summary>
public sealed record DelayExcuseState(bool Late, bool CanRequest, DelayExcuseDto? Excuse);

// ── X12 time tracking ──

public sealed record TimeEntryRequest(DateOnly WorkDate, int Minutes, string? Note);

public sealed record TimeEntryDto(
    Guid Id, UserReference? User, DateOnly WorkDate, int? Minutes, DateTime? StartedAtUtc, string? Note, string Source, bool CanEdit);

public sealed record TimeEntryList(IReadOnlyList<TimeEntryDto> Entries, int TotalMinutes, decimal? EstimatedHours, bool CanLog);

public sealed record RunningTimer(Guid EntryId, Guid TaskId, string Reference, DateTime StartedAtUtc);

// ── evaluation (Q22) and self-assessment (X13) ──

public sealed record EvaluationRequest(short Accuracy, short Completeness, short Timeliness, short Professionalism, short Responsiveness, string? Note);

public sealed record EvaluationRemoveRequest(string? Reason);

public sealed record EvaluationScoresDto(short Accuracy, short Completeness, short Timeliness, short Professionalism, short Responsiveness,
    decimal Average, string? Note, DateTime AtUtc);

/// <summary>
/// What the caller may see of a task's evaluation. Self scores are blind to the evaluator until the evaluation is saved, and
/// evaluator scores are blind to the assignee until the self-assessment is done or its window closed (Q41).
/// </summary>
public sealed record TaskEvaluationDto(
    UserReference? Evaluator, EvaluationScoresDto? Evaluation, EvaluationScoresDto? Self, bool HasEvaluation, bool HasSelf,
    bool CanEvaluate, bool CanEdit, bool CanRemove, bool CanAssessSelf, DateOnly? SelfAssessUntil);
