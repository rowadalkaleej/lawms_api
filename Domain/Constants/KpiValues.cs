namespace Domain.Constants;

/// <summary>Kinds of rows in <c>kpi_facts</c> (feature 08, 03-design §2; report kinds reserved for the Reports module, X1).</summary>
public static class KpiFactKinds
{
    public const string TaskAssigned = "task_assigned";
    public const string TaskFinished = "task_finished";
    public const string ReviewDecided = "review_decided";
    public const string RoutingFinished = "routing_finished";
    public const string WorkItemFinished = "work_item_finished";
    public const string TaskEvaluated = "task_evaluated";
    public const string ReportSubmitted = "report_submitted";
    public const string ReportDecided = "report_decided";

    // Letters (feature 10, 09 §4). An approval decision is a review_decided fact of the approver.
    public const string LetterStarted = "letter_started";
    public const string LetterAnswered = "letter_answered";
    public const string LetterApproved = "letter_approved";
    public const string LetterSent = "letter_sent";
    public const string LetterDeadlineChanged = "letter_deadline_changed";
    public const string LetterReopened = "letter_reopened";

    public static IReadOnlyList<string> All { get; } =
        [TaskAssigned, TaskFinished, ReviewDecided, RoutingFinished, WorkItemFinished, TaskEvaluated, ReportSubmitted, ReportDecided,
         LetterStarted, LetterAnswered, LetterApproved, LetterSent, LetterDeadlineChanged, LetterReopened];

    /// <summary>Kinds with at most one row per subject: a later event replaces the row (reopen → done again).</summary>
    public static IReadOnlyList<string> Single { get; } = [TaskFinished, WorkItemFinished, TaskEvaluated, RoutingFinished];
}

/// <summary>Q8: on delete the manager keeps (default) or removes the record's KPI facts.</summary>
public static class KpiHistoryChoices
{
    public const string Keep = "keep";
    public const string Remove = "remove";

    public static bool IsValid(string? value) => value is null or Keep or Remove;
}

public static class KpiSubjectKinds
{
    public const string Task = "task";
    public const string Routing = "routing";
    public const string WorkItem = "work_item";
    public const string Report = "report";
    public const string Correspondence = "correspondence";
}

public static class KpiOutcomes
{
    public const string Done = "done";
    public const string Cancelled = "cancelled";
    public const string Approved = "approved";
    public const string ChangesRequested = "changes_requested";
    public const string Completed = "completed";
    public const string Returned = "returned";
    public const string Closed = "closed";
}

public static class KpiFactSources
{
    public const string Live = "live";
    public const string Backfill = "backfill";
}

/// <summary>Load levels (03-design §7).</summary>
public static class LoadLevels
{
    public const string Light = "light";
    public const string Moderate = "moderate";
    public const string High = "high";

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(Light, "Light", "خفيف"),
        new(Moderate, "Moderate", "متوسط"),
        new(High, "High", "مرتفع"),
    ];
}

/// <summary>Period presets (Q16). Custom periods are at most 366 days.</summary>
public static class KpiPeriods
{
    public const string Last30 = "last_30";
    public const string Last90 = "last_90";
    public const string Last180 = "last_180";
    public const string ThisMonth = "this_month";
    public const string LastMonth = "last_month";
    public const string ThisYear = "this_year";
    public const string Custom = "custom";

    public const int MaxDays = 366;
    public static readonly DateOnly Earliest = new(2020, 1, 1);

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(Last30, "Last 30 days", "آخر 30 يومًا"),
        new(Last90, "Last 90 days", "آخر 90 يومًا"),
        new(Last180, "Last 6 months", "آخر 6 أشهر"),
        new(ThisMonth, "This month", "هذا الشهر"),
        new(LastMonth, "Last month", "الشهر الماضي"),
        new(ThisYear, "This year", "هذا العام"),
        new(Custom, "Custom", "مخصص"),
    ];

    public static bool IsPreset(string? value) => value is Last30 or Last90 or Last180 or ThisMonth or LastMonth or ThisYear;
}

/// <summary>The five quality criteria (Q22, prototype).</summary>
public static class EvaluationCriteria
{
    public const string Accuracy = "accuracy";
    public const string Completeness = "completeness";
    public const string Timeliness = "timeliness";
    public const string Professionalism = "professionalism";
    public const string Responsiveness = "responsiveness";

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(Accuracy, "Accuracy", "الدقة"),
        new(Completeness, "Completeness", "الاكتمال"),
        new(Timeliness, "Timeliness", "الالتزام بالوقت"),
        new(Professionalism, "Professionalism", "الاحترافية"),
        new(Responsiveness, "Responsiveness", "الاستجابة"),
    ];
}

/// <summary>Reasons for an excused delay (X11).</summary>
public static class DelayExcuseReasons
{
    public const string ExternalParty = "external_party";
    public const string AuthoritySchedule = "authority_schedule";
    public const string WaitingInformation = "waiting_information";
    public const string Other = "other";

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(ExternalParty, "External party", "جهة خارجية"),
        new(AuthoritySchedule, "Court or authority schedule", "مواعيد محكمة أو جهة رسمية"),
        new(WaitingInformation, "Waiting for information", "انتظار معلومات"),
        new(Other, "Other", "أخرى"),
    ];

    public static bool IsValid(string? value) => All.Any(x => x.Key == value);
}

public static class DelayExcuseDecisions
{
    public const string Approved = "approved";
    public const string Rejected = "rejected";
}

public static class TimeEntrySources
{
    public const string Timer = "timer";
    public const string Manual = "manual";
    public const string Migrated = "migrated";
}

public static class KpiPendingKinds
{
    public const string ExcuseDelay = "task.excuse_delay";
}

public static class KpiLimits
{
    public const int NoteMax = 1000;
    public const int ReasonMin = 3;
    public const int ReasonMax = 1000;
    public const int CapacityReasonMax = 300;
    public const int TimeNoteMax = 300;
    public const int MaxRedistribute = 50;
    public const int MaxExportRows = 10_000;
    public const int ExcuseRequestDays = 30;
    public const int SelfAssessmentDays = 7;
    public const int TimeEntryEditDays = 7;
    public const int MinutesPerEntryMax = 1440;
    public const int BenchmarkMinPeople = 3;
    public const int DigestDropPoints = 10;
    public const int DigestReviewWaitWorkingDays = 2;
}

/// <summary>One KPI shown in the app (03-design §6): label, definition text, direction, unit, group.</summary>
public sealed record KpiDefinition(
    string Code, string Group, string NameEn, string NameAr, string DefinitionEn, string DefinitionAr, string Direction, string Unit,
    bool Available = true);

public static class KpiDirections
{
    public const string Higher = "higher";
    public const string Lower = "lower";
    public const string Neutral = "neutral";
}

public static class KpiUnits
{
    public const string Count = "count";
    public const string Percent = "percent";
    public const string Days = "days";
    public const string Hours = "hours";
    public const string Score = "score";
}

/// <summary>Every KPI the app computes, with the text of "How these are calculated" (03-design §6.2, X1, X12, X16).</summary>
public static class KpiCatalog
{
    public const string Assigned = "assigned";
    public const string Completed = "completed";
    public const string CompletionRate = "completion_rate";
    public const string OnTimeRate = "on_time_rate";
    public const string OverdueNow = "overdue_now";
    public const string CompletionDays = "completion_days";
    public const string ReviewTurnaround = "review_turnaround";
    public const string FirstPassRate = "first_pass_rate";
    public const string AvgRework = "avg_rework";
    public const string RoutingResponse = "routing_response";
    public const string RoutingOnTime = "routing_on_time";
    public const string ItemsClosed = "items_closed";
    public const string ItemsOnTime = "items_on_time";
    public const string EffortAccuracy = "effort_accuracy";
    public const string Quality = "quality";
    public const string HoursLogged = "hours_logged";
    public const string ReportsSubmitted = "reports_submitted";
    public const string ReportsApproved = "reports_approved";
    public const string ReportFirstPass = "report_first_pass_rate";

    public static IReadOnlyList<KpiDefinition> All { get; } =
    [
        new(Assigned, "delivery", "Assigned", "المسندة",
            "Tasks given to the person in the period (each assignment once).", "المهام التي أُسندت إلى الشخص خلال الفترة (كل إسناد مرة واحدة).",
            KpiDirections.Neutral, KpiUnits.Count),
        new(Completed, "delivery", "Completed", "المنجزة",
            "Tasks the person finished in the period.", "المهام التي أنجزها الشخص خلال الفترة.", KpiDirections.Higher, KpiUnits.Count),
        new(CompletionRate, "delivery", "Completion rate", "نسبة الإنجاز",
            "Tasks due in the period that are done, divided by tasks due in the period. Cancelled tasks are excluded.",
            "المهام المستحقة في الفترة والمنجزة مقسومة على المهام المستحقة في الفترة. تُستبعد المهام الملغاة.", KpiDirections.Higher, KpiUnits.Percent),
        new(OnTimeRate, "delivery", "On-time rate", "الإنجاز في الوقت",
            "Tasks done on or before the due date in force at completion, divided by done tasks with a due date. Approved excused delays count as on time.",
            "المهام المنجزة في موعدها المعتمد عند الإنجاز أو قبله مقسومة على المنجزة ذات الموعد. التأخير المعذور المعتمد يُحتسب في الوقت.",
            KpiDirections.Higher, KpiUnits.Percent),
        new(OverdueNow, "delivery", "Overdue now", "متأخرة الآن",
            "Open tasks (to do or in progress) past their due date today.", "المهام المفتوحة (قيد الانتظار أو التنفيذ) التي تجاوزت موعدها اليوم.",
            KpiDirections.Lower, KpiUnits.Count),
        new(CompletionDays, "delivery", "Completion time", "مدة الإنجاز",
            "Median working days from the assignment to the person until done (average in the tooltip).",
            "وسيط أيام العمل من إسناد المهمة إلى الشخص حتى إنجازها (المتوسط في التلميح).", KpiDirections.Lower, KpiUnits.Days),
        new(ReviewTurnaround, "reviews", "Review turnaround", "زمن المراجعة",
            "Median working hours from submission for review to the person's decision.",
            "وسيط ساعات العمل من تقديم المهمة للمراجعة حتى قرار الشخص.", KpiDirections.Lower, KpiUnits.Hours),
        new(FirstPassRate, "reviews", "First-pass approval", "الاعتماد من أول مرة",
            "Reviewed done tasks approved without a change request, divided by reviewed done tasks.",
            "المهام المراجعة المنجزة المعتمدة دون طلب تعديل مقسومة على المهام المراجعة المنجزة.", KpiDirections.Higher, KpiUnits.Percent),
        new(AvgRework, "reviews", "Rework rounds", "جولات التعديل",
            "Average change requests per reviewed done task.", "متوسط طلبات التعديل لكل مهمة مراجعة منجزة.", KpiDirections.Lower, KpiUnits.Count),
        new(RoutingResponse, "routings", "Routing response time", "زمن الرد على المعاملات",
            "Median working hours from receiving a routing (action, response, coordination, delegation) to completing or returning it.",
            "وسيط ساعات العمل من استلام المعاملة (إجراء، رد، تنسيق، تفويض) حتى إنجازها أو إعادتها.", KpiDirections.Lower, KpiUnits.Hours),
        new(RoutingOnTime, "routings", "Routings answered on time", "المعاملات المنجزة في موعدها",
            "Routings answered on or before their deadline, divided by answered routings with a deadline.",
            "المعاملات التي أُجيب عنها في موعدها أو قبله مقسومة على المعاملات ذات الموعد.", KpiDirections.Higher, KpiUnits.Percent),
        new(ItemsClosed, "items", "Work items closed", "موضوعات مغلقة",
            "Work items the person owned and closed in the period.", "موضوعات العمل التي يملكها الشخص وأُغلقت خلال الفترة.",
            KpiDirections.Higher, KpiUnits.Count),
        new(ItemsOnTime, "items", "Items closed on time", "موضوعات مغلقة في موعدها",
            "Closed on or before the item's due date, divided by items closed.", "المغلقة في موعدها أو قبله مقسومة على الموضوعات المغلقة.",
            KpiDirections.Higher, KpiUnits.Percent),
        new(EffortAccuracy, "effort", "Actual vs estimate", "الفعلي مقابل المقدر",
            "Hours spent divided by hours estimated on done tasks with both (100% = exact).",
            "الساعات الفعلية مقسومة على المقدرة في المهام المنجزة التي لها الاثنتان (100% = مطابق).", KpiDirections.Neutral, KpiUnits.Percent),
        new(HoursLogged, "effort", "Hours logged", "الساعات المسجلة",
            "Time entries the person logged in the period.", "الوقت الذي سجله الشخص خلال الفترة.", KpiDirections.Neutral, KpiUnits.Hours),
        new(Quality, "quality", "Quality (1–5)", "الجودة (1–5)",
            "Average evaluation of the person's tasks evaluated in the period.", "متوسط تقييم مهام الشخص المقيّمة خلال الفترة.",
            KpiDirections.Higher, KpiUnits.Score),
        new(ReportsSubmitted, "reports", "Reports submitted", "التقارير المقدمة",
            "Reports the person submitted for approval in the period (each version once).", "التقارير التي رفعها الشخص للاعتماد خلال الفترة (كل إصدار مرة واحدة).",
            KpiDirections.Neutral, KpiUnits.Count),
        new(ReportsApproved, "reports", "Reports approved", "التقارير المعتمدة",
            "Reports approved in the period.", "التقارير المعتمدة خلال الفترة.", KpiDirections.Higher, KpiUnits.Count),
        new(ReportFirstPass, "reports", "Reports approved first time", "التقارير المعتمدة من أول مرة",
            "Reports approved without changes, divided by reports decided.", "التقارير المعتمدة دون تعديل مقسومة على التقارير التي بُت فيها.",
            KpiDirections.Higher, KpiUnits.Percent),
    ];

    public static bool IsValid(string? code) => All.Any(k => k.Code == code);

    public static KpiDefinition Get(string code) => All.First(k => k.Code == code);
}
