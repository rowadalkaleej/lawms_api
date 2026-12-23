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
        w.MapGet("/", async (IWorkloadService s, IKpiExportService x, CancellationToken ct, string? format = null, string? lang = null) =>
                Format(format) is { } bad ? bad : IsXlsx(format) ? File(await x.WorkloadAsync(lang, ct)) : Ok(await s.TeamAsync(ct)))
            .WithMetadata(new HasPermissionAttribute(Permissions.Workload.View)).RequireRateLimiting(RateLimitPolicies.KpiExport)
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
        p.MapGet("/team", async (IPerformanceService s, IKpiExportService x, CancellationToken ct, string? preset = null, DateOnly? from = null,
                DateOnly? to = null, string? format = null, string? lang = null) =>
                Format(format) is { } bad ? bad
                : IsXlsx(format) ? File(await x.TeamPerformanceAsync(preset, from, to, lang, ct)) : Ok(await s.TeamAsync(preset, from, to, ct)))
            .WithMetadata(new HasPermissionAttribute(Permissions.Performance.ViewTeam)).RequireRateLimiting(RateLimitPolicies.KpiExport)
            .WithSummary("One row per listed person.").Produces<PerformanceTeam>().ProducesProblem(403);
        p.MapGet("/{userId:guid}", async (Guid userId, IPerformanceService s, CancellationToken ct, string? preset = null, DateOnly? from = null,
                DateOnly? to = null) => Ok(await s.PersonAsync(userId, preset, from, to, ct))).WithMetadata(checkedInService)
            .WithSummary("One person's KPIs (self or performance.view_team; audited when not self).")
            .Produces<PersonPerformance>().ProducesProblem(403).ProducesProblem(404);
        p.MapGet("/{userId:guid}/trend", async (Guid userId, IPerformanceService s, CancellationToken ct, int months = 6) =>
                Ok(await s.TrendAsync(userId, months, ct))).WithMetadata(checkedInService)
            .WithSummary("Monthly series for the person.").Produces<PerformanceTrend>().ProducesProblem(403);
        p.MapGet("/{userId:guid}/records", async (Guid userId, IPerformanceService s, IKpiExportService x, CancellationToken ct, string? kpi = null,
                string? preset = null, DateOnly? from = null, DateOnly? to = null, int page = 1, string? format = null, string? lang = null) =>
                Format(format) is { } bad ? bad
                : IsXlsx(format) ? File(await x.PersonRecordsAsync(userId, kpi, preset, from, to, lang, ct))
                : Ok(await s.RecordsAsync(userId, kpi, preset, from, to, page, ct))).WithMetadata(checkedInService)
            .RequireRateLimiting(RateLimitPolicies.KpiExport)
            .WithSummary("Records behind a number (visible records only).").Produces<PagedResult<PerformanceRecord>>().ProducesProblem(403);

        app.MapGet("/api/dashboard", async (IDashboardService s, IKpiExportService x, CancellationToken ct, string? preset = null, DateOnly? from = null,
                DateOnly? to = null, Guid? categoryId = null, Guid? userId = null, string? format = null, string? lang = null) =>
                Format(format) is { } bad ? bad
                : IsXlsx(format) ? File(await x.DashboardAsync(preset, from, to, categoryId, userId, lang, ct))
                : Ok(await s.GetAsync(preset, from, to, categoryId, userId, ct)))
            .WithTags("Dashboard").RequireAuthorization().WithMetadata(new HasPermissionAttribute(Permissions.Dashboard.View))
            .RequireRateLimiting(RateLimitPolicies.KpiExport)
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

        // ── added features (09-added-features) ──
        w.MapGet("/forecast", async (IKpiExtrasService s, CancellationToken ct, int weeks = 4) => Ok(await s.ForecastAsync(weeks, ct)))
            .WithMetadata(new HasPermissionAttribute(Permissions.Workload.View))
            .WithSummary("X8: load points of open tasks due per week against weekly capacity.").Produces<WorkloadForecast>();
        w.MapGet("/candidates", async (IKpiExtrasService s, CancellationToken ct, Guid? taskId = null, Guid? workItemId = null) =>
                Ok(await s.CandidatesAsync(taskId, workItemId, ct)))
            .WithMetadata(new HasPermissionAttribute(Permissions.Workload.View))
            .WithSummary("X9: people with their load level, lightest first, flagged when not on a confidential item.")
            .Produces<IReadOnlyList<AssignCandidate>>();
        w.MapGet("/{userId:guid}/capacity", async (Guid userId, IKpiExtrasService s, CancellationToken ct) =>
                await s.CapacityAsync(userId, ct) is { } c ? Results.Ok(c) : Results.NoContent())
            .WithMetadata(new HasPermissionAttribute(Permissions.Workload.View))
            .WithSummary("X2: the person's own capacity, or 204 when the shared one applies.").Produces<PersonCapacity>().Produces(204);
        w.MapPut("/{userId:guid}/capacity", async (Guid userId, [FromBody] CapacityRequest body, IKpiExtrasService s, CancellationToken ct) =>
                Ok(await s.SetCapacityAsync(userId, body, ct))).RequireRateLimiting(RateLimitPolicies.KpiWrite)
            .WithMetadata(new HasPermissionAttribute(Permissions.Workload.View))
            .WithSummary("X2: set a person's capacity with a reason and an optional end date.").Produces<PersonCapacity>().ProducesProblem(400);
        w.MapDelete("/{userId:guid}/capacity", async (Guid userId, IKpiExtrasService s, CancellationToken ct) =>
                NoContent(await s.ClearCapacityAsync(userId, ct))).RequireRateLimiting(RateLimitPolicies.KpiWrite)
            .WithMetadata(new HasPermissionAttribute(Permissions.Workload.View)).WithSummary("X2: back to the shared capacity.").Produces(204);

        p.MapGet("/team/routings", async (IKpiExtrasService s, CancellationToken ct, string? preset = null, DateOnly? from = null, DateOnly? to = null) =>
                Ok(await s.RoutingReportAsync(preset, from, to, null, ct)))
            .WithMetadata(new HasPermissionAttribute(Permissions.Performance.ViewTeam))
            .WithSummary("X16: routings answered, response and acknowledge times, on time, returned, open and overdue now.").Produces<RoutingReport>();
        p.MapGet("/me/routings", async (IKpiExtrasService s, Application.Abstractions.Authentication.ICurrentUser me, CancellationToken ct, string? preset = null, DateOnly? from = null,
                DateOnly? to = null) => Ok(await s.RoutingReportAsync(preset, from, to, me.UserId, ct))).WithMetadata(self)
            .WithSummary("X16: my own routing row.").Produces<RoutingReport>();
        p.MapGet("/team/letters", async (IKpiExtrasService s, CancellationToken ct, string? preset = null, DateOnly? from = null, DateOnly? to = null) =>
                Ok(await s.LetterReportAsync(preset, from, to, null, ct)))
            .WithMetadata(new HasPermissionAttribute(Permissions.Performance.ViewTeam))
            .WithSummary("Letters per person and for the team: time to each step, on time, returns, overdue now. Totals only.").Produces<LetterReport>();
        p.MapGet("/me/letters", async (IKpiExtrasService s, Application.Abstractions.Authentication.ICurrentUser me, CancellationToken ct, string? preset = null, DateOnly? from = null,
                DateOnly? to = null) => Ok(await s.LetterReportAsync(preset, from, to, me.UserId, ct))).WithMetadata(self)
            .WithSummary("My own letter row.").Produces<LetterReport>();
        p.MapPost("/{userId:guid}/summary-generated", async (Guid userId, [FromBody] SummaryGeneratedRequest body, IKpiExtrasService s,
                CancellationToken ct) => NoContent(await s.SummaryGeneratedAsync(userId, body, ct)))
            .WithMetadata(new HasPermissionAttribute(Permissions.Performance.ViewTeam)).RequireRateLimiting(RateLimitPolicies.KpiWrite)
            .WithSummary("X14: record that a performance summary was printed (nothing else is stored).").Produces(204);

        app.MapGet("/api/dashboard/categories", async (IKpiExtrasService s, CancellationToken ct, string? preset = null, DateOnly? from = null,
                DateOnly? to = null) => Ok(await s.CategoriesAsync(preset, from, to, ct)))
            .WithTags("Dashboard").RequireAuthorization().WithMetadata(new HasPermissionAttribute(Permissions.Dashboard.View))
            .WithSummary("X10: KPIs per work item category and per task type.").Produces<CategoryKpis>();

        var targets = app.MapGroup("/api/kpi-targets").WithTags("KPI settings").RequireAuthorization();
        targets.MapGet("/", async (IKpiExtrasService s, CancellationToken ct) => Results.Ok(await s.TargetsAsync(ct))).WithMetadata(checkedInService)
            .WithSummary("X3: KPI targets (everyone reads them for the colours).").Produces<IReadOnlyList<KpiTargetDto>>();
        targets.MapPut("/", async ([FromBody] KpiTargetsRequest body, IKpiExtrasService s, CancellationToken ct) => Ok(await s.SetTargetsAsync(body, ct)))
            .WithMetadata(new HasPermissionAttribute(Permissions.Performance.ViewTeam)).RequireRateLimiting(RateLimitPolicies.KpiWrite)
            .WithSummary("X3: set or remove targets (null target removes).").Produces<IReadOnlyList<KpiTargetDto>>().ProducesProblem(400);

        app.MapGet("/api/overview/kpis", async (IKpiExtrasService s, CancellationToken ct) => Results.Ok(await s.OverviewAsync(ct)))
            .WithTags("Overview").RequireAuthorization().WithMetadata(self)
            .WithSummary("X7: my load, due soon, on-time rate, reviews waiting; team tiles for team viewers.").Produces<OverviewKpis>();
    }

    private static IResult NoContent(Result r) => r.IsSuccess ? Results.NoContent() : r.ToProblem();

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();

    // X6: the page endpoints also answer ?format=xlsx (rule V and permissions are the screen's; limited by "kpi-export").
    private static bool IsXlsx(string? format) => string.Equals(format, "xlsx", StringComparison.OrdinalIgnoreCase);

    private static IResult? Format(string? format) =>
        format is null || IsXlsx(format) || string.Equals(format, "json", StringComparison.OrdinalIgnoreCase)
            ? null : Result.Failure(Domain.Errors.KpiErrors.ExportFormatInvalid).ToProblem();

    private static IResult File(Result<KpiFile> r) =>
        r.IsSuccess ? Results.File(r.Value.Content, KpiFile.ContentType, r.Value.FileName) : r.ToProblem();
}
