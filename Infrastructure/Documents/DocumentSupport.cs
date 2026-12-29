using System.Text.Json;
using Application.Abstractions.Notifications;
using Application.DTOs.Documents;
using Application.Interfaces;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Documents;

/// <summary>
/// Document visibility (03-design §4), the only place the rule lives:
/// not denied ∧ (department manager ∨ named ∨ (for the record's people ∧ on the record) ∨ (internal ∧ <c>documents.read</c> ∧ sees the
/// record)). The record's level is asked live, so raising a record hides its documents at once. Sets are IN / NOT IN sub-queries
/// (04-schema §3). A task that has not started can't have documents (LK3), so its extra rule is not needed here.
/// </summary>
internal sealed class DocumentVisibility(
    ApplicationDbContext db, IWorkItemAccess items, IReportAccess reports, ITaskAccess tasks, ICorrespondenceAccess letters, PermissionHolders holders)
    : IDocumentAccess
{
    public IQueryable<Document> Visible(IQueryable<Document> documents, WorkItemViewer viewer)
    {
        var me = viewer.UserId;
        // A denial wins over everything, full access included (OD1). A token that holds the permission has no live denial.
        if (!viewer.Has(Permissions.Documents.Read))
        {
            var denied = holders.Denials(Permissions.Documents.Read);
            documents = documents.Where(_ => !denied.Any(o => o.UserId == me));
        }
        if (viewer.FullAccess) return documents;

        var named = db.DocumentPeople.Where(p => p.UserId == me).Select(p => p.DocumentId);
        var hiddenItems = items.HiddenIds(viewer);
        var onItems = ItemsOf(viewer, Permissions.WorkItems.Read);
        var onItemsOfTasks = ItemsOf(viewer, Permissions.Tasks.Read);
        var onItemsOfReports = ItemsOf(viewer, Permissions.Reports.Read);
        var onReports = ReportsOf(viewer);
        var myLetters = letters.Visible(db.Letters, viewer.AsAssigned()).Select(l => l.Id);   // every letter is restricted: seen = assigned

        var strictItems = db.WorkItems.Where(w => w.Confidentiality != Confidentiality.Internal).Select(w => w.Id);
        var strictReports = db.Reports.Where(r => r.EffectiveLevel != Confidentiality.Internal).Select(r => r.Id);
        var reads = viewer.Has(Permissions.Documents.Read);
        var readsItems = viewer.Has(Permissions.WorkItems.Read);
        var readsTasks = viewer.Has(Permissions.Tasks.Read);
        var readsReports = viewer.Has(Permissions.Reports.Read);
        // Someone who reads work items sees every item they are on, so "on the item" already says that it is not hidden from them, and a
        // report they are on is only blocked by a restricted item they are not on. One set less to build in every query (load test).
        var blockingItems = readsItems ? strictItems : hiddenItems;

        return documents.Where(d => named.Contains(d.Id)
            || (d.Audience == DocumentAudiences.Record
                && ((d.WorkItemId != null && d.TaskId == null && d.ReportId == null && d.CorrespondenceId == null && onItems.Contains(d.WorkItemId.Value))
                    || (d.TaskId != null && d.WorkItemId != null && onItemsOfTasks.Contains(d.WorkItemId.Value)
                        && (readsItems || !hiddenItems.Contains(d.WorkItemId.Value)))
                    || (d.ReportId != null && onReports.Contains(d.ReportId.Value)
                        && (d.WorkItemId == null || !blockingItems.Contains(d.WorkItemId.Value)))
                    || (d.ReportId != null && d.WorkItemId != null && onItemsOfReports.Contains(d.WorkItemId.Value)
                        && (readsItems || !hiddenItems.Contains(d.WorkItemId.Value)))
                    || (d.CorrespondenceId != null && myLetters.Contains(d.CorrespondenceId.Value))))
            || (reads && d.Confidentiality == Confidentiality.Internal && d.CorrespondenceId == null
                && (d.WorkItemId == null || !strictItems.Contains(d.WorkItemId.Value))
                && (d.TaskId == null || readsTasks)
                && (d.ReportId == null || (readsReports && !strictReports.Contains(d.ReportId.Value)))
                && (d.WorkItemId == null || d.TaskId != null || d.ReportId != null || readsItems)));
    }

    /// <summary>The work items the viewer is on; none when an administrator denied them the module that asks (09 RR4).</summary>
    private IQueryable<Guid> ItemsOf(WorkItemViewer viewer, string permission)
    {
        var me = viewer.UserId;
        var mine = db.WorkItemPeople.Where(p => p.UserId == me);
        if (!viewer.Has(permission))
        {
            var denied = holders.Denials(permission);
            mine = mine.Where(_ => !denied.Any(o => o.UserId == me));
        }
        return mine.Select(p => p.WorkItemId);
    }

    private IQueryable<Guid> ReportsOf(WorkItemViewer viewer)
    {
        var me = viewer.UserId;
        var mine = db.ReportPeople.Where(p => p.UserId == me);
        if (!viewer.Has(Permissions.Reports.Read))
        {
            var denied = holders.Denials(Permissions.Reports.Read);
            mine = mine.Where(_ => !denied.Any(o => o.UserId == me));
        }
        return mine.Select(p => p.ReportId);
    }

    public async Task<IReadOnlySet<Guid>> WhoCanSeeAsync(Guid documentId, IEnumerable<Guid> userIds, CancellationToken ct = default)
    {
        var d = await db.Documents.AsNoTracking().Include(x => x.People).FirstOrDefaultAsync(x => x.Id == documentId, ct);
        var able = d is null ? new HashSet<Guid>() : await WhoCanBeNamedAsync(userIds, ct);
        if (d is null || able.Count == 0) return new HashSet<Guid>();
        var asked = able.ToList();
        var result = new HashSet<Guid>(asked.Where(d.IsNamed));
        result.UnionWith(await holders.FullAccessAmongAsync(asked, ct));
        if (d.Link is not { } link)
        {
            if (d.Confidentiality == Confidentiality.Internal)
                result.UnionWith(await holders.ActiveAmongAsync(Permissions.Documents.Read, asked, ct));
            return result;
        }
        if (d.Audience == DocumentAudiences.Record)
            result.UnionWith((await RecordPeopleAsync(link, ct)).Where(able.Contains));
        if (d.Confidentiality == Confidentiality.Internal && await IsInternalAsync(link, ct))
        {
            var readers = await holders.ActiveAmongAsync(Permissions.Documents.Read, asked, ct);
            result.UnionWith(link.Kind switch
            {
                DocumentLinkKinds.Task => await tasks.WhoCanSeeAsync(link.RecordId, readers, ct),
                DocumentLinkKinds.Report => await reports.WhoCanSeeAsync(link.RecordId, readers, ct),
                _ => await items.WhoCanSeeAsync(link.RecordId, readers, ct),
            });
        }
        return result;
    }

    private async Task<bool> IsInternalAsync(DocumentLink link, CancellationToken ct) =>
        link.Kind != DocumentLinkKinds.Correspondence
        && !await db.WorkItems.AnyAsync(w => w.Id == link.WorkItemId && w.Confidentiality != Confidentiality.Internal, ct)
        && (link.Kind != DocumentLinkKinds.Report || !await db.Reports.AnyAsync(r => r.Id == link.RecordId && r.EffectiveLevel != Confidentiality.Internal, ct));

    public async Task<IReadOnlySet<Guid>> RecordPeopleAsync(DocumentLink record, CancellationToken ct = default)
    {
        var onItem = await db.WorkItemPeople.AsNoTracking().Where(p => p.WorkItemId == record.WorkItemId).Select(p => p.UserId).ToListAsync(ct);
        var strictItem = await db.WorkItems.AnyAsync(w => w.Id == record.WorkItemId && w.Confidentiality != Confidentiality.Internal, ct);
        if (record.Kind == DocumentLinkKinds.Correspondence)
        {
            var people = onItem;
            if (!strictItem)   // on an internal item, or none, the letter has its own people
            {
                var letter = await db.Letters.AsNoTracking().Where(l => l.Id == record.RecordId)
                    .Select(l => new { l.ResponsibleId, l.CreatedById, l.ApproverId }).FirstOrDefaultAsync(ct);
                if (letter is null) return new HashSet<Guid>();
                people = await db.Routings.AsNoTracking().Where(r => r.SubjectKind == RoutingSubjectKinds.Correspondence && r.SubjectId == record.RecordId)
                    .Select(r => r.ToUserId).Distinct().ToListAsync(ct);
                people.AddRange([letter.ResponsibleId, letter.CreatedById, .. letter.ApproverId is { } a ? new[] { a } : []]);
            }
            return await letters.WhoCanSeeAsync(record.RecordId, people, ct);   // drops forwards that were taken back
        }

        var assigned = onItem;
        if (record.Kind == DocumentLinkKinds.Report)
        {
            var onReport = await db.ReportPeople.AsNoTracking().Where(p => p.ReportId == record.RecordId).Select(p => p.UserId).ToListAsync(ct);
            // A report never opens a restricted item its people are not on.
            assigned = strictItem ? onItem : [.. onItem, .. onReport];
        }
        var able = await holders.AssignableAmongAsync(DocumentPolicy.ReadPermission(record.Kind), true, assigned, ct);
        return strictItem && record.Kind != DocumentLinkKinds.WorkItem
            ? await holders.AssignableAmongAsync(Permissions.WorkItems.Read, true, able, ct) : able;
    }

    public async Task<IReadOnlySet<Guid>> WhoCanBeNamedAsync(IEnumerable<Guid> userIds, CancellationToken ct = default) =>
        await holders.AssignableAmongAsync(Permissions.Documents.Read, true, [.. userIds.Distinct()], ct);
}

/// <summary>Notification recipients of a document must still be able to see it at dispatch.</summary>
internal sealed class DocumentNotificationSubjectAccess(IDocumentAccess access) : INotificationSubjectAccess
{
    public string Kind => DocumentTexts.SubjectKind;

    public async Task<IReadOnlySet<Guid>> WhoCanSeeAsync(string subjectId, IReadOnlyCollection<Guid> userIds, CancellationToken ct = default) =>
        Guid.TryParse(subjectId, out var id) ? await access.WhoCanSeeAsync(id, userIds, ct) : new HashSet<Guid>();
}

/// <summary>The record a document is linked to, as the document rules need it.</summary>
/// <param name="Level">The stricter of the record's own level and its work item's.</param>
/// <param name="ItemArchived">The work item of a task, report or letter is archived.</param>
/// <param name="Seen">The viewer can open the record, module permission included.</param>
internal sealed record DocumentRecord(
    string Kind, Guid Id, string Reference, string Title, string Level, string Status, bool Archived, bool ItemArchived, Guid? WorkItemId, bool Seen)
{
    public DocumentLink Link => new(Kind, Id, WorkItemId);
    public bool ReadOnly => Archived || ItemArchived;
    public bool Open => DocumentPolicy.IsRecordOpen(Kind, Status, Archived, ItemArchived);
}

/// <summary>Loads linked records of any kind, singly or in batches, and says whether the viewer can open them.</summary>
internal sealed class DocumentRecords(
    ApplicationDbContext db, IWorkItemAccess items, ITaskAccess tasks, IReportAccess reports, ICorrespondenceAccess letters, PermissionHolders holders)
{
    public async Task<DocumentRecord?> LoadAsync(string kind, Guid id, WorkItemViewer viewer, CancellationToken ct) =>
        (await LoadManyAsync([(kind, id)], viewer, ct)).GetValueOrDefault((kind, id));

    public async Task<Dictionary<(string Kind, Guid Id), DocumentRecord>> LoadManyAsync(
        IEnumerable<(string Kind, Guid Id)> keys, WorkItemViewer viewer, CancellationToken ct)
    {
        var byKind = keys.Distinct().ToLookup(k => k.Kind, k => k.Id);
        var result = new Dictionary<(string, Guid), DocumentRecord>();
        void Add(string kind, Guid id, string reference, string title, string level, string status, bool archived, bool itemArchived, Guid? itemId, bool opens) =>
            result[(kind, id)] = new DocumentRecord(kind, id, reference, title, level, status, archived, itemArchived, itemId,
                DocumentPolicy.SeesRecord(kind, level, opens, viewer));

        var ids = byKind[DocumentLinkKinds.WorkItem].ToList();
        if (ids.Count > 0)
        {
            var seen = await items.Visible(db.WorkItems.AsNoTracking(), viewer).Where(w => ids.Contains(w.Id)).Select(w => w.Id).ToHashSetAsync(ct);
            foreach (var w in await db.WorkItems.AsNoTracking().Where(w => ids.Contains(w.Id))
                         .Select(w => new { w.Id, w.Reference, w.Title, w.Confidentiality, w.Status, Archived = w.ArchivedAtUtc != null }).ToListAsync(ct))
                Add(DocumentLinkKinds.WorkItem, w.Id, w.Reference, w.Title, w.Confidentiality, w.Status, w.Archived, false, w.Id, seen.Contains(w.Id));
        }

        ids = [.. byKind[DocumentLinkKinds.Task]];
        if (ids.Count > 0)
        {
            var seen = await tasks.Visible(db.Tasks.AsNoTracking(), viewer).Where(t => ids.Contains(t.Id)).Select(t => t.Id).ToHashSetAsync(ct);
            // The task rule asks only about the item; a denial of tasks is left to the endpoints there, and to us here.
            if (!viewer.Has(Permissions.Tasks.Read) && await holders.Denials(Permissions.Tasks.Read).AnyAsync(o => o.UserId == viewer.UserId, ct))
                seen.Clear();
            foreach (var t in await (from t in db.Tasks.AsNoTracking()
                                     where ids.Contains(t.Id)
                                     from w in db.WorkItems.Where(w => w.Id == t.WorkItemId).DefaultIfEmpty()
                                     select new
                                     {
                                         t.Id, t.Reference, t.Title, t.Status, t.WorkItemId, Archived = t.ArchivedAtUtc != null,
                                         ItemLevel = (string?)w!.Confidentiality, ItemArchived = w != null && w.ArchivedAtUtc != null,
                                     }).ToListAsync(ct))
                Add(DocumentLinkKinds.Task, t.Id, t.Reference, t.Title, t.ItemLevel ?? Confidentiality.Internal, t.Status, t.Archived, t.ItemArchived,
                    t.WorkItemId, seen.Contains(t.Id));
        }

        ids = [.. byKind[DocumentLinkKinds.Report]];
        if (ids.Count > 0)
        {
            var seen = await reports.Visible(db.Reports.AsNoTracking(), viewer).Where(r => ids.Contains(r.Id)).Select(r => r.Id).ToHashSetAsync(ct);
            foreach (var r in await (from r in db.Reports.AsNoTracking()
                                     where ids.Contains(r.Id)
                                     from w in db.WorkItems.Where(w => w.Id == r.WorkItemId).DefaultIfEmpty()
                                     select new
                                     {
                                         r.Id, r.Reference, r.Title, r.Status, r.WorkItemId, r.EffectiveLevel, Archived = r.ArchivedAtUtc != null,
                                         ItemLevel = (string?)w!.Confidentiality, ItemArchived = w != null && w.ArchivedAtUtc != null,
                                     }).ToListAsync(ct))
                Add(DocumentLinkKinds.Report, r.Id, r.Reference, r.Title, DocumentPolicy.EffectiveLevel(r.EffectiveLevel, r.ItemLevel), r.Status, r.Archived,
                    r.ItemArchived, r.WorkItemId, seen.Contains(r.Id));
        }

        ids = [.. byKind[DocumentLinkKinds.Correspondence]];
        if (ids.Count > 0)
        {
            var seen = await letters.Visible(db.Letters.AsNoTracking(), viewer).Where(l => ids.Contains(l.Id)).Select(l => l.Id).ToHashSetAsync(ct);
            foreach (var l in await (from l in db.Letters.AsNoTracking()
                                     where ids.Contains(l.Id)
                                     from w in db.WorkItems.Where(w => w.Id == l.WorkItemId).DefaultIfEmpty()
                                     select new
                                     {
                                         l.Id, l.Reference, l.Subject, l.Status, l.WorkItemId, Archived = l.ArchivedAtUtc != null,
                                         ItemArchived = w != null && w.ArchivedAtUtc != null,
                                     }).ToListAsync(ct))
                Add(DocumentLinkKinds.Correspondence, l.Id, l.Reference, l.Subject, Confidentiality.OfLetters, l.Status, l.Archived, l.ItemArchived,
                    l.WorkItemId, seen.Contains(l.Id));
        }
        return result;
    }
}

/// <summary>One counter per year (Q7). Runs inside the create transaction, so a failed upload leaves no gap.</summary>
internal sealed class DocumentReferenceGenerator(ApplicationDbContext db)
{
    public async Task<int> NextAsync(int year, CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""
            INSERT INTO lawms.document_counters (year, last_value) VALUES ({year}, 1)
            ON CONFLICT (year) DO UPDATE SET last_value = lawms.document_counters.last_value + 1
            RETURNING last_value AS "Value"
            """).ToListAsync(ct)).Single();
}

/// <summary>
/// Row locks. A command locks its document first and the record it links to second, a task or report before its work item. A letter comes
/// before the documents that are on it already, because linking a letter to a work item locks the letter and then moves its documents (C5).
/// </summary>
internal static class DocumentLocks
{
    public static Task LockAsync(ApplicationDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToArray();
        return db.Database.ExecuteSqlAsync($"SELECT id FROM lawms.documents WHERE id = ANY({list}) ORDER BY id FOR UPDATE", ct);
    }

    /// <summary>
    /// Locks a document and holds its record and that record's work item, so that neither its level, its people nor its archive state changes
    /// before the caller commits. False when the document was linked to a letter a moment ago: the letter had to be held first.
    /// </summary>
    public static async Task<bool> LockWithRecordAsync(ApplicationDbContext db, Guid id, CancellationToken ct)
    {
        var letter = await db.Documents.Where(d => d.Id == id).Select(d => d.CorrespondenceId).FirstOrDefaultAsync(ct);
        if (letter is { } letterId) await HoldRecordAsync(db, DocumentLinkKinds.Correspondence, letterId, ct);
        await LockAsync(db, [id], ct);
        var links = await db.Documents.Where(d => d.Id == id).Select(d => new { d.WorkItemId, d.TaskId, d.ReportId, d.CorrespondenceId }).FirstOrDefaultAsync(ct);
        if (links is null) return true;   // deleted: the caller finds nothing to work on
        if (links.CorrespondenceId != letter) return false;
        if (links.TaskId is { } taskId) await HoldRecordAsync(db, DocumentLinkKinds.Task, taskId, ct);
        if (links.ReportId is { } reportId) await HoldRecordAsync(db, DocumentLinkKinds.Report, reportId, ct);
        if (links.WorkItemId is { } itemId) await HoldRecordAsync(db, DocumentLinkKinds.WorkItem, itemId, ct);
        return true;
    }

    /// <summary>
    /// Holds the record as it is until the document is saved: it can't be deleted, archived or (a letter) linked to a work item in
    /// between, so <c>work_item_id</c> is always the item of the record.
    /// </summary>
    public static Task HoldRecordAsync(ApplicationDbContext db, string kind, Guid id, CancellationToken ct) => kind switch
    {
        DocumentLinkKinds.WorkItem => db.Database.ExecuteSqlAsync($"SELECT id FROM lawms.work_items WHERE id = {id} FOR SHARE", ct),
        DocumentLinkKinds.Task => db.Database.ExecuteSqlAsync($"SELECT id FROM lawms.tasks WHERE id = {id} FOR SHARE", ct),
        DocumentLinkKinds.Report => db.Database.ExecuteSqlAsync($"SELECT id FROM lawms.reports WHERE id = {id} FOR SHARE", ct),
        DocumentLinkKinds.Correspondence => db.Database.ExecuteSqlAsync($"SELECT id FROM lawms.correspondence WHERE id = {id} FOR SHARE", ct),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown link kind."),
    };
}

/// <summary>Texts, payloads and facts shared by the document services.</summary>
internal static class DocumentTexts
{
    public const string SubjectKind = "document";
    public const string EntityName = "Document";
    public const string VersionEntityName = "DocumentVersion";

    /// <summary>Scan status shown for a version whose file was found infected later and deleted.</summary>
    public const string Infected = "infected";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Link(string reference) => $"/documents/{reference}";

    public static NotificationSubject Subject(Document document) =>
        new(SubjectKind, document.Id.ToString(), document.Reference, Link(document.Reference));

    /// <summary>Template values: the title only travels for documents that are internal, record included.</summary>
    public static Dictionary<string, string> Params(Document document, string level, params (string Key, string Value)[] extra)
    {
        var p = new Dictionary<string, string> { ["ref"] = document.Reference, ["conf"] = level };
        if (level == Confidentiality.Internal)
            p["title"] = document.Title;
        foreach (var (k, v) in extra)
            p[k] = v;
        return p;
    }

    /// <summary>"You were given access" carries the reference only (09 RR6).</summary>
    public static Dictionary<string, string> AccessParams(Document document, string level)
    {
        var p = Params(document, level);
        p.Remove("title");
        return p;
    }

    public static string Data(object value) => JsonSerializer.Serialize(value, Json);

    /// <summary>Data of a "people changed" activity. Names travel with the row: someone who was removed is no longer on the page.</summary>
    public static async Task<string> PeopleDataAsync(ApplicationDbContext db, IReadOnlyList<Guid> added, IReadOnlyList<Guid> removed, string audience,
        string? reason, CancellationToken ct)
    {
        var refs = await People.RefsAsync(db, [.. added, .. removed], ct);
        object[] Names(IReadOnlyList<Guid> ids) =>
            [.. ids.Where(refs.ContainsKey).Select(u => new { userId = u, nameEn = refs[u].FullNameEn, nameAr = refs[u].FullNameAr })];
        return Data(new { added = Names(added), removed = Names(removed), audience, reason });
    }

    /// <summary>A saved copy says where it came from: <c>DOC-2026-0001 v2 - original name.pdf</c>.</summary>
    public static string DownloadName(string reference, DocumentVersion v) => $"{reference} v{v.Number} - {v.OriginalName}";

    public static string Level(Document d, DocumentRecord? record) => DocumentPolicy.EffectiveLevel(d.Confidentiality, record?.Level);

    /// <summary>The documents of one record. A work item also has those of its tasks, reports and letters.</summary>
    public static System.Linq.Expressions.Expression<Func<Document, bool>> OfRecord(string kind, Guid id) => kind switch
    {
        DocumentLinkKinds.WorkItem => d => d.WorkItemId == id,
        DocumentLinkKinds.Task => d => d.TaskId == id,
        DocumentLinkKinds.Report => d => d.ReportId == id,
        DocumentLinkKinds.Correspondence => d => d.CorrespondenceId == id,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown link kind."),
    };

    /// <summary>LK8: someone who can't open the record learns only that there is one.</summary>
    public static DocumentLinkInfo? LinkInfo(DocumentRecord? r) =>
        r is null ? null : r.Seen ? new DocumentLinkInfo(r.Kind, r.Id, r.Reference, r.Title) : new DocumentLinkInfo(Hidden: true);

    /// <summary>
    /// Being assigned allows no change (09 RR3): what a person may do because they added the document or uploaded a version still needs
    /// a permission of the module.
    /// </summary>
    public static bool ActsInModule(WorkItemViewer v) =>
        v.Has(Permissions.Documents.Read) || v.Has(Permissions.Documents.Create) || v.Has(Permissions.Documents.Manage);

    /// <summary>
    /// What the policy needs. <paramref name="d"/> was loaded through <see cref="IDocumentAccess.Visible"/>, so the viewer does see it:
    /// when nothing else explains why, they are on the record.
    /// </summary>
    public static async Task<DocumentFacts> FactsAsync(ApplicationDbContext db, Document d, DocumentRecord? record, WorkItemViewer v, CancellationToken ct)
    {
        var me = v.UserId;
        var role = d.WorkItemId is { } itemId
            ? await db.WorkItemPeople.AsNoTracking().Where(p => p.WorkItemId == itemId && p.UserId == me).Select(p => p.Role).FirstOrDefaultAsync(ct) : null;
        var named = await db.DocumentPeople.AsNoTracking().AnyAsync(p => p.DocumentId == d.Id && p.UserId == me, ct);
        var access = new DocumentAccess(d.Confidentiality, d.Audience, record?.Level, named, ViewerIsOnRecord: record is not null && !named,
            record?.Seen == true, ViewerIsDenied: false);
        return new DocumentFacts(access, d.IsArchived, record?.ReadOnly == true, d.IsOnHold, d.CreatedById == me && ActsInModule(v), role);
    }

    /// <summary>FA4: the department manager opens a document they are not assigned to.</summary>
    public static async Task<bool> OpensWithFullAccessAsync(ApplicationDbContext db, IDocumentAccess access, Guid id, WorkItemViewer v, CancellationToken ct) =>
        v.FullAccess && !await access.Visible(db.Documents.AsNoTracking(), v.AsAssigned()).AnyAsync(x => x.Id == id, ct);

    public static DocumentVersionFacts Facts(DocumentVersion x, Guid me) =>
        new(x.IsApproved, x.IsWithdrawn, x.UploadedById == me, x.Kind, x.ScanStatus, x.PurgedAtUtc is not null);

    public static bool CanWithdraw(DocumentFacts f, DocumentVersionFacts x, WorkItemViewer v) => ActsInModule(v) && DocumentPolicy.CanWithdraw(f, x, v);
}
