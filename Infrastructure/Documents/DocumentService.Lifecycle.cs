using Application.Abstractions.Authentication;
using Application.DTOs.Documents;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;

namespace Infrastructure.Documents;

/// <summary>Legal hold (03-design §8), archive and delete (§9).</summary>
internal sealed partial class DocumentService
{
    // ── legal hold: also on an archived document or record (LH5, DR15) ──

    public Task<Result<DocumentSavedResponse>> PlaceHoldAsync(Guid id, DocumentReasonRequest r, CancellationToken ct = default) =>
        ChangeAsync(id, r.Version, (_, v) => DocumentPolicy.HoldsByReference(v), DocumentErrors.NotAllowed,
            l => HoldAsync(l.Document, l.Level, r.Reason, ct), ct);

    public Task<Result<DocumentSavedResponse>> ReleaseHoldAsync(Guid id, DocumentReasonRequest r, CancellationToken ct = default) =>
        ChangeAsync(id, r.Version, (_, v) => DocumentPolicy.HoldsByReference(v), DocumentErrors.NotAllowed,
            l => ReleaseAsync(l.Document, l.Level, r.Reason, ct), ct);

    /// <summary>LH9: a hold officer who can't open the document. The answer is the reference and the hold, nothing else.</summary>
    public async Task<Result<HoldByReferenceResponse>> HoldByReferenceAsync(HoldByReferenceRequest r, bool hold, CancellationToken ct = default)
    {
        if (!DocumentPolicy.HoldsByReference(Viewer)) return DocumentErrors.NotAllowed;
        if (!DocumentPolicy.IsReason(r.Reason)) return DocumentErrors.ReasonRequired;
        var reference = (r.Reference ?? "").Trim().ToUpperInvariant();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var id = await db.Documents.Where(d => d.Reference == reference).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct);
        if (id is not { } found) return DocumentErrors.NotFound;
        await DocumentLocks.LockAsync(db, [found], ct);
        var d = await db.Documents.FirstOrDefaultAsync(x => x.Id == found, ct);
        if (d is null) return DocumentErrors.NotFound;
        var record = d.Link is { } link ? await records.LoadAsync(link.Kind, link.RecordId, Viewer, ct) : null;
        var level = DocumentTexts.Level(d, record);
        var done = hold ? await HoldAsync(d, level, r.Reason, ct) : await ReleaseAsync(d, level, r.Reason, ct);
        if (done.IsFailure) return done.Error;
        await tx.CommitAsync(ct);
        return new HoldByReferenceResponse(d.Reference, d.IsOnHold);
    }

    private async Task<Result> HoldAsync(Document d, string level, string? reason, CancellationToken ct)
    {
        var pending = await db.DocumentVersions.AnyAsync(v => v.DocumentId == d.Id && v.ScanStatus == WorkItemAttachment.ScanPending && v.PurgedAtUtc == null, ct);
        var placed = d.PlaceHold(reason ?? "", pending, Me, Now);
        if (placed.IsFailure) return placed;
        Activity(d, DocumentActivityKinds.HoldPlaced, new { reason = d.LegalHoldReason });
        Notify(d, level, NotificationTypes.DocumentHoldPlaced, [d.CreatedById]);
        await LogAsync(AuditAction.DocumentHoldPlaced, d, $"Placed a legal hold on document {d.Reference}.", new { d.Reference, Reason = d.LegalHoldReason }, ct);
        return Result.Success();
    }

    private async Task<Result> ReleaseAsync(Document d, string level, string? reason, CancellationToken ct)
    {
        var before = new { d.LegalHoldAtUtc, d.LegalHoldById, d.LegalHoldReason };
        var released = d.ReleaseHold(reason ?? "");
        if (released.IsFailure) return released;
        var why = reason!.Trim();
        Activity(d, DocumentActivityKinds.HoldReleased, new { reason = why });
        Notify(d, level, NotificationTypes.DocumentHoldReleased, [d.CreatedById]);
        await audit.LogAsync(AuditAction.DocumentHoldReleased, AuditOutcome.Success, DocumentTexts.EntityName, d.Id.ToString(),
            $"Released the legal hold on document {d.Reference}.", oldValues: before, newValues: new { d.Reference, Reason = why }, ct: ct);
        return Result.Success();
    }

    // ── archive ──

    public Task<Result<DocumentSavedResponse>> ArchiveAsync(Guid id, DocumentReasonRequest r, CancellationToken ct = default) =>
        ChangeAsync(id, r.Version, DocumentPolicy.CanArchive, DocumentErrors.NotAllowed, async l =>
        {
            var d = l.Document;
            var done = d.Archive(r.Reason ?? "", Me, Now);
            if (done.IsFailure) return done;
            Activity(d, DocumentActivityKinds.Archived, new { reason = d.ArchiveReason });
            await sends.OnArchivedAsync(d, d.ArchiveReason!, ct);
            await LogAsync(AuditAction.DocumentArchived, d, $"Archived document {d.Reference}.", new { d.Reference, Reason = d.ArchiveReason }, ct);
            return Result.Success();
        }, ct);

    /// <summary>Also while its record is archived (OD14).</summary>
    public Task<Result<DocumentSavedResponse>> UnarchiveAsync(Guid id, DocumentReasonRequest r, CancellationToken ct = default) =>
        ChangeAsync(id, r.Version, (f, v) => DocumentPolicy.CanUnarchive(f with { IsArchived = true }, v), DocumentErrors.NotAllowed, async l =>
        {
            var d = l.Document;
            var done = d.Unarchive(r.Reason ?? "");
            if (done.IsFailure) return done;
            var reason = r.Reason!.Trim();
            Activity(d, DocumentActivityKinds.Unarchived, new { reason });
            await LogAsync(AuditAction.DocumentUnarchived, d, $"Restored document {d.Reference} from the archive.", new { d.Reference, Reason = reason }, ct);
            return Result.Success();
        }, ct);

    // ── delete (DR11, DR12) ──

    public async Task<Result<DocumentDeletePreview>> DeletePreviewAsync(Guid id, CancellationToken ct = default)
    {
        var d = await access.Visible(db.Documents.AsNoTracking(), Viewer).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return Hidden();
        if (!Viewer.Has(Permissions.Documents.Delete)) return DocumentErrors.NotAllowed;
        if (d.ArchivedAtUtc is not { } archived) return DocumentErrors.NotArchived;
        var sizes = await db.DocumentVersions.Where(v => v.DocumentId == id).Select(v => v.SizeBytes).ToListAsync(ct);
        var by = d.LegalHoldById is { } officer ? (await People.RefsAsync(db, [officer], ct)).GetValueOrDefault(officer) : null;
        return new DocumentDeletePreview(sizes.Count, sizes.Sum(),
            DateOnly.FromDateTime(archived.AddDays((await settingsStore.GetAsync(ct)).DeleteAfterArchiveDays)),
            d.LegalHoldAtUtc is { } held ? new DocumentHoldInfo(by, held, d.LegalHoldReason) : null);
    }

    /// <summary>
    /// Permanent delete, as for work items: archived long enough, not held, typed reference, password; then one transaction. The
    /// state is checked again under the row lock, so a hold or a restore in between is seen. The files go after the commit.
    /// </summary>
    public async Task<Result> DeleteAsync(Guid id, DeleteDocumentRequest r, CancellationToken ct = default)
    {
        if (!Viewer.Has(Permissions.Documents.Delete)) return DocumentErrors.NotAllowed;
        if (!DocumentPolicy.IsReason(r.Reason)) return DocumentErrors.ReasonRequired;
        var d = await access.Visible(db.Documents.AsNoTracking(), Viewer).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return Hidden();
        var days = (await settingsStore.GetAsync(ct)).DeleteAfterArchiveDays;
        var allowed = DocumentPolicy.CheckDelete(d.ArchivedAtUtc, d.IsOnHold, days, Now);
        if (allowed.IsFailure)
        {
            await RejectDeleteAsync(d, WhyNotDeleted(allowed.Error), ct);
            return allowed;
        }
        if (!string.Equals(r.ConfirmReference?.Trim(), d.Reference, StringComparison.OrdinalIgnoreCase))
        {
            await RejectDeleteAsync(d, "reference_mismatch", ct);
            return DocumentErrors.ConfirmMismatch;
        }
        var check = await passwords.ConfirmAsync(Me, r.Password ?? "", ct);
        if (check != PasswordConfirmationResult.Confirmed)
        {
            await RejectDeleteAsync(d, check == PasswordConfirmationResult.LockedOut ? "locked_out" : "wrong_password", ct);
            return check == PasswordConfirmationResult.LockedOut ? AuthErrors.LockedOut(null) : DocumentErrors.PasswordIncorrect;
        }

        Error? refused = null;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            db.ChangeTracker.Clear();
            await DocumentLocks.LockAsync(db, [id], ct);
            d = await access.Visible(db.Documents.AsNoTracking(), Viewer).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (d is null) return Hidden();
            allowed = DocumentPolicy.CheckDelete(d.ArchivedAtUtc, d.IsOnHold, days, Now);
            if (allowed.IsFailure) refused = allowed.Error;
            else if (await removal.DeleteAsync([id], r.Reason!, null, ct) == 0) refused = DocumentErrors.OnHold;
            else await tx.CommitAsync(ct);
        }
        if (refused is not null)
        {
            removal.Forget();
            await RejectDeleteAsync(d, WhyNotDeleted(refused), ct);   // after the rollback, so the row stays
            return refused;
        }
        await removal.RemoveFilesAsync(ct);
        return Result.Success();
    }

    private static string WhyNotDeleted(Error refused) =>
        refused.Code == DocumentErrors.OnHold.Code ? "on_hold" : refused.Code == DocumentErrors.NotArchived.Code ? "not_archived" : "too_early";

    private Task RejectDeleteAsync(Document d, string why, CancellationToken ct) =>
        audit.LogAsync(AuditAction.DocumentDeleteRejected, AuditOutcome.Failure, DocumentTexts.EntityName, d.Id.ToString(),
            $"Refused to delete document {d.Reference}.", newValues: new { d.Reference }, failureReason: why, ct: ct);
}
