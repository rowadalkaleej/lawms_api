using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Correspondence;
using Infrastructure.Documents;
using Infrastructure.Notifications;
using Infrastructure.Persistence;
using Infrastructure.Reports;
using Infrastructure.WorkItems;

namespace Infrastructure.Handovers;

/// <summary>The records that need a new owner. The list and the handover itself use the same queries.</summary>
internal static class LeftBehind
{
    public static IQueryable<WorkItem> WorkItems(ApplicationDbContext db) => db.WorkItems.Where(w => w.Confidentiality != Confidentiality.Internal
        && w.ArchivedAtUtc == null && w.Status != WorkItemStatuses.Closed && w.Status != WorkItemStatuses.Cancelled
        && db.Users.Any(u => u.Id == w.OwnerId && !u.IsActive));

    public static IQueryable<Letter> Letters(ApplicationDbContext db) => db.Letters.Where(l => l.ArchivedAtUtc == null
        && db.Users.Any(u => u.Id == l.ResponsibleId && !u.IsActive));

    public static IQueryable<Report> Reports(ApplicationDbContext db) => db.Reports.Where(r => r.EffectiveLevel != Confidentiality.Internal
        && r.ArchivedAtUtc == null && r.Status != ReportStatuses.Cancelled && db.Users.Any(u => u.Id == r.AuthorId && !u.IsActive));

    /// <summary>
    /// Restricted documents that nobody assigned can open any more (feature 11, 03-design §4, OD7): none of the named people, nor of the
    /// record's people when it is for them, is active and not denied. The department manager doesn't count. An internal document needs
    /// nobody, and one on an archived record is read-only. "The record's people" are the ones of <see cref="IDocumentAccess.RecordPeopleAsync"/>.
    /// </summary>
    public static IQueryable<Document> Documents(ApplicationDbContext db, PermissionHolders holders)
    {
        var denied = holders.Denials(Permissions.Documents.Read);
        var able = db.Users.Where(u => u.IsActive && !denied.Any(o => o.UserId == u.Id)).Select(u => u.Id);
        var strictItems = db.WorkItems.Where(w => w.Confidentiality != Confidentiality.Internal).Select(w => w.Id);
        var strictReports = db.Reports.Where(r => r.EffectiveLevel != Confidentiality.Internal).Select(r => r.Id);

        // Denied the module of the record, or the restricted work item it is on: not one of its people.
        IQueryable<Guid> AbleFor(string module)
        {
            var refused = holders.Denials(module);
            return able.Where(u => !refused.Any(o => o.UserId == u));
        }
        var ableForItems = AbleFor(Permissions.WorkItems.Read);
        IQueryable<Guid> ItemsWithPeople(string module)
        {
            var people = AbleFor(module);
            return db.WorkItemPeople.Where(p => people.Contains(p.UserId) && (!strictItems.Contains(p.WorkItemId) || ableForItems.Contains(p.UserId)))
                .Select(p => p.WorkItemId);
        }
        var items = ItemsWithPeople(Permissions.WorkItems.Read);
        var itemsForTasks = ItemsWithPeople(Permissions.Tasks.Read);
        var itemsForReports = ItemsWithPeople(Permissions.Reports.Read);
        var itemsForLetters = ItemsWithPeople(Permissions.Correspondence.Read);
        var ableForReports = AbleFor(Permissions.Reports.Read);
        var ableForLetters = AbleFor(Permissions.Correspondence.Read);
        var reports = db.ReportPeople.Where(p => ableForReports.Contains(p.UserId)
            && !db.Reports.Any(r => r.Id == p.ReportId && r.WorkItemId != null && strictItems.Contains(r.WorkItemId.Value))).Select(p => p.ReportId);
        var forwards = db.Routings.Where(r => r.SubjectKind == RoutingSubjectKinds.Correspondence && r.Status != RoutingStatuses.Cancelled
            && r.Status != RoutingStatuses.Returned && ableForLetters.Contains(r.ToUserId)).Select(r => r.SubjectId);
        var letters = db.Letters.Where(l => l.WorkItemId != null && strictItems.Contains(l.WorkItemId.Value)
            ? itemsForLetters.Contains(l.WorkItemId.Value)
            : ableForLetters.Contains(l.ResponsibleId) || ableForLetters.Contains(l.CreatedById)
              || (l.ApproverId != null && ableForLetters.Contains(l.ApproverId.Value)) || forwards.Contains(l.Id)).Select(l => l.Id);

        return db.Documents.Where(d => d.ArchivedAtUtc == null
            && (d.Confidentiality != Confidentiality.Internal || d.CorrespondenceId != null
                || (d.WorkItemId != null && strictItems.Contains(d.WorkItemId.Value)) || (d.ReportId != null && strictReports.Contains(d.ReportId.Value)))
            && !db.WorkItems.Any(w => w.Id == d.WorkItemId && w.ArchivedAtUtc != null) && !db.Tasks.Any(t => t.Id == d.TaskId && t.ArchivedAtUtc != null)
            && !db.Reports.Any(r => r.Id == d.ReportId && r.ArchivedAtUtc != null) && !db.Letters.Any(l => l.Id == d.CorrespondenceId && l.ArchivedAtUtc != null)
            && !db.DocumentPeople.Any(p => p.DocumentId == d.Id && able.Contains(p.UserId))
            && !(d.Audience == DocumentAudiences.Record
                && ((d.TaskId != null && d.WorkItemId != null && itemsForTasks.Contains(d.WorkItemId.Value))
                    || (d.ReportId != null && (reports.Contains(d.ReportId.Value) || (d.WorkItemId != null && itemsForReports.Contains(d.WorkItemId.Value))))
                    || (d.CorrespondenceId != null && letters.Contains(d.CorrespondenceId.Value))
                    || (d.WorkItemId != null && d.TaskId == null && d.ReportId == null && d.CorrespondenceId == null && items.Contains(d.WorkItemId.Value)))));
    }
}

internal sealed class HandoverService(
    ApplicationDbContext db, IWorkItemAccess access, IWorkItemService workItems, ICorrespondenceService letters, IReportService reports,
    IDocumentService documents, PermissionHolders holders) : IHandoverService
{
    private const int Max = 500;

    private WorkItemViewer Viewer => access.CurrentViewer;

    public async Task<IReadOnlyList<HandoverRow>> ListAsync(CancellationToken ct = default)
    {
        var rows = new List<(string Kind, string Reference, Guid Left)>();
        if (Viewer.Has(Permissions.WorkItems.Transfer))
            rows.AddRange((await LeftBehind.WorkItems(db).OrderBy(w => w.Id).Take(Max).Select(w => new { w.Reference, Left = w.OwnerId }).ToListAsync(ct))
                .Select(x => (WorkItemTexts.SubjectKind, x.Reference, x.Left)));
        if (Viewer.Has(Permissions.Correspondence.Manage))
            rows.AddRange((await LeftBehind.Letters(db).OrderBy(l => l.Id).Take(Max).Select(l => new { l.Reference, Left = l.ResponsibleId }).ToListAsync(ct))
                .Select(x => (CorrespondenceTexts.SubjectKind, x.Reference, x.Left)));
        if (Viewer.Has(Permissions.Reports.Manage))
            rows.AddRange((await LeftBehind.Reports(db).OrderBy(r => r.Id).Take(Max).Select(r => new { r.Reference, Left = r.AuthorId }).ToListAsync(ct))
                .Select(x => (ReportTexts.SubjectKind, x.Reference, x.Left)));
        if (Viewer.Has(Permissions.Documents.Manage))   // who left: the person who added it, or the last one named
            rows.AddRange((await LeftBehind.Documents(db, holders).OrderBy(d => d.Id).Take(Max).Select(d => new
                {
                    d.Reference,
                    Left = db.DocumentPeople.Where(p => p.DocumentId == d.Id).OrderByDescending(p => p.UserId == d.CreatedById).ThenByDescending(p => p.AddedAtUtc)
                        .Select(p => (Guid?)p.UserId).FirstOrDefault() ?? d.CreatedById,
                }).ToListAsync(ct))
                .Select(x => (DocumentTexts.SubjectKind, x.Reference, x.Left)));
        var refs = await People.RefsAsync(db, rows.Select(r => r.Left), ct);
        return [.. rows.Select(r => new HandoverRow(r.Kind, r.Reference, refs.GetValueOrDefault(r.Left)))];
    }

    public async Task<Result> HandOverAsync(HandoverRequest r, CancellationToken ct = default)
    {
        var reason = r.Reason?.Trim();
        if (reason is not { Length: >= WorkItemLimits.ReasonMin and <= 1000 }) return HandoverErrors.ReasonRequired;
        if (r.NewOwnerId == Viewer.UserId) return HandoverErrors.NotYourself;
        var reference = (r.Reference ?? "").Trim().ToUpperInvariant();
        // References are unique across the four kinds; each module looks only at its own records that need a new owner.
        if (Viewer.Has(Permissions.WorkItems.Transfer) && await LeftBehind.WorkItems(db).AnyAsync(w => w.Reference == reference, ct))
            return await workItems.HandOverAsync(reference, r.NewOwnerId, reason, ct);
        if (Viewer.Has(Permissions.Correspondence.Manage) && await LeftBehind.Letters(db).AnyAsync(l => l.Reference == reference, ct))
            return await letters.HandOverAsync(reference, r.NewOwnerId, reason, ct);
        if (Viewer.Has(Permissions.Reports.Manage) && await LeftBehind.Reports(db).AnyAsync(x => x.Reference == reference, ct))
            return await reports.HandOverAsync(reference, r.NewOwnerId, reason, ct);
        if (Viewer.Has(Permissions.Documents.Manage) && await LeftBehind.Documents(db, holders).AnyAsync(d => d.Reference == reference, ct))
            return await documents.HandOverAsync(reference, r.NewOwnerId, reason, ct);
        return HandoverErrors.NotFound;
    }
}
