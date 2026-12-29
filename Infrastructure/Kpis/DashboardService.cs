using Domain.Errors;
using Application.DTOs.Kpis;
using Application.Interfaces;
using Infrastructure.Notifications;
using Infrastructure.Persistence;

namespace Infrastructure.Kpis;

/// <summary>Dashboard (03-design §6.3): tiles, 6-month trend, active items by category, overdue list. Visible records only.</summary>
internal sealed class DashboardService(ApplicationDbContext db, KpiScope scope) : IDashboardService
{
    private static readonly string[] OpenStatuses = [TaskStatuses.Todo, TaskStatuses.InProgress, TaskStatuses.InReview, TaskStatuses.OnHold];
    private static readonly string[] ReviewKinds = [TaskPendingKinds.Review, WorkItemPendingKinds.ClosureApproval];

    public async Task<Result<Dashboard>> GetAsync(string? preset, DateOnly? from, DateOnly? to, Guid? categoryId, Guid? userId, CancellationToken ct = default)
    {
        if (!scope.CanViewDashboard) return KpiErrors.Forbidden;
        if (userId is not null && userId != scope.Me && !(scope.CanViewTeam || scope.CanViewWorkload)) return KpiErrors.Forbidden;   // Q12
        var (period, error) = await scope.PeriodAsync(preset, from, to, ct);
        if (error is not null) return error;
        return await scope.CachedAsync($"dashboard:{period.From:yyyyMMdd}-{period.To:yyyyMMdd}:{categoryId:N}:{userId:N}", KpiCache.Numbers,
            () => BuildAsync(period, categoryId, userId, ct));
    }

    private async Task<Result<Dashboard>> BuildAsync(KpiPeriod period, Guid? categoryId, Guid? userId, CancellationToken ct)
    {
        var s = await scope.SettingsAsync(ct);
        var today = await scope.TodayAsync(ct);
        var cal = await scope.CalendarAsync(ct);
        var fromUtc = cal.StartOfDayUtc(period.From);
        var toUtc = cal.StartOfDayUtc(period.To.AddDays(1));

        var items = scope.CountableItems(null).Where(w => w.ArchivedAtUtc == null);
        var tasks = scope.CountableTasks(null).Where(t => t.ArchivedAtUtc == null);
        if (categoryId is { } cat)
        {
            items = items.Where(w => w.CategoryId == cat);
            var inCategory = db.WorkItems.Where(w => w.CategoryId == cat).Select(w => w.Id);
            tasks = tasks.Where(t => t.WorkItemId != null && inCategory.Contains(t.WorkItemId.Value));
        }
        if (userId is { } person)
        {
            items = items.Where(w => w.OwnerId == person);
            tasks = tasks.Where(t => t.AssigneeId == person);
        }

        var active = await items.CountAsync(w => w.Status != WorkItemStatuses.Closed && w.Status != WorkItemStatuses.Cancelled, ct);
        var closed = await items.CountAsync(w => w.Status == WorkItemStatuses.Closed && w.ClosedAtUtc >= fromUtc && w.ClosedAtUtc < toUtc, ct);
        var open = await tasks.CountAsync(t => OpenStatuses.Contains(t.Status), ct);
        var completed = await tasks.CountAsync(t => t.Status == TaskStatuses.Done && t.CompletedAtUtc >= fromUtc && t.CompletedAtUtc < toUtc, ct);
        var overdueQ = tasks.Where(t => (t.Status == TaskStatuses.Todo || t.Status == TaskStatuses.InProgress) && t.DueDate < today);
        var overdue = await overdueQ.CountAsync(ct);
        var unassigned = await tasks.CountAsync(t => OpenStatuses.Contains(t.Status) && t.AssigneeId == null, ct);
        var soonEnd = today.AddDays(s.DueSoonDays);
        var dueSoon = await tasks.CountAsync(t => (t.Status == TaskStatuses.Todo || t.Status == TaskStatuses.InProgress)
                                                  && t.DueDate >= today && t.DueDate <= soonEnd, ct);
        var reviewsQ = db.PendingActions.AsNoTracking().Where(p => p.ResolvedAtUtc == null && ReviewKinds.Contains(p.Kind));
        if (userId is { } r) reviewsQ = reviewsQ.Where(p => p.AssigneeUserId == r);
        var reviews = await reviewsQ.CountAsync(ct);
        var routingsQ = scope.CountableRoutings(null)
            .Where(x => (x.Status == RoutingStatuses.Received || x.Status == RoutingStatuses.InAction) && x.Purpose != RoutingPurposes.Information);
        if (userId is { } rt) routingsQ = routingsQ.Where(x => x.ToUserId == rt);
        var routings = await routingsQ.CountAsync(ct);

        var facts = scope.Countable(db.KpiFacts.AsNoTracking(), null);
        if (userId is { } fu) facts = facts.Where(f => f.UserId == fu);
        if (categoryId is { } fc) facts = facts.Where(f => f.CategoryId == fc);
        var onTime = await facts.Where(f => f.Kind == KpiFactKinds.TaskFinished && f.Outcome == KpiOutcomes.Done && f.DueDate != null
                                            && f.OccurredOn >= period.From && f.OccurredOn <= period.To)
            .GroupBy(f => 1).Select(g => new { N = g.Count(), On = g.Count(f => f.OnTime == true) }).FirstOrDefaultAsync(ct);
        var onTimeRate = KpiMath.Rate(onTime?.On ?? 0, onTime?.N ?? 0, s.MinRecords);

        string RateTone(int? v) => v is { } x ? KpiMath.Tone(x, s, null, KpiDirections.Higher) : "neutral";
        // The work item list opens with the dashboard's category and person. Names are the web list's URL parameters, not the API's.
        var sameItems = (categoryId is { } c ? $"&category={c}" : "") + (userId is { } u ? $"&owner={u}" : "");
        // The task list opens on the scope that holds every task the tile counts. A viewer who may not use such a scope
        // (dashboard.view without tasks.read_all: administrator, executive viewer) gets the number without a link.
        string? TaskLink(string filters, bool unassigned = false)
        {
            var v = scope.Viewer;
            var list = !v.Has(Permissions.Tasks.Read) ? null
                : userId == scope.Me ? TaskScopes.Mine
                : v.Has(Permissions.Tasks.ReadAll) ? TaskScopes.All
                : unassigned && userId is null && v.Has(Permissions.Tasks.Assign) ? TaskScopes.Unassigned
                : null;
            if (list is null) return null;
            return $"/tasks?scope={list}&{filters}" + (categoryId is { } inCategory ? $"&category={inCategory}" : "")
                   + (userId is { } assignee && list != TaskScopes.Mine ? $"&assignee={assignee}" : "");
        }
        var openStatuses = "status=" + string.Join(',', OpenStatuses);
        var tiles = new List<DashboardTile>
        {
            new("active_items", active, "neutral", "/work-items?tab=active" + sameItems),
            new("items_closed", closed, "neutral", $"/work-items?tab=closed&status=closed&closedFrom={period.From:yyyy-MM-dd}&closedTo={period.To:yyyy-MM-dd}{sameItems}"),
            new("open_tasks", open, "neutral", TaskLink(openStatuses)),
            new("tasks_completed", completed, "neutral", TaskLink($"status=done&completedFrom={period.From:yyyy-MM-dd}&completedTo={period.To:yyyy-MM-dd}")),
            new("overdue_tasks", overdue, overdue > 0 ? "alert" : "neutral", TaskLink("overdue=true")),
            new("unassigned_tasks", unassigned, unassigned > 0 ? "warn" : "neutral", TaskLink(openStatuses + "&unassigned=true", unassigned: true)),
            new("reviews_waiting", reviews, "neutral", userId is null || userId == scope.Me ? "/inbox?tab=reviews" : null),
            new("routings_waiting", routings, "neutral", null),
            new("due_soon", dueSoon, "neutral", TaskLink($"dueWithin={s.DueSoonDays}")),
            new("on_time_rate", onTimeRate.Value, RateTone(onTimeRate.Value), scope.CanViewTeam ? "/performance/team" : null),
        };

        // Trend: last 6 months, assigned vs completed (facts).
        var first = new DateOnly(today.Year, today.Month, 1).AddMonths(-5);
        var trendRows = await facts.Where(f => f.OccurredOn >= first && (f.Kind == KpiFactKinds.TaskAssigned
                                                                         || (f.Kind == KpiFactKinds.TaskFinished && f.Outcome == KpiOutcomes.Done)))
            .GroupBy(f => new { f.OccurredOn.Year, f.OccurredOn.Month, f.Kind }).Select(g => new { g.Key.Year, g.Key.Month, g.Key.Kind, N = g.Count() })
            .ToListAsync(ct);
        var trend = Enumerable.Range(0, 6).Select(i => first.AddMonths(i)).Select(m => new DashboardTrendPoint($"{m:yyyy-MM}",
            trendRows.Where(x => x.Year == m.Year && x.Month == m.Month && x.Kind == KpiFactKinds.TaskAssigned).Sum(x => x.N),
            trendRows.Where(x => x.Year == m.Year && x.Month == m.Month && x.Kind == KpiFactKinds.TaskFinished).Sum(x => x.N))).ToList();

        var byCat = await items.Where(w => w.Status != WorkItemStatuses.Closed && w.Status != WorkItemStatuses.Cancelled)
            .GroupBy(w => w.CategoryId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        var catIds = byCat.Select(c => c.Key).ToList();
        var labels = await db.LookupItems.AsNoTracking().Where(l => catIds.Contains(l.Id)).Select(l => new { l.Id, l.NameEn, l.NameAr })
            .ToDictionaryAsync(l => l.Id, ct);
        var categories = byCat.Select(c => new DashboardCategory(c.Key, labels.GetValueOrDefault(c.Key)?.NameEn ?? "—",
            labels.GetValueOrDefault(c.Key)?.NameAr ?? "—", c.N)).OrderByDescending(c => c.Active).ToList();

        // Overdue and escalated: newest 50 (by due date, most late first).
        var named = scope.VisibleTasks(null).Select(t => t.Id);   // this list names tasks, so only visible ones
        var late = await overdueQ.Where(t => named.Contains(t.Id)).OrderBy(t => t.DueDate).Take(50)
            .Select(t => new { t.Id, t.Reference, t.Title, t.AssigneeId, Due = t.DueDate!.Value }).ToListAsync(ct);
        var lateIds = late.Select(t => t.Id.ToString()).ToList();
        var escalation = await db.PendingActions.AsNoTracking()
            .Where(p => p.Kind == TaskPendingKinds.Overdue && p.ResolvedAtUtc == null && lateIds.Contains(p.SubjectId))
            .GroupBy(p => p.SubjectId).Select(g => new { g.Key, Level = g.Max(p => p.EscalationLevel) }).ToDictionaryAsync(x => x.Key, x => (int)x.Level, ct);
        var lateTaskIds = late.Select(t => t.Id).ToList();
        var delays = (await db.TaskUpdates.AsNoTracking().Where(u => lateTaskIds.Contains(u.TaskId) && u.Kind == WorkItemUpdateKinds.Delay)
                .Select(u => new { u.TaskId, u.Body, u.CreatedAtUtc }).ToListAsync(ct))
            .GroupBy(u => u.TaskId).ToDictionary(g => g.Key, g => g.OrderByDescending(u => u.CreatedAtUtc).First().Body);
        var refs = await People.RefsAsync(db, late.Where(t => t.AssigneeId != null).Select(t => t.AssigneeId!.Value), ct);
        var overdueList = late.Select(t => new DashboardOverdue(t.Id, t.Reference, t.Title,
            t.AssigneeId is { } a ? refs.GetValueOrDefault(a) : null, t.Due, today.DayNumber - t.Due.DayNumber,
            escalation.GetValueOrDefault(t.Id.ToString()), delays.GetValueOrDefault(t.Id))).ToList();

        return new Dashboard(period, tiles, trend, categories, overdueList, overdue);
    }
}
