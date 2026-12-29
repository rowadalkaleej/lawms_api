namespace Domain.Services;

/// <summary>Who is asking (A3): the user id and the permissions from their token.</summary>
public sealed record WorkItemViewer(Guid UserId, IReadOnlySet<string> Permissions)
{
    public bool Has(string permission) => Permissions.Contains(permission);
    public bool Manages => Has(Constants.Permissions.WorkItems.Manage);

    /// <summary>The department manager: counts as assigned to every record, and their own work is approved by default (feature 11, 09 §3–§4).</summary>
    public bool FullAccess => Has(Constants.Permissions.Records.FullAccess);

    /// <summary>The same person without full access: tells whether they are assigned to a record themselves (FA4).</summary>
    public WorkItemViewer AsAssigned() =>
        FullAccess ? this with { Permissions = Permissions.Where(p => p != Constants.Permissions.Records.FullAccess).ToHashSet(StringComparer.Ordinal) } : this;
}

/// <summary>What the policy needs to know about one item.</summary>
public sealed record WorkItemState(
    string Status, string Confidentiality, bool IsArchived, Guid OwnerId, string? ViewerRole,
    Guid? PendingApproverId, bool ViewerHasOpenUpdateRequest, bool AttachmentsEnabled);

/// <summary>
/// Allowed actions for a viewer on one item (03-design §6, 09 §2, 11 §3). The server returns these keys so the
/// web never re-implements the rules; services re-check the same functions before acting.
/// </summary>
public static class WorkItemPolicy
{
    public static bool CanSee(WorkItemState s, WorkItemViewer v) =>
        Constants.Confidentiality.CanSee(s.Confidentiality, s.ViewerRole is not null || v.FullAccess);

    public static bool ActsAsOwner(WorkItemState s, WorkItemViewer v) => s.OwnerId == v.UserId || v.Manages;

    public static bool CanPostUpdate(WorkItemState s, WorkItemViewer v) =>
        !s.IsArchived && s.Status != WorkItemStatuses.Cancelled
        && (s.ViewerRole is WorkItemRoles.Owner or WorkItemRoles.Member || v.Manages);

    public static bool CanComment(WorkItemState s) => !s.IsArchived && s.Status != WorkItemStatuses.Cancelled;

    public static bool CanAttach(WorkItemState s, WorkItemViewer v) =>
        s.AttachmentsEnabled && !s.IsArchived && !WorkItemStatuses.IsFinished(s.Status)
        && (s.ViewerRole is WorkItemRoles.Owner or WorkItemRoles.Member || v.Manages);

    public static IReadOnlyList<string> AllowedActions(WorkItemState s, WorkItemViewer v)
    {
        var a = new List<string>();
        if (!CanSee(s, v))
            return a;

        if (s.IsArchived)
        {
            if (v.Has(Constants.Permissions.WorkItems.Archive)) a.Add(WorkItemActions.Unarchive);
            if (v.Has(Constants.Permissions.WorkItems.Delete)) a.Add(WorkItemActions.Delete);
            return a;
        }

        var owner = ActsAsOwner(s, v);
        var editable = !WorkItemStatuses.IsFinished(s.Status);
        if (owner)
        {
            if (editable) a.AddRange([WorkItemActions.Edit, WorkItemActions.ManagePeople, WorkItemActions.ChangeConfidentiality]);
            switch (s.Status)
            {
                case WorkItemStatuses.Open:
                    a.AddRange([WorkItemActions.Start, WorkItemActions.Hold, WorkItemActions.Close, WorkItemActions.Cancel]);
                    break;
                case WorkItemStatuses.InProgress:
                    a.AddRange([WorkItemActions.Hold, WorkItemActions.Close, WorkItemActions.Cancel]);
                    break;
                case WorkItemStatuses.OnHold:
                    a.AddRange([WorkItemActions.Resume, WorkItemActions.Cancel]);
                    break;
                case WorkItemStatuses.InReview:
                    a.Add(WorkItemActions.WithdrawClosure);
                    break;
                case WorkItemStatuses.Closed:
                    a.Add(WorkItemActions.Reopen);
                    break;
            }
        }
        if (s.Status == WorkItemStatuses.InReview && (s.PendingApproverId == v.UserId || v.FullAccess))
            a.AddRange([WorkItemActions.ApproveClosure, WorkItemActions.RejectClosure]);
        if (editable && v.Has(Constants.Permissions.WorkItems.Transfer))
            a.Add(WorkItemActions.Transfer);
        if (CanPostUpdate(s, v)) a.Add(WorkItemActions.PostUpdate);
        if (CanComment(s)) a.Add(WorkItemActions.Comment);
        if (editable && v.Manages && s.OwnerId != v.UserId && !s.ViewerHasOpenUpdateRequest)
            a.Add(WorkItemActions.RequestUpdate);
        if (CanAttach(s, v)) a.Add(WorkItemActions.Attach);
        if (WorkItemStatuses.IsFinished(s.Status) && v.Has(Constants.Permissions.WorkItems.Archive))
            a.Add(WorkItemActions.Archive);
        if (editable && v.Has(Constants.Permissions.Tasks.Create) && (s.ViewerRole is WorkItemRoles.Owner or WorkItemRoles.Member || v.Manages))
            a.Add(WorkItemActions.AddTask);   // feature 06 (Q7)
        if (editable && v.Has(Constants.Permissions.Reports.Create))
            a.Add(WorkItemActions.AddReport);   // feature 09: anyone who sees an open item and may create reports
        if (editable && v.Has(Constants.Permissions.Correspondence.Create))
            a.Add(WorkItemActions.AddCorrespondence);   // feature 10: the same for letters
        if (DocumentPolicy.CanAddTo(DocumentLinkKinds.WorkItem, s.Status, s.IsArchived, false, v)) a.Add(WorkItemActions.AddDocument);
        return a;
    }
}
