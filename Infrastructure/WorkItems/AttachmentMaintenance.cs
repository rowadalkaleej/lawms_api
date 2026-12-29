using Application.Abstractions.Files;
using Application.Interfaces;
using Infrastructure.Files;
using Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.WorkItems;

/// <summary>
/// Attachment jobs (09 §5, §9): purge removed files after the keep period, delete orphan files and stale quarantine
/// files, re-hash a sample to prove integrity, and scan files kept as "pending" while the scanner was down.
/// </summary>
internal sealed class AttachmentMaintenance(
    ApplicationDbContext db,
    IAttachmentFileStore files,
    IVirusScanner scanner,
    IOptions<AntivirusOptions> antivirus,
    WorkItemSettingsStore settingsStore,
    IAuditService audit,
    TimeProvider time,
    ILogger<AttachmentMaintenance> logger)
{
    public static readonly TimeSpan OrphanAge = TimeSpan.FromHours(1);
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Removed longer than the keep period: delete the file, keep the row as a tombstone. Not for documents (feature 11, C6): their
    /// versions are never removed, a withdrawn one keeps its file.
    /// </summary>
    public async Task<int> PurgeRemovedAsync(CancellationToken ct)
    {
        var settings = await settingsStore.GetAsync(ct);
        var before = Now.AddDays(-settings.AttachmentKeepRemovedDays);
        var rows = await db.WorkItemAttachments.Where(a => a.RemovedAtUtc != null && a.RemovedAtUtc < before && a.PurgedAtUtc == null)
            .OrderBy(a => a.RemovedAtUtc).Take(500).ToListAsync(ct);
        foreach (var a in rows)
        {
            files.Delete(a.StorageKey);
            a.MarkPurged(Now);
        }
        // Task files (feature 06, 10 TA4) follow the same keep period.
        var taskRows = await db.TaskAttachments.Where(a => a.RemovedAtUtc != null && a.RemovedAtUtc < before && a.PurgedAtUtc == null)
            .OrderBy(a => a.RemovedAtUtc).Take(500).ToListAsync(ct);
        foreach (var a in taskRows)
        {
            files.Delete(a.StorageKey);
            a.MarkPurged(Now);
        }
        // Report files (feature 09, Q13) follow the same keep period.
        var reportRows = await db.ReportAttachments.Where(a => a.RemovedAtUtc != null && a.RemovedAtUtc < before && a.PurgedAtUtc == null)
            .OrderBy(a => a.RemovedAtUtc).Take(500).ToListAsync(ct);
        foreach (var a in reportRows)
        {
            files.Delete(a.StorageKey);
            a.MarkPurged(Now);
        }
        // Letter files (feature 10, Q14) follow the same keep period.
        var letterRows = await db.LetterAttachments.Where(a => a.RemovedAtUtc != null && a.RemovedAtUtc < before && a.PurgedAtUtc == null)
            .OrderBy(a => a.RemovedAtUtc).Take(500).ToListAsync(ct);
        foreach (var a in letterRows)
        {
            files.Delete(a.StorageKey);
            a.MarkPurged(Now);
        }
        await db.SaveChangesAsync(ct);
        return rows.Count + taskRows.Count + reportRows.Count + letterRows.Count;
    }

    /// <summary>Deleted work items (11 D9): delete the files listed in the tombstone that are still on disk, then mark it done.</summary>
    public async Task<int> PurgeDeletedRecordFilesAsync(CancellationToken ct)
    {
        var rows = await db.DeletedRecords.Where(d => d.FilesPurgedAtUtc == null).OrderBy(d => d.DeletedAtUtc).Take(200).ToListAsync(ct);
        var done = 0;
        foreach (var record in rows)
        {
            var ok = true;
            foreach (var key in DeletedRecordFiles.Keys(record.Summary))
            {
                try { files.Delete(key); }
                catch (IOException e) { ok = false; logger.LogWarning(e, "Could not delete file {Key} of deleted record {Id}", key, record.Id); }
            }
            if (!ok) continue;
            record.MarkFilesPurged(Now);
            done++;
        }
        await db.SaveChangesAsync(ct);
        return done;
    }

    /// <summary>
    /// Files without a row (a save failed after the move) and quarantine left-overs, older than an hour. Every table that
    /// stores a <c>storage_key</c> must be listed here: a file whose owner is not listed is deleted as an orphan.
    /// </summary>
    public async Task<int> DeleteOrphansAsync(CancellationToken ct)
    {
        var deleted = files.DeleteStaleTemp(OrphanAge);
        var keys = files.StoredKeysOlderThan(OrphanAge);
        foreach (var chunk in keys.Chunk(500))
        {
            var list = chunk.ToList();
            var known = await db.WorkItemAttachments.AsNoTracking().Where(a => list.Contains(a.StorageKey) && a.PurgedAtUtc == null)
                .Select(a => a.StorageKey).ToListAsync(ct);
            // Task files (feature 06, 10 TA9) share the store.
            known.AddRange(await db.TaskAttachments.AsNoTracking().Where(a => list.Contains(a.StorageKey) && a.PurgedAtUtc == null)
                .Select(a => a.StorageKey).ToListAsync(ct));
            // Report files (feature 09, Q13) share the store too.
            known.AddRange(await db.ReportAttachments.AsNoTracking().Where(a => list.Contains(a.StorageKey) && a.PurgedAtUtc == null)
                .Select(a => a.StorageKey).ToListAsync(ct));
            // Letter files (feature 10, C10) share the store too.
            known.AddRange(await db.LetterAttachments.AsNoTracking().Where(a => list.Contains(a.StorageKey) && a.PurgedAtUtc == null)
                .Select(a => a.StorageKey).ToListAsync(ct));
            // Versions of documents (feature 11, C6) share the store too, withdrawn ones included.
            known.AddRange(await db.DocumentVersions.AsNoTracking().Where(v => list.Contains(v.StorageKey) && v.PurgedAtUtc == null)
                .Select(v => v.StorageKey).ToListAsync(ct));
            foreach (var key in list.Except(known))
            {
                files.Delete(key);
                deleted++;
                logger.LogWarning("Deleted orphan attachment file {Key}", key);
            }
        }
        return deleted;
    }

    /// <summary>
    /// Re-hashes <paramref name="sample"/> random files of all five owners (work items, tasks, reports, letters, documents); a mismatch or
    /// a missing file is a security event.
    /// </summary>
    public async Task<int> CheckIntegrityAsync(int sample, CancellationToken ct)
    {
        var rows = await db.WorkItemAttachments.AsNoTracking().Where(a => a.PurgedAtUtc == null)
                .Select(a => new { Entity = "WorkItemAttachment", a.Id, OwnerId = a.WorkItemId, a.StorageKey, a.Sha256 })
            .Concat(db.TaskAttachments.AsNoTracking().Where(a => a.PurgedAtUtc == null)
                .Select(a => new { Entity = "TaskAttachment", a.Id, OwnerId = a.TaskId, a.StorageKey, a.Sha256 }))
            .Concat(db.ReportAttachments.AsNoTracking().Where(a => a.PurgedAtUtc == null)
                .Select(a => new { Entity = "ReportAttachment", a.Id, OwnerId = a.ReportId, a.StorageKey, a.Sha256 }))
            .Concat(db.LetterAttachments.AsNoTracking().Where(a => a.PurgedAtUtc == null)
                .Select(a => new { Entity = "CorrespondenceAttachment", a.Id, OwnerId = a.LetterId, a.StorageKey, a.Sha256 }))
            .Concat(db.DocumentVersions.AsNoTracking().Where(v => v.PurgedAtUtc == null)
                .Select(v => new { Entity = "DocumentVersion", v.Id, OwnerId = v.DocumentId, v.StorageKey, v.Sha256 }))
            .OrderBy(a => EF.Functions.Random()).Take(sample).ToListAsync(ct);
        var bad = 0;
        foreach (var r in rows)
        {
            var hash = await files.HashAsync(r.StorageKey, ct);
            if (hash == r.Sha256) continue;
            bad++;
            await audit.LogAsync(AuditAction.AttachmentIntegrityFailed, AuditOutcome.Failure, r.Entity, r.Id.ToString(),
                "A stored file does not match its recorded hash.", newValues: new { r.OwnerId, Expected = r.Sha256, Found = hash ?? "missing" },
                failureReason: hash is null ? "missing" : "hash_mismatch", ct: ct);
        }
        return bad;
    }

    /// <summary>
    /// Optional mode: scan files kept while the scanner was down, for all five owners. Infected files are removed and reported; a
    /// document then falls back to its newest version left. Stops as soon as the scanner is unavailable again.
    /// </summary>
    public async Task<int> RescanPendingAsync(CancellationToken ct)
    {
        if (antivirus.Value.Mode == AntivirusOptions.ModeOff || scanner.Engine is null)
            return 0;
        var pending = new List<PendingFile>();
        pending.AddRange((await db.WorkItemAttachments.Where(a => a.ScanStatus == WorkItemAttachment.ScanPending && a.PurgedAtUtc == null)
            .OrderBy(a => a.UploadedAtUtc).Take(100).ToListAsync(ct))
            .Select(a => new PendingFile("WorkItemAttachment", a.Id, a.WorkItemId, a.StorageKey, a.Sha256, a.MarkScanned, a.MarkPurged)));
        pending.AddRange((await db.TaskAttachments.Where(a => a.ScanStatus == WorkItemAttachment.ScanPending && a.PurgedAtUtc == null)
            .OrderBy(a => a.UploadedAtUtc).Take(100).ToListAsync(ct))
            .Select(a => new PendingFile("TaskAttachment", a.Id, a.TaskId, a.StorageKey, a.Sha256, a.MarkScanned, a.MarkPurged)));
        pending.AddRange((await db.ReportAttachments.Where(a => a.ScanStatus == WorkItemAttachment.ScanPending && a.PurgedAtUtc == null)
            .OrderBy(a => a.UploadedAtUtc).Take(100).ToListAsync(ct))
            .Select(a => new PendingFile("ReportAttachment", a.Id, a.ReportId, a.StorageKey, a.Sha256, a.MarkScanned, a.MarkPurged)));
        pending.AddRange((await db.LetterAttachments.Where(a => a.ScanStatus == WorkItemAttachment.ScanPending && a.PurgedAtUtc == null)
            .OrderBy(a => a.UploadedAtUtc).Take(100).ToListAsync(ct))
            .Select(a => new PendingFile("CorrespondenceAttachment", a.Id, a.LetterId, a.StorageKey, a.Sha256, a.MarkScanned, a.MarkPurged)));
        var done = 0;
        foreach (var a in pending)
        {
            var path = files.PathOf(a.StorageKey);
            if (path is null) continue;
            var scan = await scanner.ScanAsync(path, ct);
            if (scan.Outcome == ScanOutcome.Unavailable) break;
            if (scan.Outcome == ScanOutcome.Infected)
            {
                files.Delete(a.StorageKey);
                a.MarkPurged(Now);
                await LogInfectedAsync(a.Entity, a.Id, a.OwnerId, a.Sha256, scan, ct);
            }
            else
            {
                a.MarkScanned(scan.Engine, Now);
                await db.SaveChangesAsync(ct);
            }
            done++;
        }
        return done + await RescanDocumentsAsync(ct);
    }

    /// <summary>
    /// The versions of documents (feature 11). Only ids are kept while a file is scanned: a version may be added or withdrawn, or its document
    /// deleted, meanwhile. The rows are read under the document's lock, which keeps the current version right.
    /// </summary>
    private async Task<int> RescanDocumentsAsync(CancellationToken ct)
    {
        var pending = await db.DocumentVersions.Where(v => v.ScanStatus == WorkItemAttachment.ScanPending && v.PurgedAtUtc == null)
            .OrderBy(v => v.UploadedAtUtc).Take(100).Select(v => new { v.Id, v.DocumentId, v.StorageKey }).ToListAsync(ct);
        var done = 0;
        foreach (var p in pending)
        {
            var path = files.PathOf(p.StorageKey);
            if (path is null) continue;
            var scan = await scanner.ScanAsync(path, ct);
            if (scan.Outcome == ScanOutcome.Unavailable) break;

            db.ChangeTracker.Clear();   // everything before this is saved; nothing read earlier may answer for the rows below
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await Documents.DocumentLocks.LockAsync(db, [p.DocumentId], ct);
            var document = await db.Documents.FirstOrDefaultAsync(d => d.Id == p.DocumentId, ct);
            var versions = await db.DocumentVersions.Where(v => v.DocumentId == p.DocumentId).ToListAsync(ct);
            var version = versions.Find(v => v.Id == p.Id);
            if (document is null || version is null) continue;   // deleted meanwhile, its file with it
            if (scan.Outcome == ScanOutcome.Infected)
            {
                files.Delete(version.StorageKey);
                version.MarkPurged(Now);
                document.PickCurrentVersion(versions);
                await LogInfectedAsync("DocumentVersion", version.Id, document.Id, version.Sha256, scan, ct);
            }
            else
            {
                version.MarkScanned(scan.Engine, Now);
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            done++;
        }
        return done;
    }

    private Task LogInfectedAsync(string entity, Guid id, Guid ownerId, string sha256, ScanResult scan, CancellationToken ct) =>
        audit.LogAsync(AuditAction.AttachmentRejectedInfected, AuditOutcome.Failure, entity, id.ToString(),
            "A file kept while the scanner was down was found infected and deleted.",
            newValues: new { OwnerId = ownerId, Sha256 = sha256, scan.Signature }, failureReason: "infected", ct: ct);

    /// <summary>One attachment waiting for the scanner, whatever record owns it.</summary>
    private sealed record PendingFile(
        string Entity, Guid Id, Guid OwnerId, string StorageKey, string Sha256, Action<string, DateTime> MarkScanned, Action<DateTime> MarkPurged);
}

/// <summary>Runs the attachment jobs every hour (integrity sample each run). Off when Attachments:MaintenanceEnabled is false.</summary>
internal sealed class AttachmentMaintenanceService(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider time,
    ILogger<AttachmentMaintenanceService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Attachments:MaintenanceEnabled", true))
            return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromHours(1), time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var jobs = scope.ServiceProvider.GetRequiredService<AttachmentMaintenance>();
                await jobs.RescanPendingAsync(stoppingToken);
                await jobs.DeleteOrphansAsync(stoppingToken);
                await jobs.PurgeRemovedAsync(stoppingToken);
                await jobs.PurgeDeletedRecordFilesAsync(stoppingToken);
                await jobs.CheckIntegrityAsync(configuration.GetValue("Attachments:IntegritySamplePerHour", 20), stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Attachment maintenance failed; it will run again in an hour");
            }
        }
    }
}

/// <summary>Reads the tombstone summary JSON (11 §4). Storage keys stay server-side: the API shows hashes and sizes only.</summary>
internal static class DeletedRecordFiles
{
    public static IEnumerable<string> Keys(string summary) =>
        Files(summary).Select(f => f.Key).Where(k => !string.IsNullOrEmpty(k))!;

    public static IReadOnlyList<(string Sha256, long Size, string? Key)> Files(string summary)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(summary);
        if (!doc.RootElement.TryGetProperty("files", out var list) || list.ValueKind != System.Text.Json.JsonValueKind.Array)
            return [];
        return [.. list.EnumerateArray().Select(f => (
            f.TryGetProperty("sha256", out var h) ? h.GetString() ?? "" : "",
            f.TryGetProperty("size", out var s) ? s.GetInt64() : 0L,
            f.TryGetProperty("key", out var k) ? k.GetString() : null))];
    }

    public static int Int(string summary, string name)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(summary);
        return doc.RootElement.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : 0;
    }

    public static string? Text(string summary, string name)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(summary);
        return doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
    }

    public static long Long(string summary, string name)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(summary);
        return doc.RootElement.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;
    }
}
