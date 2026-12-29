using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Files;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.Reports;
using Infrastructure.Tasks;
using Infrastructure.WorkItems;
using Npgsql;

namespace Infrastructure.Documents;

/// <summary>The archive data and reference of the record a document is deleted with (RV1, DR14).</summary>
internal sealed record DocumentParent(string Reference, DateTime ArchivedAtUtc, Guid ArchivedById, string ArchiveReason);

/// <summary>
/// The only code that deletes documents (03-design §8, §9), on their own or with their record. Runs in the caller's transaction and
/// writes a tombstone for each document with the storage keys of all its versions, because the hourly job reads them from there. The files
/// go after the caller's commit: <see cref="RemoveFilesAsync"/>.
/// </summary>
internal sealed class DocumentRemoval(
    ApplicationDbContext db, ICurrentUser currentUser, IWorkItemAccess itemAccess, DocumentRecords records, IAttachmentFileStore files,
    IAuditService audit, TimeProvider time, ILogger<DocumentRemoval> logger)
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private readonly List<(DeletedRecord Tombstone, IReadOnlyList<string> Keys)> _removed = [];

    /// <summary>
    /// Deletes these documents and returns how many went. A document under legal hold stays (layer 2 of 03-design §8): the statement
    /// skips it, whatever an earlier check said, and the foreign key then refuses to delete its record.
    /// </summary>
    public async Task<int> DeleteAsync(IReadOnlyCollection<Guid> documentIds, string reason, DocumentParent? parent, CancellationToken ct)
    {
        var ids = documentIds.ToList();
        if (ids.Count == 0) return 0;
        await DocumentLocks.LockAsync(db, ids, ct);
        var documents = await db.Documents.AsNoTracking().Include(d => d.People).Where(d => ids.Contains(d.Id)).OrderBy(d => d.Id).ToListAsync(ct);
        var versions = (await db.DocumentVersions.AsNoTracking().Where(v => ids.Contains(v.DocumentId)).OrderBy(v => v.Number).ToListAsync(ct)).ToLookup(v => v.DocumentId);
        var categoryIds = documents.Select(d => d.CategoryId).Distinct().ToList();
        var categories = await db.LookupItems.AsNoTracking().Where(l => categoryIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Code, ct);
        var linked = await records.LoadManyAsync(documents.Where(d => d.Link is not null).Select(d => (d.Link!.Kind, d.Link.RecordId)), itemAccess.CurrentViewer, ct);

        await RemoveTracesAsync(ids, ct);
        // Versions, people and history go with the row (FK cascade).
        await db.Documents.Where(d => ids.Contains(d.Id) && d.LegalHoldAtUtc == null).ExecuteDeleteAsync(ct);
        var kept = await db.Documents.Where(d => ids.Contains(d.Id)).Select(d => d.Id).ToHashSetAsync(ct);

        var me = currentUser.UserId;
        foreach (var d in documents.Where(d => !kept.Contains(d.Id)))
        {
            var level = DocumentTexts.Level(d, d.Link is { } link ? linked.GetValueOrDefault((link.Kind, link.RecordId)) : null);
            var own = versions[d.Id].ToList();
            var bytes = own.Sum(v => v.SizeBytes);
            // "attachments", "bytes" and "files" are what the Deleted records page and the purge job read.
            var summary = DocumentTexts.Data(new
            {
                people = d.People.Count, versions = own.Count, attachments = own.Count, bytes, deletedWith = parent?.Reference,
                files = own.Select(v => new { number = v.Number, sha256 = v.Sha256, size = v.SizeBytes, key = v.StorageKey }),
            });
            var tombstone = DeletedRecord.ForDocument(d, level, categories.GetValueOrDefault(d.CategoryId), summary, me, reason, Now,
                parent is null ? null : (parent.ArchivedAtUtc, parent.ArchivedById, parent.ArchiveReason));
            db.DeletedRecords.Add(tombstone);
            _removed.Add((tombstone, [.. own.Select(v => v.StorageKey)]));
            // Saves the tombstone too; that is safe here, because the caller's delete transaction decides about all of it.
            await audit.LogAsync(AuditAction.DocumentDeleted, AuditOutcome.Success, DocumentTexts.EntityName, d.Id.ToString(),
                parent is null ? $"Permanently deleted document {d.Reference}." : $"Permanently deleted document {d.Reference} with {parent.Reference}.",
                newValues: new
                {
                    d.Reference, Confidentiality = level, Reason = reason.Trim(), TombstoneId = tombstone.Id, Versions = own.Count, Bytes = bytes,
                    DeletedWith = parent?.Reference,
                }, ct: ct);
        }
        return documents.Count - kept.Count;
    }

    /// <summary>Sends, their reminders and the notifications have no foreign key to the document.</summary>
    private async Task RemoveTracesAsync(List<Guid> ids, CancellationToken ct)
    {
        var routings = db.Routings.Where(r => r.SubjectKind == RoutingSubjectKinds.Document && ids.Contains(r.SubjectId));
        var routingIds = (await routings.Select(r => r.Id).ToListAsync(ct)).Select(i => i.ToString()).ToList();
        if (routingIds.Count > 0)
        {
            await db.PendingActions.Where(p => p.Kind == RoutingPendingKinds.Act && routingIds.Contains(p.SubjectId)).ExecuteDeleteAsync(ct);
            await db.Notifications.Where(n => n.SubjectKind == "routing" && routingIds.Contains(n.SubjectId!)).ExecuteDeleteAsync(ct);
        }
        await db.RoutingSends.Where(s => s.SubjectKind == RoutingSubjectKinds.Document && ids.Contains(s.SubjectId)).ExecuteDeleteAsync(ct);
        await routings.ExecuteDeleteAsync(ct);
        var subjects = ids.Select(i => i.ToString()).ToList();
        await db.Notifications.Where(n => n.SubjectKind == DocumentTexts.SubjectKind && subjects.Contains(n.SubjectId!)).ExecuteDeleteAsync(ct);
    }

    /// <summary>Only after the commit: deletes the files of what this request deleted. The hourly job finishes any that failed.</summary>
    public async Task RemoveFilesAsync(CancellationToken ct)
    {
        if (_removed.Count == 0) return;
        foreach (var (tombstone, keys) in _removed)
        {
            var ok = true;
            foreach (var key in keys)
            {
                try { files.Delete(key); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    ok = false;
                    logger.LogWarning(e, "Could not delete file {Key} of a deleted document; the job will retry", key);
                }
            }
            if (ok) tombstone.MarkFilesPurged(Now);
        }
        _removed.Clear();
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The transaction rolled back: nothing was deleted, so no file may go.</summary>
    public void Forget()
    {
        _removed.Clear();
        db.ChangeTracker.Clear();
    }
}

/// <summary>A "document added" row in the history of a work item, task, report or letter.</summary>
internal sealed record DocumentAddedRow(Guid Id, string Data)
{
    public static Guid? DocumentOf(string data)
    {
        using var json = JsonDocument.Parse(data);
        return json.RootElement.TryGetProperty("documentId", out var id) && id.TryGetGuid(out var value) ? value : null;
    }
}

/// <summary>
/// What happens to documents when their work item, task or report is deleted (feature 11, C1–C4). They go with it, each with its own
/// tombstone; one under legal hold, or one the caller can't open, stops everything. The state and level of a record are asked live (A2), so
/// changing it only matters for what was sent (<see cref="DocumentSends"/>).
/// </summary>
internal sealed class DocumentRecordHooks(
    ApplicationDbContext db, IWorkItemAccess itemAccess, IDocumentAccess access, DocumentRemoval removal, DocumentSends sends, IAuditService audit)
    : IWorkItemLifecycleHook, ITaskLifecycleHook
{
    /// <summary>Reason code when a document was added while the record was being deleted, and it isn't held.</summary>
    private const string HasDocuments = "has_documents";

    private const string OnHold = "on_hold";
    private const string HiddenDocuments = "hidden_documents";

    /// <summary>All documents that go with the record: a work item's include those on its tasks, reports and letters, a task's those on its subtasks.</summary>
    private IQueryable<Document> Of(string kind, Guid recordId) => kind == DocumentLinkKinds.Task
        ? db.Documents.AsNoTracking().Where(d => d.TaskId != null
            && db.Tasks.Where(t => t.Id == recordId || t.ParentId == recordId).Select(t => t.Id).Contains(d.TaskId.Value))
        : db.Documents.AsNoTracking().Where(DocumentTexts.OfRecord(kind, recordId));

    /// <summary>LH4: held documents by reference only, because the reader may not be allowed to see their titles.</summary>
    public async Task<IReadOnlyList<string>> HeldAsync(string kind, Guid recordId, CancellationToken ct) =>
        await Of(kind, recordId).Where(d => d.LegalHoldAtUtc != null).OrderBy(d => d.ReferenceYear).ThenBy(d => d.ReferenceNumber)
            .Select(d => d.Reference).Take(50).ToListAsync(ct);

    /// <summary>DR14: whoever deletes a record must be able to open everything that goes with it.</summary>
    public Task<bool> HasHiddenAsync(string kind, Guid recordId, CancellationToken ct)
    {
        var visible = access.Visible(db.Documents, itemAccess.CurrentViewer).Select(d => d.Id);
        return Of(kind, recordId).AnyAsync(d => !visible.Contains(d.Id), ct);
    }

    /// <summary>For the delete dialogs: how many documents go with the record, counting those the caller can open.</summary>
    public Task<int> CountAsync(string kind, Guid recordId, CancellationToken ct) =>
        access.Visible(Of(kind, recordId), itemAccess.CurrentViewer).CountAsync(ct);

    /// <summary>
    /// "Document added" rows of one record that its page leaves out, also from the total: the caller can't open the document now, whatever
    /// was true when the row was written (03-design §4). A row without the document's id is left out too.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> HiddenRowsAsync(IQueryable<DocumentAddedRow> added, CancellationToken ct)
    {
        var rows = (await added.ToListAsync(ct)).Select(r => (r.Id, Document: DocumentAddedRow.DocumentOf(r.Data))).ToList();
        if (rows.Count == 0) return [];
        var ids = rows.Where(r => r.Document is not null).Select(r => r.Document!.Value).Distinct().ToList();
        var seen = await access.Visible(db.Documents.AsNoTracking(), itemAccess.CurrentViewer).Where(d => ids.Contains(d.Id)).Select(d => d.Id).ToHashSetAsync(ct);
        return [.. rows.Where(r => r.Document is not { } d || !seen.Contains(d)).Select(r => r.Id)];
    }

    /// <summary>
    /// Runs the delete of a record. When the database refuses it because of a document (the foreign keys, or the legal hold trigger), the
    /// transaction has rolled back and the answer is the module's "delete blocked" with the held documents (C3). After a successful
    /// delete the files of its documents go. A refusal because of documents is audited here, after the rollback.
    /// </summary>
    public async Task<Result> GuardedAsync(string kind, Guid recordId, Func<Task<Result>> delete, Func<IReadOnlyList<string>, Error> blocked, CancellationToken ct)
    {
        try
        {
            var result = await delete();
            if (result.IsSuccess)
            {
                await removal.RemoveFilesAsync(ct);
                return result;
            }
            removal.Forget();
            if (result.Error.Code == DocumentErrors.HasHiddenDocuments.Code) await LogRefusalAsync(kind, recordId, HiddenDocuments, [], ct);
            else if (HeldIn(result.Error) is { Count: > 0 } blocking) await LogRefusalAsync(kind, recordId, OnHold, blocking, ct);
            return result;
        }
        catch (Exception e) when (IsRefusal(e))
        {
            removal.Forget();
            var held = await HeldAsync(kind, recordId, ct);
            await LogRefusalAsync(kind, recordId, held.Count > 0 ? OnHold : HasDocuments, held, ct);
            return blocked(held.Count > 0 ? held : [HasDocuments]);
        }
    }

    /// <summary>The held documents a guard named in "delete blocked". Other modules add reason codes of their own to the same list.</summary>
    private static List<string> HeldIn(Error error) => error.Metadata?.GetValueOrDefault("reasons") is IEnumerable<string> reasons
        ? [.. reasons.Where(r => r.StartsWith(Document.ReferencePrefix, StringComparison.Ordinal))] : [];

    /// <summary>
    /// One row about the record, by its reference. Held documents are named by reference; about hidden ones the row says nothing more,
    /// because its reader may not be allowed to know them either.
    /// </summary>
    private async Task LogRefusalAsync(string kind, Guid recordId, string why, IReadOnlyList<string> held, CancellationToken ct)
    {
        var (entity, name, references) = kind switch
        {
            DocumentLinkKinds.WorkItem => (WorkItemTexts.EntityName, "work item", db.WorkItems.Where(w => w.Id == recordId).Select(w => w.Reference)),
            DocumentLinkKinds.Task => (TaskTexts.EntityName, "task", db.Tasks.Where(t => t.Id == recordId).Select(t => t.Reference)),
            _ => (ReportTexts.EntityName, "report", db.Reports.Where(r => r.Id == recordId).Select(r => r.Reference)),
        };
        var reference = await references.FirstOrDefaultAsync(ct);
        await audit.LogAsync(AuditAction.DocumentDeleteRejected, AuditOutcome.Failure, entity, recordId.ToString(),
            $"Refused to delete {name} {reference} because of its documents.",
            newValues: held.Count > 0 ? new { Reference = reference, Held = held } : (object)new { Reference = reference }, failureReason: why, ct: ct);
    }

    private static readonly string[] ForeignKeys = ["fk_documents_work_items", "fk_documents_tasks", "fk_documents_reports", "fk_documents_correspondence"];

    /// <summary>
    /// PostgreSQL 17 and earlier report ON DELETE RESTRICT as 23503, 18 as 23001; the hold trigger raises 23001 without a constraint name (OD13).
    /// </summary>
    internal static bool IsRefusal(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is PostgresException { SqlState: PostgresErrorCodes.RestrictViolation or PostgresErrorCodes.ForeignKeyViolation } p)
                return ForeignKeys.Contains(p.ConstraintName)
                    || (p.SqlState == PostgresErrorCodes.RestrictViolation && string.IsNullOrEmpty(p.ConstraintName) && p.MessageText == "document is under legal hold");
        return false;
    }

    /// <summary>
    /// Inside the record's delete transaction, before its row goes. Deletes only documents the caller can open; one that was added a
    /// moment ago and is hidden stays, and the foreign key refuses the record.
    /// </summary>
    public async Task DeleteForRecordsAsync(string kind, Guid recordId, string reason, CancellationToken ct)
    {
        var ids = await access.Visible(Of(kind, recordId), itemAccess.CurrentViewer).Select(d => d.Id).ToListAsync(ct);
        if (ids.Count == 0) return;
        var parent = kind switch
        {
            DocumentLinkKinds.WorkItem => await db.WorkItems.AsNoTracking().Where(w => w.Id == recordId)
                .Select(w => new { w.Reference, w.ArchivedAtUtc, w.ArchivedById, w.ArchiveReason }).SingleOrDefaultAsync(ct),
            DocumentLinkKinds.Task => await db.Tasks.AsNoTracking().Where(t => t.Id == recordId)
                .Select(t => new { t.Reference, t.ArchivedAtUtc, t.ArchivedById, t.ArchiveReason }).SingleOrDefaultAsync(ct),
            _ => await db.Reports.AsNoTracking().Where(r => r.Id == recordId)
                .Select(r => new { r.Reference, r.ArchivedAtUtc, r.ArchivedById, r.ArchiveReason }).SingleOrDefaultAsync(ct),
        };
        // Gone or restored meanwhile: the service's own statement finds no archived row and rolls back.
        if (parent is not { ArchivedAtUtc: { } at, ArchivedById: { } by }) return;
        await removal.DeleteAsync(ids, reason, new DocumentParent(parent.Reference, at, by, parent.ArchiveReason ?? ""), ct);
    }

    // ── work items ──

    public Task OnDeletingAsync(Guid workItemId, string reason, CancellationToken ct = default) =>
        DeleteForRecordsAsync(DocumentLinkKinds.WorkItem, workItemId, reason, ct);

    public async Task<IReadOnlyDictionary<string, object>> DeleteSummaryAsync(Guid workItemId, CancellationToken ct = default) =>
        new Dictionary<string, object> { ["documents"] = await Of(DocumentLinkKinds.WorkItem, workItemId).CountAsync(ct) };

    /// <summary>The files of documents go through their own tombstones (<see cref="GuardedAsync"/>).</summary>
    public Task<IReadOnlyList<string>> StorageKeysAsync(Guid workItemId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>Q17: documents of a closed or cancelled item can still be edited, get versions and be approved.</summary>
    public Task OnFinishedAsync(WorkItem item, string reason, CancellationToken ct = default) => Task.CompletedTask;

    public Task<IReadOnlyList<string>> BlockingPeopleRemovalAsync(WorkItem item, IReadOnlyCollection<Guid> leaving, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>Nobody joins a work item because of a document (03-design §10).</summary>
    public Task<IReadOnlyList<Guid>> PeopleToAddOnRaiseAsync(WorkItem item, string level, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Guid>>([]);

    public Task OnChangedAsync(WorkItem item, CancellationToken ct = default) => Task.CompletedTask;

    public Task OnPeopleRemovedAsync(WorkItem item, IReadOnlyCollection<Guid> removed, CancellationToken ct = default) => Task.CompletedTask;

    public Task OnAccessChangedAsync(WorkItem item, CancellationToken ct = default) => item.IsArchived
        ? sends.OnRecordArchivedAsync(DocumentLinkKinds.WorkItem, item.Id, item.ArchiveReason, ct)
        : sends.OnRecordAccessChangedAsync(DocumentLinkKinds.WorkItem, item.Id, ct);

    // ── tasks ──

    /// <summary>The ids are one standalone task and its subtasks; the documents of all take the archive data of the task itself.</summary>
    public async Task OnDeletingAsync(IReadOnlyCollection<Guid> taskIds, string reason, CancellationToken ct = default)
    {
        var ids = taskIds.ToList();
        var root = await db.Tasks.Where(t => ids.Contains(t.Id) && t.ParentId == null).Select(t => (Guid?)t.Id).SingleOrDefaultAsync(ct);
        if (root is { } id) await DeleteForRecordsAsync(DocumentLinkKinds.Task, id, reason, ct);
    }

    public Task OnFinishedAsync(WorkTask task, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>The sends end once the archive is saved: <see cref="OnTaskArchivedAsync"/>.</summary>
    public Task OnArchivedAsync(WorkTask task, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>After the archive of a task is saved, in the same transaction.</summary>
    public Task OnTaskArchivedAsync(WorkTask task, CancellationToken ct) =>
        sends.OnRecordArchivedAsync(DocumentLinkKinds.Task, task.Id, task.ArchiveReason, ct);

    public Task OnReassignedAsync(WorkTask task, Guid? previousAssignee, bool viaRouting, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>
/// Layer 1 of legal hold (03-design §8): asked just before a work item, task or report is deleted, so the message can name the documents.
/// Registered once per kind, beside the guard that protects work items with letters.
/// </summary>
internal sealed class DocumentDeleteGuard(string recordKind, DocumentRecordHooks documents) : IDeleteGuard
{
    public string RecordKind => recordKind;

    public Task<IReadOnlyList<string>> BlockersAsync(Guid recordId, CancellationToken ct = default) => documents.HeldAsync(recordKind, recordId, ct);
}
