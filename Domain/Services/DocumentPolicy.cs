using Domain.Entities;
using Domain.Errors;

namespace Domain.Services;

/// <summary>What decides whether the viewer sees a document (feature 11, 03-design §4). The query filter in the access class says the same in SQL.</summary>
/// <param name="OwnLevel">The document's own level.</param>
/// <param name="Audience">Who a restricted document is for: the record's people or named people only.</param>
/// <param name="RecordLevel">The level of the linked record, or null without a link.</param>
/// <param name="ViewerIsNamed">The viewer is one of the document's named people.</param>
/// <param name="ViewerIsOnRecord">The viewer is assigned to the linked record. Full access does not count.</param>
/// <param name="ViewerSeesRecord">The viewer can open the linked record: <see cref="DocumentPolicy.SeesRecord"/>.</param>
/// <param name="ViewerIsDenied">An administrator denied the viewer <c>documents.read</c>. Not the same as not holding it.</param>
public sealed record DocumentAccess(
    string OwnLevel, string Audience, string? RecordLevel, bool ViewerIsNamed, bool ViewerIsOnRecord, bool ViewerSeesRecord, bool ViewerIsDenied);

/// <summary>What the policy needs to know about one document and the viewer.</summary>
/// <param name="Access">Decides whether the viewer sees it; every action starts there.</param>
/// <param name="IsArchived">The document itself is archived.</param>
/// <param name="RecordArchived">Its record is archived, or the work item of its record.</param>
/// <param name="IsOnHold">Under legal hold.</param>
/// <param name="ViewerAddedIt">The viewer added the document.</param>
/// <param name="ViewerItemRole">The viewer's role on the document's work item, or null.</param>
public sealed record DocumentFacts(
    DocumentAccess Access, bool IsArchived, bool RecordArchived, bool IsOnHold, bool ViewerAddedIt, string? ViewerItemRole)
{
    public bool ReadOnly => IsArchived || RecordArchived;
    public bool HasLink => Access.RecordLevel is not null;
}

/// <summary>One version of a document as the policy sees it. <c>IsPurged</c> = found infected later, the file is gone.</summary>
public sealed record DocumentVersionFacts(bool IsApproved, bool IsWithdrawn, bool ViewerUploadedIt, string Kind, string ScanStatus, bool IsPurged);

/// <summary>
/// Who sees a document and who may do what on it (feature 11, 03-design §3–§9). Being assigned opens a document and allows no
/// change; an explicit denial wins over everything. The server returns the action keys so the web never re-implements the
/// rules; the services re-check the same functions before acting.
/// </summary>
public static class DocumentPolicy
{
    // ── visibility (03-design §4) ──

    /// <summary>The stricter of the document's own level and its record's.</summary>
    public static string EffectiveLevel(string ownLevel, string? recordLevel) =>
        ownLevel == Confidentiality.Restricted || recordLevel == Confidentiality.Restricted ? Confidentiality.Restricted : Confidentiality.Internal;

    public static bool IsAssigned(DocumentAccess a) =>
        a.ViewerIsNamed || (a.Audience == DocumentAudiences.Record && a.ViewerIsOnRecord);

    public static bool CanSee(DocumentAccess a, WorkItemViewer v) =>
        !a.ViewerIsDenied
        && (v.FullAccess || IsAssigned(a)
            || (EffectiveLevel(a.OwnLevel, a.RecordLevel) == Confidentiality.Internal && v.Has(Constants.Permissions.Documents.Read)
                && (a.RecordLevel is null || a.ViewerSeesRecord)));

    /// <summary>
    /// Whether the viewer can open the linked record. <paramref name="recordRuleOpensIt"/> is the answer of the record's own access
    /// class, which leaves the permission of the module to its endpoints; an internal record needs it here.
    /// </summary>
    public static bool SeesRecord(string linkKind, string recordLevel, bool recordRuleOpensIt, WorkItemViewer v) =>
        recordRuleOpensIt && (recordLevel == Confidentiality.Restricted || v.FullAccess || v.Has(ReadPermission(linkKind)));

    /// <summary>The read permission of the module a linked record belongs to.</summary>
    public static string ReadPermission(string linkKind) => linkKind switch
    {
        DocumentLinkKinds.WorkItem => Constants.Permissions.WorkItems.Read,
        DocumentLinkKinds.Task => Constants.Permissions.Tasks.Read,
        DocumentLinkKinds.Report => Constants.Permissions.Reports.Read,
        DocumentLinkKinds.Correspondence => Constants.Permissions.Correspondence.Read,
        _ => throw new ArgumentOutOfRangeException(nameof(linkKind), linkKind, "Unknown link kind."),
    };

    // ── who may do what (03-design §3) ──

    private static bool Manages(WorkItemViewer v) => v.Has(Constants.Permissions.Documents.Manage);

    /// <summary>Q10: who added it, <c>documents.manage</c> holders, the owner and members of its work item; always with <c>documents.create</c>.</summary>
    public static bool IsEditor(DocumentFacts f, WorkItemViewer v) =>
        CanSee(f.Access, v) && v.Has(Constants.Permissions.Documents.Create)
        && (f.ViewerAddedIt || Manages(v) || f.ViewerItemRole is WorkItemRoles.Owner or WorkItemRoles.Member);

    public static bool CanEdit(DocumentFacts f, WorkItemViewer v) => !f.ReadOnly && IsEditor(f, v);

    public static bool CanAddVersion(DocumentFacts f, WorkItemViewer v) => CanEdit(f, v);

    /// <summary>People and level: who added it, or a <c>documents.manage</c> holder who sees it.</summary>
    public static bool CanChangePeople(DocumentFacts f, WorkItemViewer v) =>
        !f.ReadOnly && CanSee(f.Access, v) && (f.ViewerAddedIt || Manages(v));

    public static bool CanChangeLevel(DocumentFacts f, WorkItemViewer v) => CanChangePeople(f, v);

    /// <summary>
    /// DR8: a restricted document on a restricted record has no other level to go to, so the action is not offered. Not part of
    /// <see cref="CanChangeLevel"/>: a direct call is told why by <see cref="CheckLevelChange"/>.
    /// </summary>
    private static bool LevelIsFixed(DocumentFacts f) =>
        f.Access.OwnLevel == Confidentiality.Restricted && f.Access.RecordLevel == Confidentiality.Restricted;

    /// <summary>LK4: once, while there is no link.</summary>
    public static bool CanLink(DocumentFacts f, WorkItemViewer v) => !f.HasLink && CanEdit(f, v);

    /// <summary>Q13: whoever sees it, for information only. The routing rules decide about each recipient.</summary>
    public static bool CanSend(DocumentFacts f, WorkItemViewer v) =>
        !f.ReadOnly && CanSee(f.Access, v) && v.Has(Constants.Permissions.Inbox.Read);

    /// <summary>LH5, DR15: also on an archived document or record.</summary>
    public static bool CanPlaceHold(DocumentFacts f, WorkItemViewer v) => !f.IsOnHold && CanSee(f.Access, v) && HoldsByReference(v);

    public static bool CanReleaseHold(DocumentFacts f, WorkItemViewer v) => f.IsOnHold && CanSee(f.Access, v) && HoldsByReference(v);

    /// <summary>LH9: a hold officer who can't open the document types its reference and learns nothing else about it.</summary>
    public static bool HoldsByReference(WorkItemViewer v) => v.Has(Constants.Permissions.Documents.LegalHold);

    public static bool CanArchive(DocumentFacts f, WorkItemViewer v) => !f.ReadOnly && CanSee(f.Access, v) && Manages(v);

    public static bool CanUnarchive(DocumentFacts f, WorkItemViewer v) => f.IsArchived && CanSee(f.Access, v) && Manages(v);

    /// <summary>
    /// Shows the delete button, also while the document is held or it is too early, because the button says why (LH3).
    /// <see cref="CheckDelete"/> decides whether the delete goes through.
    /// </summary>
    public static bool CanDelete(DocumentFacts f, WorkItemViewer v) =>
        f.IsArchived && CanSee(f.Access, v) && v.Has(Constants.Permissions.Documents.Delete);

    public static IReadOnlyList<string> AllowedActions(DocumentFacts f, WorkItemViewer v)
    {
        var a = new List<string>();
        void Add(bool ok, string key) { if (ok) a.Add(key); }
        Add(CanEdit(f, v), DocumentActions.Edit);
        Add(CanAddVersion(f, v), DocumentActions.AddVersion);
        Add(CanChangePeople(f, v), DocumentActions.ChangePeople);
        Add(CanChangeLevel(f, v) && !LevelIsFixed(f), DocumentActions.ChangeLevel);
        Add(CanLink(f, v), DocumentActions.Link);
        Add(CanSend(f, v), DocumentActions.Send);
        Add(CanPlaceHold(f, v), DocumentActions.PlaceHold);
        Add(CanReleaseHold(f, v), DocumentActions.ReleaseHold);
        Add(CanArchive(f, v), DocumentActions.Archive);
        Add(CanUnarchive(f, v), DocumentActions.Unarchive);
        Add(CanDelete(f, v), DocumentActions.Delete);
        return a;
    }

    // ── one version (03-design §3, §5, §6) ──

    /// <summary>DR9: never one's own upload, except the department manager.</summary>
    private static bool MayDecideApproval(DocumentFacts f, DocumentVersionFacts x, WorkItemViewer v) =>
        !f.ReadOnly && CanSee(f.Access, v) && v.Has(Constants.Permissions.Approvals.Perform) && (!x.ViewerUploadedIt || v.FullAccess);

    /// <summary>Not a withdrawn version, and not one whose file can't be read yet (virus scan pending) or is gone (found infected).</summary>
    public static bool CanApprove(DocumentFacts f, DocumentVersionFacts x, WorkItemViewer v) =>
        !x.IsApproved && !x.IsWithdrawn && !x.IsPurged && x.ScanStatus != WorkItemAttachment.ScanPending && MayDecideApproval(f, x, v);

    /// <summary>A mark is removed by anyone who could set it.</summary>
    public static bool CanUnapprove(DocumentFacts f, DocumentVersionFacts x, WorkItemViewer v) => x.IsApproved && MayDecideApproval(f, x, v);

    public static bool CanWithdraw(DocumentFacts f, DocumentVersionFacts x, WorkItemViewer v) =>
        !f.ReadOnly && !x.IsApproved && !x.IsWithdrawn && CanSee(f.Access, v) && (x.ViewerUploadedIt || Manages(v));

    /// <summary>
    /// Every version, not only the current one. A withdrawn file only for <c>documents.manage</c> holders, a file that waits for the
    /// virus scan only for its uploader, an infected one for nobody.
    /// </summary>
    public static bool CanDownload(DocumentFacts f, DocumentVersionFacts x, WorkItemViewer v) =>
        CanSee(f.Access, v) && !x.IsPurged && (!x.IsWithdrawn || Manages(v))
        && (x.ScanStatus != WorkItemAttachment.ScanPending || x.ViewerUploadedIt);

    /// <summary>PDF and images only.</summary>
    public static bool CanPreview(DocumentFacts f, DocumentVersionFacts x, WorkItemViewer v) =>
        x.Kind is AttachmentKinds.Pdf or AttachmentKinds.Image && CanDownload(f, x, v);

    // ── links (03-design §7) ──

    /// <summary>LK3: new documents and links need an open record.</summary>
    /// <param name="linkKind">The kind of record.</param>
    /// <param name="status">Its status.</param>
    /// <param name="isArchived">The record itself is archived.</param>
    /// <param name="itemArchived">The work item of a task, report or letter is archived.</param>
    public static bool IsRecordOpen(string linkKind, string status, bool isArchived, bool itemArchived) =>
        !isArchived && !itemArchived && linkKind switch
        {
            DocumentLinkKinds.WorkItem => !WorkItemStatuses.IsFinished(status),
            DocumentLinkKinds.Task => TaskStatuses.IsOpen(status) && status != TaskStatuses.Scheduled,
            DocumentLinkKinds.Report => status != ReportStatuses.Cancelled,
            DocumentLinkKinds.Correspondence => status != CorrespondenceStatuses.Cancelled,
            _ => false,
        };

    /// <summary>C10: a record offers "add document" while it is open, to whoever sees it and may add documents.</summary>
    public static bool CanAddTo(string linkKind, string status, bool isArchived, bool itemArchived, WorkItemViewer v) =>
        v.Has(Constants.Permissions.Documents.Create) && IsRecordOpen(linkKind, status, isArchived, itemArchived);

    /// <summary>LK2–LK4. A record the person can't see answers the same as a missing one, whatever its state.</summary>
    public static Result CheckLink(bool hasLink, bool viewerSeesRecord, bool recordIsOpen) =>
        hasLink ? DocumentErrors.AlreadyLinked
        : !viewerSeesRecord ? DocumentErrors.LinkInvalid
        : !recordIsOpen ? DocumentErrors.RecordNotOpen
        : Result.Success();

    // ── level and people (03-design §2, §4) ──

    /// <summary>
    /// Checks the chosen level and says who the document is for. Nothing is filled in for a restricted document: the record's
    /// people are chosen, someone is named, or "only me" is confirmed (DR19, DR20).
    /// </summary>
    /// <param name="level">The chosen level, or null when nothing was chosen.</param>
    /// <param name="audience">The record's people or named people only; matters on a restricted document only.</param>
    /// <param name="recordLevel">The level of the linked record, or null without a link.</param>
    /// <param name="recordHasPeople">False without a link and on a task without a work item.</param>
    /// <param name="namesSomeone">At least one person besides the one who adds the document.</param>
    /// <param name="onlyMe">"Only me" was confirmed.</param>
    public static Result<string> ResolveAudience(
        string? level, string? audience, string? recordLevel, bool recordHasPeople, bool namesSomeone, bool onlyMe)
    {
        if (!Confidentiality.IsValid(level)) return DocumentErrors.LevelRequired;
        if (level == Confidentiality.Internal)
            return recordLevel == Confidentiality.Restricted ? DocumentErrors.LevelBelowRecord : DocumentAudiences.Record;
        return audience switch
        {
            DocumentAudiences.Record when recordHasPeople => DocumentAudiences.Record,
            DocumentAudiences.Named when namesSomeone || onlyMe => DocumentAudiences.Named,
            _ => DocumentErrors.PeopleRequired,
        };
    }

    /// <summary>Never less strict than the record; lowering needs a reason. Raising asks for the people: <see cref="ResolveAudience"/>.</summary>
    public static Result CheckLevelChange(string from, string to, string? recordLevel, string? reason)
    {
        if (!Confidentiality.IsValid(to)) return DocumentErrors.LevelRequired;
        if (to == Confidentiality.Internal && recordLevel == Confidentiality.Restricted) return DocumentErrors.LevelBelowRecord;
        return IsLowering(from, to) && !IsReason(reason) ? DocumentErrors.ReasonRequired : Result.Success();
    }

    public static bool IsLowering(string from, string to) => Confidentiality.Level(to) < Confidentiality.Level(from);

    /// <summary>A denied person can't be named; the answer never says why.</summary>
    public static bool CanBeNamed(bool isActive, bool isDenied) => isActive && !isDenied;

    /// <summary>
    /// Only the department manager removes the person who added the document, with a reason, and one active person always remains.
    /// </summary>
    public static Result CheckPeopleChange(bool removesWhoAddedIt, int activePeopleLeft, string? reason, WorkItemViewer v)
    {
        if (removesWhoAddedIt && !v.FullAccess) return DocumentErrors.NotAllowed;
        if (removesWhoAddedIt && !IsReason(reason)) return DocumentErrors.ReasonRequired;
        return activePeopleLeft < 1 ? DocumentErrors.LastPerson : Result.Success();
    }

    // ── delete (03-design §8, §9) ──

    /// <summary>DR11, DR12: archived, not held, and long enough ago. The days count from archiving, not from the release (LH6).</summary>
    public static Result CheckDelete(DateTime? archivedAtUtc, bool isOnHold, int daysAfterArchive, DateTime nowUtc)
    {
        if (archivedAtUtc is not { } archived) return DocumentErrors.NotArchived;
        if (isOnHold) return DocumentErrors.OnHold;
        var from = archived.AddDays(daysAfterArchive);
        return nowUtc < from ? DocumentErrors.DeleteTooEarly(DateOnly.FromDateTime(from)) : Result.Success();
    }

    public static bool IsReason(string? reason) =>
        reason?.Trim().Length is >= DocumentLimits.ReasonMin and <= DocumentLimits.ReasonMax;
}
