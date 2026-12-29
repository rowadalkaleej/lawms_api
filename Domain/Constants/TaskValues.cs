namespace Domain.Constants;

/// <summary>Task status (feature 06, 03-design §5, 09 §3). <c>scheduled</c> = created, hidden until released.</summary>
public static class TaskStatuses
{
    public const string Scheduled = "scheduled";
    public const string Todo = "todo";
    public const string InProgress = "in_progress";
    public const string InReview = "in_review";
    public const string Done = "done";
    public const string OnHold = "on_hold";
    public const string Cancelled = "cancelled";

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(Scheduled, "Scheduled", "مجدولة"),
        new(Todo, "To do", "قيد الانتظار"),
        new(InProgress, "In progress", "قيد التنفيذ"),
        new(InReview, "In review", "قيد المراجعة"),
        new(Done, "Done", "منجزة"),
        new(OnHold, "On hold", "معلقة"),
        new(Cancelled, "Cancelled", "ملغاة"),
    ];

    /// <summary>Open work: blocks closing the work item (03-design §2, 09 SC8).</summary>
    public static IReadOnlyList<string> Open { get; } = [Scheduled, Todo, InProgress, InReview, OnHold];

    /// <summary>Counts for overdue (prototype isOverdue): on hold, in review and scheduled are never overdue.</summary>
    public static IReadOnlyList<string> Active { get; } = [Todo, InProgress];

    /// <summary>Statuses shown on the board (on hold only when asked).</summary>
    public static IReadOnlyList<string> Board { get; } = [Todo, InProgress, InReview, Done, OnHold];

    public static bool IsValid(string? value) => All.Any(v => v.Key == value);

    public static bool IsOpen(string status) => status is Scheduled or Todo or InProgress or InReview or OnHold;

    public static bool IsActive(string status) => status is Todo or InProgress;

    public static bool IsFinished(string status) => status is Done or Cancelled;
}

public static class TaskComplexities
{
    public const string Simple = "simple";
    public const string Moderate = "moderate";
    public const string Complex = "complex";

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(Simple, "Simple", "بسيطة"),
        new(Moderate, "Moderate", "متوسطة"),
        new(Complex, "Complex", "معقدة"),
    ];

    public static bool IsValid(string? value) => value is Simple or Moderate or Complex;
}

public static class ReviewDecisions
{
    public const string Approve = "approve";
    public const string Changes = "changes";

    public static bool IsValid(string? value) => value is Approve or Changes;
}

/// <summary>Where a review group member came from (03-design §7, owner answer Q13).</summary>
public static class TaskReviewerSources
{
    public const string ItemSupervisor = "item_supervisor";
    public const string Chosen = "chosen";
}

/// <summary>Repeat rules for recurring tasks and calendar events (03-design §10, §12.2).</summary>
public static class RecurrenceFrequencies
{
    public const string Weekly = "weekly";
    public const string Monthly = "monthly";

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(Weekly, "Every week", "كل أسبوع"),
        new(Monthly, "Every month", "كل شهر"),
    ];

    public static bool IsValid(string? value) => value is Weekly or Monthly;

    /// <summary>Weekly: day of week 0–6 (Sunday = 0). Monthly: day of month 1–31 (last day when shorter).</summary>
    public static bool IsValidDay(string frequency, int day) => frequency switch
    {
        Weekly => day is >= 0 and <= 6,
        Monthly => day is >= 1 and <= 31,
        _ => false,
    };
}

public static class TaskSeriesStopReasons
{
    public const string Manual = "manual";
    public const string ItemClosed = "item_closed";
    public const string ItemCancelled = "item_cancelled";
    public const string ItemArchived = "item_archived";
    public const string AssigneeInactive = "assignee_inactive";
    public const string Ended = "ended";
}

/// <summary>List scopes and tabs (03-design §4, 09 §4).</summary>
public static class TaskScopes
{
    public const string Mine = "mine";
    public const string Created = "created";
    public const string Review = "review";
    public const string MyItems = "my_items";
    public const string Participating = "participating";
    public const string Overdue = "overdue";
    public const string Unassigned = "unassigned";
    public const string Scheduled = "scheduled";
    public const string All = "all";

    public static bool IsValid(string? value) =>
        value is Mine or Created or Review or MyItems or Participating or Overdue or Unassigned or Scheduled or All;
}

/// <summary>Keys of <c>allowedActions</c> returned with a task (03-design §6, 09, 10).</summary>
public static class TaskActions
{
    public const string Edit = "edit";
    public const string Start = "start";
    public const string Complete = "complete";
    public const string SubmitReview = "submit_review";
    public const string WithdrawReview = "withdraw_review";
    public const string Approve = "approve";
    public const string RequestChanges = "request_changes";
    public const string Hold = "hold";
    public const string Resume = "resume";
    public const string Reopen = "reopen";
    public const string Cancel = "cancel";
    public const string Reassign = "reassign";
    public const string ChangeReviewer = "change_reviewer";
    public const string ChangeDeadline = "change_deadline";
    public const string ChecklistTick = "checklist_tick";
    public const string ChecklistEdit = "checklist_edit";
    public const string ChecklistAdd = "checklist_add";
    public const string Participants = "participants";
    public const string AddSubtask = "add_subtask";
    public const string PostUpdate = "post_update";
    public const string Comment = "comment";
    public const string Effort = "effort";
    public const string Series = "series";
    public const string StopSeries = "stop_series";
    public const string Release = "release";
    public const string Attach = "attach";
    public const string AddDocument = "add_document";
    public const string Archive = "archive";
    public const string Unarchive = "unarchive";
    public const string Delete = "delete";
}

/// <summary>Kinds of rows in a task's history (03-design §18, 09 §8).</summary>
public static class TaskActivityKinds
{
    public const string Created = "created";
    public const string Scheduled = "scheduled";
    public const string Released = "released";
    public const string ReleaseFailed = "release_failed";
    public const string DetailsChanged = "details_changed";
    public const string StatusChanged = "status_changed";
    public const string Assigned = "assigned";
    public const string ReviewerChanged = "reviewer_changed";
    public const string ReviewSubmitted = "review_submitted";
    public const string ReviewApproved = "review_approved";
    public const string ChangesRequested = "changes_requested";
    public const string ReviewWithdrawn = "review_withdrawn";
    public const string DeadlineChanged = "deadline_changed";
    public const string ChecklistChanged = "checklist_changed";
    public const string ParticipantsChanged = "participants_changed";
    public const string SubtaskAdded = "subtask_added";
    public const string UpdatePosted = "update_posted";
    public const string EffortChanged = "effort_changed";
    public const string SeriesChanged = "series_changed";
    public const string CancelledByItem = "cancelled_by_item";
    public const string AttachmentAdded = "attachment_added";
    public const string AttachmentRenamed = "attachment_renamed";
    public const string AttachmentRemoved = "attachment_removed";
    public const string AttachmentRestored = "attachment_restored";
    public const string DocumentAdded = "document_added";   // feature 11
    public const string Archived = "archived";
    public const string Unarchived = "unarchived";

    /// <summary>On the work item's history when task people are added to it (T4).</summary>
    public const string AddedToItemAsMember = "added_to_item_as_member";
}

/// <summary>Pending action kinds opened by tasks and calendar events (03-design §14).</summary>
public static class TaskPendingKinds
{
    public const string Start = "task.start";
    public const string Review = "task.review";
    public const string Overdue = "task.overdue";
    public const string VerifyLegalDate = "calendar.verify_legal_date";

    public static IReadOnlyList<string> TaskKinds { get; } = [Start, Review, Overdue];
}

/// <summary>Limits fixed in code (03-design §16, 10 TA6).</summary>
public static class TaskLimits
{
    public const int TitleMin = 3;
    public const int TitleMax = 300;
    public const int DescriptionMax = 8000;
    public const int ReasonMin = 3;
    public const int ReasonMax = 1000;
    public const int CommentMax = 4000;
    public const int UpdateMax = 2000;
    public const int MaxParticipants = 20;
    public const int MaxChecklist = 50;
    public const int ChecklistTextMax = 300;
    public const decimal MaxHours = 999.5m;
    public const int MaxMentions = 20;
    public const int AuthorRemoveHours = 24;
    public const int MaxActiveFilesPerTask = 50;
    public const int TaskQuotaMb = 250;
    public const int BoardPerColumnDefault = 50;
    public const int OldDoneDays = 90;
    public const int DueWithinMax = 365;

    /// <summary>0–999.5 in steps of 0.5.</summary>
    public static bool ValidHours(decimal? hours) => hours is null || (hours >= 0 && hours <= MaxHours && hours * 2 == decimal.Truncate(hours.Value * 2));
}

/// <summary>Calendar event values (03-design §12).</summary>
public static class CalendarEventTypes
{
    public const string Meeting = "meeting";
    public const string FollowUp = "follow_up";
    public const string LegalDate = "legal_date";

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(Meeting, "Meeting", "اجتماع"),
        new(FollowUp, "Follow-up", "متابعة"),
        new(LegalDate, "Legal date", "موعد نظامي"),
    ];

    public static bool IsValid(string? value) => value is Meeting or FollowUp or LegalDate;
}

public static class CalendarEventStatuses
{
    public const string Scheduled = "scheduled";
    public const string Cancelled = "cancelled";
}

public static class LegalDateVerification
{
    public const string NotVerified = "not_verified";
    public const string Verified = "verified";
}

public static class CalendarEntryKinds
{
    public const string Task = "task";
    public const string WorkItem = "work_item";
    public const string Event = "event";
    public const string Report = "report";
    public const string Correspondence = "correspondence";
    public const string NonWorking = "non_working";

    public static IReadOnlyList<string> All { get; } = [Task, WorkItem, Event, Report, Correspondence, NonWorking];
}

public static class CalendarLimits
{
    public const int MaxRangeDays = 42;
    public const int TitleMin = 3;
    public const int TitleMax = 200;
    public const int NoteMax = 2000;
    public const int SourceNoteMax = 1000;
    public const int MaxInvitees = 50;
    public const int CancelledVisibleDays = 30;
}
