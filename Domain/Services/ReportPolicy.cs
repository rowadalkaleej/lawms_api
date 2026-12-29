namespace Domain.Services;

/// <summary>
/// What the report policy needs to know about one report and the viewer (03-design §6, 09 §2). <c>ItemFinished</c> and
/// <c>ItemArchived</c> describe the report's work item, if any.
/// </summary>
public sealed record ReportFacts(
    string Status, bool IsArchived, bool IsRevision, bool HasSteps, bool ViewerIsAuthor, bool ViewerIsContributor, bool ViewerIsCurrentApprover,
    bool ViewerIsItemOwner, bool ItemArchived, bool ItemFinished);

/// <summary>
/// Who may do what on a report (03-design §6, 09 AP2–AP7, Q16, Q19, Q22, Q24, Q30). The server returns the action keys so the
/// web never re-implements the rules; the services re-check the same functions before acting.
/// </summary>
public static class ReportPolicy
{
    /// <summary>Acts as author: the author or a <c>reports.manage</c> holder who can see the report.</summary>
    public static bool ActsAsAuthor(ReportFacts f, WorkItemViewer v) => f.ViewerIsAuthor || v.Has(Constants.Permissions.Reports.Manage);

    public static bool IsWriter(ReportFacts f) => f.ViewerIsAuthor || f.ViewerIsContributor;

    private static bool Live(ReportFacts f) => !f.IsArchived && !f.ItemArchived;

    public static bool CanEdit(ReportFacts f, WorkItemViewer v) =>
        Live(f) && f.Status == ReportStatuses.Draft && (IsWriter(f) || v.Has(Constants.Permissions.Reports.Manage));

    public static bool CanManagePeople(ReportFacts f, WorkItemViewer v) => Live(f) && f.Status != ReportStatuses.Cancelled && ActsAsAuthor(f, v);

    public static bool CanChangeAuthor(ReportFacts f, WorkItemViewer v) =>
        Live(f) && f.Status != ReportStatuses.Cancelled && v.Has(Constants.Permissions.Reports.Manage);

    public static bool CanRaiseLevel(ReportFacts f, WorkItemViewer v) => CanManagePeople(f, v);

    public static bool CanSubmit(ReportFacts f, WorkItemViewer v) => Live(f) && f.Status == ReportStatuses.Draft && f.HasSteps && ActsAsAuthor(f, v);

    public static bool CanFinalise(ReportFacts f, WorkItemViewer v) => Live(f) && f.Status == ReportStatuses.Draft && !f.HasSteps && ActsAsAuthor(f, v);

    public static bool CanRecall(ReportFacts f, WorkItemViewer v) => Live(f) && f.Status == ReportStatuses.InApproval && ActsAsAuthor(f, v);

    /// <summary>The current approver, never a writer. The department manager may decide any report (feature 11, 09 §4).</summary>
    public static bool CanDecide(ReportFacts f, WorkItemViewer v) =>
        Live(f) && f.Status == ReportStatuses.InApproval && (v.FullAccess || (f.ViewerIsCurrentApprover && !IsWriter(f)));

    public static bool CanChangeApprover(ReportFacts f, WorkItemViewer v) => CanRecall(f, v);

    public static bool CanRevise(ReportFacts f, WorkItemViewer v) =>
        Live(f) && f.Status is ReportStatuses.Approved or ReportStatuses.Issued && ActsAsAuthor(f, v);

    public static bool CanDiscardRevision(ReportFacts f, WorkItemViewer v) => Live(f) && f.IsRevision && f.Status == ReportStatuses.Draft && ActsAsAuthor(f, v);

    public static bool CanCancel(ReportFacts f, WorkItemViewer v) => Live(f) && !f.IsRevision && ReportStatuses.IsOpen(f.Status) && ActsAsAuthor(f, v);

    /// <summary>Q16: the author, or a <c>reports.issue</c> holder.</summary>
    public static bool CanIssue(ReportFacts f, WorkItemViewer v) =>
        Live(f) && f.Status == ReportStatuses.Approved && (f.ViewerIsAuthor || v.Has(Constants.Permissions.Reports.Issue));

    /// <summary>Q19: author, <c>reports.manage</c> or the item's owner, who also hold <c>tasks.create</c>; approved / issued only.</summary>
    public static bool CanCreateFollowUp(ReportFacts f, WorkItemViewer v) =>
        Live(f) && !f.ItemFinished && f.Status is ReportStatuses.Approved or ReportStatuses.Issued
        && (ActsAsAuthor(f, v) || f.ViewerIsItemOwner) && v.Has(Constants.Permissions.Tasks.Create);

    /// <summary>Q13: writers in draft; the author side also adds supporting files later (not cancelled).</summary>
    public static bool CanAttach(ReportFacts f, WorkItemViewer v) =>
        CanEdit(f, v) || (Live(f) && f.Status != ReportStatuses.Cancelled && ActsAsAuthor(f, v));

    public static bool CanComment(ReportFacts f) => Live(f) && f.Status != ReportStatuses.Cancelled;

    /// <summary>Q24 / V4: send for information only, once approved or issued.</summary>
    public static bool CanDistribute(ReportFacts f, WorkItemViewer v) =>
        Live(f) && f.Status is ReportStatuses.Approved or ReportStatuses.Issued && (ActsAsAuthor(f, v) || v.Has(Constants.Permissions.Reports.Issue));

    public static bool CanArchive(ReportFacts f, WorkItemViewer v) =>
        !f.IsArchived && f.Status is ReportStatuses.Issued or ReportStatuses.Cancelled && v.Has(Constants.Permissions.Reports.Archive);

    public static bool CanUnarchive(ReportFacts f, WorkItemViewer v) => f.IsArchived && !f.ItemArchived && v.Has(Constants.Permissions.Reports.Archive);

    public static bool CanDelete(ReportFacts f, WorkItemViewer v) => f.IsArchived && v.Has(Constants.Permissions.Reports.Delete);

    public static IReadOnlyList<string> AllowedActions(ReportFacts f, WorkItemViewer v)
    {
        var a = new List<string>();
        void Add(bool ok, string key) { if (ok) a.Add(key); }
        Add(CanEdit(f, v), ReportActions.Edit);
        Add(CanManagePeople(f, v), ReportActions.ManagePeople);
        Add(CanChangeAuthor(f, v), ReportActions.ChangeAuthor);
        Add(CanRaiseLevel(f, v), ReportActions.ChangeConfidentiality);
        Add(CanSubmit(f, v), ReportActions.Submit);
        Add(CanFinalise(f, v), ReportActions.Finalise);
        Add(CanRecall(f, v), ReportActions.Recall);
        Add(CanDecide(f, v), ReportActions.Decide);
        Add(CanChangeApprover(f, v), ReportActions.ChangeApprover);
        Add(CanRevise(f, v), ReportActions.Revise);
        Add(CanDiscardRevision(f, v), ReportActions.DiscardRevision);
        Add(CanIssue(f, v), ReportActions.Issue);
        Add(CanCancel(f, v), ReportActions.Cancel);
        Add(CanCreateFollowUp(f, v), ReportActions.CreateFollowUp);
        Add(CanAttach(f, v), ReportActions.Attach);
        Add(DocumentPolicy.CanAddTo(DocumentLinkKinds.Report, f.Status, f.IsArchived, f.ItemArchived, v), ReportActions.AddDocument);
        Add(CanComment(f), ReportActions.Comment);
        Add(CanDistribute(f, v), ReportActions.Distribute);
        a.Add(ReportActions.Print);
        Add(CanArchive(f, v), ReportActions.Archive);
        Add(CanUnarchive(f, v), ReportActions.Unarchive);
        Add(CanDelete(f, v), ReportActions.Delete);
        return a;
    }
}
