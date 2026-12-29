namespace Domain.Constants;

/// <summary>A value fixed in code with its labels (feature 05, 03-design §2).</summary>
public sealed record LabeledValue(string Key, string NameEn, string NameAr);

/// <summary>Work item status (03-design §5). "Archived" is a flag, not a status (11 §3).</summary>
public static class WorkItemStatuses
{
    public const string Open = "open";
    public const string InProgress = "in_progress";
    public const string InReview = "in_review";
    public const string OnHold = "on_hold";
    public const string Closed = "closed";
    public const string Cancelled = "cancelled";

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(Open, "Open", "مفتوح"),
        new(InProgress, "In progress", "قيد العمل"),
        new(InReview, "In review", "قيد المراجعة"),
        new(OnHold, "On hold", "معلق"),
        new(Closed, "Closed", "مغلق"),
        new(Cancelled, "Cancelled", "ملغى"),
    ];

    public static bool IsValid(string? value) => All.Any(v => v.Key == value);

    /// <summary>Closed or cancelled: no more work, can be archived.</summary>
    public static bool IsFinished(string status) => status is Closed or Cancelled;
}

/// <summary>Two levels (feature 11, 09 §1): internal, and restricted to the people assigned to the record and the department manager.</summary>
public static class Confidentiality
{
    public const string Internal = "internal";
    public const string Restricted = "restricted";

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(Internal, "Internal", "داخلي"),
        new(Restricted, "Restricted", "مقيد"),
    ];

    public static bool IsValid(string? value) => value is Internal or Restricted;

    public static int Level(string value) => value == Restricted ? 1 : 0;

    /// <summary>Every letter is restricted, on any work item or none (feature 11, 09 §1).</summary>
    public const string OfLetters = Restricted;

    /// <summary>
    /// The single visibility rule: a restricted record is for the people assigned to it. <c>records.full_access</c> (the department
    /// manager) counts as being assigned; no other permission opens it.
    /// </summary>
    public static bool CanSee(string confidentiality, bool isAssigned) => confidentiality == Internal || isAssigned;
}

/// <summary>A person's position on one work item (A4). One row per person; the stronger role wins.</summary>
public static class WorkItemRoles
{
    public const string Owner = "owner";
    public const string Member = "member";
    public const string Viewer = "viewer";
    public const string Creator = "creator";

    public static int Strength(string role) => role switch { Owner => 3, Member => 2, Viewer => 1, _ => 0 };
}

public static class WorkItemUpdateKinds
{
    public const string Update = "update";
    public const string Obstacle = "obstacle";
    public const string Delay = "delay";

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(Update, "Progress update", "تحديث إنجاز"),
        new(Obstacle, "Obstacle", "عائق"),
        new(Delay, "Delay reason", "سبب تأخير"),
    ];

    public static bool IsValid(string? value) => value is Update or Obstacle or Delay;
}

public static class ClosureRequestStatuses
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Withdrawn = "withdrawn";
}

public static class ClosureApprovalModes
{
    public const string None = "none";
    public const string OneStage = "one_stage";

    public static bool IsValid(string? value) => value is None or OneStage;
}

/// <summary>Keys of <c>allowedActions</c> returned with a work item (03-design §6, 09 §2, 11 §3).</summary>
public static class WorkItemActions
{
    public const string Edit = "edit";
    public const string Start = "start";
    public const string Hold = "hold";
    public const string Resume = "resume";
    public const string Close = "close";
    public const string Reopen = "reopen";
    public const string Cancel = "cancel";
    public const string WithdrawClosure = "withdraw_closure";
    public const string ApproveClosure = "approve_closure";
    public const string RejectClosure = "reject_closure";
    public const string Transfer = "transfer";
    public const string ManagePeople = "manage_people";
    public const string ChangeConfidentiality = "change_confidentiality";
    public const string PostUpdate = "post_update";
    public const string Comment = "comment";
    public const string RequestUpdate = "request_update";
    public const string Attach = "attach";
    public const string Archive = "archive";
    public const string Unarchive = "unarchive";
    public const string Delete = "delete";
    public const string AddTask = "add_task";
    public const string AddReport = "add_report";
    public const string AddCorrespondence = "add_correspondence";
    public const string AddDocument = "add_document";
}

/// <summary>Kinds of rows in a work item's activity history (03-design §10).</summary>
public static class WorkItemActivityKinds
{
    public const string Created = "created";
    public const string DetailsChanged = "details_changed";
    public const string StatusChanged = "status_changed";
    public const string ClosureRequested = "closure_requested";
    public const string ClosureApproved = "closure_approved";
    public const string ClosureRejected = "closure_rejected";
    public const string ClosureWithdrawn = "closure_withdrawn";
    public const string OwnershipTransferred = "ownership_transferred";
    public const string PeopleAdded = "people_added";
    public const string PeopleRemoved = "people_removed";
    public const string ConfidentialityChanged = "confidentiality_changed";
    public const string UpdatePosted = "update_posted";
    public const string UpdateRequested = "update_requested";
    public const string AttachmentAdded = "attachment_added";
    public const string AttachmentRenamed = "attachment_renamed";
    public const string AttachmentRemoved = "attachment_removed";
    public const string AttachmentRestored = "attachment_restored";
    public const string Archived = "archived";
    public const string Unarchived = "unarchived";
    public const string AddedAsMemberForTask = "added_to_item_as_member";
    public const string TasksCancelled = "tasks_cancelled";
    public const string DocumentAdded = "document_added";   // feature 11
}

/// <summary>Pending action kinds opened by work items (03-design §9).</summary>
public static class WorkItemPendingKinds
{
    public const string Start = "work_item.start";
    public const string ClosureApproval = "work_item.closure_approval";
    public const string UpdateRequest = "work_item.update_request";

    public static IReadOnlyList<string> All { get; } = [Start, ClosureApproval, UpdateRequest];
}

/// <summary>Limits fixed in code (03-design §7, 09 §4). Settings may lower the file limits, never raise them.</summary>
public static class WorkItemLimits
{
    public const int TitleMin = 3;
    public const int TitleMax = 300;
    public const int DescriptionMax = 8000;
    public const int ReasonMin = 3;
    public const int ReasonMax = 1000;
    public const int OutcomeMax = 4000;
    public const int CommentMax = 4000;
    public const int UpdateMax = 2000;
    public const int MaxPeople = 50;
    public const int AuthorRemoveHours = 24;

    public const int MaxFileMbCeiling = 100;
    public const int MaxFilesPerUploadCeiling = 20;
    public const int MaxActiveFilesPerItem = 100;
    public const int ItemQuotaMbCeiling = 5000;
    public const int FileNameMax = 200;
    public const int AttachmentDescriptionMax = 500;
}

/// <summary>
/// The attachment allowlist (09 §3), decided by content. Lives in code: the admin can only turn kinds off and lower
/// limits, never add a kind.
/// </summary>
public static class AttachmentKinds
{
    public const string Pdf = "pdf";
    public const string Word = "word";
    public const string Excel = "excel";
    public const string PowerPoint = "powerpoint";
    public const string Markdown = "markdown";
    public const string Text = "text";
    public const string Csv = "csv";
    public const string Image = "image";

    public sealed record Kind(string Key, string NameEn, string NameAr, IReadOnlyList<string> Extensions, bool Previewable);

    public static IReadOnlyList<Kind> All { get; } =
    [
        new(Pdf, "PDF", "PDF", [".pdf"], true),
        new(Word, "Word", "Word", [".docx"], false),
        new(Excel, "Excel", "Excel", [".xlsx"], false),
        new(PowerPoint, "PowerPoint", "PowerPoint", [".pptx"], false),
        new(Markdown, "Markdown", "Markdown", [".md"], true),
        new(Text, "Text", "نص", [".txt"], true),
        new(Csv, "CSV", "CSV", [".csv"], true),
        new(Image, "Images", "صور", [".png", ".jpg", ".jpeg"], true),
    ];

    public static bool IsValid(string? key) => All.Any(k => k.Key == key);

    public static Kind? ByExtension(string extension) =>
        All.FirstOrDefault(k => k.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase));

    /// <summary>Extensions refused even as an inner extension (F7: report.exe.pdf).</summary>
    public static IReadOnlySet<string> Refused { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".docm", ".xlsm", ".pptm", ".dotm", ".xltm", ".potm", ".doc", ".xls", ".ppt", ".rtf",
        ".htm", ".html", ".xhtml", ".svg", ".xml", ".xsl", ".mht", ".mhtml",
        ".exe", ".dll", ".com", ".scr", ".pif", ".cpl", ".msi", ".msp", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe",
        ".js", ".jse", ".wsf", ".wsh", ".hta", ".jar", ".sh", ".bash", ".py", ".pl", ".rb", ".php", ".apk", ".app", ".deb", ".rpm",
        ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".cab", ".iso", ".img", ".vhd", ".vhdx", ".dmg",
        ".lnk", ".url", ".reg", ".inf", ".msg", ".eml", ".chm",
    };
}
