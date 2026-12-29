using System.Text.Json;
using Application.Abstractions.Notifications;
using Application.DTOs.Routings;
using Application.Interfaces;
using Infrastructure.Correspondence;
using Infrastructure.Documents;
using Infrastructure.Persistence;
using Infrastructure.Reports;
using Infrastructure.Tasks;
using Infrastructure.WorkItems;
using Microsoft.Extensions.Caching.Memory;

namespace Infrastructure.Routings;

/// <summary>
/// The routed record as the routing rules need it (03-design §4, §9). <c>WorkItemId</c> is the item itself or the task's
/// item (null for a standalone task); <c>Confidentiality</c> is the item's (standalone tasks are internal, letters at least
/// restricted). <c>OpenedByForward</c>: a letter outside a restricted item, where the forward itself gives access.
/// </summary>
internal sealed record RoutingSubject(
    string Kind, Guid Id, string Reference, string Title, string Confidentiality, Guid? WorkItemId, Guid? ItemOwnerId, string Status,
    bool Archived, bool Cancelled, bool Finished, bool Scheduled, string Priority, DateOnly? DueDate, Guid? TaskAssigneeId, Guid? TaskCreatedById,
    bool ItemFinished = false, bool OpenedByForward = false)
{
    public RoutingRecordState State => new(Archived, Cancelled, Finished);
    public bool Routable => State.Open && !Scheduled;
    public string Link => Kind switch
    {
        RoutingSubjectKinds.Task => TaskTexts.Link(Reference),
        RoutingSubjectKinds.Report => ReportTexts.Link(Reference),
        RoutingSubjectKinds.Correspondence => CorrespondenceTexts.Link(Reference),
        RoutingSubjectKinds.Document => DocumentTexts.Link(Reference),   // always the current version
        _ => WorkItemTexts.Link(Reference),
    };

    public RoutingSubjectDto ToDto() => new(Kind, Id, Reference, Title, Confidentiality, Link);
}

/// <summary>Loads routed records (work items, tasks, reports, letters and documents) by id, singly or in batches, with visibility when asked.</summary>
internal sealed class RoutingSubjects(ApplicationDbContext db, IWorkItemAccess items, ITaskAccess tasks, IReportAccess reports,
    ICorrespondenceAccess correspondence, IDocumentAccess documents)
{
    public async Task<RoutingSubject?> LoadAsync(string kind, Guid id, WorkItemViewer? viewer, CancellationToken ct)
    {
        var all = await LoadManyAsync([(kind, id)], ct);
        if (!all.TryGetValue((kind, id), out var subject)) return null;
        if (viewer is not null && !await CanSeeAsync(subject, viewer, ct)) return null;
        return subject;
    }

    public async Task<bool> CanSeeAsync(RoutingSubject s, WorkItemViewer viewer, CancellationToken ct) => s.Kind switch
    {
        RoutingSubjectKinds.Task => await tasks.Visible(db.Tasks.AsNoTracking(), viewer).AnyAsync(t => t.Id == s.Id, ct),
        // Being assigned is enough for a restricted report; an internal one needs the permission.
        RoutingSubjectKinds.Report => (s.Confidentiality != Confidentiality.Internal || viewer.Has(Domain.Constants.Permissions.Reports.Read))
                                      && await reports.Visible(db.Reports.AsNoTracking(), viewer).AnyAsync(r => r.Id == s.Id, ct),
        RoutingSubjectKinds.Correspondence => await correspondence.Visible(db.Letters.AsNoTracking(), viewer).AnyAsync(l => l.Id == s.Id, ct),
        RoutingSubjectKinds.Document => await documents.Visible(db.Documents.AsNoTracking(), viewer).AnyAsync(d => d.Id == s.Id, ct),
        _ => await items.Visible(db.WorkItems.AsNoTracking(), viewer).AnyAsync(w => w.Id == s.Id, ct),
    };

    /// <summary>Who is sending. <paramref name="passingOn"/>: the caller holds an open forward of the record and passes it on.</summary>
    public async Task<RoutingSenderFacts> SenderFactsAsync(RoutingSubject s, WorkItemViewer viewer, bool passingOn, CancellationToken ct)
    {
        var me = viewer.UserId;
        string? role = null;
        if (s.WorkItemId is { } itemId)
            role = await db.WorkItemPeople.AsNoTracking().Where(p => p.WorkItemId == itemId && p.UserId == me).Select(p => p.Role).FirstOrDefaultAsync(ct);
        var letter = s.Kind == RoutingSubjectKinds.Correspondence && !passingOn
            ? await db.Letters.AsNoTracking().FirstAsync(l => l.Id == s.Id, ct) : null;
        return new RoutingSenderFacts(s.Kind, role, s.ItemOwnerId == me, s.TaskAssigneeId == me,
            passingOn || (letter is not null && CorrespondencePolicy.CanForward(CorrespondenceTexts.Facts(letter, me, s.Archived), viewer)));
    }

    /// <summary>Who among <paramref name="userIds"/> may open the record (active, module read permission, visibility).</summary>
    public Task<IReadOnlySet<Guid>> WhoCanSeeAsync(RoutingSubject s, IEnumerable<Guid> userIds, CancellationToken ct) => s.Kind switch
    {
        RoutingSubjectKinds.Task => tasks.WhoCanSeeAsync(s.Id, userIds, ct),
        RoutingSubjectKinds.Report => reports.WhoCanSeeAsync(s.Id, userIds, ct),
        RoutingSubjectKinds.Correspondence => correspondence.WhoCanSeeAsync(s.Id, userIds, ct),
        RoutingSubjectKinds.Document => documents.WhoCanSeeAsync(s.Id, userIds, ct),
        _ => items.WhoCanSeeAsync(s.Id, userIds, ct),
    };

    public async Task<Dictionary<(string Kind, Guid Id), RoutingSubject>> LoadManyAsync(IEnumerable<(string Kind, Guid Id)> keys, CancellationToken ct)
    {
        var list = keys.Distinct().ToList();
        var result = new Dictionary<(string, Guid), RoutingSubject>();
        var taskIds = list.Where(k => k.Kind == RoutingSubjectKinds.Task).Select(k => k.Id).ToList();
        var itemIds = list.Where(k => k.Kind == RoutingSubjectKinds.WorkItem).Select(k => k.Id).ToList();
        var reportIds = list.Where(k => k.Kind == RoutingSubjectKinds.Report).Select(k => k.Id).ToList();
        var letterIds = list.Where(k => k.Kind == RoutingSubjectKinds.Correspondence).Select(k => k.Id).ToList();
        var letterRows = letterIds.Count == 0 ? [] : await db.Letters.AsNoTracking().Where(l => letterIds.Contains(l.Id)).ToListAsync(ct);
        var reportRows = reportIds.Count == 0 ? [] : await db.Reports.AsNoTracking().Where(r => reportIds.Contains(r.Id))
            .Select(r => new { r.Id, r.Reference, r.Title, r.Status, r.WorkItemId, r.ArchivedAtUtc, r.EffectiveLevel, r.DueDate })
            .ToListAsync(ct);
        var taskRows = taskIds.Count == 0 ? [] : await db.Tasks.AsNoTracking().Where(t => taskIds.Contains(t.Id))
            .Select(t => new { t.Id, t.Reference, t.Title, t.Status, t.WorkItemId, t.ArchivedAtUtc, t.Priority, t.DueDate, t.AssigneeId, t.CreatedById })
            .ToListAsync(ct);
        var allItemIds = itemIds.Concat(taskRows.Where(t => t.WorkItemId != null).Select(t => t.WorkItemId!.Value))
            .Concat(reportRows.Where(r => r.WorkItemId != null).Select(r => r.WorkItemId!.Value))
            .Concat(letterRows.Where(l => l.WorkItemId != null).Select(l => l.WorkItemId!.Value)).Distinct().ToList();
        var itemRows = allItemIds.Count == 0 ? [] : await db.WorkItems.AsNoTracking().Where(w => allItemIds.Contains(w.Id))
            .Select(w => new { w.Id, w.Reference, w.Title, w.Status, w.Confidentiality, w.ArchivedAtUtc, w.OwnerId, w.Priority, w.DueDate })
            .ToListAsync(ct);
        var byItem = itemRows.ToDictionary(w => w.Id);
        foreach (var w in itemRows.Where(w => itemIds.Contains(w.Id)))
            result[(RoutingSubjectKinds.WorkItem, w.Id)] = new RoutingSubject(RoutingSubjectKinds.WorkItem, w.Id, w.Reference, w.Title,
                w.Confidentiality, w.Id, w.OwnerId, w.Status, w.ArchivedAtUtc != null, w.Status == WorkItemStatuses.Cancelled,
                w.Status == WorkItemStatuses.Closed, false, w.Priority, w.DueDate, null, null);
        foreach (var t in taskRows)
        {
            var item = t.WorkItemId is { } wi ? byItem.GetValueOrDefault(wi) : null;
            result[(RoutingSubjectKinds.Task, t.Id)] = new RoutingSubject(RoutingSubjectKinds.Task, t.Id, t.Reference, t.Title,
                item?.Confidentiality ?? Confidentiality.Internal, t.WorkItemId, item?.OwnerId, t.Status,
                t.ArchivedAtUtc != null || item?.ArchivedAtUtc != null,
                t.Status == TaskStatuses.Cancelled || item?.Status == WorkItemStatuses.Cancelled,
                t.Status == TaskStatuses.Done || item?.Status == WorkItemStatuses.Closed,
                t.Status == TaskStatuses.Scheduled, t.Priority, t.DueDate, t.AssigneeId, t.CreatedById);
        }
        // Reports (feature 09): only an approved / issued report can be routed (information only); drafts count as "scheduled".
        foreach (var r in reportRows)
        {
            var item = r.WorkItemId is { } wi ? byItem.GetValueOrDefault(wi) : null;
            result[(RoutingSubjectKinds.Report, r.Id)] = new RoutingSubject(RoutingSubjectKinds.Report, r.Id, r.Reference, r.Title,
                r.EffectiveLevel, r.WorkItemId, item?.OwnerId, r.Status, r.ArchivedAtUtc != null || item?.ArchivedAtUtc != null,
                r.Status == ReportStatuses.Cancelled, false, r.Status is not (ReportStatuses.Approved or ReportStatuses.Issued),
                Priorities.Medium, r.DueDate, null, null);
        }
        // Letters (feature 10): a closed or cancelled work item does not end their routings (V2), only its archive does.
        foreach (var l in letterRows)
        {
            var item = l.WorkItemId is { } wi ? byItem.GetValueOrDefault(wi) : null;
            result[(RoutingSubjectKinds.Correspondence, l.Id)] = new RoutingSubject(RoutingSubjectKinds.Correspondence, l.Id, l.Reference, l.Subject,
                Confidentiality.OfLetters, l.WorkItemId, item?.OwnerId, l.Status, l.IsArchived || item?.ArchivedAtUtc != null,
                l.Status == CorrespondenceStatuses.Cancelled, CorrespondencePolicy.IsRoutingFinished(l.Status), false, Priorities.Medium,
                l.AwaitsReply ? l.ReplyDueDate : null, null, null, item is not null && WorkItemStatuses.IsFinished(item.Status),
                item is null || item.Confidentiality == Confidentiality.Internal);
        }
        // Documents (feature 11): read-only means archived, the document or its record. A closed or cancelled record changes nothing (Q17).
        var documentIds = list.Where(k => k.Kind == RoutingSubjectKinds.Document).Select(k => k.Id).ToList();
        var documentRows = documentIds.Count == 0 ? [] : await db.Documents.AsNoTracking().Where(d => documentIds.Contains(d.Id))
            .Select(d => new
            {
                d.Id, d.Reference, d.Title, d.Confidentiality, d.WorkItemId,
                RecordRestricted = d.CorrespondenceId != null
                    || db.WorkItems.Any(w => w.Id == d.WorkItemId && w.Confidentiality != Confidentiality.Internal)
                    || db.Reports.Any(r => r.Id == d.ReportId && r.EffectiveLevel != Confidentiality.Internal),
                Archived = d.ArchivedAtUtc != null || db.WorkItems.Any(w => w.Id == d.WorkItemId && w.ArchivedAtUtc != null)
                    || db.Tasks.Any(t => t.Id == d.TaskId && t.ArchivedAtUtc != null) || db.Reports.Any(r => r.Id == d.ReportId && r.ArchivedAtUtc != null)
                    || db.Letters.Any(l => l.Id == d.CorrespondenceId && l.ArchivedAtUtc != null),
            }).ToListAsync(ct);
        foreach (var d in documentRows)
            result[(RoutingSubjectKinds.Document, d.Id)] = new RoutingSubject(RoutingSubjectKinds.Document, d.Id, d.Reference, d.Title,
                DocumentPolicy.EffectiveLevel(d.Confidentiality, d.RecordRestricted ? Confidentiality.Restricted : null), d.WorkItemId, null, "",
                d.Archived, false, false, false, Priorities.Medium, null, null, null);
        return result;
    }
}

/// <summary>Per-year counter: n recipients take n numbers in one statement (04-schema §2). Runs in the send transaction.</summary>
internal sealed class RoutingReferenceGenerator(ApplicationDbContext db)
{
    /// <summary>Returns the first of <paramref name="count"/> consecutive numbers.</summary>
    public async Task<int> NextBlockAsync(int year, int count, CancellationToken ct)
    {
        var last = (await db.Database.SqlQuery<int>($"""
            INSERT INTO lawms.routing_counters (year, last_value) VALUES ({year}, {count})
            ON CONFLICT (year) DO UPDATE SET last_value = lawms.routing_counters.last_value + {count}
            RETURNING last_value AS "Value"
            """).ToListAsync(ct)).Single();
        return last - count + 1;
    }
}

/// <summary>The single inbox settings row, cached 60 s and dropped on change. A missing row means the defaults.</summary>
internal sealed class RoutingSettingsStore(ApplicationDbContext db, IMemoryCache cache)
{
    private const string Key = "routing:settings";

    public async Task<RoutingSettings> GetAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(Key, out RoutingSettings? cached) && cached is not null)
            return cached;
        var row = await db.RoutingSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == RoutingSettings.SingletonId, ct) ?? RoutingSettings.Default();
        cache.Set(Key, row, TimeSpan.FromSeconds(60));
        return row;
    }

    public void Invalidate() => cache.Remove(Key);
}

/// <summary>Inbox counts are cached 30 s per user and dropped by writes that touch the user (05-api §4).</summary>
internal sealed class RoutingCountsCache(IMemoryCache cache)
{
    private static string Key(Guid userId) => $"routing:counts:{userId:N}";

    public bool TryGet(Guid userId, out InboxCounts? counts) => cache.TryGetValue(Key(userId), out counts);

    public void Set(Guid userId, InboxCounts counts) => cache.Set(Key(userId), counts, TimeSpan.FromSeconds(30));

    public void Invalidate(IEnumerable<Guid> userIds)
    {
        foreach (var id in userIds.Distinct())
            cache.Remove(Key(id));
    }
}

/// <summary>Task delegation lookups (03-design §7, C2): rights are read live from the open delegation routing.</summary>
internal static class TaskDelegation
{
    public static Task<bool> IsActiveDelegateAsync(ApplicationDbContext db, Guid taskId, Guid userId, CancellationToken ct) =>
        db.Routings.AsNoTracking().AnyAsync(r => r.SubjectKind == RoutingSubjectKinds.Task && r.SubjectId == taskId && r.ToUserId == userId
                                                 && r.Purpose == RoutingPurposes.Delegation
                                                 && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction), ct);

    public static async Task<List<Guid>> DelegatedToAsync(ApplicationDbContext db, IReadOnlyCollection<Guid> taskIds, Guid userId, CancellationToken ct)
    {
        if (taskIds.Count == 0) return [];
        var ids = taskIds.ToList();
        return await db.Routings.AsNoTracking()
            .Where(r => r.SubjectKind == RoutingSubjectKinds.Task && ids.Contains(r.SubjectId) && r.ToUserId == userId
                        && r.Purpose == RoutingPurposes.Delegation && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction))
            .Select(r => r.SubjectId).ToListAsync(ct);
    }

    public static Task<Guid?> ActiveDelegateAsync(ApplicationDbContext db, Guid taskId, CancellationToken ct) =>
        db.Routings.AsNoTracking()
            .Where(r => r.SubjectKind == RoutingSubjectKinds.Task && r.SubjectId == taskId && r.Purpose == RoutingPurposes.Delegation
                        && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction))
            .Select(r => (Guid?)r.ToUserId).FirstOrDefaultAsync(ct);
}

/// <summary>Notification recipients of a routing must still be a party and able to open its record (R26).</summary>
internal sealed class RoutingNotificationSubjectAccess(ApplicationDbContext db, RoutingSubjects subjects) : INotificationSubjectAccess
{
    public string Kind => RoutingTexts.SubjectKind;

    public async Task<IReadOnlySet<Guid>> WhoCanSeeAsync(string subjectId, IReadOnlyCollection<Guid> userIds, CancellationToken ct = default)
    {
        if (!Guid.TryParse(subjectId, out var id)) return new HashSet<Guid>();
        var r = await db.Routings.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.SubjectKind, x.SubjectId, x.FromUserId, x.ToUserId }).FirstOrDefaultAsync(ct);
        if (r is null) return new HashSet<Guid>();
        var parties = userIds.Where(u => u == r.FromUserId || u == r.ToUserId).ToList();
        if (parties.Count == 0) return new HashSet<Guid>();
        var subject = await subjects.LoadAsync(r.SubjectKind, r.SubjectId, null, ct);
        return subject is null ? new HashSet<Guid>() : await subjects.WhoCanSeeAsync(subject, parties, ct);
    }
}

/// <summary>Texts and payload helpers shared by the routing services.</summary>
internal static class RoutingTexts
{
    public const string SubjectKind = "routing";
    public const string EntityName = "Routing";

    /// <summary>Activity kind on a work item when a recipient is added as member for a routing (V6 reads it back).</summary>
    public const string AddedAsMemberForRouting = "added_as_member_for_routing";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Link(string reference) => $"/inbox/{reference}";

    public static NotificationSubject Subject(Routing r) => new(SubjectKind, r.Id.ToString(), r.Reference, Link(r.Reference));

    /// <summary>Template values (Q27): record title only for internal records; never instructions, responses or reasons (R22).</summary>
    public static Dictionary<string, string> Params(Routing r, RoutingSubject s, params (string Key, string Value)[] extra)
    {
        var p = new Dictionary<string, string>
        {
            ["ref"] = r.Reference, ["purpose"] = r.Purpose, ["kind"] = s.Kind, ["rec"] = s.Reference, ["conf"] = s.Confidentiality,
        };
        if (s.Confidentiality == Confidentiality.Internal) p["title"] = s.Title;
        if (r.DueDate is { } due) p["due"] = due.ToString("yyyy-MM-dd");
        foreach (var (k, v) in extra) p[k] = v;
        return p;
    }

    /// <summary>"For action: WI-2026-0041 · title" (reference only for restricted records, C3).</summary>
    public static (string En, string Ar) PendingTitle(Routing r, RoutingSubject s)
    {
        var rule = RoutingPurposes.Get(r.Purpose);
        var internalRecord = s.Confidentiality == Confidentiality.Internal;
        var (kindEn, kindAr) = s.Kind switch
        {
            RoutingSubjectKinds.Task => ("task", "مهمة مقيدة"),
            RoutingSubjectKinds.Report => ("report", "تقرير مقيد"),
            RoutingSubjectKinds.Correspondence => ("letter", "مراسلة مقيدة"),
            RoutingSubjectKinds.Document => ("document", "مستند مقيد"),
            _ => ("work item", "موضوع عمل مقيد"),
        };
        var en = internalRecord ? $"{s.Reference} · {s.Title}" : $"restricted {kindEn} {s.Reference}";
        var ar = internalRecord ? $"{s.Reference} · {s.Title}" : $"{kindAr} {s.Reference}";
        return ($"{rule.NameEn}: {en}", $"{rule.NameAr}: {ar}");
    }

    public static string? Preview(string? text) =>
        text is null ? null : text.Length <= RoutingLimits.PreviewLength ? text : text[..RoutingLimits.PreviewLength] + "…";

    public static string Data(object value) => JsonSerializer.Serialize(value, Json);
}
