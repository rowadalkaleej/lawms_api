namespace Domain.Errors;

/// <summary>
/// Task errors (feature 06, 03-design §21). Codes follow the built convention (<c>Task.NotFound</c>, like
/// <c>WorkItem.NotFound</c>); validation failures are 400 like Feature 05. Not visible and missing give the same 404.
/// </summary>
public static class TaskErrors
{
    public static readonly Error NotFound = Error.NotFound("Task.NotFound", "This task doesn't exist or you don't have access to it.");
    public static readonly Error Concurrency = Error.Conflict("Task.Concurrency", "Someone else changed this task. Reload and try again.");
    public static readonly Error InvalidTransition = Error.Conflict("Task.InvalidTransition", "This action is not allowed in the task's current status.");
    public static readonly Error NotAllowed = Error.Forbidden("Task.NotAllowed", "You can't do this on this task.");
    public static readonly Error Archived = Error.Conflict("Task.Archived", "This task (or its work item) is archived and read-only.");
    public static readonly Error WorkItemNotOpen = Error.Conflict("Task.WorkItemNotOpen", "Tasks can only be added to an open work item.");
    public static readonly Error WorkItemNotFound = Error.BadRequest("Task.WorkItemNotFound", "The work item doesn't exist or you don't have access to it.");
    public static readonly Error CreateNotAllowed = Error.Forbidden("Task.CreateNotAllowed",
        "Only the owner, members and people who manage work items can add tasks to this work item.");
    public static readonly Error TypeInactive = Error.BadRequest("Task.TypeInactive", "Choose an active task type.");
    public static readonly Error AssigneeInvalid = Error.BadRequest("Task.AssigneeInvalid", "The assignee must be an active user who can open tasks.");
    public static readonly Error AssigneeRequired = Error.BadRequest("Task.AssigneeRequired", "Choose who does this task.");
    public static readonly Error ReviewerInvalid = Error.BadRequest("Task.ReviewerInvalid",
        "The reviewer must be an active user who can review, can open this task, and is not the assignee.");
    public static readonly Error ParticipantInvalid = Error.BadRequest("Task.ParticipantInvalid",
        "Every participant must be an active user who can open tasks, and not the assignee.");
    public static readonly Error TooManyParticipants = Error.BadRequest("Task.TooManyParticipants", $"A task can have at most {TaskLimits.MaxParticipants} participants.");
    public static readonly Error AssignNotAllowed = Error.Forbidden("Task.AssignNotAllowed", "Only people who assign tasks or the work item's owner can give tasks to others.");
    public static readonly Error ChecklistIncomplete = Error.Conflict("Task.ChecklistIncomplete", "Tick every checklist line first.");
    public static readonly Error ChecklistTooLong = Error.BadRequest("Task.ChecklistTooLong", $"A checklist can have at most {TaskLimits.MaxChecklist} lines of 1 to 300 characters.");
    public static readonly Error ChecklistItemNotFound = Error.NotFound("Task.ChecklistItemNotFound", "The checklist line was not found.");
    public static readonly Error OpenSubtasks = Error.Conflict("Task.OpenSubtasks", "Finish or cancel the subtasks first.");
    public static readonly Error ReviewRequired = Error.Conflict("Task.ReviewRequired", "This task needs a review. Submit it for review instead.");
    public static readonly Error ReviewNotRequired = Error.Conflict("Task.ReviewNotRequired", "This task doesn't need a review. Complete it instead.");
    public static readonly Error ReviewerRequired = Error.BadRequest("Task.ReviewerRequired",
        "Nobody can review this task: there is no supervisor on its work item. Choose a reviewer.");
    public static readonly Error NotReviewer = Error.Forbidden("Task.NotReviewer", "Only the task's reviewers can decide this review.");
    public static readonly Error ReviewAlreadyDecided = Error.Conflict("Task.ReviewAlreadyDecided", "Another reviewer already decided this review.");
    public static readonly Error NoteRequired = Error.BadRequest("Task.NoteRequired", "Say what needs to change (3 to 1,000 characters).");
    public static readonly Error DueRequiredForRecurrence = Error.BadRequest("Task.DueRequiredForRecurrence", "A repeating task needs a due date.");
    public static readonly Error RecurrenceInvalid = Error.BadRequest("Task.RecurrenceInvalid", "Choose every week (day 0–6) or every month (day 1–31), ending on or after the due date.");
    public static readonly Error ScheduleAndRepeat = Error.BadRequest("Task.ScheduleAndRepeat", "A task can't be both hidden until its start date and repeating.");
    public static readonly Error ScheduleNeedsFutureStart = Error.BadRequest("Task.ScheduleNeedsFutureStart", "Only a task that starts after today can be hidden until its start date.");
    public static readonly Error SubtaskDepth = Error.BadRequest("Task.SubtaskDepth", "A subtask can't have subtasks.");
    public static readonly Error ParentInvalid = Error.BadRequest("Task.ParentInvalid", "The parent task must be open and on the same work item.");
    public static readonly Error ReasonRequired = Error.BadRequest("Task.ReasonRequired", "Give a reason (3 to 1,000 characters).");
    public static readonly Error DueBeforeStart = Error.BadRequest("Task.DueBeforeStart", "The due date must be on or after the start date.");
    public static readonly Error DeadlineNotAllowed = Error.Forbidden("Task.DeadlineNotAllowed",
        "Only the task's creator and the supervisors on its work item can set or change the due date.");
    public static readonly Error HoursInvalid = Error.BadRequest("Task.HoursInvalid", "Hours must be 0 to 999.5 in steps of 0.5.");
    public static readonly Error MentionInvalid = Error.BadRequest("Task.MentionInvalid", "You can only mention people who can open this task.");
    public static readonly Error CommentNotFound = Error.NotFound("Task.CommentNotFound", "The comment was not found.");
    public static readonly Error CommentNotEditable = Error.Forbidden("Task.CommentNotEditable", "Only the author can change this comment.");
    public static readonly Error NoSeries = Error.Conflict("Task.NoSeries", "This task doesn't repeat.");
    public static readonly Error SettingsInvalid = Error.BadRequest("Task.SettingsInvalid", "One or more settings are out of range.");

    // archive and delete (standalone tasks, 03-design §17)
    public static readonly Error ArchiveNotAllowed = Error.Conflict("Task.ArchiveNotAllowed",
        "Only done or cancelled tasks without a work item can be archived. Tasks of a work item follow their work item.");
    public static readonly Error NotArchived = Error.Conflict("Task.NotArchived", "Archive the task before deleting it.");
    public static readonly Error ConfirmMismatch = Error.BadRequest("Task.ConfirmMismatch", "Type the task's reference exactly to confirm.");
    public static readonly Error PasswordIncorrect = Error.BadRequest("Task.PasswordIncorrect", "The password is not correct.");

    public static Error DeleteTooEarly(DateOnly availableFrom) =>
        Error.Conflict("Task.DeleteTooEarly", $"This task can be deleted from {availableFrom:yyyy-MM-dd}.")
            with { Metadata = new Dictionary<string, object?> { ["availableFrom"] = availableFrom.ToString("yyyy-MM-dd") } };

    public static Error DeleteBlocked(IReadOnlyList<string> reasons) =>
        Error.Conflict("Task.DeleteBlocked", "Something linked to this task prevents deleting it.")
            with { Metadata = new Dictionary<string, object?> { ["reasons"] = reasons } };

    /// <summary>
    /// T4: on a confidential / restricted item every task person must be on the item. <paramref name="canAdd"/> tells the
    /// web whether to offer "add them as members" (send again with <c>confirmAddToWorkItem</c>).
    /// </summary>
    public static Error PersonNotOnItem(IReadOnlyList<Guid> people, bool canAdd) =>
        Error.BadRequest("Task.PersonNotOnItem", canAdd
                ? "Some people are not on this confidential work item. Confirm to add them as members."
                : "Some people are not on this confidential work item, and you can't add them. Ask the item's owner.")
            with { Metadata = new Dictionary<string, object?> { ["people"] = people, ["canAdd"] = canAdd } };
}

/// <summary>Calendar errors (03-design §21).</summary>
public static class CalendarErrors
{
    public static readonly Error RangeTooLarge = Error.BadRequest("Calendar.RangeTooLarge", $"Ask for at most {CalendarLimits.MaxRangeDays} days at a time.");
    public static readonly Error RangeInvalid = Error.BadRequest("Calendar.RangeInvalid", "The end of the range must be after its start.");
    public static readonly Error ScopeNotAllowed = Error.Forbidden("Calendar.ScopeNotAllowed", "You can only see your own calendar.");
    public static readonly Error EventNotFound = Error.NotFound("Calendar.EventNotFound", "This event doesn't exist or you don't have access to it.");
    public static readonly Error Concurrency = Error.Conflict("Calendar.Concurrency", "Someone else changed this event. Reload and try again.");
    public static readonly Error NotAllowed = Error.Forbidden("Calendar.NotAllowed", "Only the event's creator, the work item's owner or a manager can change this event.");
    public static readonly Error Cancelled = Error.Conflict("Calendar.Cancelled", "This event is cancelled.");
    public static readonly Error TypeInvalid = Error.BadRequest("Calendar.TypeInvalid", "Choose meeting, follow-up or legal date.");
    public static readonly Error TitleInvalid = Error.BadRequest("Calendar.TitleInvalid", "The title must be 3 to 200 characters.");
    public static readonly Error TimeInvalid = Error.BadRequest("Calendar.TimeInvalid", "The end time must be after the start time.");
    public static readonly Error InviteeInvalid = Error.BadRequest("Calendar.InviteeInvalid", "Every invitee must be an active user who can open tasks.");
    public static readonly Error TooManyInvitees = Error.BadRequest("Calendar.TooManyInvitees", $"An event can have at most {CalendarLimits.MaxInvitees} invitees.");
    public static readonly Error SourceNoteRequired = Error.BadRequest("Calendar.SourceNoteRequired", "Say where this legal date comes from (3 to 1,000 characters).");
    public static readonly Error VerifierInvalid = Error.BadRequest("Calendar.VerifierInvalid",
        "The verifier must be an active user who can review, can open the work item, and is not you.");
    public static readonly Error NotVerifier = Error.Forbidden("Calendar.NotVerifier", "Only the chosen verifier can verify this legal date.");
    public static readonly Error NotLegalDate = Error.Conflict("Calendar.NotLegalDate", "Only legal dates are verified.");
    public static readonly Error AlreadyVerified = Error.Conflict("Calendar.AlreadyVerified", "This legal date is already verified.");
    public static readonly Error NoteTooLong = Error.BadRequest("Calendar.NoteTooLong", "The note can be at most 2,000 characters.");
}
