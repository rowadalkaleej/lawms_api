using Application.Abstractions.Files;
using Application.DTOs.Documents;
using Application.DTOs.WorkItems;
using Domain.Errors;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Documents;

/// <summary>
/// Files of documents (03-design §2, §5): create with version 1, copy an attachment, add a version, withdraw one, download. A file is
/// checked in quarantine first and moved into the store as the last step before the rows are saved; anything that fails after that
/// deletes it again, and the rollback gives the numbers back. Only a commit that fails leaves the file: PostgreSQL may have saved the row
/// before the answer was lost, and the orphan cleanup removes the file when it didn't.
/// </summary>
internal sealed partial class DocumentService
{
    // ── the file on its way in ──

    public async Task<Result<DocumentUpload>> StartUploadAsync(CancellationToken ct = default)
    {
        if (!Viewer.Has(Permissions.Documents.Create)) return DocumentErrors.NotAllowed;
        // The person who adds a document is always one of its people, and someone who was denied documents can't be (09 RR4).
        if (!(await access.WhoCanBeNamedAsync([Me], ct)).Contains(Me)) return DocumentErrors.NotAllowed;
        return await NewUploadAsync(null, ct);
    }

    public async Task<Result<DocumentUpload>> StartVersionUploadAsync(Guid id, CancellationToken ct = default)
    {
        var d = await access.Visible(db.Documents.AsNoTracking(), Viewer).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return Hidden();
        var l = await WithFactsAsync(d, ct);
        return DocumentPolicy.CanAddVersion(l.Facts, Viewer) ? await NewUploadAsync(id, ct)
            : Refused(l.Facts, DocumentPolicy.CanAddVersion, DocumentErrors.NotAllowed);
    }

    private async Task<Result<DocumentUpload>> NewUploadAsync(Guid? documentId, CancellationToken ct)
    {
        var settings = await settingsStore.GetAsync(ct);
        return settings.AttachmentsEnabled ? new DocumentUpload { DocumentId = documentId, Rules = DocumentFiles.Rules(settings) } : AttachmentErrors.Disabled;
    }

    public async Task AddFileAsync(DocumentUpload upload, string fileName, Stream content, CancellationToken ct = default)
    {
        if (++upload.Seen > DocumentLimits.FilesPerUpload) return;
        var result = await pipeline.ValidateAsync(content, fileName, upload.Rules, ct);
        if (result.IsSuccess)
        {
            upload.File = result.Value;
            return;
        }
        upload.Refused = result.Error;
        if (result.Error.Code == AttachmentErrors.Infected.Code)   // the file name stays out: it is often the title
            await audit.LogAsync(AuditAction.AttachmentRejectedInfected, AuditOutcome.Failure, DocumentTexts.EntityName, upload.DocumentId?.ToString(),
                "A file was refused by the virus scanner.", newValues: new { Signature = result.Error.Metadata?.GetValueOrDefault("signature") },
                failureReason: "infected", ct: ct);
    }

    public void Abandon(DocumentUpload upload)
    {
        if (upload.File is { } file) files.DeleteTemp(file.TempPath);
        upload.File = null;
    }

    private Result<ValidatedFile> Checked(DocumentUpload upload) =>
        upload.Seen != DocumentLimits.FilesPerUpload ? DocumentErrors.FileRequired
        : upload.Refused is { } refused ? refused
        : upload.File is not { } file ? DocumentErrors.FileRequired
        : !files.HasRoomFor(file.Size) ? AttachmentErrors.StorageFull
        : file;

    // ── create ──

    public async Task<Result<CreateDocumentResponse>> CreateAsync(DocumentUpload upload, CreateDocumentRequest r, CancellationToken ct = default)
    {
        if (!Viewer.Has(Permissions.Documents.Create)) return DocumentErrors.NotAllowed;
        var file = Checked(upload);
        if (file.IsFailure) return file.Error;
        if (!await CategoryIsActiveAsync(r.CategoryId, ct)) return DocumentErrors.CategoryInvalid;
        var year = (await calendar.TodayAsync(ct)).Year;

        string? key = null;
        var committing = false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var chosen = await RecordAsync(r.LinkKind, r.LinkId, ct);
            if (chosen.IsFailure) return chosen.Error;
            var record = chosen.Value;
            var people = (r.People ?? []).Append(Me).Distinct().ToList();
            var audience = DocumentPolicy.ResolveAudience(r.Confidentiality, r.Audience, record?.Level, record?.Link.RecordHasPeople == true,
                people.Count > 1, r.OnlyMe);
            if (audience.IsFailure) return audience.Error;
            if (people.Count > DocumentLimits.MaxPeople || (await access.WhoCanBeNamedAsync(people, ct)).Count != people.Count)
                return DocumentErrors.PersonNotAllowed;

            var number = await references.NextAsync(year, ct);
            var d = Document.Create(year, number, new DocumentDraft(r.Title!, r.CategoryId, r.Description, r.Confidentiality!, audience.Value,
                record?.Link, people), Me, Now);
            db.Documents.Add(d);
            var level = DocumentTexts.Level(d, record);
            Activity(d, DocumentActivityKinds.Added, new { number = 1 });
            var version = Store(d, file.Value, 1, r.Note, out key);
            if (record is not null) RecordActivity(d, record);
            Notify(d, level, NotificationTypes.DocumentPersonAdded, people);
            await LogAsync(AuditAction.DocumentAdded, d, $"Added document {d.Reference}.", new
            {
                d.Reference, Record = record?.Reference, Confidentiality = level, d.Audience, People = people, version.Kind, version.SizeBytes, version.Sha256,
            }, ct);
            await LogDefaultApprovalAsync(d, version, ct);
            committing = true;
            await tx.CommitAsync(CancellationToken.None);   // giving up the request here would leave the answer open
            upload.File = null;
            return new CreateDocumentResponse(d.Id, d.Reference, d.Version);
        }
        catch
        {
            if (key is not null && !committing) files.Delete(key);
            throw;
        }
    }

    /// <summary>
    /// S6: copies an attachment under a new key, because a removed attachment is deleted after 30 days. The document always goes to the
    /// attachment's own record, so the file can't leave a restricted record.
    /// </summary>
    public async Task<Result<CreateDocumentResponse>> CreateFromAttachmentAsync(CreateDocumentFromAttachmentRequest r, CancellationToken ct = default)
    {
        var started = await StartUploadAsync(ct);
        if (started.IsFailure) return started.Error;
        var id = r.AttachmentId;
        var source = r.AttachmentKind switch
        {
            DocumentLinkKinds.WorkItem => await db.WorkItemAttachments.Where(a => a.Id == id).Select(a => new { RecordId = a.WorkItemId, a.ScanStatus }).FirstOrDefaultAsync(ct),
            DocumentLinkKinds.Task => await db.TaskAttachments.Where(a => a.Id == id).Select(a => new { RecordId = a.TaskId, a.ScanStatus }).FirstOrDefaultAsync(ct),
            DocumentLinkKinds.Report => await db.ReportAttachments.Where(a => a.Id == id).Select(a => new { RecordId = a.ReportId, a.ScanStatus }).FirstOrDefaultAsync(ct),
            _ => await db.LetterAttachments.Where(a => a.Id == id).Select(a => new { RecordId = a.LetterId, a.ScanStatus }).FirstOrDefaultAsync(ct),
        };
        if (source is null || (await records.LoadAsync(r.AttachmentKind!, source.RecordId, Viewer, ct))?.Seen != true) return AttachmentErrors.NotFound;
        if ((r.LinkKind ?? r.AttachmentKind) != r.AttachmentKind || (r.LinkId ?? source.RecordId) != source.RecordId) return DocumentErrors.LinkInvalid;

        // The module's own read checks that the file is still there and records the opening on a restricted record.
        var content = r.AttachmentKind switch
        {
            DocumentLinkKinds.WorkItem => await itemFiles.ContentAsync(source.RecordId, id, false, ct),
            DocumentLinkKinds.Task => await taskFiles.ContentAsync(source.RecordId, id, false, ct),
            DocumentLinkKinds.Report => await reportFiles.ContentAsync(source.RecordId, id, false, ct),
            _ => await letterFiles.ContentAsync(source.RecordId, id, false, ct),
        };
        if (content.IsFailure) return content.Error;
        if (source.ScanStatus == WorkItemAttachment.ScanPending) return AttachmentErrors.ScanPending;   // also for its uploader

        var upload = started.Value;
        try
        {
            await using (var stream = File.OpenRead(content.Value.PhysicalPath))
                await AddFileAsync(upload, content.Value.FileName, stream, ct);
            return await CreateAsync(upload, r.ToData() with { LinkKind = r.AttachmentKind, LinkId = source.RecordId }, ct);
        }
        catch (FileNotFoundException)
        {
            return AttachmentErrors.NotFound;   // purged a moment ago
        }
        finally
        {
            Abandon(upload);
        }
    }

    // ── a new version ──

    public async Task<Result<AddDocumentVersionResponse>> AddVersionAsync(DocumentUpload upload, int basedOn, string? note, CancellationToken ct = default)
    {
        var id = upload.DocumentId ?? throw new InvalidOperationException("The upload was not started for a document.");
        var file = Checked(upload);
        if (file.IsFailure) return file.Error;

        string? key = null;
        var committing = false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var l = await LoadAsync(id, ct);   // the lock: a second upload waits here and then sees the first one's version
            if (l is null) return Hidden();
            if (!DocumentPolicy.CanAddVersion(l.Facts, Viewer)) return Refused(l.Facts, DocumentPolicy.CanAddVersion, DocumentErrors.NotAllowed);
            var d = l.Document;
            // LH7: a later scan could find this file infected and delete it. Asked under the lock, so a hold placed during the upload counts.
            if (d.IsOnHold && file.Value.ScanStatus == WorkItemAttachment.ScanPending) return DocumentErrors.ScanPending;
            var current = await db.DocumentVersions.Where(v => v.DocumentId == id && v.Number == d.CurrentVersion).Select(v => v.Sha256).FirstOrDefaultAsync(ct);
            var number = d.TakeNextVersion(basedOn, file.Value.Sha256, current, basedOn == d.LastVersion ? null : await LastAddedByAsync(d, ct), Now);
            if (number.IsFailure)
            {
                db.ChangeTracker.Clear();
                return number.Error;
            }

            Activity(d, DocumentActivityKinds.VersionAdded, new { number = number.Value });
            var version = Store(d, file.Value, number.Value, note, out key);
            Notify(d, l.Level, NotificationTypes.DocumentVersionAdded, [d.CreatedById], ("number", Number(number.Value)));
            await LogAsync(AuditAction.DocumentVersionAdded, d, $"Added version {number.Value} to document {d.Reference}.",
                new { d.Reference, Number = number.Value, version.Kind, version.SizeBytes, version.Sha256 }, ct);
            await LogDefaultApprovalAsync(d, version, ct);
            committing = true;
            await tx.CommitAsync(CancellationToken.None);   // giving up the request here would leave the answer open
            upload.File = null;
            return new AddDocumentVersionResponse(number.Value, d.Version);
        }
        catch
        {
            if (key is not null && !committing) files.Delete(key);
            throw;
        }
    }

    /// <summary>Who added the newest version, in the caller's language (DR5).</summary>
    private async Task<string?> LastAddedByAsync(Document d, CancellationToken ct)
    {
        var arabic = await db.Users.Where(u => u.Id == Me).Select(u => u.PreferredLanguage == Languages.Arabic).FirstOrDefaultAsync(ct);
        return await db.DocumentVersions.Where(v => v.DocumentId == d.Id && v.Number == d.LastVersion)
            .Join(db.Users, v => v.UploadedById, u => u.Id, (_, u) => arabic ? u.FirstNameAr + " " + u.LastNameAr : u.FirstNameEn + " " + u.LastNameEn)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>Moves the file into the store under a new key and adds the version row. From here on a failure must delete the key.</summary>
    private DocumentVersion Store(Document d, ValidatedFile file, int number, string? note, out string key)
    {
        var id = Guid.CreateVersion7();
        key = files.Commit(file.TempPath, id, Now);
        var version = DocumentVersion.Create(id, d.Id, number, file.Name, file.Extension, file.Kind, file.ContentType, file.Size, file.Sha256, key, note,
            file.ScanStatus, file.ScanEngine, Me, Viewer.FullAccess, Now);
        db.DocumentVersions.Add(version);
        if (version.ApprovedByDefault) Activity(d, DocumentActivityKinds.Approved, new { number, byDefault = true });
        return version;
    }

    /// <summary>DR9: the department manager's upload is approved in the same step, and the log says so.</summary>
    private Task LogDefaultApprovalAsync(Document d, DocumentVersion version, CancellationToken ct) => !version.ApprovedByDefault ? Task.CompletedTask
        : LogAsync(AuditAction.DocumentVersionApproved, d, $"Approved version {version.Number} of document {d.Reference} by default.",
            new { d.Reference, version.Number, version.Sha256, ByDefault = true }, ct);

    // ── withdraw ──

    public Task<Result<DocumentSavedResponse>> WithdrawAsync(Guid id, int number, DocumentReasonRequest r, CancellationToken ct = default) =>
        ChangeVersionAsync(id, number, r.Version, DocumentTexts.CanWithdraw,
            x => x.IsWithdrawn ? DocumentErrors.VersionWithdrawn : x.IsApproved ? DocumentErrors.VersionApproved : DocumentErrors.NotAllowed,
            async (l, x) =>
            {
                var done = x.Withdraw(r.Reason ?? "", Me, Now);
                if (done.IsFailure) return done;
                var d = l.Document;
                d.PickCurrentVersion(await db.DocumentVersions.Where(v => v.DocumentId == id).ToListAsync(ct));
                Activity(d, DocumentActivityKinds.VersionWithdrawn, new { number, reason = x.WithdrawReason });
                await LogAsync(AuditAction.DocumentVersionWithdrawn, d, $"Withdrew version {number} of document {d.Reference}.",
                    new { d.Reference, Number = number, x.Sha256, d.CurrentVersion, Reason = x.WithdrawReason }, ct);
                return Result.Success();
            }, ct);

    // ── download ──

    public async Task<Result<AttachmentContent>> ContentAsync(Guid id, int number, bool inline, CancellationToken ct = default)
    {
        var d = await access.Visible(db.Documents.AsNoTracking(), Viewer).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return Hidden();
        var l = await WithFactsAsync(d, ct);
        var v = await db.DocumentVersions.AsNoTracking().FirstOrDefaultAsync(x => x.DocumentId == id && x.Number == number, ct);
        if (v is null || v.PurgedAtUtc is not null) return AttachmentErrors.NotFound;
        var facts = DocumentTexts.Facts(v, Me);
        if (!DocumentPolicy.CanDownload(l.Facts, facts, Viewer))
            return v.IsWithdrawn && !Viewer.Has(Permissions.Documents.Manage) ? DocumentErrors.VersionWithdrawn : AttachmentErrors.ScanPending;
        var path = files.PathOf(v.StorageKey);
        if (path is null)
        {
            logger.LogError("Version {Number} of document {DocumentId} has no file", number, id);
            return AttachmentErrors.NotFound;
        }
        if (l.Level != Confidentiality.Internal)   // DR17: every time
        {
            var fullAccess = await DocumentTexts.OpensWithFullAccessAsync(db, access, d.Id, Viewer, ct);
            await audit.LogAsync(AuditAction.DocumentFileOpened, AuditOutcome.Success, DocumentTexts.EntityName, d.Id.ToString(),
                $"Opened version {number} of document {d.Reference}{(fullAccess ? " with full access" : "")}.",
                newValues: new { d.Reference, Number = number, v.Sha256, v.SizeBytes, FullAccess = fullAccess }, ct: ct);
        }
        return new AttachmentContent(path, v.ContentType, DocumentTexts.DownloadName(d.Reference, v), v.Sha256, l.Level == Confidentiality.Internal,
            inline && DocumentPolicy.CanPreview(l.Facts, facts, Viewer));
    }
}

/// <summary>What a document file may be: the kinds and size of the work item settings (03-design §5, A9).</summary>
internal static class DocumentFiles
{
    public static FileRules Rules(WorkItemSettings s) => new(
        AttachmentKinds.All.Select(k => k.Key).Except(s.AttachmentDisabledKinds).ToHashSet(),
        (long)Math.Min(s.AttachmentMaxFileMb, WorkItemLimits.MaxFileMbCeiling) * 1024 * 1024);
}
