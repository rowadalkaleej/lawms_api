using Domain.Errors;

namespace Domain.Entities;

/// <summary>
/// One finished event credited to one person (feature 08, 02-architecture A1): append-only, written in the unit of work of
/// the event. Measures are computed when the row is written (on time, working minutes) so period queries only aggregate.
/// <c>subject_id</c> has no foreign key on purpose (facts may outlive deleted records, Q8); <c>RecordId</c> is the task
/// or work item the fact belongs to (for routings: the routed record), used to remove facts with a record.
/// </summary>
public sealed class KpiFact
{
    public Guid Id { get; private set; }
    public string Kind { get; private set; } = string.Empty;
    public Guid UserId { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
    public DateOnly OccurredOn { get; private set; }
    public string SubjectKind { get; private set; } = string.Empty;
    public Guid SubjectId { get; private set; }
    public Guid RecordId { get; private set; }
    public Guid? WorkItemId { get; private set; }
    public string Level { get; private set; } = Constants.Confidentiality.Internal;
    public Guid? CategoryId { get; private set; }
    public Guid? TaskTypeId { get; private set; }
    public string? Outcome { get; private set; }
    public string? Priority { get; private set; }
    public string? Complexity { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public bool? OnTime { get; private set; }
    public bool? Extended { get; private set; }
    public bool? Excused { get; private set; }
    public int? WorkingMinutes { get; private set; }
    public int? AcknowledgeMinutes { get; private set; }
    public bool? Reviewed { get; private set; }
    public short? ReworkCount { get; private set; }
    public decimal? EstimatedHours { get; private set; }
    public decimal? ActualHours { get; private set; }
    public decimal? Score { get; private set; }
    public string? Purpose { get; private set; }
    public string Source { get; private set; } = KpiFactSources.Live;

    private KpiFact() { }

    public static KpiFact Create(KpiFactDraft d) => new()
    {
        Id = Guid.CreateVersion7(),
        Kind = d.Kind,
        UserId = d.UserId,
        OccurredAtUtc = d.OccurredAtUtc,
        OccurredOn = d.OccurredOn,
        SubjectKind = d.SubjectKind,
        SubjectId = d.SubjectId,
        RecordId = d.RecordId,
        WorkItemId = d.WorkItemId,
        Level = d.Level,
        CategoryId = d.CategoryId,
        TaskTypeId = d.TaskTypeId,
        Outcome = d.Outcome,
        Priority = d.Priority,
        Complexity = d.Complexity,
        DueDate = d.DueDate,
        OnTime = d.OnTime,
        Extended = d.Extended,
        Excused = d.Excused,
        WorkingMinutes = d.WorkingMinutes is { } m ? Math.Max(0, m) : null,
        AcknowledgeMinutes = d.AcknowledgeMinutes is { } a ? Math.Max(0, a) : null,
        Reviewed = d.Reviewed,
        ReworkCount = d.ReworkCount,
        EstimatedHours = d.EstimatedHours,
        ActualHours = d.ActualHours,
        Score = d.Score,
        Purpose = d.Purpose,
        Source = d.Source,
    };

    /// <summary>A later event of a single kind (03 §6: re-done after reopen) replaces the row's content, keeping its id.</summary>
    public void Replace(KpiFactDraft d)
    {
        var n = Create(d);
        (UserId, OccurredAtUtc, OccurredOn, RecordId, WorkItemId, Level, CategoryId, TaskTypeId, Outcome, Priority, Complexity) =
            (n.UserId, n.OccurredAtUtc, n.OccurredOn, n.RecordId, n.WorkItemId, n.Level, n.CategoryId, n.TaskTypeId, n.Outcome, n.Priority, n.Complexity);
        (DueDate, OnTime, Extended, Excused, WorkingMinutes, AcknowledgeMinutes, Reviewed, ReworkCount, EstimatedHours, ActualHours, Score, Purpose, Source) =
            (n.DueDate, n.OnTime, n.Extended, n.Excused, n.WorkingMinutes, n.AcknowledgeMinutes, n.Reviewed, n.ReworkCount, n.EstimatedHours,
                n.ActualHours, n.Score, n.Purpose, n.Source);
    }

    /// <summary>X11: an approved excuse makes a late completion count as on time.</summary>
    public void MarkExcused()
    {
        Excused = true;
        if (DueDate is not null) OnTime = true;
    }
}

/// <summary>What one fact is made of; the recorder fills it from the record (02-architecture §3.3).</summary>
public sealed record KpiFactDraft(
    string Kind, Guid UserId, DateTime OccurredAtUtc, DateOnly OccurredOn, string SubjectKind, Guid SubjectId, Guid RecordId,
    Guid? WorkItemId, string Level, Guid? CategoryId = null, Guid? TaskTypeId = null, string? Outcome = null, string? Priority = null,
    string? Complexity = null, DateOnly? DueDate = null, bool? OnTime = null, bool? Extended = null, bool? Excused = null,
    int? WorkingMinutes = null, int? AcknowledgeMinutes = null, bool? Reviewed = null, short? ReworkCount = null,
    decimal? EstimatedHours = null, decimal? ActualHours = null, decimal? Score = null, string? Purpose = null,
    string Source = KpiFactSources.Live);

/// <summary>
/// Quality evaluation of a done task (Q22, E1–E8) and the assignee's blind self-assessment (X13, Q41). One row per task;
/// created by whichever comes first.
/// </summary>
public sealed class TaskEvaluation
{
    public Guid TaskId { get; private set; }
    public Guid AssigneeId { get; private set; }
    public Guid? EvaluatorId { get; private set; }
    public short? Accuracy { get; private set; }
    public short? Completeness { get; private set; }
    public short? Timeliness { get; private set; }
    public short? Professionalism { get; private set; }
    public short? Responsiveness { get; private set; }
    public string? Note { get; private set; }
    public DateTime? EvaluatedAtUtc { get; private set; }
    public DateTime? EvaluationUpdatedAtUtc { get; private set; }
    public short? SelfAccuracy { get; private set; }
    public short? SelfCompleteness { get; private set; }
    public short? SelfTimeliness { get; private set; }
    public short? SelfProfessionalism { get; private set; }
    public short? SelfResponsiveness { get; private set; }
    public string? SelfNote { get; private set; }
    public DateTime? SelfAtUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public uint Version { get; private set; }

    private TaskEvaluation() { }

    public static TaskEvaluation Start(Guid taskId, Guid assigneeId, DateTime nowUtc) =>
        new() { TaskId = taskId, AssigneeId = assigneeId, CreatedAtUtc = nowUtc };

    public bool HasEvaluation => EvaluatorId is not null;
    public bool HasSelf => SelfAtUtc is not null;

    public decimal? Average => HasEvaluation
        ? Math.Round((Accuracy!.Value + Completeness!.Value + Timeliness!.Value + Professionalism!.Value + Responsiveness!.Value) / 5m, 2)
        : null;

    public decimal? SelfAverage => HasSelf
        ? Math.Round((SelfAccuracy!.Value + SelfCompleteness!.Value + SelfTimeliness!.Value + SelfProfessionalism!.Value + SelfResponsiveness!.Value) / 5m, 2)
        : null;

    public static bool ValidScores(EvaluationScores s) =>
        new[] { s.Accuracy, s.Completeness, s.Timeliness, s.Professionalism, s.Responsiveness }.All(v => v is >= 1 and <= 5);

    public Result Evaluate(Guid evaluatorId, EvaluationScores s, string? note, DateTime nowUtc)
    {
        if (evaluatorId == AssigneeId) return KpiErrors.EvaluationNotAllowed;
        if (!ValidScores(s)) return KpiErrors.ScoresInvalid;
        if (HasEvaluation && EvaluatorId != evaluatorId) return KpiErrors.EvaluationExists;
        if (HasEvaluation) EvaluationUpdatedAtUtc = nowUtc;
        else EvaluatedAtUtc = nowUtc;
        EvaluatorId = evaluatorId;
        (Accuracy, Completeness, Timeliness, Professionalism, Responsiveness) = (s.Accuracy, s.Completeness, s.Timeliness, s.Professionalism, s.Responsiveness);
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        return Result.Success();
    }

    public void ClearEvaluation()
    {
        EvaluatorId = null;
        Accuracy = Completeness = Timeliness = Professionalism = Responsiveness = null;
        Note = null;
        EvaluatedAtUtc = EvaluationUpdatedAtUtc = null;
    }

    public Result AssessSelf(Guid assigneeId, EvaluationScores s, string? note, DateTime nowUtc)
    {
        if (assigneeId != AssigneeId) return KpiErrors.Forbidden;
        if (HasSelf) return KpiErrors.SelfAssessmentExists;
        if (!ValidScores(s)) return KpiErrors.ScoresInvalid;
        (SelfAccuracy, SelfCompleteness, SelfTimeliness, SelfProfessionalism, SelfResponsiveness) =
            (s.Accuracy, s.Completeness, s.Timeliness, s.Professionalism, s.Responsiveness);
        SelfNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        SelfAtUtc = nowUtc;
        return Result.Success();
    }

    public bool IsEmpty => !HasEvaluation && !HasSelf;
}

public sealed record EvaluationScores(short Accuracy, short Completeness, short Timeliness, short Professionalism, short Responsiveness);

/// <summary>KPI settings, one row (03-design §10, X4, X5).</summary>
public sealed class KpiSettings
{
    public const int SingletonId = 1;

    public int Id { get; private set; } = SingletonId;
    public short CapacityPoints { get; private set; } = 20;
    public short WeightSimple { get; private set; } = 1;
    public short WeightModerate { get; private set; } = 2;
    public short WeightComplex { get; private set; } = 3;
    public short LightBelowPercent { get; private set; } = 60;
    public short HighAbovePercent { get; private set; } = 100;
    public short DueSoonDays { get; private set; } = 7;
    public short MinRecords { get; private set; } = 5;
    public short GoodRatePercent { get; private set; } = 85;
    public short WarnRatePercent { get; private set; } = 70;
    public string DefaultPeriod { get; private set; } = KpiPeriods.Last90;
    public short EvaluationEditDays { get; private set; } = 7;
    public short OverdueAlertCount { get; private set; } = 5;
    public bool DigestEnabled { get; private set; } = true;
    public DateTime? BackfilledAtUtc { get; private set; }
    public Guid? UpdatedById { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    public static KpiSettings Default() => new();

    public static Result Validate(KpiSettingsValues v)
    {
        var ok = v.CapacityPoints is >= 1 and <= 200
                 && v.WeightSimple is >= 0 and <= 10 && v.WeightModerate is >= 0 and <= 10 && v.WeightComplex is >= 0 and <= 10
                 && v.LightBelowPercent is >= 1 and <= 300 && v.HighAbovePercent is >= 1 and <= 300 && v.LightBelowPercent < v.HighAbovePercent
                 && v.DueSoonDays is >= 1 and <= 30 && v.MinRecords is >= 1 and <= 50
                 && v.GoodRatePercent is >= 1 and <= 100 && v.WarnRatePercent is >= 1 and <= 100 && v.WarnRatePercent < v.GoodRatePercent
                 && KpiPeriods.IsPreset(v.DefaultPeriod) && v.EvaluationEditDays is >= 0 and <= 30 && v.OverdueAlertCount is >= 1 and <= 100;
        return ok ? Result.Success() : KpiErrors.SettingsInvalid;
    }

    public void Update(KpiSettingsValues v, Guid by, DateTime nowUtc)
    {
        CapacityPoints = (short)v.CapacityPoints;
        WeightSimple = (short)v.WeightSimple;
        WeightModerate = (short)v.WeightModerate;
        WeightComplex = (short)v.WeightComplex;
        LightBelowPercent = (short)v.LightBelowPercent;
        HighAbovePercent = (short)v.HighAbovePercent;
        DueSoonDays = (short)v.DueSoonDays;
        MinRecords = (short)v.MinRecords;
        GoodRatePercent = (short)v.GoodRatePercent;
        WarnRatePercent = (short)v.WarnRatePercent;
        DefaultPeriod = v.DefaultPeriod;
        EvaluationEditDays = (short)v.EvaluationEditDays;
        OverdueAlertCount = (short)v.OverdueAlertCount;
        DigestEnabled = v.DigestEnabled;
        UpdatedById = by;
        UpdatedAtUtc = nowUtc;
    }

    public void MarkBackfilled(DateTime nowUtc) => BackfilledAtUtc = nowUtc;

    public KpiSettingsValues Values => new(CapacityPoints, WeightSimple, WeightModerate, WeightComplex, LightBelowPercent, HighAbovePercent,
        DueSoonDays, MinRecords, GoodRatePercent, WarnRatePercent, DefaultPeriod, EvaluationEditDays, OverdueAlertCount, DigestEnabled);

    public int Weight(string complexity) => complexity switch
    {
        Constants.TaskComplexities.Simple => WeightSimple,
        Constants.TaskComplexities.Complex => WeightComplex,
        _ => WeightModerate,
    };
}

public sealed record KpiSettingsValues(
    int CapacityPoints, int WeightSimple, int WeightModerate, int WeightComplex, int LightBelowPercent, int HighAbovePercent,
    int DueSoonDays, int MinRecords, int GoodRatePercent, int WarnRatePercent, string DefaultPeriod, int EvaluationEditDays,
    int OverdueAlertCount, bool DigestEnabled);

/// <summary>A person's own capacity (X2); no row ⇒ the shared capacity. Expired rows are ignored on read.</summary>
public sealed class KpiPersonCapacity
{
    public Guid UserId { get; private set; }
    public short CapacityPoints { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public DateOnly? ValidUntil { get; private set; }
    public Guid UpdatedById { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private KpiPersonCapacity() { }

    public static KpiPersonCapacity Create(Guid userId, Guid by, DateTime nowUtc) => new() { UserId = userId, UpdatedById = by, UpdatedAtUtc = nowUtc };

    public void Set(int points, string reason, DateOnly? until, Guid by, DateTime nowUtc)
    {
        CapacityPoints = (short)points;
        Reason = reason.Trim();
        ValidUntil = until;
        UpdatedById = by;
        UpdatedAtUtc = nowUtc;
    }

    public bool IsActive(DateOnly today) => ValidUntil is null || ValidUntil >= today;
}

/// <summary>One overall target per KPI (X3, Q33).</summary>
public sealed class KpiTarget
{
    public string KpiCode { get; private set; } = string.Empty;
    public decimal Target { get; private set; }
    public string Direction { get; private set; } = Constants.KpiDirections.Higher;
    public decimal WarnMargin { get; private set; }
    public Guid UpdatedById { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private KpiTarget() { }

    public static KpiTarget Create(string code, decimal target, string direction, decimal margin, Guid by, DateTime nowUtc) => new()
    {
        KpiCode = code, Target = target, Direction = direction, WarnMargin = margin, UpdatedById = by, UpdatedAtUtc = nowUtc,
    };

    public void Update(decimal target, decimal margin, Guid by, DateTime nowUtc)
    {
        Target = target;
        WarnMargin = margin;
        UpdatedById = by;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>Percent KPIs 0–100, others 0–10 000; margin 0 to the target's scale (X3).</summary>
    public static bool Valid(KpiDefinition k, decimal target, decimal margin)
    {
        var max = k.Unit == Constants.KpiUnits.Percent ? 100m : k.Unit == Constants.KpiUnits.Score ? 5m : 10_000m;
        return k.Available && k.Direction != Constants.KpiDirections.Neutral && target >= 0 && target <= max && margin >= 0 && margin <= max;
    }
}

/// <summary>An excused delay request on a late task (X11, Q38).</summary>
public sealed class TaskDelayExcuse
{
    public Guid TaskId { get; private set; }
    public string ReasonKind { get; private set; } = Constants.DelayExcuseReasons.Other;
    public string Reason { get; private set; } = string.Empty;
    public Guid RequestedById { get; private set; }
    public DateTime RequestedAtUtc { get; private set; }
    public string? Decision { get; private set; }
    public Guid? DecidedById { get; private set; }
    public DateTime? DecidedAtUtc { get; private set; }
    public string? Note { get; private set; }
    public uint Version { get; private set; }

    private TaskDelayExcuse() { }

    public static TaskDelayExcuse Request(Guid taskId, string kind, string reason, Guid by, DateTime nowUtc) => new()
    {
        TaskId = taskId, ReasonKind = kind, Reason = reason.Trim(), RequestedById = by, RequestedAtUtc = nowUtc,
    };

    public bool IsPending => Decision is null;
    public bool IsApproved => Decision == Constants.DelayExcuseDecisions.Approved;

    public Result Decide(bool approve, Guid by, string? note, DateTime nowUtc)
    {
        if (!IsPending) return KpiErrors.ExcuseDecided;
        if (by == RequestedById) return KpiErrors.ExcuseSelf;
        Decision = approve ? Constants.DelayExcuseDecisions.Approved : Constants.DelayExcuseDecisions.Rejected;
        DecidedById = by;
        DecidedAtUtc = nowUtc;
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        return Result.Success();
    }

    /// <summary>A rejected request may be asked again with a new reason.</summary>
    public void Renew(string kind, string reason, Guid by, DateTime nowUtc)
    {
        ReasonKind = kind;
        Reason = reason.Trim();
        RequestedById = by;
        RequestedAtUtc = nowUtc;
        Decision = null;
        DecidedById = null;
        DecidedAtUtc = null;
        Note = null;
    }
}

/// <summary>Time spent on a task (X12, Q39–Q40): a manual entry, or a timer while <see cref="Minutes"/> is null.</summary>
public sealed class TaskTimeEntry
{
    public Guid Id { get; private set; }
    public Guid TaskId { get; private set; }
    public Guid UserId { get; private set; }
    public DateOnly WorkDate { get; private set; }
    public int? Minutes { get; private set; }
    public DateTime? StartedAtUtc { get; private set; }
    public string? Note { get; private set; }
    public string Source { get; private set; } = Constants.TimeEntrySources.Manual;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    private TaskTimeEntry() { }

    public bool IsRunning => Minutes is null;

    public static TaskTimeEntry Manual(Guid taskId, Guid userId, DateOnly date, int minutes, string? note, DateTime nowUtc, string source = Constants.TimeEntrySources.Manual) => new()
    {
        Id = Guid.CreateVersion7(), TaskId = taskId, UserId = userId, WorkDate = date, Minutes = minutes,
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(), Source = source, CreatedAtUtc = nowUtc,
    };

    public static TaskTimeEntry StartTimer(Guid taskId, Guid userId, DateOnly today, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(), TaskId = taskId, UserId = userId, WorkDate = today, StartedAtUtc = nowUtc,
        Source = Constants.TimeEntrySources.Timer, CreatedAtUtc = nowUtc,
    };

    /// <summary>Stops the timer: at least one minute, at most one day.</summary>
    public void Stop(DateTime nowUtc)
    {
        var minutes = (int)Math.Ceiling((nowUtc - StartedAtUtc!.Value).TotalMinutes);
        Minutes = Math.Clamp(minutes, 1, Constants.KpiLimits.MinutesPerEntryMax);
        UpdatedAtUtc = nowUtc;
    }

    public void Edit(DateOnly date, int minutes, string? note, DateTime nowUtc)
    {
        WorkDate = date;
        Minutes = minutes;
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        UpdatedAtUtc = nowUtc;
    }
}
