namespace Domain.Entities;

/// <summary>Something waiting for one person to act (feature 04, 09-action-required §1, §7).</summary>
public sealed class PendingAction
{
    public const string OutcomeActed = "acted";
    public const string OutcomeReassigned = "reassigned";
    public const string OutcomeCancelled = "cancelled";

    public Guid Id { get; private set; }
    public string Kind { get; private set; } = string.Empty;
    public string SubjectId { get; private set; } = string.Empty;
    public string Reference { get; private set; } = string.Empty;
    public string TitleEn { get; private set; } = string.Empty;
    public string TitleAr { get; private set; } = string.Empty;
    public string Link { get; private set; } = string.Empty;
    public Guid AssigneeUserId { get; private set; }
    public Guid? AssignedByUserId { get; private set; }
    public string Priority { get; private set; } = Priorities.Medium;
    public DateOnly? DueDate { get; private set; }
    public DateTime OpenedAtUtc { get; private set; }
    public DateTime? PriorityChangedAtUtc { get; private set; }
    public DateTime? ResolvedAtUtc { get; private set; }
    public string? Outcome { get; private set; }
    public short ReminderCount { get; private set; }
    public short EscalationLevel { get; private set; }
    public DateTime? LastRemindedAtUtc { get; private set; }
    public DateTime? LastEscalatedAtUtc { get; private set; }

    private PendingAction() { }

    public static PendingAction Open(
        string kind, string subjectId, string reference, string titleEn, string titleAr, string link,
        Guid assigneeUserId, Guid? assignedByUserId, string priority, DateOnly? dueDate, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(),
        Kind = kind,
        SubjectId = subjectId,
        Reference = reference,
        TitleEn = titleEn,
        TitleAr = titleAr,
        Link = Notification.IsInAppPath(link.StartsWith('/') ? link : "/" + link)
            ? (link.StartsWith('/') ? link : "/" + link)
            : throw new ArgumentException("The link must be a path inside the app.", nameof(link)),
        AssigneeUserId = assigneeUserId,
        AssignedByUserId = assignedByUserId,
        Priority = Priorities.IsValid(priority) ? priority : throw new ArgumentException($"Unknown priority '{priority}'.", nameof(priority)),
        DueDate = dueDate,
        OpenedAtUtc = nowUtc,
    };

    public bool IsOpen => ResolvedAtUtc is null;

    /// <summary>When the wait started for the current priority (a raised priority restarts the clock).</summary>
    public DateTime ClockStartUtc => PriorityChangedAtUtc ?? OpenedAtUtc;

    public void Resolve(string outcome, DateTime nowUtc)
    {
        if (!IsOpen)
            return;
        ResolvedAtUtc = nowUtc;
        Outcome = outcome;
    }

    public void ChangePriority(string priority, DateTime nowUtc)
    {
        if (!Priorities.IsValid(priority) || priority == Priority)
            return;
        Priority = priority;
        PriorityChangedAtUtc = nowUtc;
        ReminderCount = 0;
        EscalationLevel = 0;
        LastRemindedAtUtc = null;
        LastEscalatedAtUtc = null;
    }

    public void ChangeDue(DateOnly? due) => DueDate = due;

    /// <summary>The module changed what may be shown (feature 05 W14: a work item became confidential).</summary>
    public void Retitle(string titleEn, string titleAr)
    {
        TitleEn = titleEn;
        TitleAr = titleAr;
    }

    public void RecordReminder(DateTime nowUtc)
    {
        ReminderCount++;
        LastRemindedAtUtc = nowUtc;
    }

    public void RecordEscalation(short level, DateTime nowUtc)
    {
        EscalationLevel = level;
        LastEscalatedAtUtc = nowUtc;
    }
}

/// <summary>The fixed priority values (feature 03 system values).</summary>
public static class Priorities
{
    public const string Low = "low";
    public const string Medium = "medium";
    public const string High = "high";
    public const string Urgent = "urgent";

    public static IReadOnlyList<string> All { get; } = [Low, Medium, High, Urgent];

    public static bool IsValid(string? value) => value is Low or Medium or High or Urgent;

    /// <summary>Urgent first.</summary>
    public static int Rank(string priority) => priority switch { Urgent => 0, High => 1, Medium => 2, _ => 3 };
}

public static class ReminderTimings
{
    public const string WorkingTime = "working_time";
    public const string AnyTime = "any_time";

    public static bool IsValid(string? value) => value is WorkingTime or AnyTime;
}

/// <summary>Reminder / escalation policy of one priority (09 §3, §7). No row = <see cref="Defaults"/>.</summary>
public sealed class ActionReminderPolicy
{
    public string Priority { get; private set; } = string.Empty;
    public bool IsEnabled { get; private set; }
    public string Timing { get; private set; } = ReminderTimings.WorkingTime;
    public int FirstAfterMinutes { get; private set; }
    public int RepeatEveryMinutes { get; private set; }
    public int? EscalateAfterMinutes { get; private set; }
    public Guid[] EscalationRoleIds { get; private set; } = [];
    public Guid[] SecondEscalationRoleIds { get; private set; } = [];
    public bool NotifyAssigner { get; private set; } = true;
    public Guid UpdatedById { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>True for the in-code default (no database row).</summary>
    public bool IsDefault { get; private set; }

    /// <summary>Role names of the default escalation steps; ids are resolved at run time.</summary>
    public string[] DefaultEscalationRoles { get; private set; } = [];
    public string[] DefaultSecondEscalationRoles { get; private set; } = [];

    private ActionReminderPolicy() { }

    private const int Hour = 60;
    private const int Day = 24 * 60;   // one "day" = one working day (its hours) or 24 clock hours

    public static ActionReminderPolicy Default(string priority) => priority switch
    {
        Priorities.Urgent => D(priority, true, 2 * Hour, 4 * Hour, 1 * Day),
        Priorities.High => D(priority, true, 1 * Day, 1 * Day, 3 * Day),
        Priorities.Medium => D(priority, false, 2 * Day, 2 * Day, 5 * Day),
        _ => D(priority, false, 3 * Day, 3 * Day, null),
    };

    private static ActionReminderPolicy D(string priority, bool enabled, int first, int repeat, int? escalate) => new()
    {
        Priority = priority,
        IsEnabled = enabled,
        Timing = ReminderTimings.WorkingTime,
        FirstAfterMinutes = first,
        RepeatEveryMinutes = repeat,
        EscalateAfterMinutes = escalate,
        NotifyAssigner = true,
        IsDefault = true,
        DefaultEscalationRoles = escalate is null ? [] : [DefaultRoles.Leader],
        DefaultSecondEscalationRoles = escalate is null ? [] : [DefaultRoles.Manager],
    };

    public static ActionReminderPolicy Create(
        string priority, bool enabled, string timing, int first, int repeat, int? escalate,
        Guid[] escalationRoleIds, Guid[] secondEscalationRoleIds, bool notifyAssigner, Guid by, DateTime nowUtc) => new()
    {
        Priority = priority,
        IsEnabled = enabled,
        Timing = timing,
        FirstAfterMinutes = first,
        RepeatEveryMinutes = repeat,
        EscalateAfterMinutes = escalate,
        EscalationRoleIds = escalationRoleIds,
        SecondEscalationRoleIds = secondEscalationRoleIds,
        NotifyAssigner = notifyAssigner,
        UpdatedById = by,
        UpdatedAtUtc = nowUtc,
    };

    public void Set(bool enabled, string timing, int first, int repeat, int? escalate,
        Guid[] escalationRoleIds, Guid[] secondEscalationRoleIds, bool notifyAssigner, Guid by, DateTime nowUtc)
    {
        IsEnabled = enabled;
        Timing = timing;
        FirstAfterMinutes = first;
        RepeatEveryMinutes = repeat;
        EscalateAfterMinutes = escalate;
        EscalationRoleIds = escalationRoleIds;
        SecondEscalationRoleIds = secondEscalationRoleIds;
        NotifyAssigner = notifyAssigner;
        UpdatedById = by;
        UpdatedAtUtc = nowUtc;
    }
}

/// <summary>One weekday of the working time (Sunday = 0).</summary>
public sealed record WorkingDay(int Day, bool On, TimeOnly Start, TimeOnly End);

/// <summary>The configurable working time (09 §3, Q18): one row, id 1. No row = <see cref="WorkingTime.Default"/>.</summary>
public sealed class WorkingTimeSettings
{
    public short Id { get; private set; } = 1;
    public string TimeZone { get; private set; } = WorkingTime.DefaultTimeZone;
    public List<WorkingDay> Week { get; private set; } = [];
    public Guid UpdatedById { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private WorkingTimeSettings() { }

    public static WorkingTimeSettings Create(string timeZone, IReadOnlyList<WorkingDay> week, Guid by, DateTime nowUtc) =>
        new() { TimeZone = timeZone, Week = [.. week.OrderBy(d => d.Day)], UpdatedById = by, UpdatedAtUtc = nowUtc };

    public void Set(string timeZone, IReadOnlyList<WorkingDay> week, Guid by, DateTime nowUtc)
    {
        TimeZone = timeZone;
        Week = [.. week.OrderBy(d => d.Day)];
        UpdatedById = by;
        UpdatedAtUtc = nowUtc;
    }
}

/// <summary>A public holiday or closure (09 §3).</summary>
public sealed class NonWorkingDay
{
    public DateOnly Date { get; private set; }
    public string LabelEn { get; private set; } = string.Empty;
    public string LabelAr { get; private set; } = string.Empty;
    public Guid CreatedById { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private NonWorkingDay() { }

    public static NonWorkingDay Create(DateOnly date, string labelEn, string labelAr, Guid by, DateTime nowUtc) =>
        new() { Date = date, LabelEn = labelEn.Trim(), LabelAr = labelAr.Trim(), CreatedById = by, CreatedAtUtc = nowUtc };
}

public static class WorkingTime
{
    public const string DefaultTimeZone = "Asia/Riyadh";

    /// <summary>Sunday–Thursday 08:00–16:00 (09 §3).</summary>
    public static IReadOnlyList<WorkingDay> DefaultWeek { get; } =
    [
        .. Enumerable.Range(0, 7).Select(d => new WorkingDay(d, d <= 4, new TimeOnly(8, 0), new TimeOnly(16, 0))),
    ];
}
