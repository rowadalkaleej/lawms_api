using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Documents;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;

namespace Infrastructure.Documents;

/// <summary>Document reads (05-api, 03-design §11). Every query starts from <see cref="IDocumentAccess.Visible"/>.</summary>
internal sealed class DocumentQueryService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IWorkItemAccess itemAccess,
    IDocumentAccess access,
    DocumentRecords records,
    WorkItemSettingsStore settingsStore,
    WorkingTimeStore workingTime,
    IPeopleQueryService people,
    IAuditService audit) : IDocumentQueryService
{
    private const int SectionMax = 100;
    private const int PickerMax = 50;

    private Guid Me => currentUser.UserId;
    private WorkItemViewer Viewer => itemAccess.CurrentViewer;

    private IQueryable<Document> Base() => access.Visible(db.Documents.AsNoTracking(), Viewer);

    public async Task<DocumentMeta> MetaAsync(CancellationToken ct = default)
    {
        var settings = await settingsStore.GetAsync(ct);
        var rules = DocumentFiles.Rules(settings);
        var categories = await db.LookupItems.AsNoTracking().Where(l => l.ListKey == LookupLists.DocumentCategories && l.IsActive)
            .OrderBy(l => l.SortOrder).ThenBy(l => l.NameEn).Select(l => new CategoryRef(l.Id, l.Code, l.NameEn, l.NameAr, l.Color, l.IsActive)).ToListAsync(ct);
        var v = Viewer;
        return new DocumentMeta(categories,
            new DocumentUploadLimits(settings.AttachmentsEnabled,
                [.. AttachmentKinds.All.Where(k => rules.AllowedKinds.Contains(k.Key)).SelectMany(k => k.Extensions)], rules.MaxBytes,
                DocumentLimits.MaxVersions, DocumentLimits.MaxPeople),
            v.Has(Permissions.Documents.Create), v.Has(Permissions.Documents.Manage), DocumentPolicy.HoldsByReference(v));
    }

    // ── list (§11) ──

    public async Task<Result<PagedResult<DocumentListItem>>> ListAsync(DocumentListQuery query, CancellationToken ct = default)
    {
        db.Database.SetCommandTimeout(5);
        var me = Me;
        var versions = db.DocumentVersions.AsNoTracking();
        var q = query.Archived ? Base().Where(d => d.ArchivedAtUtc != null) : Base().Where(d => d.ArchivedAtUtc == null);
        if (query.Tab == "mine") q = q.Where(d => d.CreatedById == me);
        if (query.CategoryId is { } category) q = q.Where(d => d.CategoryId == category);
        q = query.LinkedTo switch
        {
            null => q,
            DocumentLinkKinds.Task => q.Where(d => d.TaskId != null),
            DocumentLinkKinds.Report => q.Where(d => d.ReportId != null),
            DocumentLinkKinds.Correspondence => q.Where(d => d.CorrespondenceId != null),
            DocumentLinkKinds.WorkItem => q.Where(d => d.WorkItemId != null && d.TaskId == null && d.ReportId == null && d.CorrespondenceId == null),
            _ => q.Where(d => d.WorkItemId == null && d.TaskId == null && d.ReportId == null && d.CorrespondenceId == null),
        };
        if (query.WorkItemId is { } itemId)
        {
            // Filtering by an item someone can't open would tell them which documents are on it (LK8).
            var seesItem = (await records.LoadAsync(DocumentLinkKinds.WorkItem, itemId, Viewer, ct))?.Seen == true;
            q = q.Where(d => seesItem && d.WorkItemId == itemId);
        }
        if (query.OnHold is { } held) q = q.Where(d => d.LegalHoldAtUtc != null == held);
        if (query.Approved is { } approved)
        {
            var marked = versions.Where(v => v.ApprovedAtUtc != null && v.PurgedAtUtc == null).Select(v => v.DocumentId);
            q = approved ? q.Where(d => marked.Contains(d.Id)) : q.Where(d => !marked.Contains(d.Id));
        }
        if (query.From is not null || query.To is not null)   // period of the current version
        {
            var zone = (await workingTime.CalendarAsync(ct)).Zone;
            DateTime Start(DateOnly day) => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified), zone);
            var inPeriod = versions;
            if (query.From is { } from) { var start = Start(from); inPeriod = inPeriod.Where(v => v.UploadedAtUtc >= start); }
            if (query.To is { } to) { var end = Start(to.AddDays(1)); inPeriod = inPeriod.Where(v => v.UploadedAtUtc < end); }
            var current = CurrentIds(inPeriod);
            q = q.Where(d => current.Contains(d.Id));
        }
        if (!string.IsNullOrWhiteSpace(query.Q))
        {
            var term = query.Q.Trim();
            if (term.Length > 100) term = term[..100];
            const string Escape = "\\";   // without it Npgsql takes % and _ in the term as wildcards
            var like = "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            var byFileName = CurrentIds(versions.Where(v => EF.Functions.ILike(v.OriginalName, like, Escape)));
            q = q.Where(d => EF.Functions.ILike(d.Reference, like, Escape) || EF.Functions.ILike(d.Title, like, Escape)
                || (d.Description != null && EF.Functions.ILike(d.Description, like, Escape)) || byFileName.Contains(d.Id));
        }
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.PageSize, 1, 100);
        IOrderedQueryable<Document> sorted = query.Sort switch
        {
            "title" => q.OrderBy(d => d.Title).ThenBy(d => d.Id),
            "reference" => q.OrderByDescending(d => d.ReferenceYear).ThenByDescending(d => d.ReferenceNumber),
            _ => q.OrderByDescending(d => d.UpdatedAtUtc).ThenByDescending(d => d.Id),
        };
        // One pass for the total and the page: counting first ran the visibility sets and the search twice, most of the time of a list
        // (load test). The ids are 16 bytes each, and the page itself is then read by key.
        var ids = await sorted.Select(d => d.Id).ToListAsync(ct);
        var onPage = ids.Skip((int)Math.Min((page - 1L) * size, int.MaxValue)).Take(size).ToList();
        var found = await db.Documents.AsNoTracking().Where(d => onPage.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        List<Document> rows = [.. onPage.Where(found.ContainsKey).Select(id => found[id])];
        return new PagedResult<DocumentListItem>(await ToItemsAsync(rows, ct), page, size, ids.Count);
    }

    /// <summary>
    /// Documents whose current version is one of <paramref name="versions"/>. A set and not a lookup per document: the lookup made
    /// PostgreSQL overestimate and compile (JIT) every search, 100 ms each (load test).
    /// </summary>
    private IQueryable<Guid> CurrentIds(IQueryable<DocumentVersion> versions) =>
        versions.Join(db.Documents, v => new { Id = v.DocumentId, Number = (int?)v.Number }, d => new { d.Id, Number = d.CurrentVersion }, (_, d) => d.Id);

    public async Task<DocumentCounts> CountsAsync(CancellationToken ct = default)
    {
        var me = Me;
        var q = Base().Where(d => d.ArchivedAtUtc == null);
        return new DocumentCounts(await q.CountAsync(ct), await q.CountAsync(d => d.CreatedById == me, ct));
    }

    public async Task<Result<RecordDocuments>> ForRecordAsync(string linkKind, Guid recordId, CancellationToken ct = default)
    {
        if ((await records.LoadAsync(linkKind, recordId, Viewer, ct))?.Seen != true)
            return linkKind switch
            {
                DocumentLinkKinds.WorkItem => WorkItemErrors.NotFound,
                DocumentLinkKinds.Task => TaskErrors.NotFound,
                DocumentLinkKinds.Report => ReportErrors.NotFound,
                _ => CorrespondenceErrors.NotFound,
            };
        var q = Base().Where(DocumentTexts.OfRecord(linkKind, recordId));
        // Archived documents stay on the page of their record, after the others (03-design §9).
        var rows = await q.OrderBy(d => d.ArchivedAtUtc != null).ThenByDescending(d => d.UpdatedAtUtc).ThenByDescending(d => d.Id).Take(SectionMax).ToListAsync(ct);
        return new RecordDocuments(await ToItemsAsync(rows, ct), rows.Count < SectionMax ? rows.Count : await q.CountAsync(ct));
    }

    private async Task<IReadOnlyList<DocumentListItem>> ToItemsAsync(IReadOnlyList<Document> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var ids = rows.Select(d => d.Id).ToList();
        var current = await (from v in db.DocumentVersions.AsNoTracking()
                             join d in db.Documents on v.DocumentId equals d.Id
                             where ids.Contains(d.Id) && v.Number == d.CurrentVersion
                             select new { v.DocumentId, v.Kind, v.UploadedById }).ToDictionaryAsync(v => v.DocumentId, ct);
        var approved = await db.DocumentVersions.AsNoTracking()
            .Where(v => ids.Contains(v.DocumentId) && v.ApprovedAtUtc != null && v.PurgedAtUtc == null)
            .GroupBy(v => v.DocumentId).Select(g => new { g.Key, Number = g.Max(v => v.Number) }).ToDictionaryAsync(g => g.Key, g => g.Number, ct);
        var linked = await records.LoadManyAsync(rows.Where(d => d.Link is not null).Select(d => (d.Link!.Kind, d.Link.RecordId)), Viewer, ct);
        var categories = await CategoriesAsync(rows.Select(d => d.CategoryId), ct);
        Guid By(Document d) => current.TryGetValue(d.Id, out var v) ? v.UploadedById : d.CreatedById;
        var refs = await People.RefsAsync(db, rows.Select(By), ct);
        return [.. rows.Select(d =>
        {
            var record = d.Link is { } link ? linked.GetValueOrDefault((link.Kind, link.RecordId)) : null;
            return new DocumentListItem(d.Id, d.Reference, d.Title, categories.GetValueOrDefault(d.CategoryId), DocumentTexts.Level(d, record),
                DocumentTexts.LinkInfo(record), d.CurrentVersion, approved.TryGetValue(d.Id, out var n) ? n : null, current.GetValueOrDefault(d.Id)?.Kind,
                d.UpdatedAtUtc, refs.GetValueOrDefault(By(d)), d.IsOnHold, d.IsArchived);
        })];
    }

    private async Task<Dictionary<Guid, CategoryRef>> CategoriesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.LookupItems.AsNoTracking().Where(l => list.Contains(l.Id))
            .Select(l => new CategoryRef(l.Id, l.Code, l.NameEn, l.NameAr, l.Color, l.IsActive)).ToDictionaryAsync(c => c.Id, ct);
    }

    // ── detail ──

    public async Task<Result<DocumentDetail>> GetAsync(string reference, CancellationToken ct = default)
    {
        var key = reference.Trim().ToUpperInvariant();
        var d = await Base().Include(x => x.People).FirstOrDefaultAsync(x => x.Reference == key, ct);
        if (d is null) return DocumentErrors.NotFound;
        var v = Viewer;
        var record = d.Link is { } link ? await records.LoadAsync(link.Kind, link.RecordId, v, ct) : null;
        var facts = await DocumentTexts.FactsAsync(db, d, record, v, ct);
        var level = DocumentTexts.Level(d, record);
        var versions = await db.DocumentVersions.AsNoTracking().Where(x => x.DocumentId == d.Id).OrderByDescending(x => x.Number).ToListAsync(ct);
        var refs = await People.RefsAsync(db, new[] { d.CreatedById, d.LegalHoldById, d.ArchivedById }
            .Concat(versions.SelectMany(x => new[] { x.UploadedById, x.ApprovedById, x.WithdrawnById })).Where(x => x is not null).Select(x => x!.Value)
            .Concat(d.People.Select(p => p.UserId)), ct);
        UserReference? P(Guid? id) => id is { } x ? refs.GetValueOrDefault(x) : null;

        if (level != Confidentiality.Internal)   // DR17: every time
        {
            var fullAccess = await DocumentTexts.OpensWithFullAccessAsync(db, access, d.Id, v, ct);
            await audit.LogAsync(AuditAction.DocumentViewed, AuditOutcome.Success, DocumentTexts.EntityName, d.Id.ToString(),
                $"Opened document {d.Reference}{(fullAccess ? " with full access" : "")}.", newValues: new { d.Reference, FullAccess = fullAccess }, ct: ct);
        }
        return new DocumentDetail(d.Id, d.Reference, d.Title, (await CategoriesAsync([d.CategoryId], ct)).GetValueOrDefault(d.CategoryId), d.Description,
            level, d.Confidentiality, d.Audience,
            [.. d.People.OrderBy(p => p.AddedAtUtc).ThenBy(p => p.UserId).Select(p => P(p.UserId)).Where(p => p is not null).Select(p => p!)],
            DocumentTexts.LinkInfo(record), d.CurrentVersion,
            versions.Where(x => x.IsApproved && x.PurgedAtUtc is null).Select(x => (int?)x.Number).Max(), d.LastVersion,
            [.. versions.Select(x => ToItem(x, facts, v, P))],
            d.LegalHoldAtUtc is { } held ? new DocumentHoldInfo(P(d.LegalHoldById), held, d.LegalHoldReason) : null, P(d.CreatedById), d.CreatedAtUtc,
            d.UpdatedAtUtc, d.ArchivedAtUtc is { } at ? new DocumentArchiveInfo(P(d.ArchivedById), at, d.ArchiveReason) : null, facts.RecordArchived,
            DocumentPolicy.AllowedActions(facts, v), d.Version);
    }

    /// <summary>A withdrawn version keeps its line, but its file, name and note are only for people who can still open it (03-design §5).</summary>
    private DocumentVersionItem ToItem(DocumentVersion x, DocumentFacts facts, WorkItemViewer v, Func<Guid?, UserReference?> person)
    {
        var f = DocumentTexts.Facts(x, Me);
        var shown = !x.IsWithdrawn || v.Has(Permissions.Documents.Manage);
        return new DocumentVersionItem(x.Number, shown ? x.OriginalName : null, shown ? x.Kind : null, shown ? x.SizeBytes : null, shown ? x.Note : null,
            person(x.UploadedById), x.UploadedAtUtc,
            x.ApprovedAtUtc is { } approved ? new DocumentApprovalInfo(person(x.ApprovedById), approved, x.ApprovedByDefault) : null,
            x.WithdrawnAtUtc is { } withdrawn ? new DocumentWithdrawalInfo(person(x.WithdrawnById), withdrawn, x.WithdrawReason) : null,
            x.PurgedAtUtc is not null ? DocumentTexts.Infected : x.ScanStatus,
            DocumentPolicy.CanPreview(facts, f, v), DocumentPolicy.CanDownload(facts, f, v), DocumentPolicy.CanApprove(facts, f, v),
            DocumentPolicy.CanUnapprove(facts, f, v), DocumentTexts.CanWithdraw(facts, f, v));
    }

    public async Task<Result<PagedResult<ActivityItem>>> ActivityAsync(Guid id, int page, int pageSize, CancellationToken ct = default)
    {
        if (!await Base().AnyAsync(d => d.Id == id, ct)) return DocumentErrors.NotFound;
        (page, pageSize) = (Math.Max(1, page), Math.Clamp(pageSize, 1, 100));
        var q = db.DocumentActivities.AsNoTracking().Where(a => a.DocumentId == id);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(a => a.OccurredAtUtc).ThenByDescending(a => a.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var refs = await People.RefsAsync(db, rows.Where(r => r.ActorId is not null).Select(r => r.ActorId!.Value), ct);
        return new PagedResult<ActivityItem>([.. rows.Select(r =>
        {
            using var doc = JsonDocument.Parse(r.Data);
            return new ActivityItem(r.Id, r.Kind, r.ActorId is { } a ? refs.GetValueOrDefault(a) : null, r.OccurredAtUtc, doc.RootElement.Clone());
        })], page, pageSize, total);
    }

    // ── people who can be named (03-design §4) ──

    public async Task<Result<DocumentPeopleOptions>> PeopleAsync(string? q, string? linkKind, Guid? linkId, CancellationToken ct = default)
    {
        IReadOnlySet<Guid>? onRecord = null;
        if (linkKind is not null || linkId is not null)
        {
            if (!DocumentLinkKinds.IsValid(linkKind) || linkId is not { } id || await records.LoadAsync(linkKind!, id, Viewer, ct) is not { Seen: true } record)
                return DocumentErrors.LinkInvalid;
            onRecord = await access.WhoCanBeNamedAsync(await access.RecordPeopleAsync(record.Link, ct), ct);
        }
        var found = await people.SearchAsync(q, null, null, PickerMax, ct);
        var able = await access.WhoCanBeNamedAsync(found.Select(p => p.User.Id), ct);
        return new DocumentPeopleOptions([.. found.Select(p => new DocumentPersonOption(p.User, p.JobTitleEn, p.JobTitleAr, p.IsAvailable,
            able.Contains(p.User.Id), onRecord?.Contains(p.User.Id) == true))], onRecord?.Count);
    }
}
