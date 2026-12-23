using Domain.Errors;
using Application.DTOs.Kpis;
using Application.DTOs.Tasks;
using Application.Interfaces;
using Infrastructure.Persistence;

namespace Infrastructure.Kpis;

/// <summary>
/// Live workload (03-design §6.1, §7, §8). Counts and lists are the records the viewer can see; the load level comes from
/// all of the person's open tasks so assignment stays fair (Q10).
/// </summary>
internal sealed class WorkloadService(ApplicationDbContext db, KpiScope scope, ITaskService tasks, IAuditService audit) : IWorkloadService
{
    private static readonly string[] Load = [TaskStatuses.Todo, TaskStatuses.InProgress, TaskStatuses.InReview];
    private static readonly string[] ReviewKinds = [TaskPendingKinds.Review, WorkItemPendingKinds.ClosureApproval];

    public async Task<Result<WorkloadTeam>> TeamAsync(CancellationToken ct = default)
    {
        if (!scope.CanViewWorkload) return KpiErrors.Forbidden;
        return await scope.CachedAsync("workload", KpiCache.Workload, async () =>
        {
            var people = await scope.WorkPeopleAsync(ct);
            var rows = await RowsAsync(people, null, ct);
            return Result.Success(new WorkloadTeam(scope.Now, (await scope.SettingsAsync(ct)).CapacityPoints, [.. KpiScope.ByName(rows, r => r.Person)]));
        });
    }

    public async Task<Result<WorkloadRow>> MeAsync(CancellationToken ct = default) => (await RowsAsync([scope.Me], scope.Me, ct)).Single();

    public async Task<Result<PersonWorkload>> PersonAsync(Guid userId, CancellationToken ct = default)
    {
        var denied = await scope.CheckPersonAsync(userId, Permissions.Workload.View, ct);
        if (denied is not null) return denied;
        var summary = (await RowsAsync([userId], userId, ct)).Single();
        var today = await scope.TodayAsync(ct);
        var visible = scope.VisibleTasks(userId).Where(t => t.AssigneeId == userId && t.ArchivedAtUtc == null);
        var taskRows = await (from t in visible
                              where Load.Contains(t.Status) || t.Status == TaskStatuses.OnHold
                              join w in db.WorkItems.AsNoTracking() on t.WorkItemId equals w.Id into wi
                              from w in wi.DefaultIfEmpty()
                              orderby t.DueDate == null, t.DueDate, t.ReferenceNumber
                              select new { t, Item = w != null ? w.Reference : null }).Take(500).ToListAsync(ct);
        var list = taskRows.Select(x => new WorkloadTask(x.t.Id, x.t.Reference, x.t.Title, x.t.Status, x.t.Priority, x.t.Complexity, x.t.DueDate,
            TaskStatuses.IsActive(x.t.Status) && x.t.DueDate < today, x.Item, x.t.EstimatedHours, x.t.ActualHours, x.t.Version)).ToList();
        var owned = await scope.VisibleItems(userId)
            .Where(w => w.OwnerId == userId && w.ArchivedAtUtc == null && w.Status != WorkItemStatuses.Closed && w.Status != WorkItemStatuses.Cancelled)
            .OrderBy(w => w.DueDate).Take(200)
            .Select(w => new WorkloadItem(w.Id, w.Reference, w.Title, w.Status, w.Priority, w.DueDate)).ToListAsync(ct);
        // Reviews waiting: only of records the viewer can open.
        var seesTasks = scope.VisibleTasks(userId).Select(t => t.Id.ToString());
        var seesItems = scope.VisibleItems(userId).Select(w => w.Id.ToString());
        var reviews = await db.PendingActions.AsNoTracking()
            .Where(p => p.AssigneeUserId == userId && p.ResolvedAtUtc == null && ReviewKinds.Contains(p.Kind)
                        && (p.Kind == TaskPendingKinds.Review ? seesTasks.Contains(p.SubjectId) : seesItems.Contains(p.SubjectId)))
            .OrderBy(p => p.OpenedAtUtc).Take(100)
            .Select(p => new WorkloadReview(p.Kind, p.Reference, p.TitleEn, p.TitleAr, p.Link, p.OpenedAtUtc)).ToListAsync(ct);
        return new PersonWorkload(summary, [.. list.Where(t => t.Status != TaskStatuses.OnHold)], [.. list.Where(t => t.Status == TaskStatuses.OnHold)],
            owned, reviews, scope.Viewer.Has(Permissions.Tasks.Assign));
    }

    /// <summary>One row per person; <paramref name="self"/> set when the rows are the viewer's own (counts everything).</summary>
    private async Task<List<WorkloadRow>> RowsAsync(IReadOnlyCollection<Guid> ids, Guid? self, CancellationToken ct)
    {
        var list = ids.ToList();
        var s = await scope.SettingsAsync(ct);
        var today = await scope.TodayAsync(ct);
        var soon = today.AddDays(s.DueSoonDays);

        // Load from ALL open tasks (Q10).
        var all = await db.Tasks.AsNoTracking()
            .Where(t => t.AssigneeId != null && list.Contains(t.AssigneeId.Value) && t.ArchivedAtUtc == null && Load.Contains(t.Status))
            .GroupBy(t => new { t.AssigneeId, t.Complexity }).Select(g => new { g.Key.AssigneeId, g.Key.Complexity, N = g.Count() }).ToListAsync(ct);

        var visible = scope.CountableTasks(self).Where(t => t.AssigneeId != null && list.Contains(t.AssigneeId.Value) && t.ArchivedAtUtc == null);
        var counts = await visible.Where(t => TaskStatuses.Open.Contains(t.Status))
            .GroupBy(t => new { t.AssigneeId, t.Status, t.Complexity })
            .Select(g => new
            {
                g.Key.AssigneeId, g.Key.Status, g.Key.Complexity, N = g.Count(),
                Overdue = g.Count(t => (t.Status == TaskStatuses.Todo || t.Status == TaskStatuses.InProgress) && t.DueDate < today),
                Soon = g.Count(t => (t.Status == TaskStatuses.Todo || t.Status == TaskStatuses.InProgress) && t.DueDate >= today && t.DueDate <= soon),
                Remaining = g.Where(t => t.EstimatedHours != null)
                    .Sum(t => t.EstimatedHours!.Value - (t.ActualHours ?? 0) > 0 ? t.EstimatedHours!.Value - (t.ActualHours ?? 0) : 0),
                NoEstimate = g.Count(t => t.EstimatedHours == null),
            }).ToListAsync(ct);
        var owned = await scope.CountableItems(self)
            .Where(w => list.Contains(w.OwnerId) && w.ArchivedAtUtc == null && w.Status != WorkItemStatuses.Closed && w.Status != WorkItemStatuses.Cancelled)
            .GroupBy(w => w.OwnerId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var reviews = await db.PendingActions.AsNoTracking()
            .Where(p => list.Contains(p.AssigneeUserId) && p.ResolvedAtUtc == null && ReviewKinds.Contains(p.Kind))
            .GroupBy(p => p.AssigneeUserId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var routings = await scope.CountableRoutings(self)
            .Where(r => list.Contains(r.ToUserId) && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction)
                        && r.Purpose != RoutingPurposes.Information)
            .GroupBy(r => r.ToUserId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var people = await scope.PeopleAsync(list, ct);
        var capacities = await scope.CapacitiesAsync(list, ct);

        var rows = new List<WorkloadRow>();
        foreach (var id in list.Where(people.ContainsKey))
        {
            var mine = counts.Where(c => c.AssigneeId == id).ToList();
            int Of(string status) => mine.Where(c => c.Status == status).Sum(c => c.N);
            var load = mine.Where(c => Load.Contains(c.Status)).ToList();
            int Cx(string complexity) => load.Where(c => c.Complexity == complexity).Sum(c => c.N);
            int AllCx(string complexity) => all.Where(a => a.AssigneeId == id && a.Complexity == complexity).Sum(a => a.N);
            var open = new OpenTaskCounts(load.Sum(c => c.N), Cx(TaskComplexities.Simple), Cx(TaskComplexities.Moderate), Cx(TaskComplexities.Complex),
                Of(TaskStatuses.Todo), Of(TaskStatuses.InProgress), Of(TaskStatuses.InReview));
            var points = KpiMath.LoadPoints(s, AllCx(TaskComplexities.Simple), AllCx(TaskComplexities.Moderate), AllCx(TaskComplexities.Complex));
            var capacity = capacities.TryGetValue(id, out var c) ? c : s.CapacityPoints;
            var percent = KpiMath.LoadPercent(points, capacity);
            rows.Add(new WorkloadRow(people[id], open, Of(TaskStatuses.OnHold), Of(TaskStatuses.Scheduled), mine.Sum(x => x.Overdue), mine.Sum(x => x.Soon),
                owned.GetValueOrDefault(id), reviews.GetValueOrDefault(id), routings.GetValueOrDefault(id),
                load.Sum(x => x.Remaining), load.Sum(x => x.NoEstimate), points, capacity, Math.Min(percent, 9999), KpiMath.LoadLevel(s, percent)));
        }
        return rows;
    }

    /// <summary>Q20: all or nothing; each row runs the F06 reassign (notices, pending actions, delegation end, audit).</summary>
    public async Task<Result<RedistributeResult>> RedistributeAsync(RedistributeRequest r, CancellationToken ct = default)
    {
        var changes = r.Changes ?? [];
        if (changes.Count == 0) return KpiErrors.RedistributeEmpty;
        if (changes.Count > KpiLimits.MaxRedistribute) return KpiErrors.RedistributeTooMany;
        if (changes.Select(c => c.TaskId).Distinct().Count() != changes.Count) return KpiErrors.RedistributeEmpty;

        var refused = new List<RedistributeRefusal>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var change in changes)
        {
            Result<TaskVersionResponse> done;
            try
            {
                done = await tasks.AssignAsync(change.TaskId,
                    new AssignTaskRequest(change.AssigneeId, "Workload redistribution", change.Version, change.ConfirmAddToWorkItem), ct);
            }
            catch (DbUpdateException)
            {
                done = KpiErrors.Concurrency;
            }
            if (done.IsFailure) refused.Add(new RedistributeRefusal(change.TaskId, done.Error.Code));
        }
        if (refused.Count > 0)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return new RedistributeResult(0, refused);
        }
        await audit.LogAsync(AuditAction.WorkloadRedistributed, AuditOutcome.Success, "Workload", null,
            $"Reassigned {changes.Count} task(s) from the workload page.",
            newValues: new { Count = changes.Count, People = changes.Select(c => c.AssigneeId).Distinct().Count() }, ct: ct);
        await tx.CommitAsync(ct);
        scope.Cache.Forget(scope.Me);
        return new RedistributeResult(changes.Count, []);
    }
}
