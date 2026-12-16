using API.Security;
using Application.Abstractions.Pagination;
using Application.DTOs.Kpis;
using Application.Interfaces;
using Domain.Constants;
using Infrastructure.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace API.Endpoints;

/// <summary>
/// Feature 08 (05-api §1): /api/workload, /api/performance, /api/dashboard, /api/kpi-settings. Permissions are checked
/// here where they are fixed and in the services where "self or permission" applies (403 / 404 per 03-design §4).
/// </summary>
internal sealed class KpiEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var self = new SelfScopedAttribute();
        var checkedInService = new AnyAuthenticatedUserAttribute();   // "self or permission", checked per call (03-design §4)
        var w = app.MapGroup("/api/workload").WithTags("Workload").RequireAuthorization();
        w.MapGet("/", async (IWorkloadService s, CancellationToken ct) => Ok(await s.TeamAsync(ct)))
            .WithMetadata(new HasPermissionAttribute(Permissions.Workload.View))
            .WithSummary("Team workload rows (visible counts, load level from all work).").Produces<WorkloadTeam>().ProducesProblem(403);
        w.MapGet("/me", async (IWorkloadService s, CancellationToken ct) => Ok(await s.MeAsync(ct))).WithMetadata(self)
            .WithSummary("My own load card.").Produces<WorkloadRow>();
        w.MapGet("/{userId:guid}", async (Guid userId, IWorkloadService s, CancellationToken ct) => Ok(await s.PersonAsync(userId, ct))).WithMetadata(checkedInService)
            .WithSummary("One person's workload with the lists (workload.view or self).").Produces<PersonWorkload>().ProducesProblem(403).ProducesProblem(404);
        w.MapPost("/redistribute", async ([FromBody] RedistributeRequest body, IWorkloadService s, CancellationToken ct) =>
            {
                var r = await s.RedistributeAsync(body, ct);
                if (r.IsFailure) return r.ToProblem();
                return r.Value.Refused.Count > 0
                    ? Results.Problem(statusCode: 409, title: "Kpi.RedistributeRefused", detail: "Some tasks can't be reassigned; nothing changed.",
                        extensions: new Dictionary<string, object?> { ["code"] = "Kpi.RedistributeRefused", ["rows"] = r.Value.Refused })
                    : Results.Ok(r.Value);
            }).RequireRateLimiting(RateLimitPolicies.KpiWrite).WithMetadata(checkedInService)
            .WithSummary("Reassign up to 50 open tasks at once, all or nothing (F06 reassign rules per task).")
            .Produces<RedistributeResult>().ProducesProblem(400).ProducesProblem(409);

        var p = app.MapGroup("/api/performance").WithTags("Performance").RequireAuthorization();
        p.MapGet("/definitions", async (IPerformanceService s, CancellationToken ct) => Results.Ok(await s.DefinitionsAsync(ct))).WithMetadata(checkedInService)
            .WithSummary("KPI codes, labels, definitions, colours, periods and the caller's flags.").Produces<KpiDefinitions>();
        p.MapGet("/me", async (IPerformanceService s, CancellationToken ct, string? preset = null, DateOnly? from = null, DateOnly? to = null) =>
                Ok(await s.MeAsync(preset, from, to, ct))).WithMetadata(self)
            .WithSummary("My KPIs for a period.").Produces<PersonPerformance>().ProducesProblem(400);
        p.MapGet("/team", async (IPerformanceService s, CancellationToken ct, string? preset = null, DateOnly? from = null, DateOnly? to = null) =>
                Ok(await s.TeamAsync(preset, from, to, ct)))
            .WithMetadata(new HasPermissionAttribute(Permissions.Performance.ViewTeam))
            .WithSummary("One row per listed person.").Produces<PerformanceTeam>().ProducesProblem(403);
        p.MapGet("/{userId:guid}", async (Guid userId, IPerformanceService s, CancellationToken ct, string? preset = null, DateOnly? from = null,
                DateOnly? to = null) => Ok(await s.PersonAsync(userId, preset, from, to, ct))).WithMetadata(checkedInService)
            .WithSummary("One person's KPIs (self or performance.view_team; audited when not self).")
            .Produces<PersonPerformance>().ProducesProblem(403).ProducesProblem(404);
        p.MapGet("/{userId:guid}/trend", async (Guid userId, IPerformanceService s, CancellationToken ct, int months = 6) =>
                Ok(await s.TrendAsync(userId, months, ct))).WithMetadata(checkedInService)
            .WithSummary("Monthly series for the person.").Produces<PerformanceTrend>().ProducesProblem(403);
        p.MapGet("/{userId:guid}/records", async (Guid userId, IPerformanceService s, CancellationToken ct, string? kpi = null, string? preset = null,
                DateOnly? from = null, DateOnly? to = null, int page = 1) => Ok(await s.RecordsAsync(userId, kpi, preset, from, to, page, ct))).WithMetadata(checkedInService)
            .WithSummary("Records behind a number (visible records only).").Produces<PagedResult<PerformanceRecord>>().ProducesProblem(403);

        app.MapGet("/api/dashboard", async (IDashboardService s, CancellationToken ct, string? preset = null, DateOnly? from = null, DateOnly? to = null,
                Guid? categoryId = null, Guid? userId = null) => Ok(await s.GetAsync(preset, from, to, categoryId, userId, ct)))
            .WithTags("Dashboard").RequireAuthorization().WithMetadata(new HasPermissionAttribute(Permissions.Dashboard.View))
            .WithSummary("Tiles, trend, active items by category, overdue list.").Produces<Dashboard>().ProducesProblem(403);

        var k = app.MapGroup("/api/kpi-settings").WithTags("KPI settings").RequireAuthorization()
            .WithMetadata(new HasPermissionAttribute(Permissions.Configuration.Manage));
        k.MapGet("/", async (IKpiSettingsService s, CancellationToken ct) => Results.Ok(await s.GetAsync(ct)))
            .WithSummary("Workload and KPI settings.").Produces<KpiSettingsDto>();
        k.MapPut("/", async ([FromBody] KpiSettingsRequest body, IKpiSettingsService s, CancellationToken ct) => Ok(await s.UpdateAsync(body, ct)))
            .RequireRateLimiting(RateLimitPolicies.KpiWrite)
            .WithSummary("Save the settings (send the updatedAtUtc you read).").Produces<KpiSettingsDto>().ProducesProblem(400).ProducesProblem(409);

        app.MapGet("/api/kpi-history/count", async (IKpiSettingsService s, CancellationToken ct, Guid? workItemId = null, Guid? taskId = null) =>
                Ok(await s.HistoryCountAsync(workItemId, taskId, ct))).WithMetadata(checkedInService)
            .WithTags("KPI settings").RequireAuthorization()
            .WithSummary("Q8: KPI records a delete would keep or remove (needs the delete permission).").Produces<KpiHistoryCount>().ProducesProblem(403);
    }

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();
}
