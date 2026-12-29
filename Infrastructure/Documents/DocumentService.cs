using Application.Abstractions.Authentication;
using Application.Abstractions.Files;
using Application.Abstractions.Notifications;
using Application.DTOs.Documents;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Documents;

/// <summary>
/// Document writes (feature 11, 03-design §3–§9). Every command runs in one transaction under the document's row lock: load what the
/// caller sees → policy → row version → change → activity → publish → audit last (<see cref="IAuditService.LogAsync"/> saves). Audit rows
/// hold the reference, never the title, a file name or a note. This file: details, link, people, level and the approved mark.
/// </summary>
internal sealed partial class DocumentService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess itemAccess,
    IDocumentAccess access,
    DocumentRecords records,
    DocumentReferenceGenerator references,
    DocumentSends sends,
    DocumentRemoval removal,
    PermissionHolders holders,
    IPasswordConfirmation passwords,
    IFileValidationPipeline pipeline,
    IAttachmentFileStore files,
    IWorkItemAttachmentService itemFiles,
    ITaskAttachmentService taskFiles,
    IReportAttachmentService reportFiles,
    ICorrespondenceAttachmentService letterFiles,
    WorkItemSettingsStore settingsStore,
    AppCalendar calendar,
    INotificationPublisher publisher,
    IAuditService audit,
    TimeProvider time,
    ILogger<DocumentService> logger) : IDocumentService
{
    private Guid Me => currentUser.UserId;
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private WorkItemViewer Viewer => itemAccess.CurrentViewer;

    /// <summary>A document loaded for a write (tracked, with its people), its record and what the policy needs.</summary>
    private sealed record Loaded(Document Document, DocumentRecord? Record, DocumentFacts Facts)
    {
        public string Level => DocumentTexts.Level(Document, Record);
        public string Reference => Document.Reference;
    }

    // ── details ──

    public Task<Result<DocumentSavedResponse>> UpdateAsync(Guid id, UpdateDocumentRequest r, CancellationToken ct = default) =>
        ChangeAsync(id, r.Version, DocumentPolicy.CanEdit, DocumentErrors.NotAllowed, async l =>
        {
            var d = l.Document;
            if (r.CategoryId != d.CategoryId && !await CategoryIsActiveAsync(r.CategoryId, ct)) return DocumentErrors.CategoryInvalid;
            var before = (d.Title, d.CategoryId, d.Description);
            var updated = d.UpdateDetails(r.Title!, r.CategoryId, r.Description, Now);
            if (updated.IsFailure) return updated;
            var fields = new List<string>();
            if (before.Title != d.Title) fields.Add("title");
            if (before.CategoryId != d.CategoryId) fields.Add("category");
            if (before.Description != d.Description) fields.Add("description");
            Activity(d, DocumentActivityKinds.DetailsChanged, new { fields });
            await LogAsync(AuditAction.DocumentDetailsChanged, d, $"Changed document {d.Reference}.", new { d.Reference, Fields = fields }, ct);
            return Result.Success();
        }, ct);

    // ── link (03-design §7) ──

    public Task<Result<DocumentSavedResponse>> LinkAsync(Guid id, LinkDocumentRequest r, CancellationToken ct = default) =>
        ChangeAsync(id, r.Version, (f, v) => DocumentPolicy.CanLink(f, v) || (f.HasLink && DocumentPolicy.CanEdit(f, v)), DocumentErrors.NotAllowed, async l =>
        {
            var d = l.Document;
            if (l.Facts.HasLink) return DocumentErrors.AlreadyLinked;
            var record = await RecordAsync(r.LinkKind, r.LinkId, ct);
            if (record.IsFailure) return record.Error;
            if (record.Value is not { } target) return DocumentErrors.LinkInvalid;

            // LK5: a restricted record makes the document restricted, and then someone says who it is for. A document that is restricted
            // already stays for its named people unless the record's people are chosen.
            var level = DocumentPolicy.EffectiveLevel(d.Confidentiality, target.Level);
            var asked = r.Audience ?? (d.Confidentiality == Confidentiality.Restricted ? d.Audience : null);
            var people = Named(d, r.People);
            var audience = DocumentPolicy.ResolveAudience(level, asked, target.Level, target.Link.RecordHasPeople, people.Any(u => u != Me),
                r.OnlyMe || (r.Audience is null && asked is not null));
            if (audience.IsFailure) return audience.Error;
            if (r.OnlyMe) IncludeMe(people, audience.Value);
            var before = (Level: d.Confidentiality, d.Audience);
            var linked = d.LinkTo(target.Link, level, audience.Value);
            if (linked.IsFailure) return linked;
            var moved = await SetNamedAsync(l with { Record = target }, people, null, before != (d.Confidentiality, d.Audience), ct);
            if (moved.IsFailure) return moved.Error;

            Activity(d, DocumentActivityKinds.Linked, new { kind = target.Kind });   // no reference: a named person may not know the record (LK8)
            RecordActivity(d, target);
            var raised = before.Level != d.Confidentiality;
            if (raised) Activity(d, DocumentActivityKinds.LevelChanged, new { from = before.Level, to = d.Confidentiality, audience = d.Audience, reason = (string?)null });
            await sends.OnLinkedAsync(d, ct);
            await LogAsync(AuditAction.DocumentLinked, d, $"Linked document {d.Reference} to {target.Reference}.",
                new { d.Reference, Record = target.Reference, d.Confidentiality, d.Audience }, ct);
            if (raised) await LogLevelAsync(AuditAction.DocumentLevelRaised, d, before.Level, null, ct);
            return Result.Success();
        }, ct);

    // ── people and level (03-design §4) ──

    public Task<Result<DocumentSavedResponse>> SetPeopleAsync(Guid id, SetDocumentPeopleRequest r, CancellationToken ct = default) =>
        ChangeAsync(id, r.Version, DocumentPolicy.CanChangePeople, DocumentErrors.NotAllowed, async l =>
        {
            var d = l.Document;
            var audience = r.Audience!;
            if (audience == DocumentAudiences.Named && d.Confidentiality == Confidentiality.Internal) return DocumentErrors.LevelRequired;
            // On an internal document "record" only means that nobody is singled out; a restricted one needs a record that has people.
            if (audience == DocumentAudiences.Record && d.Confidentiality == Confidentiality.Restricted && l.Record?.Link.RecordHasPeople != true)
                return DocumentErrors.PeopleRequired;
            var before = d.Audience;
            d.ChangeLevel(d.Confidentiality, audience);
            var moved = await SetNamedAsync(l, [.. r.People!.Distinct()], r.Reason, before != audience, ct);
            if (moved.IsFailure) return moved.Error;
            if (moved.Value.Added.Count == 0 && moved.Value.Removed.Count == 0 && before != audience)
                await PeopleChangedAsync(l, [], [], r.Reason, ct);
            await sends.OnAccessChangedAsync(d, ct);
            return Result.Success();
        }, ct);

    public Task<Result<DocumentSavedResponse>> ChangeLevelAsync(Guid id, ChangeDocumentLevelRequest r, CancellationToken ct = default) =>
        ChangeAsync(id, r.Version, DocumentPolicy.CanChangeLevel, DocumentErrors.NotAllowed, async l =>
        {
            var d = l.Document;
            var from = d.Confidentiality;
            var allowed = DocumentPolicy.CheckLevelChange(from, r.Confidentiality ?? "", l.Record?.Level, r.Reason);
            if (allowed.IsFailure) return allowed;
            var to = r.Confidentiality!;
            if (to == from) return Result.Success();
            var people = Named(d, r.People);
            var audience = DocumentPolicy.ResolveAudience(to, r.Audience, l.Record?.Level, l.Record?.Link.RecordHasPeople == true,
                people.Any(u => u != Me), r.OnlyMe);
            if (audience.IsFailure) return audience.Error;
            if (r.OnlyMe) IncludeMe(people, audience.Value);
            var changed = d.ChangeLevel(to, audience.Value);
            if (changed.IsFailure) return changed;
            // Once internal, the people no longer decide who opens it: nobody has to be named first (owner's decision 2026-12-29).
            var moved = await SetNamedAsync(l, people, r.Reason, to != Confidentiality.Internal, ct);
            if (moved.IsFailure) return moved.Error;

            var reason = Clean(r.Reason);
            Activity(d, DocumentActivityKinds.LevelChanged, new { from, to, audience = d.Audience, reason });
            await sends.OnAccessChangedAsync(d, ct);
            await LogLevelAsync(DocumentPolicy.IsLowering(from, to) ? AuditAction.DocumentLevelLowered : AuditAction.DocumentLevelRaised, d, from, reason, ct);
            return Result.Success();
        }, ct);

    private Task LogLevelAsync(AuditAction action, Document d, string from, string? reason, CancellationToken ct) =>
        audit.LogAsync(action, AuditOutcome.Success, DocumentTexts.EntityName, d.Id.ToString(), $"Level of document {d.Reference}: {from} → {d.Confidentiality}.",
            oldValues: new { Confidentiality = from }, newValues: new { d.Reference, d.Confidentiality, d.Audience, Reason = reason }, ct: ct);

    /// <summary>The people who were sent, plus the person who added the document when they are still named; or the people named already.</summary>
    private static List<Guid> Named(Document d, IReadOnlyList<Guid>? sent) =>
        sent is null ? [.. d.People.Select(p => p.UserId)]
        : [.. sent.Concat(d.IsNamed(d.CreatedById) ? [d.CreatedById] : []).Distinct()];

    /// <summary>"Only me" means the caller, also when someone else added the document: otherwise they would lose it at once.</summary>
    private void IncludeMe(List<Guid> people, string audience)
    {
        if (audience == DocumentAudiences.Named && !people.Contains(Me)) people.Add(Me);
    }

    /// <summary>
    /// Replaces the named people: new ones must be active and not denied, the person who added the document stays unless the
    /// department manager removes them with a reason, and one active person always remains. New people get a notice (09 RR6).
    /// </summary>
    /// <param name="l">The document, with its new level and audience.</param>
    /// <param name="people">Everyone who is named from now on.</param>
    /// <param name="reason">Needed to remove the person who added the document.</param>
    /// <param name="audienceMoved">The level or the audience changed: the same people may no longer be enough.</param>
    /// <param name="ct">Cancellation.</param>
    private async Task<Result<(IReadOnlyList<Guid> Added, IReadOnlyList<Guid> Removed)>> SetNamedAsync(Loaded l, List<Guid> people, string? reason,
        bool audienceMoved, CancellationToken ct)
    {
        var d = l.Document;
        var added = people.Where(u => !d.IsNamed(u)).ToList();
        var removed = d.People.Select(p => p.UserId).Except(people).ToList();
        var same = added.Count == 0 && removed.Count == 0;
        if (same && !audienceMoved) return Result.Success<(IReadOnlyList<Guid>, IReadOnlyList<Guid>)>(([], []));
        if (people.Count > DocumentLimits.MaxPeople || (await access.WhoCanBeNamedAsync(added, ct)).Count != added.Count)
            return DocumentErrors.PersonNotAllowed;
        var left = new HashSet<Guid>(await access.WhoCanBeNamedAsync(people, ct));
        if (d.Audience == DocumentAudiences.Record && l.Record is { } record)
            left.UnionWith(await access.WhoCanBeNamedAsync(await access.RecordPeopleAsync(record.Link, ct), ct));
        var allowed = DocumentPolicy.CheckPeopleChange(removed.Contains(d.CreatedById), left.Count, reason, Viewer);
        if (allowed.IsFailure) return allowed.Error;
        if (same) return Result.Success<(IReadOnlyList<Guid>, IReadOnlyList<Guid>)>(([], []));
        var changed = d.SetPeople(people, Me, Now);
        if (changed.IsFailure) return changed;
        Notify(d, l.Level, NotificationTypes.DocumentPersonAdded, added);
        await PeopleChangedAsync(l, added, removed, reason, ct);
        return changed;
    }

    private async Task PeopleChangedAsync(Loaded l, IReadOnlyList<Guid> added, IReadOnlyList<Guid> removed, string? reason, CancellationToken ct)
    {
        var d = l.Document;
        var why = Clean(reason);
        db.DocumentActivities.Add(DocumentActivity.Create(d.Id, DocumentActivityKinds.PeopleChanged, Me,
            await DocumentTexts.PeopleDataAsync(db, added, removed, d.Audience, why, ct), Now));
        await LogAsync(AuditAction.DocumentPeopleChanged, d, $"Changed the people of document {d.Reference}.",
            new { d.Reference, d.Audience, Added = added, Removed = removed, Reason = why }, ct);
    }

    /// <summary>
    /// "Nobody left" (03-design §4, C12): a <c>documents.manage</c> holder gives a document without an active assigned person to someone else, by
    /// reference and without opening it. The people it had stay named; an inactive or denied person can't open it.
    /// </summary>
    public async Task<Result> HandOverAsync(string reference, Guid newPersonId, string reason, CancellationToken ct = default)
    {
        if (!Viewer.Has(Permissions.Documents.Manage) || newPersonId == Me) return HandoverErrors.NotFound;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var left = Handovers.LeftBehind.Documents(db, holders).Where(d => d.Reference == reference);
        if (await left.Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct) is not { } id) return HandoverErrors.NotFound;
        await DocumentLocks.LockAsync(db, [id], ct);
        // Asked again under the lock: someone may have been named meanwhile.
        if (await left.Include(d => d.People).FirstOrDefaultAsync(ct) is not { } document) return HandoverErrors.NotFound;
        if ((await access.WhoCanBeNamedAsync([newPersonId], ct)).Count == 0) return HandoverErrors.NewOwnerInvalid;
        document.AddPerson(newPersonId, Me, Now);
        db.Entry(document).Property(x => x.LastVersion).IsModified = true;
        db.DocumentActivities.Add(DocumentActivity.Create(id, DocumentActivityKinds.PeopleChanged, Me,
            await DocumentTexts.PeopleDataAsync(db, [newPersonId], [], document.Audience, reason, ct), Now));
        Notify(document, Confidentiality.Restricted, NotificationTypes.DocumentPersonAdded, [newPersonId]);
        await LogAsync(AuditAction.DocumentHandedOver, document, $"Handed over document {document.Reference}.",
            new { document.Reference, To = newPersonId, Reason = reason }, ct);
        await tx.CommitAsync(ct);
        return Result.Success();
    }

    // ── approved mark (03-design §6) ──

    public Task<Result<DocumentSavedResponse>> ApproveAsync(Guid id, int number, uint version, CancellationToken ct = default) =>
        ChangeVersionAsync(id, number, version, DocumentPolicy.CanApprove, x => WhyNotApproved(x), async (l, x) =>
        {
            var done = x.Approve(Me, Viewer.FullAccess, Now);
            if (done.IsFailure) return done;
            Activity(l.Document, DocumentActivityKinds.Approved, new { number, byDefault = x.ApprovedByDefault });
            Notify(l.Document, l.Level, NotificationTypes.DocumentApproved, [x.UploadedById], ("number", Number(number)));
            await LogAsync(AuditAction.DocumentVersionApproved, l.Document, $"Approved version {number} of document {l.Reference}.",
                new { l.Reference, Number = number, x.Sha256, ByDefault = x.ApprovedByDefault }, ct);
            return Result.Success();
        }, ct);

    private Error WhyNotApproved(DocumentVersion x) =>
        x.IsWithdrawn ? DocumentErrors.VersionWithdrawn
        : x.PurgedAtUtc is not null ? AttachmentErrors.Infected
        : x.IsApproved ? DocumentErrors.VersionApproved
        : !Viewer.Has(Permissions.Approvals.Perform) ? DocumentErrors.NotAllowed
        : x.UploadedById == Me && !Viewer.FullAccess ? DocumentErrors.OwnVersion
        : x.ScanStatus == WorkItemAttachment.ScanPending ? DocumentErrors.ScanPending
        : DocumentErrors.NotAllowed;

    public Task<Result<DocumentSavedResponse>> UnapproveAsync(Guid id, int number, DocumentReasonRequest r, CancellationToken ct = default) =>
        ChangeVersionAsync(id, number, r.Version, DocumentPolicy.CanUnapprove,
            x => !x.IsApproved ? DocumentErrors.Concurrency
                : x.UploadedById == Me && Viewer.Has(Permissions.Approvals.Perform) ? DocumentErrors.OwnVersion : DocumentErrors.NotAllowed,
            async (l, x) =>
            {
                var done = x.RemoveApproval(r.Reason ?? "");
                if (done.IsFailure) return done;
                var reason = r.Reason!.Trim();
                Activity(l.Document, DocumentActivityKinds.ApprovalRemoved, new { number, reason });
                await LogAsync(AuditAction.DocumentApprovalRemoved, l.Document, $"Removed the approval of version {number} of document {l.Reference}.",
                    new { l.Reference, Number = number, x.Sha256, Reason = reason }, ct);
                return Result.Success();
            }, ct);

    // ── the frame of every write ──

    /// <summary>
    /// Locks the document, checks the policy and then the row version, runs <paramref name="change"/> and commits. The row is always
    /// written, so its version moves also when only people or a file version changed (OD19).
    /// </summary>
    private async Task<Result<DocumentSavedResponse>> ChangeAsync(Guid id, uint version, Func<DocumentFacts, WorkItemViewer, bool> allowed, Error refusal,
        Func<Loaded, Task<Result>> change, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var l = await LoadAsync(id, ct);
        if (l is null) return Hidden();
        if (!allowed(l.Facts, Viewer)) return Refused(l.Facts, allowed, refusal);
        if (version != l.Document.Version) return DocumentErrors.Concurrency;
        db.Entry(l.Document).Property(x => x.LastVersion).IsModified = true;
        var done = await change(l);
        if (done.IsFailure)
        {
            db.ChangeTracker.Clear();   // the transaction rolls back
            return done.Error;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new DocumentSavedResponse(l.Document.Version);
    }

    /// <summary>The same for one version of the file.</summary>
    private Task<Result<DocumentSavedResponse>> ChangeVersionAsync(Guid id, int number, uint version,
        Func<DocumentFacts, DocumentVersionFacts, WorkItemViewer, bool> allowed, Func<DocumentVersion, Error> refusal,
        Func<Loaded, DocumentVersion, Task<Result>> change, CancellationToken ct) =>
        ChangeAsync(id, version, (_, _) => true, DocumentErrors.NotAllowed, async l =>
        {
            var x = await db.DocumentVersions.FirstOrDefaultAsync(v => v.DocumentId == id && v.Number == number, ct);
            if (x is null) return AttachmentErrors.NotFound;
            var facts = DocumentTexts.Facts(x, Me);
            if (!allowed(l.Facts, facts, Viewer)) return Refused(l.Facts, (f, v) => allowed(f, facts, v), refusal(x));
            return await change(l, x);
        }, ct);

    /// <summary>Locks the document, then loads it when the caller sees it.</summary>
    private async Task<Loaded?> LoadAsync(Guid id, CancellationToken ct)
    {
        await DocumentLocks.LockAsync(db, [id], ct);
        var d = await access.Visible(db.Documents, Viewer).Include(x => x.People).FirstOrDefaultAsync(x => x.Id == id, ct);
        return d is null ? null : await WithFactsAsync(d, ct);
    }

    private async Task<Loaded> WithFactsAsync(Document d, CancellationToken ct)
    {
        var record = d.Link is { } link ? await records.LoadAsync(link.Kind, link.RecordId, Viewer, ct) : null;
        return new Loaded(d, record, await DocumentTexts.FactsAsync(db, d, record, Viewer, ct));
    }

    /// <summary>
    /// The answer for a document the caller can't open, the same whether or not it exists (09 RC5): 404 with <c>documents.read</c>,
    /// 403 without it.
    /// </summary>
    private Error Hidden() => Viewer.Has(Permissions.Documents.Read) ? DocumentErrors.NotFound : DocumentErrors.NotAllowed;

    /// <summary>Someone who may do this, but not on a read-only document, is told that it is archived.</summary>
    private Error Refused(DocumentFacts f, Func<DocumentFacts, WorkItemViewer, bool> allowed, Error otherwise) =>
        !f.ReadOnly || !allowed(f with { IsArchived = false, RecordArchived = false }, Viewer) ? otherwise
        : f.IsArchived ? DocumentErrors.Archived : DocumentErrors.RecordArchived;

    // ── helpers ──

    /// <summary>LK1–LK3: the record someone chose, held until the document is saved. Success without a value when nothing was chosen.</summary>
    private async Task<Result<DocumentRecord?>> RecordAsync(string? kind, Guid? id, CancellationToken ct)
    {
        if (kind is null && id is null) return Result.Success<DocumentRecord?>(null);
        if (!DocumentLinkKinds.IsValid(kind) || id is not { } recordId) return DocumentErrors.LinkInvalid;
        await DocumentLocks.HoldRecordAsync(db, kind!, recordId, ct);
        var record = await records.LoadAsync(kind!, recordId, Viewer, ct);
        var ok = DocumentPolicy.CheckLink(false, record?.Seen == true, record?.Open == true);
        return ok.IsFailure ? ok.Error : Result.Success(record);
    }

    private Task<bool> CategoryIsActiveAsync(Guid categoryId, CancellationToken ct) =>
        db.LookupItems.AnyAsync(l => l.Id == categoryId && l.ListKey == LookupLists.DocumentCategories && l.IsActive, ct);

    private void Activity(Document d, string kind, object data) =>
        db.DocumentActivities.Add(DocumentActivity.Create(d.Id, kind, Me, DocumentTexts.Data(data), Now));

    /// <summary>
    /// "Document added" on the record's page. Left out when people who read that page can't open the document: named people only, and a
    /// restricted document on an internal record. The page asks again who can open it when it is read, by the id in the data
    /// (<see cref="DocumentRecordHooks.HiddenRowsAsync"/>).
    /// </summary>
    private void RecordActivity(Document d, DocumentRecord record)
    {
        if (d.Audience == DocumentAudiences.Named || (d.Confidentiality == Confidentiality.Restricted && record.Level == Confidentiality.Internal)) return;
        var data = DocumentTexts.Data(new { reference = d.Reference, documentId = d.Id });
        switch (record.Kind)
        {
            case DocumentLinkKinds.WorkItem:
                db.WorkItemActivities.Add(WorkItemActivity.Create(record.Id, WorkItemActivityKinds.DocumentAdded, Me, data, Now));
                break;
            case DocumentLinkKinds.Task:
                db.TaskActivities.Add(TaskActivity.Create(record.Id, TaskActivityKinds.DocumentAdded, Me, data, Now));
                break;
            case DocumentLinkKinds.Report:
                db.ReportActivities.Add(ReportActivity.Create(record.Id, ReportActivityKinds.DocumentAdded, Me, data, Now));
                break;
            default:
                db.LetterActivities.Add(LetterActivity.Create(record.Id, CorrespondenceActivityKinds.DocumentAdded, Me, data, Now));
                break;
        }
    }

    /// <summary>Nobody is told about their own action. "You were given access" carries the reference only (09 RR6).</summary>
    private void Notify(Document d, string level, string type, IReadOnlyCollection<Guid> userIds, params (string Key, string Value)[] extra)
    {
        var to = userIds.Where(u => u != Me).Distinct().ToList();
        if (to.Count == 0) return;
        var parameters = type == NotificationTypes.DocumentPersonAdded ? DocumentTexts.AccessParams(d, level) : DocumentTexts.Params(d, level, extra);
        publisher.Publish(new NotificationRequest(type, RecipientSpec.Users(to), Me, DocumentTexts.Subject(d), parameters));
    }

    private Task LogAsync(AuditAction action, Document d, string text, object values, CancellationToken ct) =>
        audit.LogAsync(action, AuditOutcome.Success, DocumentTexts.EntityName, d.Id.ToString(), text, newValues: values, ct: ct);

    private static string Number(int number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
