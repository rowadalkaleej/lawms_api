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

namespace Infrastructure.Reports;

/// <summary>
/// Files on reports (Q13, V1): the work item pipeline and settings for kinds and file size; at most
/// <see cref="ReportSettings.MaxAttachmentsPerReport"/> active files and 250 MB per report; a row lock on the report while committing.
/// Writers attach in draft; the author side also adds supporting files later (not when cancelled). Visibility is the report's.
/// </summary>
internal sealed class ReportAttachmentService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess itemAccess,
    IReportAccess access,
    IFileValidationPipeline pipeline,
    IAttachmentFileStore files,
    WorkItemSettingsStore settingsStore,
    ReportSettingsStore reportSettings,
    IAuditService audit,
    TimeProvider time,
    ILogger<ReportAttachmentService> logger) : IReportAttachmentService
{
    private const string EntityName = "ReportAttachment";
    private const long QuotaBytes = 250L * 1024 * 1024;

    private Guid Me => currentUser.UserId;
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private WorkItemViewer Viewer => itemAccess.CurrentViewer;

    private sealed record Ctx(Report Report, ReportFacts Facts, WorkItemSettings Settings, int MaxFiles);

    // ── read ──

    public async Task<Result<AttachmentList>> ListAsync(Guid reportId, bool includeRemoved, CancellationToken ct = default)
    {
        var c = await LoadAsync(reportId, ct);
        if (c is null) return ReportErrors.NotFound;
        var manager = ReportPolicy.ActsAsAuthor(c.Facts, Viewer);
        var q = db.ReportAttachments.AsNoTracking().Where(a => a.ReportId == reportId && a.PurgedAtUtc == null);
        if (!(includeRemoved && manager)) q = q.Where(a => a.RemovedAtUtc == null);
        var rows = await q.OrderByDescending(a => a.UploadedAtUtc).ToListAsync(ct);
        var refs = await RefsAsync(rows, ct);
        var active = rows.Where(r => !r.IsRemoved).ToList();
        return new AttachmentList([.. rows.Select(r => ToItem(r, c, refs))], Limits(c, active.Sum(a => a.SizeBytes), active.Count),
            c.Settings.AttachmentsEnabled && ReportPolicy.CanAttach(c.Facts, Viewer));
    }

    public async Task<Result<AttachmentContent>> ContentAsync(Guid reportId, Guid attachmentId, bool inline, CancellationToken ct = default)
    {
        var c = await LoadAsync(reportId, ct);
        if (c is null) return ReportErrors.NotFound;
        var a = await db.ReportAttachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attachmentId && x.ReportId == reportId, ct);
        if (a is null || a.IsRemoved || a.PurgedAtUtc is not null) return AttachmentErrors.NotFound;
        if (a.ScanStatus == WorkItemAttachment.ScanPending && a.UploadedById != Me) return AttachmentErrors.ScanPending;
        if (inline && !(a.Kind is AttachmentKinds.Pdf or AttachmentKinds.Image)) inline = false;
        var path = files.PathOf(a.StorageKey);
        if (path is null)
        {
            logger.LogError("Attachment {AttachmentId} of report {ReportId} has no file", a.Id, reportId);
            return AttachmentErrors.NotFound;
        }
        var internalReport = c.Report.EffectiveLevel == Confidentiality.Internal;
        if (!internalReport)
            await AuditDownloadAsync(c, a, ct);
        return new AttachmentContent(path, a.ContentType, a.OriginalName, a.Sha256, internalReport, inline);
    }

    private async Task AuditDownloadAsync(Ctx c, ReportAttachment a, CancellationToken ct)
    {
        var id = a.Id.ToString();
        var me = Me;
        if (c.Settings.RestrictedViewAuditMinutes > 0)
        {
            var since = Now.AddMinutes(-c.Settings.RestrictedViewAuditMinutes);
            if (await db.AuditLogs.AnyAsync(x => x.Action == AuditAction.WorkItemAttachmentDownloaded && x.EntityId == id && x.UserId == me
                                                 && x.TimestampUtc > since, ct))
                return;
        }
        await audit.LogAsync(AuditAction.WorkItemAttachmentDownloaded, AuditOutcome.Success, EntityName, id,
            $"Opened a file of report {c.Report.Reference}.", newValues: new { c.Report.Reference, a.Sha256, a.SizeBytes }, ct: ct);
    }

    // ── upload ──

    public async Task<Result<UploadSession>> StartUploadAsync(Guid reportId, CancellationToken ct = default)
    {
        var c = await LoadAsync(reportId, ct);
        if (c is null) return ReportErrors.NotFound;
        if (!c.Settings.AttachmentsEnabled) return AttachmentErrors.Disabled;
        if (c.Facts.IsArchived || c.Facts.ItemArchived) return ReportErrors.Archived;
        if (!ReportPolicy.CanAttach(c.Facts, Viewer)) return c.Report.Status == ReportStatuses.Cancelled ? ReportErrors.InvalidState : ReportErrors.NotAllowed;
        var kinds = AttachmentKinds.All.Select(k => k.Key).Except(c.Settings.AttachmentDisabledKinds).ToHashSet();
        return new UploadSession
        {
            ReportId = reportId,
            WorkItemId = c.Report.WorkItemId ?? Guid.Empty,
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
            await audit.LogAsync(AuditAction.AttachmentRejectedInfected, AuditOutcome.Failure, ReportTexts.EntityName, session.ReportId.ToString(),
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
        var accepted = new List<ReportAttachment>();
        Ctx? c;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlAsync($"SELECT id FROM lawms.reports WHERE id = {session.ReportId} FOR UPDATE", ct);
            c = await LoadAsync(session.ReportId, ct);
            if (c is null) { Abandon(session); return ReportErrors.NotFound; }
            if (!ReportPolicy.CanAttach(c.Facts, Viewer)) { Abandon(session); return ReportErrors.InvalidState; }

            var current = await db.ReportAttachments.Where(a => a.ReportId == c.Report.Id && a.RemovedAtUtc == null)
                .Select(a => new { a.Sha256, a.OriginalName, a.SizeBytes }).ToListAsync(ct);
            var hashes = current.ToDictionary(x => x.Sha256, x => x.OriginalName);
            var used = current.Sum(x => x.SizeBytes);
            var count = current.Count;
            foreach (var (index, file) in session.Valid.OrderBy(v => v.Index))
            {
                Error? refuse = null;
                if (hashes.TryGetValue(file.Sha256, out var existing))
                    refuse = new Error(AttachmentErrors.Duplicate.Code, $"This file is already attached as \"{existing}\".", AttachmentErrors.Duplicate.Status);
                else if (count >= c.MaxFiles)
                    refuse = Error.Conflict("Attachment.ReportFileLimit", "This report has the most files allowed.");
                else if (used + file.Size > QuotaBytes)
                    refuse = Error.Conflict("Attachment.ReportQuotaExceeded", "This report has no space left for this file.");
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
                var row = ReportAttachment.Create(id, c.Report.Id, file.Name, file.Extension, file.Kind, file.ContentType, file.Size, file.Sha256,
                    key, index < descriptions.Count ? descriptions[index] : null, file.ScanStatus, file.ScanEngine, Me, Now);
                db.ReportAttachments.Add(row);
                accepted.Add(row);
                hashes[file.Sha256] = file.Name;
                used += file.Size;
                count++;
            }
            session.Valid.Clear();

            if (accepted.Count > 0)
            {
                db.ReportActivities.Add(ReportActivity.Create(c.Report.Id, ReportActivityKinds.AttachmentAdded, Me,
                    ReportTexts.Data(new { files = accepted.Select(a => new { id = a.Id, name = a.OriginalName }) }), Now));
                await audit.LogAsync(AuditAction.ReportAttachmentAdded, AuditOutcome.Success, ReportTexts.EntityName, c.Report.Id.ToString(),
                    $"Added {accepted.Count} file(s) to report {c.Report.Reference}.",
                    newValues: new { c.Report.Reference, Files = accepted.Select(a => new { a.Id, a.Kind, a.SizeBytes, a.Sha256 }) }, ct: ct);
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

    public async Task<Result<AttachmentItem>> RenameAsync(Guid reportId, Guid attachmentId, RenameAttachmentRequest request, CancellationToken ct = default)
    {
        var (c, a, error) = await LoadForChangeAsync(reportId, attachmentId, ct);
        if (a is null) return error!;
        if (a.IsRemoved) return AttachmentErrors.NotFound;
        if (!CanRename(a, c!)) return AttachmentErrors.NotRenamable;
        if (request.Description is { Length: > WorkItemLimits.AttachmentDescriptionMax }) return AttachmentErrors.InvalidDescription;
        string? newName = null;
        if (request.Name is not null)
        {
            var renamed = FileNameRules.Rename(request.Name, a.Extension);
            if (renamed.IsFailure) return renamed.Error;
            newName = renamed.Value == a.OriginalName ? null : renamed.Value;
        }
        a.Rename(newName, request.Description, request.Description is not null);
        await db.SaveChangesAsync(ct);
        return ToItem(a, c!, await RefsAsync([a], ct));
    }

    public async Task<Result> RemoveAsync(Guid reportId, Guid attachmentId, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length is < ReportLimits.ReasonMin or > ReportLimits.ReasonMax)
            return ReportErrors.ReasonRequired;
        var (c, a, error) = await LoadForChangeAsync(reportId, attachmentId, ct);
        if (a is null) return error!;
        if (a.IsRemoved) return AttachmentErrors.NotFound;
        if (!CanRemove(a, c!)) return AttachmentErrors.NotRemovable;
        a.Remove(Me, reason, Now);
        db.ReportActivities.Add(ReportActivity.Create(c!.Report.Id, ReportActivityKinds.AttachmentRemoved, Me,
            ReportTexts.Data(new { id = a.Id, name = a.OriginalName, reason = a.RemovalReason }), Now));
        await audit.LogAsync(AuditAction.ReportAttachmentRemoved, AuditOutcome.Success, EntityName, a.Id.ToString(),
            $"Removed a file from report {c.Report.Reference}.", newValues: new { c.Report.Reference, a.Sha256, Reason = a.RemovalReason }, ct: ct);
        return Result.Success();
    }

    public async Task<Result<AttachmentItem>> RestoreAsync(Guid reportId, Guid attachmentId, CancellationToken ct = default)
    {
        var (c, a, error) = await LoadForChangeAsync(reportId, attachmentId, ct);
        if (a is null) return error!;
        if (!a.IsRemoved) return AttachmentErrors.NotFound;
        if (!ReportPolicy.ActsAsAuthor(c!.Facts, Viewer)) return ReportErrors.NotAllowed;
        if (a.PurgedAtUtc is not null || a.RemovedAtUtc!.Value.AddDays(c.Settings.AttachmentKeepRemovedDays) < Now || files.PathOf(a.StorageKey) is null)
            return AttachmentErrors.RestoreExpired;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM lawms.reports WHERE id = {reportId} FOR UPDATE", ct);
        var active = await db.ReportAttachments.Where(x => x.ReportId == reportId && x.RemovedAtUtc == null).Select(x => new { x.Sha256, x.SizeBytes }).ToListAsync(ct);
        if (active.Any(x => x.Sha256 == a.Sha256)) return AttachmentErrors.Duplicate;
        if (active.Count >= c.MaxFiles) return Error.Conflict("Attachment.ReportFileLimit", "This report has the most files allowed.");
        if (active.Sum(x => x.SizeBytes) + a.SizeBytes > QuotaBytes)
            return Error.Conflict("Attachment.ReportQuotaExceeded", "This report has no space left for this file.");
        a.Restore();
        db.ReportActivities.Add(ReportActivity.Create(c.Report.Id, ReportActivityKinds.AttachmentRestored, Me,
            ReportTexts.Data(new { id = a.Id, name = a.OriginalName }), Now));
        await audit.LogAsync(AuditAction.ReportAttachmentRestored, AuditOutcome.Success, EntityName, a.Id.ToString(),
            $"Restored a file on report {c.Report.Reference}.", newValues: new { c.Report.Reference, a.Sha256 }, ct: ct);
        await tx.CommitAsync(ct);
        return ToItem(a, c, await RefsAsync([a], ct));
    }

    // ── helpers ──

    private async Task<Ctx?> LoadAsync(Guid reportId, CancellationToken ct)
    {
        var report = await access.Visible(db.Reports.AsNoTracking(), Viewer).Include(r => r.People).Include(r => r.ApprovalSteps)
            .AsSplitQuery().FirstOrDefaultAsync(r => r.Id == reportId, ct);
        if (report is null) return null;
        var item = report.WorkItemId is { } wi
            ? await db.WorkItems.AsNoTracking().Where(w => w.Id == wi).Select(w => new { w.OwnerId, w.ArchivedAtUtc, w.Status }).FirstOrDefaultAsync(ct)
            : null;
        var settings = await settingsStore.GetAsync(ct);
        var max = (await reportSettings.GetAsync(ct)).MaxAttachmentsPerReport;
        var facts = new ReportFacts(report.Status, report.IsArchived, report.IsRevision, report.HasSteps, report.IsAuthor(Me), report.IsContributor(Me),
            report.IsCurrentApprover(Me), item?.OwnerId == Me, item?.ArchivedAtUtc != null, item is not null && WorkItemStatuses.IsFinished(item.Status));
        return new Ctx(report, facts, settings, max);
    }

    private async Task<(Ctx? Ctx, ReportAttachment? Attachment, Error? Error)> LoadForChangeAsync(Guid reportId, Guid attachmentId, CancellationToken ct)
    {
        var c = await LoadAsync(reportId, ct);
        if (c is null) return (null, null, ReportErrors.NotFound);
        if (c.Facts.IsArchived || c.Facts.ItemArchived) return (null, null, ReportErrors.Archived);
        if (!ReportPolicy.CanAttach(c.Facts, Viewer)) return (null, null, ReportErrors.NotAllowed);
        var a = await db.ReportAttachments.FirstOrDefaultAsync(x => x.Id == attachmentId && x.ReportId == reportId && x.PurgedAtUtc == null, ct);
        return a is null ? (null, null, AttachmentErrors.NotFound) : (c, a, null);
    }

    private bool Editable(Ctx c) => ReportPolicy.CanAttach(c.Facts, Viewer);

    private bool CanRename(ReportAttachment a, Ctx c) =>
        Editable(c) && !a.IsRemoved && (a.UploadedById == Me || ReportPolicy.ActsAsAuthor(c.Facts, Viewer));

    private bool CanRemove(ReportAttachment a, Ctx c) =>
        Editable(c) && !a.IsRemoved
        && (ReportPolicy.ActsAsAuthor(c.Facts, Viewer) || (a.UploadedById == Me && a.UploadedAtUtc.AddHours(TaskLimits.AuthorRemoveHours) > Now));

    private AttachmentItem ToItem(ReportAttachment a, Ctx c, IReadOnlyDictionary<Guid, UserReference> refs)
    {
        var downloadable = !a.IsRemoved && (a.ScanStatus != WorkItemAttachment.ScanPending || a.UploadedById == Me);
        return new AttachmentItem(a.Id, a.OriginalName, a.Kind, a.SizeBytes, a.Sha256, a.Description, a.ScanStatus,
            refs.GetValueOrDefault(a.UploadedById), a.UploadedAtUtc, downloadable,
            downloadable && a.Kind is AttachmentKinds.Pdf or AttachmentKinds.Image, CanRename(a, c), CanRemove(a, c),
            a.IsRemoved && Editable(c) && ReportPolicy.ActsAsAuthor(c.Facts, Viewer) && a.RemovedAtUtc!.Value.AddDays(c.Settings.AttachmentKeepRemovedDays) > Now,
            a.RemovedAtUtc, a.RemovedById is { } r ? refs.GetValueOrDefault(r) : null, a.RemovalReason);
    }

    private Task<Dictionary<Guid, UserReference>> RefsAsync(IReadOnlyList<ReportAttachment> rows, CancellationToken ct) =>
        People.RefsAsync(db, rows.Select(r => r.UploadedById).Concat(rows.Where(r => r.RemovedById != null).Select(r => r.RemovedById!.Value)), ct);

    private static long MaxFileBytes(WorkItemSettings s) => (long)Math.Min(s.AttachmentMaxFileMb, WorkItemLimits.MaxFileMbCeiling) * 1024 * 1024;

    private static AttachmentLimits Limits(Ctx c, long used, int count) => new(
        c.Settings.AttachmentsEnabled,
        [.. AttachmentKinds.All.Where(k => !c.Settings.AttachmentDisabledKinds.Contains(k.Key)).SelectMany(k => k.Extensions)],
        MaxFileBytes(c.Settings), Math.Min(c.Settings.AttachmentMaxFilesPerUpload, WorkItemLimits.MaxFilesPerUploadCeiling), c.MaxFiles,
        QuotaBytes, used, count);

    private static UploadRejection Reject(string name, Error e) => new(name, e.Code, e.Description);
}
