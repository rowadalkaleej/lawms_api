using Application.Abstractions.Authentication;
using Application.Abstractions.Files;
using Application.Abstractions.Notifications;
using Application.DTOs.Admin;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Files;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Tasks;

/// <summary>
/// Files on tasks (10 TA1–TA11): the work item pipeline (F1–F16) and the work item settings for kinds and file size, per-task
/// limits (≤ 50 active files, ≤ 250 MB), a row lock on the task while committing. Visibility is the task's (404 when hidden).
/// </summary>
internal sealed class TaskAttachmentService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess itemAccess,
    ITaskAccess access,
    IFileValidationPipeline pipeline,
    IAttachmentFileStore files,
    WorkItemSettingsStore settingsStore,
    TaskLifecycle lifecycle,
    IAuditService audit,
    TimeProvider time,
    ILogger<TaskAttachmentService> logger) : ITaskAttachmentService
{
    private Guid Me => currentUser.UserId;
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private WorkItemViewer Viewer => itemAccess.CurrentViewer;

    private sealed record Ctx(WorkTask Task, WorkItem? Item, TaskFacts Facts, WorkItemSettings Settings)
    {
        public string Confidentiality => Item?.Confidentiality ?? Domain.Constants.Confidentiality.Internal;
    }

    // ── read ──

    public async Task<Result<AttachmentList>> ListAsync(Guid taskId, bool includeRemoved, CancellationToken ct = default)
    {
        var c = await LoadAsync(taskId, ct);
        if (c is null) return TaskErrors.NotFound;
        var manager = TaskPolicy.IsManager(c.Facts, Viewer);
        var q = db.TaskAttachments.AsNoTracking().Where(a => a.TaskId == taskId && a.PurgedAtUtc == null);
        if (!(includeRemoved && manager)) q = q.Where(a => a.RemovedAtUtc == null);
        var rows = await q.OrderByDescending(a => a.UploadedAtUtc).ToListAsync(ct);
        var refs = await RefsAsync(rows, ct);
        var active = rows.Where(r => !r.IsRemoved).ToList();
        return new AttachmentList([.. rows.Select(r => ToItem(r, c, refs))], Limits(c.Settings, active.Sum(a => a.SizeBytes), active.Count),
            TaskPolicy.CanAttach(c.Facts, Viewer));
    }

    public async Task<Result<AttachmentContent>> ContentAsync(Guid taskId, Guid attachmentId, bool inline, CancellationToken ct = default)
    {
        var c = await LoadAsync(taskId, ct);
        if (c is null) return TaskErrors.NotFound;
        var a = await db.TaskAttachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attachmentId && x.TaskId == taskId, ct);
        if (a is null || a.IsRemoved || a.PurgedAtUtc is not null) return AttachmentErrors.NotFound;
        if (a.ScanStatus == WorkItemAttachment.ScanPending && a.UploadedById != Me) return AttachmentErrors.ScanPending;
        if (inline && !(a.Kind is AttachmentKinds.Pdf or AttachmentKinds.Image)) inline = false;
        var path = files.PathOf(a.StorageKey);
        if (path is null)
        {
            logger.LogError("Attachment {AttachmentId} of task {TaskId} has no file", a.Id, taskId);
            return AttachmentErrors.NotFound;
        }
        if (c.Confidentiality != Confidentiality.Internal)
            await AuditDownloadAsync(c, a, ct);
        return new AttachmentContent(path, a.ContentType, a.OriginalName, a.Sha256, c.Confidentiality == Confidentiality.Internal, inline);
    }

    private async Task AuditDownloadAsync(Ctx c, TaskAttachment a, CancellationToken ct)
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
        await audit.LogAsync(AuditAction.WorkItemAttachmentDownloaded, AuditOutcome.Success, "TaskAttachment", id,
            $"Opened a file of task {c.Task.Reference}.", newValues: new { c.Task.Reference, a.Sha256, a.SizeBytes }, ct: ct);
    }

    /// <summary>TA8: files of the item's tasks the caller can see, for the item's Files tab.</summary>
    public async Task<IReadOnlyList<TaskFileItem>> ForWorkItemAsync(Guid workItemId, CancellationToken ct = default)
    {
        var tasks = access.Visible(db.Tasks.AsNoTracking(), Viewer).Where(t => t.WorkItemId == workItemId);
        var rows = await (from a in db.TaskAttachments.AsNoTracking()
                          join t in tasks on a.TaskId equals t.Id
                          where a.RemovedAtUtc == null && a.PurgedAtUtc == null
                          orderby a.UploadedAtUtc descending
                          select new { a, t.Reference }).Take(500).ToListAsync(ct);
        var refs = await RefsAsync([.. rows.Select(r => r.a)], ct);
        return [.. rows.Select(r =>
        {
            var a = r.a;
            var downloadable = a.ScanStatus != WorkItemAttachment.ScanPending || a.UploadedById == Me;
            return new TaskFileItem(a.TaskId, r.Reference, new AttachmentItem(a.Id, a.OriginalName, a.Kind, a.SizeBytes, a.Sha256, a.Description,
                a.ScanStatus, refs.GetValueOrDefault(a.UploadedById), a.UploadedAtUtc, downloadable,
                downloadable && a.Kind is AttachmentKinds.Pdf or AttachmentKinds.Image, false, false, false, null, null, null));
        })];
    }

    // ── upload ──

    public async Task<Result<UploadSession>> StartUploadAsync(Guid taskId, CancellationToken ct = default)
    {
        var c = await LoadAsync(taskId, ct);
        if (c is null) return TaskErrors.NotFound;
        if (!c.Settings.AttachmentsEnabled) return AttachmentErrors.Disabled;
        if (c.Facts.IsArchived) return TaskErrors.Archived;
        if (!TaskPolicy.CanAttach(c.Facts, Viewer))
            return c.Task.IsOpen ? TaskErrors.NotAllowed : TaskErrors.InvalidTransition;
        var kinds = AttachmentKinds.All.Select(k => k.Key).Except(c.Settings.AttachmentDisabledKinds).ToHashSet();
        return new UploadSession
        {
            TaskId = taskId,
            WorkItemId = c.Task.WorkItemId ?? Guid.Empty,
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
            await audit.LogAsync(AuditAction.AttachmentRejectedInfected, AuditOutcome.Failure, TaskTexts.EntityName, session.TaskId.ToString(),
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
        var accepted = new List<TaskAttachment>();
        Ctx? c;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlAsync($"SELECT id FROM lawms.tasks WHERE id = {session.TaskId} FOR UPDATE", ct);
            c = await LoadAsync(session.TaskId, ct);
            if (c is null) { Abandon(session); return TaskErrors.NotFound; }
            if (!TaskPolicy.CanAttach(c.Facts, Viewer)) { Abandon(session); return TaskErrors.InvalidTransition; }

            var current = await db.TaskAttachments.Where(a => a.TaskId == c.Task.Id && a.RemovedAtUtc == null)
                .Select(a => new { a.Sha256, a.OriginalName, a.SizeBytes }).ToListAsync(ct);
            var hashes = current.ToDictionary(x => x.Sha256, x => x.OriginalName);
            var used = current.Sum(x => x.SizeBytes);
            var count = current.Count;
            var quota = (long)TaskLimits.TaskQuotaMb * 1024 * 1024;
            foreach (var (index, file) in session.Valid.OrderBy(v => v.Index))
            {
                Error? refuse = null;
                if (hashes.TryGetValue(file.Sha256, out var existing))
                    refuse = new Error(AttachmentErrors.Duplicate.Code, $"This file is already attached as \"{existing}\".", AttachmentErrors.Duplicate.Status);
                else if (count >= TaskLimits.MaxActiveFilesPerTask)
                    refuse = Error.Conflict("Attachment.TaskFileLimit", "This task has the most files allowed.");
                else if (used + file.Size > quota)
                    refuse = Error.Conflict("Attachment.TaskQuotaExceeded", "This task has no space left for this file.");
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
                var row = TaskAttachment.Create(id, c.Task.Id, file.Name, file.Extension, file.Kind, file.ContentType, file.Size, file.Sha256,
                    key, index < descriptions.Count ? descriptions[index] : null, file.ScanStatus, file.ScanEngine, Me, Now);
                db.TaskAttachments.Add(row);
                accepted.Add(row);
                hashes[file.Sha256] = file.Name;
                used += file.Size;
                count++;
            }
            session.Valid.Clear();

            if (accepted.Count > 0)
            {
                db.TaskActivities.Add(TaskActivity.Create(c.Task.Id, TaskActivityKinds.AttachmentAdded, Me,
                    TaskTexts.Data(new { files = accepted.Select(a => new { id = a.Id, name = a.OriginalName }) }), Now));
                lifecycle.Notify(c.Task, c.Confidentiality, NotificationTypes.TaskAttachmentAdded, [.. AttachmentAudience(c).Where(u => u != Me)], Me,
                    ("count", accepted.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                await audit.LogAsync(AuditAction.TaskAttachmentAdded, AuditOutcome.Success, TaskTexts.EntityName, c.Task.Id.ToString(),
                    $"Added {accepted.Count} file(s) to task {c.Task.Reference}.",
                    newValues: new { c.Task.Reference, Files = accepted.Select(a => new { a.Id, a.Kind, a.SizeBytes, a.Sha256 }) }, ct: ct);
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

    public async Task<Result<AttachmentItem>> RenameAsync(Guid taskId, Guid attachmentId, RenameAttachmentRequest request, CancellationToken ct = default)
    {
        var (c, a, error) = await LoadForChangeAsync(taskId, attachmentId, ct);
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
        var oldName = a.OriginalName;
        a.Rename(newName, request.Description, request.Description is not null);
        if (newName is not null)
            db.TaskActivities.Add(TaskActivity.Create(c!.Task.Id, TaskActivityKinds.AttachmentRenamed, Me,
                TaskTexts.Data(new { id = a.Id, from = oldName, to = newName }), Now));
        await db.SaveChangesAsync(ct);
        return ToItem(a, c!, await RefsAsync([a], ct));
    }

    public async Task<Result> RemoveAsync(Guid taskId, Guid attachmentId, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length is < TaskLimits.ReasonMin or > TaskLimits.ReasonMax)
            return TaskErrors.ReasonRequired;
        var (c, a, error) = await LoadForChangeAsync(taskId, attachmentId, ct);
        if (a is null) return error!;
        if (a.IsRemoved) return AttachmentErrors.NotFound;
        if (!CanRemove(a, c!)) return AttachmentErrors.NotRemovable;
        a.Remove(Me, reason, Now);
        db.TaskActivities.Add(TaskActivity.Create(c!.Task.Id, TaskActivityKinds.AttachmentRemoved, Me,
            TaskTexts.Data(new { id = a.Id, name = a.OriginalName, reason = a.RemovalReason }), Now));
        await audit.LogAsync(AuditAction.TaskAttachmentRemoved, AuditOutcome.Success, "TaskAttachment", a.Id.ToString(),
            $"Removed a file from task {c.Task.Reference}.", newValues: new { c.Task.Reference, a.Sha256, Reason = a.RemovalReason }, ct: ct);
        return Result.Success();
    }

    public async Task<Result<AttachmentItem>> RestoreAsync(Guid taskId, Guid attachmentId, CancellationToken ct = default)
    {
        var (c, a, error) = await LoadForChangeAsync(taskId, attachmentId, ct);
        if (a is null) return error!;
        if (!a.IsRemoved) return AttachmentErrors.NotFound;
        if (!TaskPolicy.IsManager(c!.Facts, Viewer)) return TaskErrors.NotAllowed;
        if (a.PurgedAtUtc is not null || a.RemovedAtUtc!.Value.AddDays(c.Settings.AttachmentKeepRemovedDays) < Now || files.PathOf(a.StorageKey) is null)
            return AttachmentErrors.RestoreExpired;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT id FROM lawms.tasks WHERE id = {taskId} FOR UPDATE", ct);
        var active = await db.TaskAttachments.Where(x => x.TaskId == taskId && x.RemovedAtUtc == null).Select(x => new { x.Sha256, x.SizeBytes }).ToListAsync(ct);
        if (active.Any(x => x.Sha256 == a.Sha256)) return AttachmentErrors.Duplicate;
        if (active.Count >= TaskLimits.MaxActiveFilesPerTask) return Error.Conflict("Attachment.TaskFileLimit", "This task has the most files allowed.");
        if (active.Sum(x => x.SizeBytes) + a.SizeBytes > (long)TaskLimits.TaskQuotaMb * 1024 * 1024)
            return Error.Conflict("Attachment.TaskQuotaExceeded", "This task has no space left for this file.");
        a.Restore();
        db.TaskActivities.Add(TaskActivity.Create(c.Task.Id, TaskActivityKinds.AttachmentRestored, Me,
            TaskTexts.Data(new { id = a.Id, name = a.OriginalName }), Now));
        await audit.LogAsync(AuditAction.TaskAttachmentRestored, AuditOutcome.Success, "TaskAttachment", a.Id.ToString(),
            $"Restored a file on task {c.Task.Reference}.", newValues: new { c.Task.Reference, a.Sha256 }, ct: ct);
        await tx.CommitAsync(ct);
        return ToItem(a, c, await RefsAsync([a], ct));
    }

    // ── helpers ──

    private async Task<Ctx?> LoadAsync(Guid taskId, CancellationToken ct)
    {
        var task = await access.Visible(db.Tasks.AsNoTracking(), Viewer).Include(t => t.Participants).Include(t => t.Reviewers)
            .AsSplitQuery().FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null) return null;
        WorkItem? item = task.WorkItemId is { } wi ? await db.WorkItems.AsNoTracking().Include(w => w.People).FirstOrDefaultAsync(w => w.Id == wi, ct) : null;
        var settings = await settingsStore.GetAsync(ct);
        var facts = new TaskFacts(task.Status, task.IsArchived || item?.IsArchived == true, task.IsStandalone, task.IsSubtask, false,
            task.CreatedById, task.AssigneeId, item?.OwnerId, item?.IsOnItem(Me) == true, task.IsParticipant(Me), task.IsInReviewGroup(Me),
            task.RequiresReview, settings.AttachmentsEnabled, item is not null && WorkItemStatuses.IsFinished(item.Status),
            await Routings.TaskDelegation.IsActiveDelegateAsync(db, task.Id, Me, ct));
        return new Ctx(task, item, facts, settings);
    }

    private async Task<(Ctx? Ctx, TaskAttachment? Attachment, Error? Error)> LoadForChangeAsync(Guid taskId, Guid attachmentId, CancellationToken ct)
    {
        var c = await LoadAsync(taskId, ct);
        if (c is null) return (null, null, TaskErrors.NotFound);
        if (c.Facts.IsArchived) return (null, null, TaskErrors.Archived);
        if (!c.Task.IsOpen) return (null, null, TaskErrors.InvalidTransition);   // TA10: done / cancelled tasks keep files read-only
        var a = await db.TaskAttachments.FirstOrDefaultAsync(x => x.Id == attachmentId && x.TaskId == taskId && x.PurgedAtUtc == null, ct);
        return a is null ? (null, null, AttachmentErrors.NotFound) : (c, a, null);
    }

    /// <summary>TA11: assignee, task managers (creator, item owner) and the review group while in review.</summary>
    private static IEnumerable<Guid> AttachmentAudience(Ctx c)
    {
        var to = new List<Guid> { c.Task.CreatedById };
        if (c.Task.AssigneeId is { } a) to.Add(a);
        if (c.Item is not null) to.Add(c.Item.OwnerId);
        if (c.Task.Status == TaskStatuses.InReview) to.AddRange(c.Task.Reviewers.Select(r => r.UserId));
        return to.Distinct();
    }

    private bool Editable(Ctx c) => !c.Facts.IsArchived && c.Task.IsOpen;

    private bool CanRename(TaskAttachment a, Ctx c) =>
        Editable(c) && !a.IsRemoved && (a.UploadedById == Me || TaskPolicy.IsManager(c.Facts, Viewer));

    private bool CanRemove(TaskAttachment a, Ctx c) =>
        Editable(c) && !a.IsRemoved
        && (TaskPolicy.IsManager(c.Facts, Viewer) || (a.UploadedById == Me && a.UploadedAtUtc.AddHours(TaskLimits.AuthorRemoveHours) > Now));

    private AttachmentItem ToItem(TaskAttachment a, Ctx c, IReadOnlyDictionary<Guid, UserReference> refs)
    {
        var downloadable = !a.IsRemoved && (a.ScanStatus != WorkItemAttachment.ScanPending || a.UploadedById == Me);
        return new AttachmentItem(a.Id, a.OriginalName, a.Kind, a.SizeBytes, a.Sha256, a.Description, a.ScanStatus,
            refs.GetValueOrDefault(a.UploadedById), a.UploadedAtUtc, downloadable,
            downloadable && a.Kind is AttachmentKinds.Pdf or AttachmentKinds.Image, CanRename(a, c), CanRemove(a, c),
            a.IsRemoved && Editable(c) && TaskPolicy.IsManager(c.Facts, Viewer) && a.RemovedAtUtc!.Value.AddDays(c.Settings.AttachmentKeepRemovedDays) > Now,
            a.RemovedAtUtc, a.RemovedById is { } r ? refs.GetValueOrDefault(r) : null, a.RemovalReason);
    }

    private Task<Dictionary<Guid, UserReference>> RefsAsync(IReadOnlyList<TaskAttachment> rows, CancellationToken ct) =>
        People.RefsAsync(db, rows.Select(r => r.UploadedById).Concat(rows.Where(r => r.RemovedById != null).Select(r => r.RemovedById!.Value)), ct);

    private static long MaxFileBytes(WorkItemSettings s) => (long)Math.Min(s.AttachmentMaxFileMb, WorkItemLimits.MaxFileMbCeiling) * 1024 * 1024;

    private static AttachmentLimits Limits(WorkItemSettings s, long used, int count) => new(
        s.AttachmentsEnabled,
        [.. AttachmentKinds.All.Where(k => !s.AttachmentDisabledKinds.Contains(k.Key)).SelectMany(k => k.Extensions)],
        MaxFileBytes(s), Math.Min(s.AttachmentMaxFilesPerUpload, WorkItemLimits.MaxFilesPerUploadCeiling), TaskLimits.MaxActiveFilesPerTask,
        (long)TaskLimits.TaskQuotaMb * 1024 * 1024, used, count);

    private static UploadRejection Reject(string name, Error e) => new(name, e.Code, e.Description);
}
