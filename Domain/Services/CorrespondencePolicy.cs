namespace Domain.Services;

/// <summary>
/// What the correspondence policy needs to know about one letter and the viewer (feature 10, 03-design §5).
/// <c>ItemArchived</c> is about the letter's work item, if any. A closed or cancelled work item does not matter (V2).
/// </summary>
public sealed record CorrespondenceFacts(
    string Type, string Direction, string Status, bool IsArchived, bool HasWorkItem, bool ViewerIsResponsible, bool ViewerIsCreator,
    bool ViewerIsApprover, bool ViewerIsSubmitter, bool ItemArchived, bool ViewerChangedIt = false)
{
    public bool Received => Direction == CorrespondenceDirections.Received;
}

/// <summary>
/// Who may do what on a letter (03-design §5, §7–§9; 09 §2). Seeing a letter never allows changing it: every action needs a
/// write permission and a role on the letter. The facts are only built for letters the viewer is assigned to. The
/// server returns the action keys so the web never re-implements the rules; the services re-check the same functions before acting.
/// </summary>
public static class CorrespondencePolicy
{
    /// <summary>The responsible person with <c>correspondence.create</c>, or an assigned person with <c>correspondence.manage</c>.</summary>
    public static bool ActsAsResponsible(CorrespondenceFacts f, WorkItemViewer v) => (f.ViewerIsResponsible && Creates(v)) || Manages(v);

    private static bool Creates(WorkItemViewer v) => v.Has(Constants.Permissions.Correspondence.Create);

    private static bool Manages(WorkItemViewer v) => v.Has(Constants.Permissions.Correspondence.Manage);

    private static bool Live(CorrespondenceFacts f) => !f.IsArchived && !f.ItemArchived;

    /// <summary>States in which fields and files may change (AP4: locked from submit on).</summary>
    private static bool Editable(CorrespondenceFacts f) =>
        f.Status is CorrespondenceStatuses.Registered or CorrespondenceStatuses.InProgress or CorrespondenceStatuses.Draft;

    public static bool CanEdit(CorrespondenceFacts f, WorkItemViewer v) =>
        Live(f) && Editable(f) && (ActsAsResponsible(f, v)
            || (f.ViewerIsCreator && Creates(v) && f.Status != CorrespondenceStatuses.InProgress));

    public static bool CanChangeDeadline(CorrespondenceFacts f, WorkItemViewer v) =>
        Live(f) && CorrespondenceStatuses.IsAwaitingReply(f.Status) && ActsAsResponsible(f, v);

    public static bool CanStart(CorrespondenceFacts f, WorkItemViewer v) =>
        Live(f) && f.Status == CorrespondenceStatuses.Registered && ActsAsResponsible(f, v);

    /// <summary>Q15: the responsible person and managers prepare the reply. A closed letter can still be answered.</summary>
    public static bool CanReply(CorrespondenceFacts f, WorkItemViewer v) =>
        Live(f) && f.Received && f.Status != CorrespondenceStatuses.Cancelled && ActsAsResponsible(f, v)
        && v.Has(Constants.Permissions.Correspondence.Create);

    /// <summary>The other side's answer to a letter we sent: for its responsible side too, never for readers. An answer can come after the archive.</summary>
    public static bool CanRegisterAnswer(CorrespondenceFacts f, WorkItemViewer v) =>
        !f.ItemArchived && f.Status == CorrespondenceStatuses.Sent && ActsAsResponsible(f, v) && Creates(v);

    public static bool CanClose(CorrespondenceFacts f, WorkItemViewer v) =>
        Live(f) && ActsAsResponsible(f, v)
        && (CorrespondenceStatuses.IsAwaitingReply(f.Status) || f.Status == CorrespondenceStatuses.Responded);

    public static bool CanReopen(CorrespondenceFacts f, WorkItemViewer v) => Live(f) && f.Status == CorrespondenceStatuses.Closed && Manages(v);

    public static bool CanSubmit(CorrespondenceFacts f, WorkItemViewer v) =>
        Live(f) && f.Status == CorrespondenceStatuses.Draft && ActsAsResponsible(f, v);

    /// <summary>
    /// CR10 / V1: never the creator, the responsible person, the submitter or anyone who changed the letter or its files. The
    /// department manager may decide any letter (feature 11, 09 §4).
    /// </summary>
    public static bool CanDecide(CorrespondenceFacts f, WorkItemViewer v) =>
        Live(f) && f.Status == CorrespondenceStatuses.InApproval && v.Has(Constants.Permissions.Approvals.Perform)
        && (v.FullAccess || (f.ViewerIsApprover && !IsSelfDecision(f)));

    public static bool IsSelfDecision(CorrespondenceFacts f) =>
        f.ViewerIsCreator || f.ViewerIsResponsible || f.ViewerIsSubmitter || f.ViewerChangedIt;

    public static bool CanRecall(CorrespondenceFacts f, WorkItemViewer v) =>
        Live(f) && (f.Status == CorrespondenceStatuses.InApproval || f.Status == CorrespondenceStatuses.Approved) && ActsAsResponsible(f, v);

    /// <summary>Q10: every letter we send, outgoing or internal, only once approved.</summary>
    public static bool CanMarkSent(CorrespondenceFacts f, WorkItemViewer v) =>
        Live(f) && ActsAsResponsible(f, v) && f.Status == CorrespondenceStatuses.Approved;

    public static bool CanCancel(CorrespondenceFacts f, WorkItemViewer v) =>
        Live(f) && CorrespondenceStatuses.IsOpen(f.Status) && ActsAsResponsible(f, v);

    public static bool CanChangeResponsible(CorrespondenceFacts f, WorkItemViewer v) =>
        Live(f) && CorrespondenceStatuses.IsOpen(f.Status) && Manages(v);

    /// <summary>CR17: once, while the letter has no work item.</summary>
    public static bool CanLink(CorrespondenceFacts f, WorkItemViewer v) =>
        Live(f) && !f.HasWorkItem && f.Status != CorrespondenceStatuses.Cancelled && ActsAsResponsible(f, v);

    /// <summary>03-design §8: a forward gives access, so it is for the responsible side, until the letter is closed, cancelled or archived.</summary>
    public static bool CanForward(CorrespondenceFacts f, WorkItemViewer v) =>
        Live(f) && ActsAsResponsible(f, v) && !IsRoutingFinished(f.Status) && f.Status != CorrespondenceStatuses.Cancelled && v.Has(Constants.Permissions.Inbox.Read);

    /// <summary>Closing a letter ends its open action routings (03-design §8).</summary>
    public static bool IsRoutingFinished(string status) => status == CorrespondenceStatuses.Closed;

    /// <summary>03-design §9: with the edit rights before submit; afterwards add only, by the responsible side.</summary>
    public static bool CanAttach(CorrespondenceFacts f, WorkItemViewer v) =>
        CanEdit(f, v) || (Live(f) && ActsAsResponsible(f, v)
            && (f.Status == CorrespondenceStatuses.Responded || f.Status == CorrespondenceStatuses.Closed || f.Status == CorrespondenceStatuses.Sent));

    public static bool CanManageFiles(CorrespondenceFacts f, WorkItemViewer v) => CanEdit(f, v);

    public static bool CanCreateFollowUp(CorrespondenceFacts f, WorkItemViewer v) =>
        Live(f) && f.Status != CorrespondenceStatuses.Cancelled && ActsAsResponsible(f, v) && v.Has(Constants.Permissions.Tasks.Create);

    public static bool CanArchive(CorrespondenceFacts f, WorkItemViewer v) =>
        Live(f) && CorrespondenceStatuses.IsArchivable(f.Status) && Manages(v);

    public static bool CanUnarchive(CorrespondenceFacts f, WorkItemViewer v) => f.IsArchived && !f.ItemArchived && Manages(v);

    public static IReadOnlyList<string> AllowedActions(CorrespondenceFacts f, WorkItemViewer v)
    {
        var a = new List<string>();
        void Add(bool ok, string key) { if (ok) a.Add(key); }
        Add(CanEdit(f, v), CorrespondenceActions.Edit);
        Add(CanChangeDeadline(f, v), CorrespondenceActions.ChangeDeadline);
        Add(CanStart(f, v), CorrespondenceActions.Start);
        Add(CanReply(f, v) || CanRegisterAnswer(f, v), CorrespondenceActions.Reply);
        Add(CanClose(f, v), CorrespondenceActions.Close);
        Add(CanReopen(f, v), CorrespondenceActions.Reopen);
        Add(CanSubmit(f, v), CorrespondenceActions.Submit);
        Add(CanDecide(f, v), CorrespondenceActions.Decide);
        Add(CanRecall(f, v), CorrespondenceActions.Recall);
        Add(CanMarkSent(f, v), CorrespondenceActions.MarkSent);
        Add(CanCancel(f, v), CorrespondenceActions.Cancel);
        Add(CanChangeResponsible(f, v), CorrespondenceActions.ChangeResponsible);
        Add(CanLink(f, v), CorrespondenceActions.Link);
        Add(CanForward(f, v), CorrespondenceActions.Forward);
        Add(CanAttach(f, v), CorrespondenceActions.Attach);
        Add(CanManageFiles(f, v), CorrespondenceActions.ManageFiles);
        Add(DocumentPolicy.CanAddTo(DocumentLinkKinds.Correspondence, f.Status, f.IsArchived, f.ItemArchived, v), CorrespondenceActions.AddDocument);
        Add(CanCreateFollowUp(f, v), CorrespondenceActions.CreateFollowUp);
        Add(CanArchive(f, v), CorrespondenceActions.Archive);
        Add(CanUnarchive(f, v), CorrespondenceActions.Unarchive);
        return a;
    }
}
