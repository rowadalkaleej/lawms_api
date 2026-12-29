using System.Text.Json.Serialization;
using Application.Abstractions.Files;
using Application.DTOs.Admin;
using Application.DTOs.WorkItems;

namespace Application.DTOs.Documents;

// Feature 11 documents (05-api). Person fields are UserReference (avatar everywhere). `Version` is the xmin row version;
// a version of the file is always called `Number`.

// ── meta and list ──

/// <summary>What the client may send, so it can pre-check a file (the server stays the authority).</summary>
public sealed record DocumentUploadLimits(
    bool UploadsEnabled, IReadOnlyList<string> AllowedExtensions, long MaxFileBytes, int MaxVersions, int MaxPeople);

public sealed record DocumentMeta(IReadOnlyList<CategoryRef> Categories, DocumentUploadLimits Limits, bool CanCreate, bool CanManage, bool CanHold);

public sealed record DocumentListQuery(
    string? Tab = null, Guid? CategoryId = null, string? LinkedTo = null, Guid? WorkItemId = null, bool? OnHold = null, bool? Approved = null,
    DateOnly? From = null, DateOnly? To = null, bool Archived = false, string? Q = null, string? Sort = null, int Page = 1, int PageSize = 25);

public sealed record DocumentCounts(int All, int Mine);

/// <summary>The linked record. For someone who can't open it only <c>{ "hidden": true }</c> is sent (LK8).</summary>
public sealed record DocumentLinkInfo(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? Id = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reference = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Title = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Hidden = false);

/// <param name="CurrentNumber">Null when every version was withdrawn.</param>
/// <param name="ApprovedNumber">The newest approved version, which can be older than the current one.</param>
/// <param name="Kind">Kind of the current file.</param>
public sealed record DocumentListItem(
    Guid Id, string Reference, string Title, CategoryRef? Category, string Confidentiality, DocumentLinkInfo? Link, int? CurrentNumber,
    int? ApprovedNumber, string? Kind, DateTime UpdatedAtUtc, UserReference? UpdatedBy, bool OnHold, bool Archived);

/// <summary>The documents of one record: the first ones, and how many of them the caller can open.</summary>
public sealed record RecordDocuments(IReadOnlyList<DocumentListItem> Items, int Total);

// ── detail ──

public sealed record DocumentApprovalInfo(UserReference? By, DateTime AtUtc, bool ByDefault);

public sealed record DocumentWithdrawalInfo(UserReference? By, DateTime AtUtc, string? Reason);

/// <summary>
/// One version. Name, kind, size and note are null on a withdrawn version for people who can't open it any more.
/// <c>ScanStatus</c> is <c>infected</c> when the file was found infected later and deleted.
/// </summary>
public sealed record DocumentVersionItem(
    int Number, string? Name, string? Kind, long? SizeBytes, string? Note, UserReference? UploadedBy, DateTime UploadedAtUtc,
    DocumentApprovalInfo? Approved, DocumentWithdrawalInfo? Withdrawn, string ScanStatus, bool CanPreview, bool CanDownload, bool CanApprove,
    bool CanUnapprove, bool CanWithdraw);

public sealed record DocumentHoldInfo(UserReference? By, DateTime AtUtc, string? Reason);

public sealed record DocumentArchiveInfo(UserReference? By, DateTime AtUtc, string? Reason);

/// <param name="Confidentiality">The stricter of its own level and the record's.</param>
public sealed record DocumentDetail(
    Guid Id, string Reference, string Title, CategoryRef? Category, string? Description, string Confidentiality, string OwnConfidentiality,
    string Audience, IReadOnlyList<UserReference> People, DocumentLinkInfo? Link, int? CurrentNumber, int? ApprovedNumber, int LastNumber,
    IReadOnlyList<DocumentVersionItem> Versions, DocumentHoldInfo? LegalHold, UserReference? CreatedBy, DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc, DocumentArchiveInfo? Archived, bool RecordArchived, IReadOnlyList<string> AllowedActions, uint Version);

/// <summary>Someone who can be named, or is marked as someone who can't, without the reason (03-design §4).</summary>
public sealed record DocumentPersonOption(
    UserReference User, string? JobTitleEn, string? JobTitleAr, bool IsAvailable, bool CanBeNamed, bool OnRecord);

/// <param name="People">People who match the search.</param>
/// <param name="RecordPeople">How many active people are assigned to the record, or null when no record was given.</param>
public sealed record DocumentPeopleOptions(IReadOnlyList<DocumentPersonOption> People, int? RecordPeople);

// ── writes ──

/// <summary>Part <c>data</c> of POST /documents. Nothing is filled in for the level or the people: see <c>DocumentPolicy.ResolveAudience</c>.</summary>
public sealed record CreateDocumentRequest(
    string? Title, Guid CategoryId, string? Description = null, string? LinkKind = null, Guid? LinkId = null, string? Note = null,
    string? Confidentiality = null, string? Audience = null, IReadOnlyList<Guid>? People = null, bool OnlyMe = false);

/// <summary>
/// S6: the same fields plus the attachment to copy. The document is always linked to the record of that attachment; another link is
/// refused, so a file can't leave a restricted record this way.
/// </summary>
public sealed record CreateDocumentFromAttachmentRequest(
    string? AttachmentKind, Guid AttachmentId, string? Title, Guid CategoryId, string? Description = null, string? LinkKind = null,
    Guid? LinkId = null, string? Note = null, string? Confidentiality = null, string? Audience = null, IReadOnlyList<Guid>? People = null,
    bool OnlyMe = false)
{
    public CreateDocumentRequest ToData() => new(Title, CategoryId, Description, LinkKind, LinkId, Note, Confidentiality, Audience, People, OnlyMe);
}

public sealed record CreateDocumentResponse(Guid Id, string Reference, uint Version);

public sealed record UpdateDocumentRequest(string? Title, Guid CategoryId, string? Description, uint Version);

/// <summary>Who the document is for; asked when the record is restricted or the document is (LK5).</summary>
public sealed record LinkDocumentRequest(
    string? LinkKind, Guid? LinkId, uint Version, string? Audience = null, IReadOnlyList<Guid>? People = null, bool OnlyMe = false);

/// <summary>The complete list of named people. A reason is needed only to remove the person who added the document.</summary>
public sealed record SetDocumentPeopleRequest(string? Audience, IReadOnlyList<Guid>? People, string? Reason, uint Version);

/// <summary>Raising asks who the document is for; lowering needs a reason. Without <c>People</c> the named people stay as they are.</summary>
public sealed record ChangeDocumentLevelRequest(
    string? Confidentiality, uint Version, string? Audience = null, IReadOnlyList<Guid>? People = null, string? Reason = null, bool OnlyMe = false);

public sealed record DocumentVersionBody(uint Version);

public sealed record DocumentReasonRequest(string? Reason, uint Version);

public sealed record DocumentSavedResponse(uint Version);

public sealed record AddDocumentVersionResponse(int Number, uint Version);

/// <summary>One file on its way in: checked while it streams, in quarantine until the document is saved.</summary>
public sealed class DocumentUpload
{
    /// <summary>The document that gets a new version, or null for a new document.</summary>
    public Guid? DocumentId { get; init; }
    public required FileRules Rules { get; init; }

    /// <summary>File parts seen. Exactly one is allowed.</summary>
    public int Seen { get; set; }
    public ValidatedFile? File { get; set; }

    /// <summary>Why the file was refused.</summary>
    public Error? Refused { get; set; }
}
