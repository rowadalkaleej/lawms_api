using System.Text.Json;
using Application.Abstractions.Notifications;
using Application.DTOs.Reports;
using Application.Interfaces;
using Infrastructure.Persistence;
using Infrastructure.WorkItems;
using Microsoft.Extensions.Caching.Memory;

namespace Infrastructure.Reports;

/// <summary>
/// Report visibility (03-design §4). A report on a work item never opens an item the viewer can't see; then internal reports are
/// open to every reader, and stricter ones to their people, the people on their item (Q7) and, when confidential,
/// <c>records.view_confidential</c> holders. Sets are IN / NOT IN sub-queries (F05 / F06 perf lessons).
/// </summary>
internal sealed class ReportAccess(ApplicationDbContext db, IWorkItemAccess items, PermissionHolders holders) : IReportAccess
{
    public IQueryable<Report> Visible(IQueryable<Report> reports, WorkItemViewer viewer)
    {
        var me = viewer.UserId;
        var hiddenItems = items.HiddenIds(viewer);
        var onItems = db.WorkItemPeople.Where(p => p.UserId == me).Select(p => p.WorkItemId);
        var mine = db.ReportPeople.Where(p => p.UserId == me).Select(p => p.ReportId);
        var q = reports.Where(r => r.WorkItemId == null || !hiddenItems.Contains(r.WorkItemId.Value));
        return viewer.CanViewConfidential
            ? q.Where(r => r.EffectiveLevel != Confidentiality.Restricted || mine.Contains(r.Id)
                           || (r.WorkItemId != null && onItems.Contains(r.WorkItemId.Value)))
            : q.Where(r => r.EffectiveLevel == Confidentiality.Internal || mine.Contains(r.Id)
                           || (r.WorkItemId != null && onItems.Contains(r.WorkItemId.Value)));
    }

    public IQueryable<Guid> HiddenIds(WorkItemViewer viewer)
    {
        var me = viewer.UserId;
        var hiddenItems = items.HiddenIds(viewer);
        var onItems = db.WorkItemPeople.Where(p => p.UserId == me).Select(p => p.WorkItemId);
        var mine = db.ReportPeople.Where(p => p.UserId == me).Select(p => p.ReportId);
        var stricter = db.Reports.Where(r => r.EffectiveLevel != Confidentiality.Internal);
        return (viewer.CanViewConfidential
                ? stricter.Where(r => (r.WorkItemId != null && hiddenItems.Contains(r.WorkItemId.Value))
                                      || (r.EffectiveLevel == Confidentiality.Restricted && !mine.Contains(r.Id)
                                          && !(r.WorkItemId != null && onItems.Contains(r.WorkItemId.Value))))
                : stricter.Where(r => (r.WorkItemId != null && hiddenItems.Contains(r.WorkItemId.Value))
                                      || (!mine.Contains(r.Id) && !(r.WorkItemId != null && onItems.Contains(r.WorkItemId.Value)))))
            .Select(r => r.Id);
    }

    public async Task<IReadOnlySet<Guid>> WhoCanSeeAsync(Guid reportId, IEnumerable<Guid> userIds, CancellationToken ct = default)
    {
        var report = await db.Reports.AsNoTracking().Where(r => r.Id == reportId)
            .Select(r => new { r.WorkItemId, r.EffectiveLevel }).FirstOrDefaultAsync(ct);
        if (report is null)
            return new HashSet<Guid>();
        var readers = await holders.ActiveAmongAsync(Permissions.Reports.Read, [.. userIds.Distinct()], ct);
        IReadOnlySet<Guid> seers = report.WorkItemId is { } itemId ? await items.WhoCanSeeAsync(itemId, readers, ct) : readers;
        if (report.EffectiveLevel == Confidentiality.Internal || seers.Count == 0)
            return seers;

        var candidates = seers.ToList();
        var result = new HashSet<Guid>(await db.ReportPeople.AsNoTracking()
            .Where(p => p.ReportId == reportId && candidates.Contains(p.UserId)).Select(p => p.UserId).ToListAsync(ct));
        if (report.WorkItemId is { } id)
            result.UnionWith(await db.WorkItemPeople.AsNoTracking()
                .Where(p => p.WorkItemId == id && candidates.Contains(p.UserId)).Select(p => p.UserId).ToListAsync(ct));
        if (report.EffectiveLevel == Confidentiality.Confidential)
            result.UnionWith(await holders.AmongAsync(Permissions.Records.ViewConfidential, candidates, ct));
        return result;
    }
}

/// <summary>Notification recipients of a report must still be able to see it at dispatch.</summary>
internal sealed class ReportNotificationSubjectAccess(IReportAccess access) : INotificationSubjectAccess
{
    public string Kind => ReportTexts.SubjectKind;

    public async Task<IReadOnlySet<Guid>> WhoCanSeeAsync(string subjectId, IReadOnlyCollection<Guid> userIds, CancellationToken ct = default) =>
        Guid.TryParse(subjectId, out var id) ? await access.WhoCanSeeAsync(id, userIds, ct) : new HashSet<Guid>();
}

/// <summary>Per-year counter row (same pattern as tasks). Runs inside the create transaction.</summary>
internal sealed class ReportReferenceGenerator(ApplicationDbContext db)
{
    public async Task<int> NextAsync(int year, CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""
            INSERT INTO lawms.report_counters (year, last_value) VALUES ({year}, 1)
            ON CONFLICT (year) DO UPDATE SET last_value = lawms.report_counters.last_value + 1
            RETURNING last_value AS "Value"
            """).ToListAsync(ct)).Single();
}

/// <summary>The single report settings row, cached 60 s and dropped on change.</summary>
internal sealed class ReportSettingsStore(ApplicationDbContext db, IMemoryCache cache)
{
    private const string Key = "reports:settings";

    public async Task<ReportSettings> GetAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(Key, out ReportSettings? cached) && cached is not null)
            return cached;
        var row = await db.ReportSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == ReportSettings.SingletonId, ct) ?? ReportSettings.Default();
        cache.Set(Key, row, TimeSpan.FromSeconds(60));
        return row;
    }

    public void Invalidate() => cache.Remove(Key);
}

/// <summary>Texts and payload helpers shared by the report services.</summary>
internal static class ReportTexts
{
    public const string SubjectKind = "report";
    public const string EntityName = "Report";
    public const string TemplateEntityName = "ReportTemplate";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Link(string reference) => $"/reports/{reference}";

    public static NotificationSubject Subject(Report report) => new(SubjectKind, report.Id.ToString(), report.Reference, Link(report.Reference));

    /// <summary>Template values: the title only travels for internal reports (03-design §12).</summary>
    public static Dictionary<string, string> Params(Report report, params (string Key, string Value)[] extra)
    {
        var p = new Dictionary<string, string> { ["ref"] = report.Reference, ["conf"] = report.EffectiveLevel };
        if (report.EffectiveLevel == Confidentiality.Internal)
            p["title"] = report.Title;
        if (report.DueDate is { } due)
            p["due"] = due.ToString("yyyy-MM-dd");
        foreach (var (k, v) in extra)
            p[k] = v;
        return p;
    }

    /// <summary>Pending action titles appear in reminder emails: reference only for confidential / restricted reports.</summary>
    public static (string En, string Ar) PendingTitle(Report report) =>
        report.EffectiveLevel == Confidentiality.Internal
            ? (report.Title, report.Title)
            : ($"Confidential report {report.Reference}", $"تقرير سري {report.Reference}");

    public static string Data(object value) => JsonSerializer.Serialize(value, Json);
}

/// <summary>Version snapshots (03-design §8): header, sections and recommendations as JSON.</summary>
internal static class ReportSnapshots
{
    public static string Build(Report report, string typeEn, string typeAr) =>
        JsonSerializer.Serialize(Of(report, typeEn, typeAr), ReportTexts.Json);

    public static ReportSnapshot Of(Report report, string typeEn, string typeAr) => new(
        report.Title, report.AddressedTo, report.ReportTypeId, typeEn, typeAr, report.Level, report.EffectiveLevel,
        [.. report.Sections.OrderBy(s => s.Position).Select(s => new SnapshotSection(s.Key, s.TitleEn, s.TitleAr, s.Kind, s.Body))],
        [.. report.LiveRecommendations().Select(r => new SnapshotRecommendation(r.Id, r.Position!.Value, r.Text))]);

    public static ReportSnapshot Parse(string json) =>
        JsonSerializer.Deserialize<ReportSnapshot>(json, ReportTexts.Json) ?? throw new InvalidOperationException("Empty report snapshot.");
}
