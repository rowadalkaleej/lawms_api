using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Correspondence;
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
}

internal sealed class HandoverService(
    ApplicationDbContext db, IWorkItemAccess access, IWorkItemService workItems, ICorrespondenceService letters, IReportService reports) : IHandoverService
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
        var refs = await People.RefsAsync(db, rows.Select(r => r.Left), ct);
        return [.. rows.Select(r => new HandoverRow(r.Kind, r.Reference, refs.GetValueOrDefault(r.Left)))];
    }

    public async Task<Result> HandOverAsync(HandoverRequest r, CancellationToken ct = default)
    {
        var reason = r.Reason?.Trim();
        if (reason is not { Length: >= WorkItemLimits.ReasonMin and <= 1000 }) return HandoverErrors.ReasonRequired;
        if (r.NewOwnerId == Viewer.UserId) return HandoverErrors.NotYourself;
        var reference = (r.Reference ?? "").Trim().ToUpperInvariant();
        // References are unique across the three kinds; each module looks only at its own records that need a new owner.
        if (Viewer.Has(Permissions.WorkItems.Transfer) && await LeftBehind.WorkItems(db).AnyAsync(w => w.Reference == reference, ct))
            return await workItems.HandOverAsync(reference, r.NewOwnerId, reason, ct);
        if (Viewer.Has(Permissions.Correspondence.Manage) && await LeftBehind.Letters(db).AnyAsync(l => l.Reference == reference, ct))
            return await letters.HandOverAsync(reference, r.NewOwnerId, reason, ct);
        if (Viewer.Has(Permissions.Reports.Manage) && await LeftBehind.Reports(db).AnyAsync(x => x.Reference == reference, ct))
            return await reports.HandOverAsync(reference, r.NewOwnerId, reason, ct);
        return HandoverErrors.NotFound;
    }
}
