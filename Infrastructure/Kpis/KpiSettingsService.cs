using Domain.Errors;
using Application.DTOs.Kpis;
using Application.Interfaces;
using Infrastructure.Persistence;

namespace Infrastructure.Kpis;

/// <summary>KPI settings (03-design §10): read and saved by <c>configuration.manage</c>, audited old → new.</summary>
internal sealed class KpiSettingsService(ApplicationDbContext db, KpiScope scope, IKpiRecorder recorder, IAuditService audit) : IKpiSettingsService
{
    private static KpiSettingsDto ToDto(KpiSettings s) => new(s.CapacityPoints, s.WeightSimple, s.WeightModerate, s.WeightComplex,
        s.LightBelowPercent, s.HighAbovePercent, s.DueSoonDays, s.MinRecords, s.GoodRatePercent, s.WarnRatePercent, s.DefaultPeriod,
        s.EvaluationEditDays, s.OverdueAlertCount, s.DigestEnabled, s.BackfilledAtUtc, s.UpdatedAtUtc);

    public async Task<KpiSettingsDto> GetAsync(CancellationToken ct = default) => ToDto(await db.KpiSettings.AsNoTracking().FirstAsync(ct));

    public async Task<Result<KpiSettingsDto>> UpdateAsync(KpiSettingsRequest r, CancellationToken ct = default)
    {
        var values = new KpiSettingsValues(r.CapacityPoints, r.WeightSimple, r.WeightModerate, r.WeightComplex, r.LightBelowPercent,
            r.HighAbovePercent, r.DueSoonDays, r.MinRecords, r.GoodRatePercent, r.WarnRatePercent, r.DefaultPeriod ?? "", r.EvaluationEditDays,
            r.OverdueAlertCount, r.DigestEnabled);
        var valid = KpiSettings.Validate(values);
        if (valid.IsFailure) return valid.Error;
        var row = await db.KpiSettings.FirstAsync(ct);
        if (row.UpdatedAtUtc is { } stamp && (r.UpdatedAtUtc is not { } seen || Math.Abs((stamp - seen).TotalMilliseconds) > 1))
            return KpiErrors.Concurrency;
        var before = row.Values;
        row.Update(values, scope.Me, scope.Now);
        await audit.LogAsync(AuditAction.KpiSettingsChanged, AuditOutcome.Success, "KpiSettings", KpiSettings.SingletonId.ToString(),
            "Changed the workload and KPI settings.", oldValues: before, newValues: values, ct: ct);
        scope.Cache.ForgetAll();   // weights, capacity, thresholds change everyone's numbers
        return ToDto(row);
    }

    public async Task<Result<KpiHistoryCount>> HistoryCountAsync(Guid? workItemId, Guid? taskId, CancellationToken ct = default)
    {
        if (workItemId is { } item)
        {
            if (!scope.Viewer.Has(Permissions.WorkItems.Delete)) return KpiErrors.Forbidden;
            // Only for a record the caller can see (no counts about confidential records they can't open).
            if (!await scope.VisibleItems(null).AnyAsync(w => w.Id == item, ct)) return KpiErrors.Forbidden;
            var (facts, people) = await recorder.CountForWorkItemAsync(item, ct);
            return new KpiHistoryCount(facts, people);
        }
        if (taskId is { } task)
        {
            if (!scope.Viewer.Has(Permissions.Tasks.Delete)) return KpiErrors.Forbidden;
            if (!await scope.VisibleTasks(null).AnyAsync(t => t.Id == task, ct)) return KpiErrors.Forbidden;
            var ids = await db.Tasks.AsNoTracking().Where(t => t.Id == task || t.ParentId == task).Select(t => t.Id).ToListAsync(ct);
            var (facts, people) = await recorder.CountForTasksAsync(ids, ct);
            return new KpiHistoryCount(facts, people);
        }
        return Error.BadRequest("Kpi.HistoryTarget", "Give a work item or a task.");
    }
}
