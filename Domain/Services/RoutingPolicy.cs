namespace Domain.Services;

/// <summary>State of the routed record as the routing rules see it (03-design §9). <c>Finished</c> = closed / done.</summary>
public sealed record RoutingRecordState(bool Archived, bool Cancelled, bool Finished)
{
    public bool Open => !Archived && !Cancelled && !Finished;
}

/// <summary>What the routing policy needs to know about one routing and the caller.</summary>
public sealed record RoutingFacts(
    string Purpose, string Status, string? CancelCause, bool RequiresAck, bool Acknowledged, bool ViewerIsSender, bool ViewerIsRecipient,
    bool AllowForward, RoutingRecordState Record, bool IsLetter = false);

/// <summary>Who is sending, as the "who may send" table needs it (03-design §4).</summary>
/// <param name="ViewerRole">The caller's role on the work item (owner / member / viewer / creator) or null.</param>
/// <param name="IsItemOwner">Owner of the work item (for a task: of the task's item).</param>
/// <param name="IsTaskAssignee">Tasks only: the caller is the assignee.</param>
/// <param name="MayForwardLetter">Letters only: the caller acts as responsible, or passes on a forward they have to act on (10/09 §2).</param>
public sealed record RoutingSenderFacts(string SubjectKind, string? ViewerRole, bool IsItemOwner, bool IsTaskAssignee, bool MayForwardLetter = false);

/// <summary>
/// Routing rules (feature 07, 03-design §4, §5, §9): allowed actions per viewer, who may send each purpose, and where a
/// recipient stands for a record. Pure functions; the services re-check them before acting.
/// </summary>
public static class RoutingPolicy
{
    // ── who may send (03-design §4) ──

    public static bool CanSend(string purpose, RoutingSenderFacts s, WorkItemViewer v)
    {
        if (!v.Has(Constants.Permissions.Inbox.Read)) return false;
        if (s.SubjectKind == RoutingSubjectKinds.Report)
            return purpose == RoutingPurposes.Information;   // feature 09: reports are distributed for information only
        if (s.SubjectKind == RoutingSubjectKinds.Document)
            return purpose == RoutingPurposes.Information;   // feature 11 (Q13): whoever sees it, also when it is passed on
        if (s.SubjectKind == RoutingSubjectKinds.Correspondence)
            return s.MayForwardLetter && purpose is (RoutingPurposes.Action or RoutingPurposes.Response or RoutingPurposes.Information);   // feature 10 (Q13)
        if (s.SubjectKind == RoutingSubjectKinds.WorkItem)
            return purpose switch
            {
                RoutingPurposes.Information => true,
                RoutingPurposes.Action or RoutingPurposes.Response or RoutingPurposes.Coordination =>
                    s.ViewerRole != WorkItemRoles.Viewer || s.IsItemOwner || v.Manages,   // V2: viewers send information only
                RoutingPurposes.Delegation => s.IsItemOwner || v.Manages,
                RoutingPurposes.Transfer => v.Has(Constants.Permissions.WorkItems.Transfer),
                _ => false,
            };
        return purpose switch
        {
            RoutingPurposes.Information or RoutingPurposes.Action or RoutingPurposes.Response or RoutingPurposes.Coordination => true,
            RoutingPurposes.Delegation => s.IsTaskAssignee || s.IsItemOwner || v.Has(Constants.Permissions.Tasks.Assign),   // V3
            RoutingPurposes.Transfer => s.IsItemOwner || v.Has(Constants.Permissions.Tasks.Assign),
            _ => false,
        };
    }

    public static IReadOnlyList<string> SendablePurposes(RoutingSenderFacts s, WorkItemViewer v) =>
        [.. RoutingPurposes.All.Select(p => p.Key).Where(p => CanSend(p, s, v))];

    // ── recipients (03-design §4) ──

    /// <summary>
    /// Where a recipient stands: sees the record ⇒ ok; a restricted item they don't see, with the module read
    /// permission, and a sender who may manage the item's people ⇒ will be added as member; otherwise refused.
    /// </summary>
    public static string RecipientAccess(string confidentiality, bool recipientSees, bool recipientHasRead, bool senderManagesPeople)
    {
        if (recipientSees) return RecipientAccessStates.Ok;
        if (confidentiality != Confidentiality.Internal && recipientHasRead && senderManagesPeople) return RecipientAccessStates.WillBeAdded;
        return RecipientAccessStates.Refused;
    }

    /// <summary>Recipient count per purpose: one for transfer / delegation, else the admin's maximum.</summary>
    public static int MaxRecipients(string purpose, int settingsMax) => RoutingPurposes.Get(purpose).SingleRecipient ? 1 : settingsMax;

    // ── actions (03-design §5, §9) ──

    public static IReadOnlyList<string> AllowedActions(RoutingFacts f)
    {
        var a = new List<string>();
        if (f.Record.Archived || f.Record.Cancelled)
        {
            a.Add(RoutingActions.OpenRecord);
            return a;
        }
        var open = RoutingStatuses.IsOpen(f.Status);
        var transfer = f.Purpose == RoutingPurposes.Transfer;
        var info = f.Purpose == RoutingPurposes.Information;
        if (f.ViewerIsRecipient && open)
        {
            if (f.RequiresAck && !f.Acknowledged) a.Add(RoutingActions.Acknowledge);
            if (f.Status == RoutingStatuses.Received && !info && !transfer && f.Record.Open) a.Add(RoutingActions.Start);
            if (!info && !transfer) a.Add(RoutingActions.Complete);
            if (info && f.Status == RoutingStatuses.Received) a.Add(RoutingActions.MarkRead);
            if (!transfer) a.Add(RoutingActions.Return);
            // Someone who only got a letter to read never gives it to others (10/09 §2).
            if (f.AllowForward && !transfer && !(f.IsLetter && info) && f.Record.Open) a.Add(RoutingActions.Forward);
        }
        if (f.ViewerIsSender)
        {
            if (open && !transfer) a.Add(RoutingActions.Cancel);
            var resendable = f.Status == RoutingStatuses.Returned
                             || (f.Status == RoutingStatuses.Cancelled && f.CancelCause == RoutingCancelCauses.Sender);
            if (resendable && !transfer && f.Record.Open) a.Add(RoutingActions.Resend);
        }
        a.Add(RoutingActions.OpenRecord);
        return a;
    }

    /// <summary>Delegate rights on a task (03-design §7): the delegate acts like the assignee for the listed actions.</summary>
    public static bool IsActiveDelegation(string purpose, string status) =>
        purpose == RoutingPurposes.Delegation && RoutingStatuses.IsOpen(status);
}
