using System.Text.RegularExpressions;

namespace Domain.Constants;

/// <summary>Report status (feature 09, 09-approval §3). Approval states are the basic step chain of the template.</summary>
public static class ReportStatuses
{
    public const string Draft = "draft";
    public const string InApproval = "in_approval";
    public const string Approved = "approved";
    public const string Issued = "issued";
    public const string Cancelled = "cancelled";

    public static IReadOnlyList<LabeledValue> All { get; } =
    [
        new(Draft, "Draft", "مسودة"),
        new(InApproval, "In approval", "قيد الاعتماد"),
        new(Approved, "Approved", "معتمد"),
        new(Issued, "Issued", "صادر"),
        new(Cancelled, "Cancelled", "ملغى"),
    ];

    /// <summary>Open work: blocks closing the work item (03-design §11, Q26).</summary>
    public static IReadOnlyList<string> Open { get; } = [Draft, InApproval];

    public static bool IsOpen(string status) => status is Draft or InApproval;

    public static bool IsValid(string? value) => All.Any(v => v.Key == value);
}

/// <summary>Kind of a report section (03-design §9).</summary>
public static class ReportSectionKinds
{
    public const string Text = "text";
    public const string Recommendations = "recommendations";

    public static bool IsValid(string? value) => value is Text or Recommendations;
}

/// <summary>A person's place on a report (03-design §2). <c>reader</c> = added for access only.</summary>
public static class ReportPersonRoles
{
    public const string Author = "author";
    public const string Contributor = "contributor";
    public const string Reader = "reader";
}

/// <summary>The five standard sections offered as presets in the template editor (Q9).</summary>
public static class ReportStandardSections
{
    public const string Background = "background";
    public const string Content = "content";
    public const string Findings = "findings";
    public const string Recommendations = "recommendations";
    public const string Conclusion = "conclusion";

    public sealed record Preset(string Key, string TitleEn, string TitleAr, string Kind);

    public static IReadOnlyList<Preset> All { get; } =
    [
        new(Background, "Background", "الخلفية", ReportSectionKinds.Text),
        new(Content, "Content", "المحتوى", ReportSectionKinds.Text),
        new(Findings, "Findings", "النتائج", ReportSectionKinds.Text),
        new(Recommendations, "Recommendations", "التوصيات", ReportSectionKinds.Recommendations),
        new(Conclusion, "Conclusion", "الخلاصة", ReportSectionKinds.Text),
    ];
}

/// <summary>Status of a frozen version snapshot (04 §2).</summary>
public static class ReportVersionStatuses
{
    public const string Submitted = "submitted";
    public const string Approved = "approved";
    public const string Superseded = "superseded";
    public const string Discarded = "discarded";
}

/// <summary>Decisions of an approval step (09 AP5, Q35).</summary>
public static class ReportDecisions
{
    public const string Approve = "approve";
    public const string Return = "return";

    public static bool IsValid(string? value) => value is Approve or Return;
}

/// <summary>Rows of the approval history (09 §4).</summary>
public static class ReportApprovalActions
{
    public const string Submitted = "submitted";
    public const string Approved = "approved";
    public const string Returned = "returned";
    public const string Recalled = "recalled";
    public const string ApproverChanged = "approver_changed";
    public const string Finalised = "finalised";
    /// <summary>The department manager submitted: approved without the steps (feature 11, 09 §4).</summary>
    public const string ApprovedByDefault = "approved_by_default";
}

/// <summary>Action keys the server returns with a report (03-design §6).</summary>
public static class ReportActions
{
    public const string Edit = "edit";
    public const string ManagePeople = "manage_people";
    public const string ChangeAuthor = "change_author";
    public const string ChangeConfidentiality = "change_confidentiality";
    public const string Submit = "submit";
    public const string Finalise = "finalise";
    public const string Recall = "recall";
    public const string Decide = "decide";
    public const string ChangeApprover = "change_approver";
    public const string Revise = "revise";
    public const string DiscardRevision = "discard_revision";
    public const string Issue = "issue";
    public const string Cancel = "cancel";
    public const string CreateFollowUp = "create_follow_up";
    public const string Attach = "attach";
    public const string AddDocument = "add_document";
    public const string Comment = "comment";
    public const string Distribute = "distribute";
    public const string Print = "print";
    public const string Archive = "archive";
    public const string Unarchive = "unarchive";
    public const string Delete = "delete";
}

/// <summary>Activity kinds shown on a report (03-design §15).</summary>
public static class ReportActivityKinds
{
    public const string Created = "created";
    public const string DetailsChanged = "details_changed";
    public const string SectionSaved = "section_saved";
    public const string RecommendationsSaved = "recommendations_saved";
    public const string PeopleChanged = "people_changed";
    public const string AuthorChanged = "author_changed";
    public const string ConfidentialityChanged = "confidentiality_changed";
    public const string Submitted = "submitted";
    public const string Approved = "approved";
    public const string Returned = "returned";
    public const string Recalled = "recalled";
    public const string ApproverChanged = "approver_changed";
    public const string Finalised = "finalised";
    public const string Issued = "issued";
    public const string Distributed = "distributed";
    public const string Revised = "revised";
    public const string RevisionDiscarded = "revision_discarded";
    public const string Cancelled = "cancelled";
    public const string AttachmentAdded = "attachment_added";
    public const string AttachmentRemoved = "attachment_removed";
    public const string AttachmentRestored = "attachment_restored";
    public const string DocumentAdded = "document_added";   // feature 11
    public const string FollowUpCreated = "follow_up_created";
    public const string Printed = "printed";
    public const string Archived = "archived";
    public const string Unarchived = "unarchived";
    public const string AddedAsMember = "added_to_item_as_member";
}

/// <summary>Pending action kinds (09 §6).</summary>
public static class ReportPendingKinds
{
    public const string Approval = "report.approval";
    public const string Revise = "report.revise";

    public static IReadOnlyList<string> All { get; } = [Approval, Revise];
}

/// <summary>List tabs (05-api).</summary>
public static class ReportTabs
{
    public const string Mine = "mine";
    public const string Decide = "decide";
    public const string All = "all";
    public const string Approved = "approved";

    public static bool IsValid(string? value) => value is Mine or Decide or All or Approved;
}

/// <summary>Limits fixed in code (03-design §19).</summary>
public static class ReportLimits
{
    public const int TitleMin = 3;
    public const int TitleMax = 200;
    public const int AddressedToMax = 200;
    public const int SectionBodyMax = 50_000;
    public const int ReportBodyMax = 200_000;
    public const int RecommendationMax = 1000;
    public const int MaxRecommendations = 30;
    public const int MaxContributors = 10;
    public const int MaxReaders = 50;
    public const int MaxSections = 12;
    public const int MaxSteps = 3;
    public const int NoteMin = 2;
    public const int NoteMax = 2000;
    public const int ReasonMin = 3;
    public const int ReasonMax = 1000;
    public const int TemplateNameMin = 3;
    public const int TemplateNameMax = 100;
    public const int DescriptionMax = 1000;
    public const int SectionTitleMax = 100;
    public const int GuidanceMax = 1000;
    public const int DefaultTextMax = 20_000;
    public const int MaxRequiredAttachments = 10;
    public const int RequiredAttachmentNameMax = 200;
    public const int MaxDistribution = 50;
    public const int MaxCandidates = 200;
    public const int MessageMax = 1000;
    public const int FollowUpTitleMax = 200;

    private static readonly Regex KeyPattern = new("^[a-z0-9_]{2,40}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool ValidKey(string? key) => key is not null && KeyPattern.IsMatch(key);
}
