using Domain.Errors;
using Domain.Services;

namespace Domain.Entities;

/// <summary>
/// The one record a document is linked to (LK1). <c>WorkItemId</c> is the record itself when it is a work item, otherwise the
/// work item of the task, report or letter, if it has one.
/// </summary>
public sealed record DocumentLink(string Kind, Guid RecordId, Guid? WorkItemId)
{
    public static DocumentLink ToWorkItem(Guid id) => new(DocumentLinkKinds.WorkItem, id, id);

    /// <summary>A task without a work item has no people of its own, so a restricted document on it is for named people only.</summary>
    public bool RecordHasPeople => Kind != DocumentLinkKinds.Task || WorkItemId is not null;
}

/// <summary>What a new document is made of. The service has already checked the category, record, level, people and permissions.</summary>
public sealed record DocumentDraft(
    string Title, Guid CategoryId, string? Description, string Confidentiality, string Audience, DocumentLink? Link,
    IReadOnlyCollection<Guid> People);

/// <summary>
/// A document in the register (feature 11, table <c>documents</c>): reference, category, own level, people, at most one linked
/// record and an optional legal hold. The files are its <see cref="DocumentVersion"/> rows. State changes return
/// <see cref="Result"/>; the services check <see cref="DocumentPolicy"/> first and add activity, notifications and audit.
/// </summary>
public sealed class Document
{
    private readonly List<DocumentPerson> _people = [];

    public Guid Id { get; private set; }
    public string Reference { get; private set; } = string.Empty;
    public int ReferenceYear { get; private set; }
    public int ReferenceNumber { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public Guid CategoryId { get; private set; }
    public string? Description { get; private set; }

    /// <summary>The highest number ever used, withdrawn versions included. Never goes down.</summary>
    public int LastVersion { get; private set; } = 1;

    /// <summary>The newest version that is not withdrawn and whose file still exists, or null when there is none (DR2).</summary>
    public int? CurrentVersion { get; private set; } = 1;

    /// <summary>Its own level. The level that counts also takes the record's: <see cref="DocumentPolicy.EffectiveLevel"/>.</summary>
    public string Confidentiality { get; private set; } = Constants.Confidentiality.Internal;
    public string Audience { get; private set; } = DocumentAudiences.Record;
    public Guid? WorkItemId { get; private set; }
    public Guid? TaskId { get; private set; }
    public Guid? ReportId { get; private set; }
    public Guid? CorrespondenceId { get; private set; }
    public DateTime? LegalHoldAtUtc { get; private set; }
    public Guid? LegalHoldById { get; private set; }
    public string? LegalHoldReason { get; private set; }
    public Guid CreatedById { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>The details or a new version; nothing else moves a document up in the list (04 §2).</summary>
    public DateTime UpdatedAtUtc { get; private set; }
    public DateTime? ArchivedAtUtc { get; private set; }
    public Guid? ArchivedById { get; private set; }
    public string? ArchiveReason { get; private set; }

    /// <summary>PostgreSQL <c>xmin</c>: optimistic concurrency. Not a version of the file.</summary>
    public uint Version { get; private set; }

    /// <summary>The named people. The person who added the document is here from the start, also on internal documents.</summary>
    public IReadOnlyList<DocumentPerson> People => _people;

    public bool IsArchived => ArchivedAtUtc is not null;
    public bool IsOnHold => LegalHoldAtUtc is not null;

    public DocumentLink? Link =>
        TaskId is { } task ? new(DocumentLinkKinds.Task, task, WorkItemId)
        : ReportId is { } report ? new(DocumentLinkKinds.Report, report, WorkItemId)
        : CorrespondenceId is { } letter ? new(DocumentLinkKinds.Correspondence, letter, WorkItemId)
        : WorkItemId is { } item ? DocumentLink.ToWorkItem(item)
        : null;

    private Document() { }

    public static Document Create(int year, int number, DocumentDraft d, Guid by, DateTime nowUtc)
    {
        var document = new Document
        {
            Id = Guid.CreateVersion7(), ReferenceYear = year, ReferenceNumber = number, Reference = FormatReference(year, number),
            Title = d.Title.Trim(), CategoryId = d.CategoryId, Description = Clean(d.Description),
            Confidentiality = d.Confidentiality, Audience = d.Audience, CreatedById = by, CreatedAtUtc = nowUtc, UpdatedAtUtc = nowUtc,
        };
        if (d.Link is { } link) document.SetLink(link);
        foreach (var userId in d.People.Prepend(by).Distinct())
            document._people.Add(DocumentPerson.Create(document.Id, userId, by, nowUtc));
        return document;
    }

    public const string ReferencePrefix = "DOC-";

    public static string FormatReference(int year, int number) =>
        $"{ReferencePrefix}{year}-{number.ToString("0000", System.Globalization.CultureInfo.InvariantCulture)}";

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // ── details, link ──

    public Result UpdateDetails(string title, Guid categoryId, string? description, DateTime nowUtc)
    {
        if (IsArchived) return DocumentErrors.Archived;
        Title = title.Trim();
        CategoryId = categoryId;
        Description = Clean(description);
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>LK4: once. The level and audience are given again, because a restricted record makes the document restricted (LK5).</summary>
    public Result LinkTo(DocumentLink link, string confidentiality, string audience)
    {
        if (IsArchived) return DocumentErrors.Archived;
        if (Link is not null) return DocumentErrors.AlreadyLinked;
        SetLink(link);
        Confidentiality = confidentiality;
        Audience = audience;
        return Result.Success();
    }

    private void SetLink(DocumentLink link)
    {
        WorkItemId = link.WorkItemId;
        TaskId = link.Kind == DocumentLinkKinds.Task ? link.RecordId : null;
        ReportId = link.Kind == DocumentLinkKinds.Report ? link.RecordId : null;
        CorrespondenceId = link.Kind == DocumentLinkKinds.Correspondence ? link.RecordId : null;
    }

    // ── level and people (03-design §4) ──

    public Result ChangeLevel(string confidentiality, string audience)
    {
        if (IsArchived) return DocumentErrors.Archived;
        Confidentiality = confidentiality;
        Audience = audience;
        return Result.Success();
    }

    public bool IsNamed(Guid userId) => _people.Any(p => p.UserId == userId);

    /// <summary>Adds a reader, for example the recipient of a send (DR16). False when they were named already.</summary>
    public bool AddPerson(Guid userId, Guid by, DateTime nowUtc)
    {
        if (IsNamed(userId)) return false;
        _people.Add(DocumentPerson.Create(Id, userId, by, nowUtc));
        return true;
    }

    /// <summary>Replaces the named people. <see cref="DocumentPolicy.CheckPeopleChange"/> has already looked at who leaves.</summary>
    public Result<(IReadOnlyList<Guid> Added, IReadOnlyList<Guid> Removed)> SetPeople(IReadOnlyCollection<Guid> people, Guid by, DateTime nowUtc)
    {
        if (IsArchived) return DocumentErrors.Archived;
        if (people.Count == 0) return DocumentErrors.LastPerson;
        var removed = _people.Select(p => p.UserId).Except(people).ToList();
        _people.RemoveAll(p => removed.Contains(p.UserId));
        var added = people.Distinct().Where(id => AddPerson(id, by, nowUtc)).ToList();
        return (added, removed);
    }

    // ── versions (03-design §5) ──

    /// <summary>
    /// Takes the next version number. <paramref name="basedOn"/> is the newest version the person saw, withdrawn ones included.
    /// Refused when someone was faster (DR5), when the file is the current one again (DR4) and after the last allowed version.
    /// </summary>
    public Result<int> TakeNextVersion(int basedOn, string sha256, string? currentSha256, string? lastAddedBy, DateTime nowUtc)
    {
        if (IsArchived) return DocumentErrors.Archived;
        if (basedOn != LastVersion) return DocumentErrors.VersionOutdated(LastVersion, lastAddedBy);
        if (string.Equals(sha256, currentSha256, StringComparison.OrdinalIgnoreCase)) return DocumentErrors.SameFile;
        if (LastVersion >= DocumentLimits.MaxVersions) return DocumentErrors.VersionLimit;
        LastVersion++;
        CurrentVersion = LastVersion;
        UpdatedAtUtc = nowUtc;
        return LastVersion;
    }

    /// <summary>
    /// After a withdrawal, or when a later virus scan removed a file: the newest version left becomes the current one (DR2).
    /// </summary>
    public void PickCurrentVersion(IEnumerable<DocumentVersion> versions) =>
        CurrentVersion = versions.Where(v => !v.IsWithdrawn && v.PurgedAtUtc is null).Select(v => (int?)v.Number).Max();

    // ── legal hold (03-design §8): also on an archived document ──

    public Result PlaceHold(string reason, bool hasPendingScan, Guid by, DateTime nowUtc)
    {
        if (IsOnHold) return DocumentErrors.OnHold;                 // LH1
        if (!DocumentPolicy.IsReason(reason)) return DocumentErrors.ReasonRequired;
        if (hasPendingScan) return DocumentErrors.ScanPending;      // LH7
        LegalHoldAtUtc = nowUtc;
        LegalHoldById = by;
        LegalHoldReason = reason.Trim();
        return Result.Success();
    }

    /// <summary>The reason goes to the history and the audit log (LH6).</summary>
    public Result ReleaseHold(string reason)
    {
        if (!IsOnHold) return DocumentErrors.NotOnHold;
        if (!DocumentPolicy.IsReason(reason)) return DocumentErrors.ReasonRequired;
        LegalHoldAtUtc = null;
        LegalHoldById = null;
        LegalHoldReason = null;
        return Result.Success();
    }

    // ── archive (03-design §9) ──

    public Result Archive(string reason, Guid by, DateTime nowUtc)
    {
        if (IsArchived) return DocumentErrors.Archived;
        if (!DocumentPolicy.IsReason(reason)) return DocumentErrors.ReasonRequired;
        ArchivedAtUtc = nowUtc;
        ArchivedById = by;
        ArchiveReason = reason.Trim();
        return Result.Success();
    }

    public Result Unarchive(string reason)
    {
        if (!IsArchived) return DocumentErrors.NotArchived;
        if (!DocumentPolicy.IsReason(reason)) return DocumentErrors.ReasonRequired;
        ArchivedAtUtc = null;
        ArchivedById = null;
        ArchiveReason = null;
        return Result.Success();
    }
}

/// <summary>Someone who may open the document (03-design §4).</summary>
public sealed class DocumentPerson
{
    public Guid DocumentId { get; private set; }
    public Guid UserId { get; private set; }
    public Guid AddedById { get; private set; }
    public DateTime AddedAtUtc { get; private set; }

    private DocumentPerson() { }

    public static DocumentPerson Create(Guid documentId, Guid userId, Guid addedById, DateTime nowUtc) => new()
    {
        DocumentId = documentId, UserId = userId, AddedById = addedById, AddedAtUtc = nowUtc,
    };
}

/// <summary>
/// One uploaded file of a document. Its file columns never change (DR3, also a database trigger); only the approved mark,
/// the withdrawal and the result of the virus scan are written later.
/// </summary>
public sealed class DocumentVersion
{
    public Guid Id { get; private set; }
    public Guid DocumentId { get; private set; }
    public int Number { get; private set; }
    public string OriginalName { get; private set; } = string.Empty;
    public string Extension { get; private set; } = string.Empty;
    public string Kind { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public long SizeBytes { get; private set; }
    public string Sha256 { get; private set; } = string.Empty;
    public string StorageKey { get; private set; } = string.Empty;
    public string? Note { get; private set; }
    public string ScanStatus { get; private set; } = WorkItemAttachment.ScanClean;
    public string? ScanEngine { get; private set; }
    public DateTime? ScannedAtUtc { get; private set; }
    public Guid UploadedById { get; private set; }
    public DateTime UploadedAtUtc { get; private set; }
    public DateTime? ApprovedAtUtc { get; private set; }
    public Guid? ApprovedById { get; private set; }

    /// <summary>Uploaded and approved by the department manager, without a second person (DR9).</summary>
    public bool ApprovedByDefault { get; private set; }

    /// <summary>Found infected by the later scan: the file is gone, the row stays.</summary>
    public DateTime? PurgedAtUtc { get; private set; }
    public DateTime? WithdrawnAtUtc { get; private set; }
    public Guid? WithdrawnById { get; private set; }
    public string? WithdrawReason { get; private set; }

    public bool IsApproved => ApprovedAtUtc is not null;
    public bool IsWithdrawn => WithdrawnAtUtc is not null;

    private DocumentVersion() { }

    public static DocumentVersion Create(Guid id, Guid documentId, int number, string originalName, string extension, string kind, string contentType,
        long size, string sha256, string storageKey, string? note, string scanStatus, string? scanEngine, Guid uploadedById,
        bool uploaderIsDepartmentManager, DateTime nowUtc)
    {
        var version = new DocumentVersion
        {
            Id = id, DocumentId = documentId, Number = number, OriginalName = originalName, Extension = extension, Kind = kind,
            ContentType = contentType, SizeBytes = size, Sha256 = sha256, StorageKey = storageKey,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            ScanStatus = scanStatus, ScanEngine = scanEngine, ScannedAtUtc = scanStatus == WorkItemAttachment.ScanClean ? nowUtc : null,
            UploadedById = uploadedById, UploadedAtUtc = nowUtc,
        };
        if (uploaderIsDepartmentManager) version.Approve(uploadedById, true, nowUtc);
        return version;
    }

    /// <summary>
    /// The approved mark (03-design §6). Only the department manager may mark their own upload; it is then "approved by default",
    /// also when they set the mark again.
    /// </summary>
    public Result Approve(Guid by, bool byDepartmentManager, DateTime nowUtc)
    {
        if (IsWithdrawn) return DocumentErrors.VersionWithdrawn;
        if (IsApproved) return DocumentErrors.VersionApproved;
        var own = by == UploadedById;
        if (own && !byDepartmentManager) return DocumentErrors.OwnVersion;
        ApprovedAtUtc = nowUtc;
        ApprovedById = by;
        ApprovedByDefault = own;
        return Result.Success();
    }

    /// <summary>The reason goes to the history. A mark that is already gone means someone else was faster.</summary>
    public Result RemoveApproval(string reason)
    {
        if (!IsApproved) return DocumentErrors.Concurrency;
        if (!DocumentPolicy.IsReason(reason)) return DocumentErrors.ReasonRequired;
        ApprovedAtUtc = null;
        ApprovedById = null;
        ApprovedByDefault = false;
        return Result.Success();
    }

    /// <summary>Readers no longer see it; the file is kept and the number is never used again. Can't be undone.</summary>
    public Result Withdraw(string reason, Guid by, DateTime nowUtc)
    {
        if (IsWithdrawn) return DocumentErrors.VersionWithdrawn;
        if (IsApproved) return DocumentErrors.VersionApproved;
        if (!DocumentPolicy.IsReason(reason)) return DocumentErrors.ReasonRequired;
        WithdrawnAtUtc = nowUtc;
        WithdrawnById = by;
        WithdrawReason = reason.Trim();
        return Result.Success();
    }

    public void MarkPurged(DateTime nowUtc) => PurgedAtUtc = nowUtc;

    public void MarkScanned(string engine, DateTime nowUtc)
    {
        ScanStatus = WorkItemAttachment.ScanClean;
        ScanEngine = engine;
        ScannedAtUtc = nowUtc;
    }
}

public sealed class DocumentActivity
{
    public Guid Id { get; private set; }
    public Guid DocumentId { get; private set; }
    public string Kind { get; private set; } = string.Empty;
    public Guid? ActorId { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
    public string Data { get; private set; } = "{}";

    private DocumentActivity() { }

    public static DocumentActivity Create(Guid documentId, string kind, Guid? actorId, string data, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(), DocumentId = documentId, Kind = kind, ActorId = actorId, Data = data, OccurredAtUtc = nowUtc,
    };
}
