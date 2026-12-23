using Application.Abstractions.Authentication;
using Application.Abstractions.Files;
using Application.DTOs.Admin;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Files;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Correspondence;

/// <summary>
/// Files on letters (03-design §9): the work item pipeline and settings for kinds and file size; at most
/// <see cref="CorrespondenceLimits.MaxAttachments"/> active files and 250 MB per letter. Every change takes the letter's row lock, the
/// same one submit takes, so nothing changes once the approver has the letter. Visibility is the letter's.
/// </summary>
internal sealed class CorrespondenceAttachmentService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess itemAccess,
    ICorrespondenceAccess access,
    IFileValidationPipeline pipeline,
    IAttachmentFileStore files,
    WorkItemSettingsStore settingsStore,
    IAuditService audit,
    TimeProvider time,
    ILogger<CorrespondenceAttachmentService> logger) : ICorrespondenceAttachmentService
{
    private const long QuotaBytes = 250L * 1024 * 1024;

    private Guid Me => currentUser.UserId;
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private WorkItemViewer Viewer => itemAccess.CurrentViewer;

    private sealed record Ctx(Letter Letter, CorrespondenceFacts Facts, WorkItemSettings Settings);

    // ── read ──

    public async Task<Result<AttachmentList>> ListAsync(Guid letterId, bool includeRemoved, CancellationToken ct = default)
    {
        var c = await LoadAsync(letterId, ct);
        if (c is null) return CorrespondenceErrors.NotFound;
        var manager = CorrespondencePolicy.CanManageFiles(c.Facts, Viewer) || CorrespondencePolicy.ActsAsResponsible(c.Facts, Viewer);
        var q = db.LetterAttachments.AsNoTracking().Where(a => a.LetterId == letterId && a.PurgedAtUtc == null);
        if (!(includeRemoved && manager)) q = q.Where(a => a.RemovedAtUtc == null);
        var rows = await q.OrderByDescending(a => a.UploadedAtUtc).ToListAsync(ct);
        var refs = await RefsAsync(rows, ct);
        var active = rows.Where(r => !r.IsRemoved).ToList();
        return new AttachmentList([.. rows.Select(r => ToItem(r, c, refs))], Limits(c, active.Sum(a => a.SizeBytes), active.Count),
            c.Settings.AttachmentsEnabled && CorrespondencePolicy.CanAttach(c.Facts, Viewer));
    }

    public async Task<Result<AttachmentContent>> ContentAsync(Guid letterId, Guid attachmentId, bool inline, CancellationToken ct = default)
    {
        var c = await LoadAsync(letterId, ct);
        if (c is null) return CorrespondenceErrors.NotFound;
        var a = await db.LetterAttachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attachmentId && x.LetterId == letterId, ct);
        if (a is null || a.IsRemoved || a.PurgedAtUtc is not null) return AttachmentErrors.NotFound;
        if (a.ScanStatus == WorkItemAttachment.ScanPending && a.UploadedById != Me) return AttachmentErrors.ScanPending;
        if (inline && !(a.Kind is AttachmentKinds.Pdf or AttachmentKinds.Image)) inline = false;
        var path = files.PathOf(a.StorageKey);
        if (path is null)
        {
            logger.LogError("Attachment {AttachmentId} of letter {LetterId} has no file", a.Id, letterId);
            return AttachmentErrors.NotFound;
        }
        await AuditDownloadAsync(c, a, ct);
        return new AttachmentContent(path, a.ContentType, a.OriginalName, a.Sha256, false, inline);
    }

    private async Task AuditDownloadAsync(Ctx c, LetterAttachment a, CancellationToken ct)
    {
        var id = a.Id.ToString();
        // FA4: the manager opened a file of a record they are not assigned to.
        var fullAccess = Viewer.FullAccess && !await access.Visible(db.Letters.AsNoTracking(), Viewer.AsAssigned()).AnyAsync(x => x.Id == c.Letter.Id, ct);
        await audit.LogAsync(AuditAction.WorkItemAttachmentDownloaded, AuditOutcome.Success, CorrespondenceTexts.AttachmentEntityName, id,
            $"Opened a file of letter {c.Letter.Reference}{(fullAccess ? " with full access" : "")}.",
            newValues: new { c.Letter.Reference, a.Sha256, a.SizeBytes, FullAccess = fullAccess }, ct: ct);
    }

    // ── upload ──

    public async Task<Result<UploadSession>> StartUploadAsync(Guid letterId, CancellationToken ct = default)
    {
        var c = await LoadAsync(letterId, ct);
        if (c is null) return CorrespondenceErrors.NotFound;
        if (!c.Settings.AttachmentsEnabled) return AttachmentErrors.Disabled;
        if (c.Facts.IsArchived || c.Facts.ItemArchived) return CorrespondenceErrors.Archived;
        if (!CorrespondencePolicy.CanAttach(c.Facts, Viewer)) return CorrespondencePolicy.ActsAsResponsible(c.Facts, Viewer) ? CorrespondenceErrors.InvalidState : CorrespondenceErrors.NotAllowed;
        var kinds = AttachmentKinds.All.Select(k => k.Key).Except(c.Settings.AttachmentDisabledKinds).ToHashSet();
        return new UploadSession
        {
            LetterId = letterId,
            WorkItemId = c.Letter.WorkItemId ?? Guid.Empty,
            Rules = new FileRules(kinds, MaxFileBytes(c.Settings)),
            MaxFiles = Math.Min(c.Settings.AttachmentMaxFilesPerUpload, WorkItemLimits.MaxFilesPerUploadCeiling),
        };
    }

    public async Task AddFileAsync(UploadSession session, string fileName, Stream content, CancellationToken ct = default)
    {
        var index = session.Seen++;
        var display = string.IsNullOrWhiteSpace(fileName) ? "(no name)" : fileName.Length > 200 ? fileName[..200] : fileName;
        if (index >= session.MaxFiles)
        {
            session.Rejected.Add(Reject(display, AttachmentErrors.TooManyFiles));
            return;
        }
        var result = await pipeline.ValidateAsync(content, fileName, session.Rules, ct);
        if (result.IsSuccess)
        {
            session.Valid.Add((index, result.Value));
            return;
        }
        if (result.Error.Code == AttachmentErrors.Infected.Code)
            session.Infected.Add((display, result.Error.Metadata?.GetValueOrDefault("signature") as string));
        session.Rejected.Add(Reject(display, result.Error));
    }

    public async Task<Result<UploadResult>> FinishUploadAsync(UploadSession session, IReadOnlyList<string?> descriptions, CancellationToken ct = default)
    {
        foreach (var (name, signature) in session.Infected)
            await audit.LogAsync(AuditAction.AttachmentRejectedInfected, AuditOutcome.Failure, CorrespondenceTexts.EntityName, session.LetterId.ToString(),
                "A file was refused by the virus scanner.", newValues: new { FileName = name, Signature = signature }, failureReason: "infected", ct: ct);
        if (session.Seen == 0) return AttachmentErrors.NoFiles;
        if (session.Valid.Count == 0) return new UploadResult([], session.Rejected);
        foreach (var (index, _) in session.Valid)
            if (index < descriptions.Count && descriptions[index] is { Length: > WorkItemLimits.AttachmentDescriptionMax })
            {
                Abandon(session);
                return AttachmentErrors.InvalidDescription;
            }

        var moved = new List<string>();
        var accepted = new List<LetterAttachment>();
        Ctx? c;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await LetterLocks.LockAsync(db, [session.LetterId], ct);
            c = await LoadAsync(session.LetterId, ct);
            if (c is null) { Abandon(session); return CorrespondenceErrors.NotFound; }
            if (!CorrespondencePolicy.CanAttach(c.Facts, Viewer)) { Abandon(session); return CorrespondenceErrors.InvalidState; }

            var current = await db.LetterAttachments.Where(a => a.LetterId == c.Letter.Id && a.RemovedAtUtc == null)
                .Select(a => new { a.Sha256, a.OriginalName, a.SizeBytes }).ToListAsync(ct);
            var hashes = current.ToDictionary(x => x.Sha256, x => x.OriginalName);
            var used = current.Sum(x => x.SizeBytes);
            var count = current.Count;
            foreach (var (index, file) in session.Valid.OrderBy(v => v.Index))
            {
                Error? refuse = null;
                if (hashes.TryGetValue(file.Sha256, out var existing))
                    refuse = new Error(AttachmentErrors.Duplicate.Code, $"This file is already attached as \"{existing}\".", AttachmentErrors.Duplicate.Status);
                else if (count >= CorrespondenceLimits.MaxAttachments)
                    refuse = Error.Conflict("Attachment.LetterFileLimit", "This letter has the most files allowed.");
                else if (used + file.Size > QuotaBytes)
                    refuse = Error.Conflict("Attachment.LetterQuotaExceeded", "This letter has no space left for this file.");
                else if (!files.HasRoomFor(file.Size))
                    refuse = AttachmentErrors.StorageFull;
                if (refuse is not null)
                {
                    files.DeleteTemp(file.TempPath);
                    session.Rejected.Add(Reject(file.Name, refuse));
                    continue;
                }
                var id = Guid.CreateVersion7();
                var key = files.Commit(file.TempPath, id, Now);
                moved.Add(key);
                var row = LetterAttachment.Create(id, c.Letter.Id, file.Name, file.Extension, file.Kind, file.ContentType, file.Size, file.Sha256,
                    key, index < descriptions.Count ? descriptions[index] : null, file.ScanStatus, file.ScanEngine, Me, Now);
                db.LetterAttachments.Add(row);
                accepted.Add(row);
                hashes[file.Sha256] = file.Name;
                used += file.Size;
                count++;
            }
            session.Valid.Clear();

            if (accepted.Count > 0)
            {
                db.LetterActivities.Add(LetterActivity.Create(c.Letter.Id, CorrespondenceActivityKinds.AttachmentAdded, Me,
                    CorrespondenceTexts.Data(new { files = accepted.Select(a => new { id = a.Id, name = a.OriginalName }) }), Now));
                await audit.LogAsync(AuditAction.CorrespondenceAttachmentAdded, AuditOutcome.Success, CorrespondenceTexts.EntityName, c.Letter.Id.ToString(),
                    $"Added {accepted.Count} file(s) to letter {c.Letter.Reference}.",
                    newValues: new { c.Letter.Reference, Files = accepted.Select(a => new { a.Id, a.Kind, a.SizeBytes, a.Sha256 }) }, ct: ct);
            }
            await tx.CommitAsync(ct);
        }
        catch
        {
            foreach (var key in moved) files.Delete(key);
            Abandon(session);
            throw;
        }
        var refs = await People.RefsAsync(db, [Me], ct);
        return new UploadResult([.. accepted.Select(a => ToItem(a, c!, refs))], session.Rejected);
    }

    public void Abandon(UploadSession session)
    {
        foreach (var (_, file) in session.Valid)
            files.DeleteTemp(file.TempPath);
        session.Valid.Clear();
    }

    // ── manage ──

    public async Task<Result<AttachmentItem>> RenameAsync(Guid letterId, Guid attachmentId, RenameAttachmentRequest request, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (c, a, error) = await LoadForChangeAsync(letterId, attachmentId, ct);
        if (a is null) return error!;
        if (a.IsRemoved) return AttachmentErrors.NotFound;
        if (request.Description is { Length: > WorkItemLimits.AttachmentDescriptionMax }) return AttachmentErrors.InvalidDescription;
        string? newName = null;
        if (request.Name is not null)
        {
            var renamed = FileNameRules.Rename(request.Name, a.Extension);
            if (renamed.IsFailure) return renamed.Error;
            newName = renamed.Value == a.OriginalName ? null : renamed.Value;
        }
        var oldName = a.OriginalName;
        a.Rename(newName, request.Description, request.Description is not null);
        db.LetterActivities.Add(LetterActivity.Create(c!.Letter.Id, CorrespondenceActivityKinds.AttachmentRenamed, Me,
            CorrespondenceTexts.Data(new { id = a.Id, name = a.OriginalName, from = oldName }), Now));
        await audit.LogAsync(AuditAction.CorrespondenceAttachmentRenamed, AuditOutcome.Success, CorrespondenceTexts.AttachmentEntityName, a.Id.ToString(),
            $"Changed the name or description of a file on letter {c.Letter.Reference}.", newValues: new { c.Letter.Reference, a.Sha256 }, ct: ct);
        await tx.CommitAsync(ct);
        return ToItem(a, c!, await RefsAsync([a], ct));
    }

    public async Task<Result> RemoveAsync(Guid letterId, Guid attachmentId, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length is < CorrespondenceLimits.ReasonMin or > CorrespondenceLimits.ReasonMax)
            return CorrespondenceErrors.ReasonRequired;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (c, a, error) = await LoadForChangeAsync(letterId, attachmentId, ct);
        if (a is null) return error!;
        if (a.IsRemoved) return AttachmentErrors.NotFound;
        a.Remove(Me, reason, Now);
        db.LetterActivities.Add(LetterActivity.Create(c!.Letter.Id, CorrespondenceActivityKinds.AttachmentRemoved, Me,
            CorrespondenceTexts.Data(new { id = a.Id, name = a.OriginalName, reason = a.RemovalReason }), Now));
        await audit.LogAsync(AuditAction.CorrespondenceAttachmentRemoved, AuditOutcome.Success, CorrespondenceTexts.AttachmentEntityName, a.Id.ToString(),
            $"Removed a file from letter {c.Letter.Reference}.", newValues: new { c.Letter.Reference, a.Sha256, Reason = a.RemovalReason }, ct: ct);
        await tx.CommitAsync(ct);
        return Result.Success();
    }

    public async Task<Result<AttachmentItem>> RestoreAsync(Guid letterId, Guid attachmentId, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (c, a, error) = await LoadForChangeAsync(letterId, attachmentId, ct);
        if (a is null) return error!;
        if (!a.IsRemoved) return AttachmentErrors.NotFound;
        if (a.PurgedAtUtc is not null || a.RemovedAtUtc!.Value.AddDays(c!.Settings.AttachmentKeepRemovedDays) < Now || files.PathOf(a.StorageKey) is null)
            return AttachmentErrors.RestoreExpired;
        var active = await db.LetterAttachments.Where(x => x.LetterId == letterId && x.RemovedAtUtc == null).Select(x => new { x.Sha256, x.SizeBytes }).ToListAsync(ct);
        if (active.Any(x => x.Sha256 == a.Sha256)) return AttachmentErrors.Duplicate;
        if (active.Count >= CorrespondenceLimits.MaxAttachments) return Error.Conflict("Attachment.LetterFileLimit", "This letter has the most files allowed.");
        if (active.Sum(x => x.SizeBytes) + a.SizeBytes > QuotaBytes)
            return Error.Conflict("Attachment.LetterQuotaExceeded", "This letter has no space left for this file.");
        a.Restore();
        db.LetterActivities.Add(LetterActivity.Create(c.Letter.Id, CorrespondenceActivityKinds.AttachmentRestored, Me,
            CorrespondenceTexts.Data(new { id = a.Id, name = a.OriginalName }), Now));
        await audit.LogAsync(AuditAction.CorrespondenceAttachmentRestored, AuditOutcome.Success, CorrespondenceTexts.AttachmentEntityName, a.Id.ToString(),
            $"Restored a file on letter {c.Letter.Reference}.", newValues: new { c.Letter.Reference, a.Sha256 }, ct: ct);
        await tx.CommitAsync(ct);
        return ToItem(a, c, await RefsAsync([a], ct));
    }

    // ── helpers ──

    private async Task<Ctx?> LoadAsync(Guid letterId, CancellationToken ct)
    {
        var letter = await access.Visible(db.Letters.AsNoTracking(), Viewer).FirstOrDefaultAsync(l => l.Id == letterId, ct);
        if (letter is null) return null;
        var item = letter.WorkItemId is { } wi
            ? await db.WorkItems.AsNoTracking().Where(w => w.Id == wi).Select(w => new { w.ArchivedAtUtc }).FirstOrDefaultAsync(ct)
            : null;
        return new Ctx(letter, CorrespondenceTexts.Facts(letter, Me, item?.ArchivedAtUtc != null), await settingsStore.GetAsync(ct));
    }

    /// <summary>Rename, remove and restore: inside a transaction, after the row lock, so a submit in between is seen.</summary>
    private async Task<(Ctx? Ctx, LetterAttachment? Attachment, Error? Error)> LoadForChangeAsync(Guid letterId, Guid attachmentId, CancellationToken ct)
    {
        await LetterLocks.LockAsync(db, [letterId], ct);
        var c = await LoadAsync(letterId, ct);
        if (c is null) return (null, null, CorrespondenceErrors.NotFound);
        if (c.Facts.IsArchived || c.Facts.ItemArchived) return (null, null, CorrespondenceErrors.Archived);
        if (!CorrespondencePolicy.CanManageFiles(c.Facts, Viewer))
            return (null, null, CorrespondencePolicy.ActsAsResponsible(c.Facts, Viewer) ? CorrespondenceErrors.InvalidState : CorrespondenceErrors.NotAllowed);
        var a = await db.LetterAttachments.FirstOrDefaultAsync(x => x.Id == attachmentId && x.LetterId == letterId && x.PurgedAtUtc == null, ct);
        return a is null ? (null, null, AttachmentErrors.NotFound) : (c, a, null);
    }

    private AttachmentItem ToItem(LetterAttachment a, Ctx c, IReadOnlyDictionary<Guid, UserReference> refs)
    {
        var manage = CorrespondencePolicy.CanManageFiles(c.Facts, Viewer);
        var downloadable = !a.IsRemoved && (a.ScanStatus != WorkItemAttachment.ScanPending || a.UploadedById == Me);
        return new AttachmentItem(a.Id, a.OriginalName, a.Kind, a.SizeBytes, a.Sha256, a.Description, a.ScanStatus,
            refs.GetValueOrDefault(a.UploadedById), a.UploadedAtUtc, downloadable,
            downloadable && a.Kind is AttachmentKinds.Pdf or AttachmentKinds.Image, manage && !a.IsRemoved, manage && !a.IsRemoved,
            a.IsRemoved && manage && a.RemovedAtUtc!.Value.AddDays(c.Settings.AttachmentKeepRemovedDays) > Now,
            a.RemovedAtUtc, a.RemovedById is { } r ? refs.GetValueOrDefault(r) : null, a.RemovalReason);
    }

    private Task<Dictionary<Guid, UserReference>> RefsAsync(IReadOnlyList<LetterAttachment> rows, CancellationToken ct) =>
        People.RefsAsync(db, rows.Select(r => r.UploadedById).Concat(rows.Where(r => r.RemovedById != null).Select(r => r.RemovedById!.Value)), ct);

    private static long MaxFileBytes(WorkItemSettings s) => (long)Math.Min(s.AttachmentMaxFileMb, WorkItemLimits.MaxFileMbCeiling) * 1024 * 1024;

    private static AttachmentLimits Limits(Ctx c, long used, int count) => new(
        c.Settings.AttachmentsEnabled,
        [.. AttachmentKinds.All.Where(k => !c.Settings.AttachmentDisabledKinds.Contains(k.Key)).SelectMany(k => k.Extensions)],
        MaxFileBytes(c.Settings), Math.Min(c.Settings.AttachmentMaxFilesPerUpload, WorkItemLimits.MaxFilesPerUploadCeiling), CorrespondenceLimits.MaxAttachments,
        QuotaBytes, used, count);

    private static UploadRejection Reject(string name, Error e) => new(name, e.Code, e.Description);
}
