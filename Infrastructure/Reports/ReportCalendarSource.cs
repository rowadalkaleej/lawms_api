using Application.DTOs.Tasks;
using Application.Interfaces;
using Infrastructure.Persistence;

namespace Infrastructure.Reports;

/// <summary>
/// Calendar entries of kind <c>report</c> (03-design §13): due dates of open reports (draft / in approval) the viewer can see.
/// "Mine" = author, contributor or the approver of the current step.
/// </summary>
internal sealed class ReportCalendarSource(ApplicationDbContext db, IReportAccess access, IWorkItemAccess items) : ICalendarSource
{
    public string Kind => CalendarEntryKinds.Report;

    public async Task<IReadOnlyList<CalendarEntry>> GetAsync(DateOnly from, DateOnly to, bool everyone, Guid? workItemId, DateOnly today,
        CancellationToken ct = default)
    {
        var viewer = items.CurrentViewer;
        if (!viewer.Has(Permissions.Reports.Read)) return [];
        var me = viewer.UserId;
        var q = access.Visible(db.Reports.AsNoTracking(), viewer)
            .Where(r => r.ArchivedAtUtc == null && r.DueDate != null && r.DueDate >= from && r.DueDate <= to
                        && (r.Status == ReportStatuses.Draft || r.Status == ReportStatuses.InApproval));
        if (!everyone)
            q = q.Where(r => db.ReportPeople.Any(p => p.ReportId == r.Id && p.UserId == me
                                                      && (p.Role == ReportPersonRoles.Author || p.Role == ReportPersonRoles.Contributor))
                             || (r.Status == ReportStatuses.InApproval
                                 && db.ReportApprovalSteps.Any(s => s.ReportId == r.Id && s.Position == r.CurrentStep && s.ApproverId == me)));
        if (workItemId is { } wi) q = q.Where(r => r.WorkItemId == wi);
        var rows = await q.OrderBy(r => r.DueDate).Take(1000)
            .Select(r => new
            {
                r.Id, r.Reference, r.Title, r.DueDate, r.Status, r.EffectiveLevel,
                Item = db.WorkItems.Where(w => w.Id == r.WorkItemId).Select(w => w.Reference).FirstOrDefault(),
            }).ToListAsync(ct);
        return [.. rows.Select(r => new CalendarEntry(Kind, r.Id, r.Reference, r.Title, r.DueDate!.Value, null, null, Priorities.Medium, r.Status,
            r.DueDate < today, r.EffectiveLevel, ReportTexts.Link(r.Reference), WorkItemReference: r.Item))];
    }
}
