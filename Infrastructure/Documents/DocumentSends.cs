using Application.Abstractions.Notifications;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.Routings;

namespace Infrastructure.Documents;

/// <summary>
/// The sends (routings) of documents (feature 11, 03-design §9, §10, LK6): who a sender may add as a reader, and what ends an open send.
/// Nobody ever joins a work item because of a document. The "access changed" methods ask who sees the document now, so they save what
/// is pending first, and need the caller's transaction, like the archive of a record. The archive of a document never saves.
/// </summary>
internal sealed class DocumentSends(
    ApplicationDbContext db, IWorkItemAccess itemAccess, IDocumentAccess access, DocumentRecords records, RoutingSubjects subjects, RoutingEffects effects,
    INotificationPublisher publisher, IAuditService audit, TimeProvider time)
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    // ── recipients (§10) ──

    /// <summary>DR16: only someone who may change the people of the document gives access to it by sending it.</summary>
    public async Task<bool> MayAddReadersAsync(Guid documentId, CancellationToken ct)
    {
        var viewer = itemAccess.CurrentViewer;
        var d = await access.Visible(db.Documents.AsNoTracking(), viewer).FirstOrDefaultAsync(x => x.Id == documentId, ct);
        if (d is null) return false;
        var record = d.Link is { } link ? await records.LoadAsync(link.Kind, link.RecordId, viewer, ct) : null;
        return DocumentPolicy.CanChangePeople(await DocumentTexts.FactsAsync(db, d, record, viewer, ct), viewer);
    }

    /// <summary>
    /// Adds the confirmed recipients to the named people. The caller holds the document's lock and has checked
    /// <see cref="MayAddReadersAsync"/> and the people under it.
    /// </summary>
    public async Task<Result> AddReadersAsync(RoutingSubject s, IReadOnlyList<Guid> people, CancellationToken ct)
    {
        var me = itemAccess.CurrentViewer.UserId;
        var d = await db.Documents.Include(x => x.People).FirstAsync(x => x.Id == s.Id, ct);
        if (d.People.Count + people.Count > DocumentLimits.MaxPeople) return DocumentErrors.PersonNotAllowed;
        var added = people.Where(u => d.AddPerson(u, me, Now)).ToList();
        if (added.Count == 0) return Result.Success();
        db.Entry(d).Property(x => x.LastVersion).IsModified = true;   // the row version moves with the people (OD19)
        db.DocumentActivities.Add(DocumentActivity.Create(d.Id, DocumentActivityKinds.PeopleChanged, me,
            await DocumentTexts.PeopleDataAsync(db, added, [], d.Audience, null, ct), Now));
        publisher.Publish(new NotificationRequest(NotificationTypes.DocumentPersonAdded, RecipientSpec.Users(added), me, DocumentTexts.Subject(d),
            DocumentTexts.AccessParams(d, s.Confidentiality)));
        await audit.LogAsync(AuditAction.DocumentPeopleChanged, AuditOutcome.Success, DocumentTexts.EntityName, d.Id.ToString(),
            $"Changed the people of document {d.Reference}.",
            newValues: new { d.Reference, d.Audience, Added = added, Removed = Array.Empty<Guid>(), BySending = true }, ct: ct);
        return Result.Success();
    }

    // ── who can no longer see it (LK6) ──

    /// <summary>People, level or link changed: sends to people who can no longer see the document end with <c>access_removed</c>.</summary>
    public async Task OnAccessChangedAsync(Document document, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        await EndLostAsync(Open().Where(r => r.SubjectId == document.Id), ct);
    }

    /// <summary>The document got its record: what was sent before belongs to that record's work item from now on.</summary>
    public async Task OnLinkedAsync(Document document, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        await MoveAsync([document.Id], document.WorkItemId, ct);
        await EndLostAsync(Open().Where(r => r.SubjectId == document.Id), ct);
    }

    /// <summary>The people or the level of a record changed: the same for every document that goes with it.</summary>
    public async Task OnRecordAccessChangedAsync(string kind, Guid recordId, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        await EndLostAsync(OpenOf(kind, recordId), ct);
    }

    /// <summary>
    /// C5: a letter and its replies moved to a work item, and their documents go with them, also the ones the caller can't see. The
    /// letters and the item's new people must be part of what is saved here.
    /// </summary>
    public async Task OnLettersLinkedAsync(IReadOnlyCollection<Guid> letterIds, Guid workItemId, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        var letters = letterIds.ToList();
        var documents = db.Documents.Where(d => d.CorrespondenceId != null && letters.Contains(d.CorrespondenceId.Value));
        await documents.ExecuteUpdateAsync(u => u.SetProperty(d => d.WorkItemId, workItemId), ct);
        var ids = await documents.Select(d => d.Id).ToListAsync(ct);
        if (ids.Count == 0) return;
        await MoveAsync(ids, workItemId, ct);
        await EndLostAsync(Open().Where(r => ids.Contains(r.SubjectId)), ct);
    }

    // ── archive (§9) ──

    /// <summary>Open sends of an archived document end with <c>record_archived</c>.</summary>
    public async Task OnArchivedAsync(Document document, string reason, CancellationToken ct) =>
        await EndAsync(await LockedAsync(Open().Where(r => r.SubjectId == document.Id), ct), RoutingCancelCauses.RecordArchived, reason, ct);

    /// <summary>
    /// The documents of an archived record are read-only. After the archive is saved and in its transaction: the saved row has waited for a send
    /// that held the record, so that send is seen here. (A work item: the inbox has ended what was open before.)
    /// </summary>
    public async Task OnRecordArchivedAsync(string kind, Guid recordId, string? reason, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        await EndAsync(await LockedAsync(OpenOf(kind, recordId), ct), RoutingCancelCauses.RecordArchived, reason, ct);
        await db.SaveChangesAsync(ct);
    }

    // ── helpers ──

    private IQueryable<Routing> Open() => db.Routings.Where(r => r.SubjectKind == RoutingSubjectKinds.Document
        && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction));

    private IQueryable<Routing> OpenOf(string kind, Guid recordId)
    {
        var ids = db.Documents.Where(DocumentTexts.OfRecord(kind, recordId)).Select(d => d.Id);
        return Open().Where(r => ids.Contains(r.SubjectId));
    }

    private async Task MoveAsync(List<Guid> documentIds, Guid? workItemId, CancellationToken ct)
    {
        await db.Routings.Where(r => r.SubjectKind == RoutingSubjectKinds.Document && documentIds.Contains(r.SubjectId))
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.WorkItemId, workItemId), ct);
        await db.RoutingSends.Where(s => s.SubjectKind == RoutingSubjectKinds.Document && documentIds.Contains(s.SubjectId))
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.WorkItemId, workItemId), ct);
    }

    /// <summary>Locked first, so a recipient who marks one as read at this moment doesn't make the whole change fail.</summary>
    private async Task<List<Routing>> LockedAsync(IQueryable<Routing> open, CancellationToken ct)
    {
        var ids = await open.Select(r => r.Id).ToArrayAsync(ct);
        if (ids.Length == 0) return [];
        await db.Database.ExecuteSqlAsync($"SELECT id FROM lawms.routings WHERE id = ANY({ids}) ORDER BY id FOR UPDATE", ct);
        return await Open().Where(r => ids.Contains(r.Id)).ToListAsync(ct);
    }

    private async Task EndLostAsync(IQueryable<Routing> open, CancellationToken ct)
    {
        var lost = new List<Routing>();
        foreach (var sends in (await LockedAsync(open, ct)).GroupBy(r => r.SubjectId))
        {
            var seers = await access.WhoCanSeeAsync(sends.Key, sends.Select(r => r.ToUserId), ct);
            lost.AddRange(sends.Where(r => !seers.Contains(r.ToUserId)));
        }
        await EndAsync(lost, RoutingCancelCauses.AccessRemoved, null, ct);
        await db.SaveChangesAsync(ct);
    }

    private async Task EndAsync(List<Routing> open, string cause, string? reason, CancellationToken ct)
    {
        if (open.Count == 0) return;
        var loaded = await subjects.LoadManyAsync(open.Select(r => (r.SubjectKind, r.SubjectId)), ct);
        foreach (var r in open)
        {
            if (loaded.TryGetValue((r.SubjectKind, r.SubjectId), out var s))
                await effects.CancelByRecordAsync(r, s, cause, reason, ct);
        }
    }
}
