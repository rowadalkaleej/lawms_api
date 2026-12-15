using Application.Abstractions.Authentication;
using Application.Abstractions.Files;
using Application.Abstractions.Notifications;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Files;
using Infrastructure.Notifications;
using Infrastructure.Persistence;

namespace Infrastructure.WorkItems;

/// <summary>
/// Attachments on work items (09). Visibility is the item's (404 when hidden). Each file is validated on its own; the
/// accepted ones are committed together under a row lock on the item so parallel uploads cannot pass the quota.
/// </summary>
internal sealed class WorkItemAttachmentService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess access,
    IFileValidationPipeline pipeline,
    IAttachmentFileStore files,
    IVirusScanner scanner,
    IOptions<AntivirusOptions> antivirus,
    WorkItemSettingsStore settingsStore,
    INotificationPublisher publisher,
    IAuditService audit,
    TimeProvider time,
    ILogger<WorkItemAttachmentService> logger) : IWorkItemAttachmentService
{
    private Guid Me => currentUser.UserId;
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private WorkItemViewer Viewer => access.CurrentViewer;

    // ── read ──

    public async Task<Result<AttachmentList>> ListAsync(Guid workItemId, bool includeRemoved, CancellationToken ct = default)
    {
        var item = await LoadAsync(workItemId, ct);
        if (item is null) return WorkItemErrors.NotFound;
        var settings = await settingsStore.GetAsync(ct);
        var ownerLike = WorkItemPolicy.ActsAsOwner(State(item, settings), Viewer);

        var q = db.WorkItemAttachments.AsNoTracking().Where(a => a.WorkItemId == workItemId && a.PurgedAtUtc == null);
        if (!(includeRemoved && ownerLike))
            q = q.Where(a => a.RemovedAtUtc == null);
        var rows = await q.OrderByDescending(a => a.UploadedAtUtc).ToListAsync(ct);
        var refs = await People.RefsAsync(db, rows.Select(r => r.UploadedById).Concat(rows.Where(r => r.RemovedById != null).Select(r => r.RemovedById!.Value)), ct);
        var active = rows.Where(r => !r.IsRemoved).ToList();
        var limits = Limits(settings, active.Sum(a => a.SizeBytes), active.Count);
        return new AttachmentList([.. rows.Select(r => ToItem(r, item, settings, refs))], limits,
            WorkItemPolicy.CanAttach(State(item, settings), Viewer));
    }

    public async Task<Result<AttachmentContent>> ContentAsync(Guid workItemId, Guid attachmentId, bool inline, CancellationToken ct = default)
    {
        var item = await LoadAsync(workItemId, ct);
        if (item is null) return WorkItemErrors.NotFound;
        var a = await db.WorkItemAttachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attachmentId && x.WorkItemId == workItemId, ct);
        if (a is null || a.IsRemoved || a.PurgedAtUtc is not null) return AttachmentErrors.NotFound;
        if (a.ScanStatus == WorkItemAttachment.ScanPending && a.UploadedById != Me) return AttachmentErrors.ScanPending;
        if (inline && !(a.Kind is AttachmentKinds.Pdf or AttachmentKinds.Image)) inline = false;
        var path = files.PathOf(a.StorageKey);
        if (path is null)
        {
            logger.LogError("Attachment {AttachmentId} of work item {WorkItemId} has no file", a.Id, workItemId);
            return AttachmentErrors.NotFound;
        }

        if (item.Confidentiality != Confidentiality.Internal)
            await AuditDownloadAsync(item, a, ct);
        return new AttachmentContent(path, a.ContentType, a.OriginalName, a.Sha256, item.Confidentiality == Confidentiality.Internal, inline);
    }

    /// <summary>Downloads of confidential / restricted files are audited, throttled like restricted views (09 §6).</summary>
    private async Task AuditDownloadAsync(WorkItem item, WorkItemAttachment a, CancellationToken ct)
    {
        var settings = await settingsStore.GetAsync(ct);
        var id = a.Id.ToString();
        var me = Me;
        if (settings.RestrictedViewAuditMinutes > 0)
        {
            var since = Now.AddMinutes(-settings.RestrictedViewAuditMinutes);
            if (await db.AuditLogs.AnyAsync(x => x.Action == AuditAction.WorkItemAttachmentDownloaded && x.EntityId == id && x.UserId == me
                                                 && x.TimestampUtc > since, ct))
                return;
        }
        await audit.LogAsync(AuditAction.WorkItemAttachmentDownloaded, AuditOutcome.Success, "WorkItemAttachment", id,
            $"Opened a file of work item {item.Reference}.", newValues: new { item.Reference, a.Sha256, a.SizeBytes }, ct: ct);
    }

    public async Task<AttachmentStorageInfo> StorageAsync(CancellationToken ct = default)
    {
        var usage = files.Usage();
        var active = await db.WorkItemAttachments.CountAsync(a => a.RemovedAtUtc == null, ct);
        var removed = await db.WorkItemAttachments.CountAsync(a => a.RemovedAtUtc != null && a.PurgedAtUtc == null, ct);
        var pending = await db.WorkItemAttachments.CountAsync(a => a.ScanStatus == WorkItemAttachment.ScanPending && a.PurgedAtUtc == null, ct);
        var reachable = false;
        if (antivirus.Value.Mode != AntivirusOptions.ModeOff && scanner.Engine is not null)
        {
            var probe = await files.SaveTempAsync(new MemoryStream("probe"u8.ToArray()), 16, ct);
            if (probe is not null)
            {
                reachable = (await scanner.ScanAsync(probe.Path, ct)).Outcome != ScanOutcome.Unavailable;
                files.DeleteTemp(probe.Path);
            }
        }
        return new AttachmentStorageInfo(usage.UsedBytes, usage.FreeBytes, usage.TotalBytes, usage.FileCount, active, removed, pending,
            antivirus.Value.Mode, reachable);
    }

    // ── upload ──

    public async Task<Result<UploadSession>> StartUploadAsync(Guid workItemId, CancellationToken ct = default)
    {
        var item = await LoadAsync(workItemId, ct);
        if (item is null) return WorkItemErrors.NotFound;
        var settings = await settingsStore.GetAsync(ct);
        if (!settings.AttachmentsEnabled) return AttachmentErrors.Disabled;
        if (item.IsArchived) return WorkItemErrors.Archived;
        if (!WorkItemPolicy.CanAttach(State(item, settings), Viewer))
            return WorkItemStatuses.IsFinished(item.Status) ? WorkItemErrors.InvalidTransition : WorkItemErrors.NotOwner;

        var kinds = AttachmentKinds.All.Select(k => k.Key).Except(settings.AttachmentDisabledKinds).ToHashSet();
        return new UploadSession
        {
            WorkItemId = workItemId,
            Rules = new FileRules(kinds, MaxFileBytes(settings)),
            MaxFiles = Math.Min(settings.AttachmentMaxFilesPerUpload, WorkItemLimits.MaxFilesPerUploadCeiling),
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
            await audit.LogAsync(AuditAction.AttachmentRejectedInfected, AuditOutcome.Failure, "WorkItem", session.WorkItemId.ToString(),
                "A file was refused by the virus scanner.", newValues: new { FileName = name, Signature = signature },
                failureReason: "infected", ct: ct);
        if (session.Seen == 0)
            return AttachmentErrors.NoFiles;
        if (session.Valid.Count == 0)
            return new UploadResult([], session.Rejected);

        foreach (var (index, file) in session.Valid)
        {
            var d = index < descriptions.Count ? descriptions[index] : null;
            if (d is { Length: > WorkItemLimits.AttachmentDescriptionMax })
            {
                Abandon(session);
                return AttachmentErrors.InvalidDescription;
            }
        }

        var moved = new List<string>();
        var accepted = new List<WorkItemAttachment>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlAsync($"SELECT id FROM lawms.work_items WHERE id = {session.WorkItemId} FOR UPDATE", ct);
            var item = await LoadAsync(session.WorkItemId, ct);
            var settings = await settingsStore.GetAsync(ct);
            if (item is null) { Abandon(session); return WorkItemErrors.NotFound; }
            if (item.IsArchived || !WorkItemPolicy.CanAttach(State(item, settings), Viewer)) { Abandon(session); return WorkItemErrors.InvalidTransition; }

            var current = await db.WorkItemAttachments.Where(a => a.WorkItemId == item.Id && a.RemovedAtUtc == null)
                .Select(a => new { a.Sha256, a.OriginalName, a.SizeBytes }).ToListAsync(ct);
            var hashes = current.ToDictionary(c => c.Sha256, c => c.OriginalName);
            var used = current.Sum(c => c.SizeBytes);
            var count = current.Count;
            var quota = ItemQuotaBytes(settings);
            var storageFull = false;

            foreach (var (index, file) in session.Valid.OrderBy(v => v.Index))
            {
                Error? refuse = null;
                if (hashes.TryGetValue(file.Sha256, out var existing))
                    refuse = new Error(AttachmentErrors.Duplicate.Code, $"This file is already attached as \"{existing}\".", AttachmentErrors.Duplicate.Status);
                else if (count >= WorkItemLimits.MaxActiveFilesPerItem)
                    refuse = AttachmentErrors.ItemFileLimit;
                else if (used + file.Size > quota)
                    refuse = AttachmentErrors.ItemQuotaExceeded;
                else if (!files.HasRoomFor(file.Size))
                {
                    refuse = AttachmentErrors.StorageFull;
                    storageFull = true;
                }
                if (refuse is not null)
                {
                    files.DeleteTemp(file.TempPath);
                    session.Rejected.Add(Reject(file.Name, refuse));
                    continue;
                }

                var id = Guid.CreateVersion7();
                var key = files.Commit(file.TempPath, id, Now);
                moved.Add(key);
                var description = index < descriptions.Count ? descriptions[index] : null;
                var row = WorkItemAttachment.Create(id, item.Id, file.Name, file.Extension, file.Kind, file.ContentType, file.Size, file.Sha256,
                    key, description, file.ScanStatus, file.ScanEngine, Me, Now);
                db.WorkItemAttachments.Add(row);
                accepted.Add(row);
                hashes[file.Sha256] = file.Name;
                used += file.Size;
                count++;
            }
            session.Valid.Clear();

            if (storageFull)
                logger.LogError("Attachment storage is low on free space; uploads are being refused");
            if (accepted.Count > 0)
            {
                db.WorkItemActivities.Add(WorkItemActivity.Create(item.Id, WorkItemActivityKinds.AttachmentAdded, Me,
                    WorkItemTexts.Data(new { files = accepted.Select(a => new { id = a.Id, name = a.OriginalName }) }), Now));
                publisher.Publish(new NotificationRequest(NotificationTypes.WorkItemAttachmentAdded,
                    RecipientSpec.Users([item.OwnerId, .. item.PeopleWithRole(WorkItemRoles.Member)]), Me, WorkItemTexts.Subject(item),
                    WorkItemTexts.Params(item, ("count", accepted.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))),
                    $"wi:{item.Id:N}:files"));
                await audit.LogAsync(AuditAction.WorkItemAttachmentAdded, AuditOutcome.Success, WorkItemTexts.EntityName, item.Id.ToString(),
                    $"Added {accepted.Count} file(s) to work item {item.Reference}.",
                    newValues: new { item.Reference, Files = accepted.Select(a => new { a.Id, a.Kind, a.SizeBytes, a.Sha256 }) }, ct: ct);
            }
            await tx.CommitAsync(ct);
        }
        catch
        {
            foreach (var key in moved)
                files.Delete(key);
            Abandon(session);
            throw;
        }

        var refs = await People.RefsAsync(db, [Me], ct);
        var itemNow = (await LoadAsync(session.WorkItemId, ct))!;
        var s2 = await settingsStore.GetAsync(ct);
        return new UploadResult([.. accepted.Select(a => ToItem(a, itemNow, s2, refs))], session.Rejected);
    }

    public void Abandon(UploadSession session)
    {
        foreach (var (_, file) in session.Valid)
            files.DeleteTemp(file.TempPath);
        session.Valid.Clear();
    }

    // ── manage ──

    public async Task<Result<AttachmentItem>> RenameAsync(Guid workItemId, Guid attachmentId, RenameAttachmentRequest request, CancellationToken ct = default)
    {
        var (item, a, settings, error) = await LoadForChangeAsync(workItemId, attachmentId, ct);
        if (a is null) return error!;
        if (a.IsRemoved) return AttachmentErrors.NotFound;
        if (!CanRename(a, item!, settings!)) return AttachmentErrors.NotRenamable;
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
        if (newName is not null)
            db.WorkItemActivities.Add(WorkItemActivity.Create(item!.Id, WorkItemActivityKinds.AttachmentRenamed, Me,
                WorkItemTexts.Data(new { id = a.Id, from = oldName, to = newName }), Now));
        await db.SaveChangesAsync(ct);
        var refs = await People.RefsAsync(db, [a.UploadedById], ct);
        return ToItem(a, item!, settings!, refs);
    }

    public async Task<Result> RemoveAsync(Guid workItemId, Guid attachmentId, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length is < WorkItemLimits.ReasonMin or > WorkItemLimits.ReasonMax)
            return WorkItemErrors.ReasonRequired;
        var (item, a, settings, error) = await LoadForChangeAsync(workItemId, attachmentId, ct);
        if (a is null) return error!;
        if (a.IsRemoved) return AttachmentErrors.NotFound;
        if (!CanRemove(a, item!, settings!)) return AttachmentErrors.NotRemovable;

        a.Remove(Me, reason, Now);
        db.WorkItemActivities.Add(WorkItemActivity.Create(item!.Id, WorkItemActivityKinds.AttachmentRemoved, Me,
            WorkItemTexts.Data(new { id = a.Id, name = a.OriginalName, reason = a.RemovalReason }), Now));
        await audit.LogAsync(AuditAction.WorkItemAttachmentRemoved, AuditOutcome.Success, "WorkItemAttachment", a.Id.ToString(),
            $"Removed a file from work item {item.Reference}.", newValues: new { item.Reference, a.Sha256, Reason = a.RemovalReason }, ct: ct);
        return Result.Success();
    }

    public async Task<Result<AttachmentItem>> RestoreAsync(Guid workItemId, Guid attachmentId, CancellationToken ct = default)
    {
        var (item, a, settings, error) = await LoadForChangeAsync(workItemId, attachmentId, ct);
        if (a is null) return error!;
        if (!a.IsRemoved) return AttachmentErrors.NotFound;
        if (!WorkItemPolicy.ActsAsOwner(State(item!, settings!), Viewer)) return WorkItemErrors.NotOwner;
        if (a.PurgedAtUtc is not null || a.RemovedAtUtc!.Value.AddDays(settings!.AttachmentKeepRemovedDays) < Now || files.PathOf(a.StorageKey) is null)
            return AttachmentErrors.RestoreExpired;

        // Same row lock as an upload, so a parallel upload can't pass the duplicate / count / quota checks with this restore.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM lawms.work_items WHERE id = {item!.Id} FOR UPDATE", ct);
        var active = await db.WorkItemAttachments.Where(x => x.WorkItemId == item.Id && x.RemovedAtUtc == null)
            .Select(x => new { x.Sha256, x.SizeBytes }).ToListAsync(ct);
        if (active.Any(x => x.Sha256 == a.Sha256)) return AttachmentErrors.Duplicate;
        if (active.Count >= WorkItemLimits.MaxActiveFilesPerItem) return AttachmentErrors.ItemFileLimit;
        if (active.Sum(x => x.SizeBytes) + a.SizeBytes > ItemQuotaBytes(settings)) return AttachmentErrors.ItemQuotaExceeded;

        a.Restore();
        db.WorkItemActivities.Add(WorkItemActivity.Create(item!.Id, WorkItemActivityKinds.AttachmentRestored, Me,
            WorkItemTexts.Data(new { id = a.Id, name = a.OriginalName }), Now));
        await audit.LogAsync(AuditAction.WorkItemAttachmentRestored, AuditOutcome.Success, "WorkItemAttachment", a.Id.ToString(),
            $"Restored a file on work item {item.Reference}.", newValues: new { item.Reference, a.Sha256 }, ct: ct);
        await tx.CommitAsync(ct);
        var refs = await People.RefsAsync(db, [a.UploadedById], ct);
        return ToItem(a, item, settings, refs);
    }

    // ── helpers ──

    private async Task<WorkItem?> LoadAsync(Guid id, CancellationToken ct) =>
        await access.Visible(db.WorkItems.AsNoTracking().Include(w => w.People), Viewer).FirstOrDefaultAsync(w => w.Id == id, ct);

    private async Task<(WorkItem? Item, WorkItemAttachment? Attachment, WorkItemSettings? Settings, Error? Error)> LoadForChangeAsync(
        Guid workItemId, Guid attachmentId, CancellationToken ct)
    {
        var item = await LoadAsync(workItemId, ct);
        if (item is null) return (null, null, null, WorkItemErrors.NotFound);
        if (item.IsArchived) return (null, null, null, WorkItemErrors.Archived);
        if (WorkItemStatuses.IsFinished(item.Status)) return (null, null, null, WorkItemErrors.InvalidTransition);
        var a = await db.WorkItemAttachments.FirstOrDefaultAsync(x => x.Id == attachmentId && x.WorkItemId == workItemId && x.PurgedAtUtc == null, ct);
        if (a is null) return (null, null, null, AttachmentErrors.NotFound);
        return (item, a, await settingsStore.GetAsync(ct), null);
    }

    private WorkItemState State(WorkItem item, WorkItemSettings settings) =>
        new(item.Status, item.Confidentiality, item.IsArchived, item.OwnerId, item.RoleOf(Me), null, false, settings.AttachmentsEnabled);

    private bool Editable(WorkItem item) => !item.IsArchived && !WorkItemStatuses.IsFinished(item.Status);

    private bool CanRename(WorkItemAttachment a, WorkItem item, WorkItemSettings s) =>
        Editable(item) && !a.IsRemoved && (a.UploadedById == Me || WorkItemPolicy.ActsAsOwner(State(item, s), Viewer));

    private bool CanRemove(WorkItemAttachment a, WorkItem item, WorkItemSettings s) =>
        Editable(item) && !a.IsRemoved
        && (WorkItemPolicy.ActsAsOwner(State(item, s), Viewer)
            || (a.UploadedById == Me && a.UploadedAtUtc.AddHours(WorkItemLimits.AuthorRemoveHours) > Now));

    private AttachmentItem ToItem(WorkItemAttachment a, WorkItem item, WorkItemSettings s, IReadOnlyDictionary<Guid, Application.DTOs.Admin.UserReference> refs)
    {
        var ownerLike = WorkItemPolicy.ActsAsOwner(State(item, s), Viewer);
        var downloadable = !a.IsRemoved && (a.ScanStatus != WorkItemAttachment.ScanPending || a.UploadedById == Me);
        return new AttachmentItem(a.Id, a.OriginalName, a.Kind, a.SizeBytes, a.Sha256, a.Description, a.ScanStatus,
            refs.GetValueOrDefault(a.UploadedById), a.UploadedAtUtc, downloadable,
            downloadable && a.Kind is AttachmentKinds.Pdf or AttachmentKinds.Image,
            CanRename(a, item, s), CanRemove(a, item, s),
            a.IsRemoved && ownerLike && Editable(item) && a.RemovedAtUtc!.Value.AddDays(s.AttachmentKeepRemovedDays) > Now,
            a.RemovedAtUtc, a.RemovedById is { } r ? refs.GetValueOrDefault(r) : null, a.RemovalReason);
    }

    private static long MaxFileBytes(WorkItemSettings s) => (long)Math.Min(s.AttachmentMaxFileMb, WorkItemLimits.MaxFileMbCeiling) * 1024 * 1024;

    private static AttachmentLimits Limits(WorkItemSettings s, long used, int count) => new(
        s.AttachmentsEnabled,
        [.. AttachmentKinds.All.Where(k => !s.AttachmentDisabledKinds.Contains(k.Key)).SelectMany(k => k.Extensions)],
        MaxFileBytes(s), Math.Min(s.AttachmentMaxFilesPerUpload, WorkItemLimits.MaxFilesPerUploadCeiling), WorkItemLimits.MaxActiveFilesPerItem,
        ItemQuotaBytes(s), used, count);

    private static long ItemQuotaBytes(WorkItemSettings s) => (long)Math.Min(s.AttachmentItemQuotaMb, WorkItemLimits.ItemQuotaMbCeiling) * 1024 * 1024;

    private static UploadRejection Reject(string name, Error e) => new(name, e.Code, e.Description);
}
