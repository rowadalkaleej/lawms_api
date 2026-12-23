using Application.DTOs.Tasks;
using Application.Interfaces;
using Infrastructure.Persistence;

namespace Infrastructure.Correspondence;

/// <summary>Calendar entries of kind <c>correspondence</c> (03-design §12): reply dates of unanswered letters. "Mine" = responsible.</summary>
internal sealed class CorrespondenceCalendarSource(ApplicationDbContext db, ICorrespondenceAccess access, IWorkItemAccess items) : ICalendarSource
{
    public string Kind => CalendarEntryKinds.Correspondence;

    public async Task<IReadOnlyList<CalendarEntry>> GetAsync(DateOnly from, DateOnly to, bool everyone, Guid? workItemId, DateOnly today,
        CancellationToken ct = default)
    {
        var viewer = items.CurrentViewer;
        if (!viewer.Has(Permissions.Correspondence.Read)) return [];
        var me = viewer.UserId;
        var q = access.Visible(db.Letters.AsNoTracking(), viewer).Where(l => l.ReplyRequired && l.AnsweredAtUtc == null
            && (l.Status == CorrespondenceStatuses.Registered || l.Status == CorrespondenceStatuses.InProgress) && l.ArchivedAtUtc == null
            && l.ReplyDueDate >= from && l.ReplyDueDate <= to);
        if (!everyone) q = q.Where(l => l.ResponsibleId == me);
        if (workItemId is { } wi) q = q.Where(l => l.WorkItemId == wi);
        var rows = await q.OrderBy(l => l.ReplyDueDate).Take(1000)
            .Select(l => new
            {
                l.Id, l.Reference, l.Subject, l.ReplyDueDate, l.Status,
                Item = db.WorkItems.Where(w => w.Id == l.WorkItemId).Select(w => new { w.Reference, w.Confidentiality }).FirstOrDefault(),
            }).ToListAsync(ct);
        return [.. rows.Select(l => new CalendarEntry(Kind, l.Id, l.Reference, l.Subject, l.ReplyDueDate!.Value, null, null, Priorities.Medium, l.Status,
            l.ReplyDueDate < today, l.Item?.Confidentiality ?? Confidentiality.Internal, CorrespondenceTexts.Link(l.Reference),
            WorkItemReference: l.Item?.Reference))];
    }
}
