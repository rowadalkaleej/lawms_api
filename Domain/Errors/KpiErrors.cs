namespace Domain.Errors;

/// <summary>Workload and KPI errors (feature 08, 03-design §13). Rule errors 400, missing 404, not allowed 403, state 409.</summary>
public static class KpiErrors
{
    public static readonly Error PeriodInvalid = Error.BadRequest("Kpi.PeriodInvalid",
        "Choose a period of at most 366 days, from 2020-01-01, with the start before the end.");
    public static readonly Error HistoryChoiceInvalid = Error.BadRequest("Kpi.HistoryChoiceInvalid",
        "Choose keep or remove for the KPI history.");
    public static readonly Error PersonNotFound = Error.NotFound("Kpi.PersonNotFound", "This person isn't listed or doesn't exist.");
    public static readonly Error Forbidden = Error.Forbidden("Kpi.Forbidden", "You can't see this person's numbers.");
    public static readonly Error RedistributeTooMany = Error.BadRequest("Kpi.RedistributeTooMany", "Reassign at most 50 tasks at once.");
    public static readonly Error RedistributeEmpty = Error.BadRequest("Kpi.RedistributeEmpty", "Choose at least one task to reassign.");
    public static Error RedistributeRefused(string details) => Error.Conflict("Kpi.RedistributeRefused", details);
    public static readonly Error EvaluationNotAllowed = Error.Forbidden("Kpi.EvaluationNotAllowed",
        "Only people allowed to evaluate can rate a done task, and never their own.");
    public static readonly Error EvaluationExists = Error.Conflict("Kpi.EvaluationExists", "This task was already evaluated by someone else.");
    public static readonly Error EvaluationLocked = Error.Conflict("Kpi.EvaluationLocked", "The time to change this evaluation has passed.");
    public static readonly Error EvaluationNotFound = Error.NotFound("Kpi.EvaluationNotFound", "This task has no evaluation.");
    public static readonly Error ScoresInvalid = Error.BadRequest("Kpi.ScoresInvalid", "Give every criterion a score from 1 to 5.");
    public static readonly Error NoteTooLong = Error.BadRequest("Kpi.NoteTooLong", "The note can be at most 1,000 characters.");
    public static readonly Error TaskNotDone = Error.Conflict("Kpi.TaskNotDone", "Only done tasks can be evaluated.");
    public static readonly Error SelfAssessmentExists = Error.Conflict("Kpi.SelfAssessmentExists", "You already rated this task.");
    public static readonly Error SelfAssessmentClosed = Error.Conflict("Kpi.SelfAssessmentClosed",
        "Self-assessment is possible within 7 days of completing the task.");
    public static readonly Error SettingsInvalid = Error.BadRequest("Kpi.SettingsInvalid", "Some KPI settings are out of range.");
    public static readonly Error TargetInvalid = Error.BadRequest("Kpi.TargetInvalid", "Unknown KPI or target out of range.");
    public static readonly Error CapacityInvalid = Error.BadRequest("Kpi.CapacityInvalid",
        "Capacity must be 0 to 200 points with a reason (3 to 300 characters), and the end date can't be in the past.");
    public static readonly Error ExcuseNotLate = Error.Conflict("Kpi.ExcuseNotLate", "Only a task finished late or overdue now can have its delay excused.");
    public static readonly Error ExcuseTooLate = Error.Conflict("Kpi.ExcuseTooLate", "A delay can be excused up to 30 days after the task was done.");
    public static readonly Error ExcusePending = Error.Conflict("Kpi.ExcusePending", "A request to excuse this delay is already waiting for a decision.");
    public static readonly Error ExcuseApproved = Error.Conflict("Kpi.ExcuseApproved", "This delay is already excused.");
    public static readonly Error ExcuseDecided = Error.Conflict("Kpi.ExcuseDecided", "This request was already decided.");
    public static readonly Error ExcuseSelf = Error.Forbidden("Kpi.ExcuseSelf", "You can't decide on your own request.");
    public static readonly Error ExcuseNotFound = Error.NotFound("Kpi.ExcuseNotFound", "There is no delay request on this task.");
    public static readonly Error ExcuseNotAllowed = Error.Forbidden("Kpi.ExcuseNotAllowed", "You can't ask or decide on this delay.");
    public static readonly Error ReasonRequired = Error.BadRequest("Kpi.ReasonRequired", "Give a reason (3 to 1,000 characters).");
    public static readonly Error ReasonKindInvalid = Error.BadRequest("Kpi.ReasonKindInvalid", "Choose a delay reason.");
    public static readonly Error TimeNotAllowed = Error.Forbidden("Kpi.TimeNotAllowed", "Only the task's people can log time on it.");
    public static readonly Error TimeInvalid = Error.BadRequest("Kpi.TimeInvalid",
        "Log 1 minute to 24 hours on a date that isn't in the future.");
    public static readonly Error TimeEntryNotFound = Error.NotFound("Kpi.TimeEntryNotFound", "This time entry doesn't exist.");
    public static readonly Error TimeEntryLocked = Error.Conflict("Kpi.TimeEntryLocked", "Time entries can be changed for 7 days.");
    public static readonly Error TimerRunning = Error.Conflict("Kpi.TimerRunning", "You already have a timer running. Stop it first.");
    public static readonly Error TimerNotRunning = Error.Conflict("Kpi.TimerNotRunning", "No timer is running on this task.");
    public static readonly Error TaskClosed = Error.Conflict("Kpi.TaskClosed", "The task is archived or not open.");
    public static readonly Error ExportFormatInvalid = Error.BadRequest("Kpi.ExportFormatInvalid", "format must be json or xlsx.");
    public static readonly Error ExportTooLarge = Error.BadRequest("Kpi.ExportTooLarge", "The export is limited to 10,000 rows. Narrow the period.");
    public static readonly Error Concurrency = Error.Conflict("Kpi.Concurrency", "Someone else changed this. Reload and try again.");
}
