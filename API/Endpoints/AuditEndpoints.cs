using API.Security;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Employees;
using Application.Features.Audit;
using Application.Interfaces;
using Domain.Constants;
using Infrastructure.Authorization;

namespace API.Endpoints;

/// <summary>/api/audit: audit log, supervised activity and audit settings (feature 03, 05-api §5).</summary>
internal sealed class AuditEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/audit").WithTags("Audit").RequireAuthorization();
        var configure = new HasPermissionAttribute(Permissions.Audit.Configure);

        group.MapGet("/logs", ([AsParameters] AuditQueryParameters q, IQueryHandler<SearchAuditQuery, PagedResult<AuditLogItem>> h, CancellationToken ct) =>
                SearchAsync(AuditScope.All, q, h, ct))
            .WithMetadata(new HasPermissionAttribute(Permissions.Audit.Read))
            .WithSummary("Audit log (date range required, ≤ 92 days).").Produces<PagedResult<AuditLogItem>>().ProducesProblem(400);
        group.MapGet("/logs/export", ExportAsync).WithMetadata(new HasPermissionAttribute(Permissions.Audit.Export))
            .RequireRateLimiting(RateLimitPolicies.AuditExport)
            .WithSummary("CSV of the filter (≤ 50,000 rows).").Produces(200, contentType: "text/csv").ProducesProblem(400).ProducesProblem(429);
        group.MapGet("/logs/{id:guid}", GetAsync).WithMetadata(new AnyAuthenticatedUserAttribute())
            .WithSummary("One entry: audit.read, own entry with audit.view_own, or an entry by an employee you supervise.")
            .Produces<AuditLogDetail>().ProducesProblem(404);
        group.MapGet("/me", ([AsParameters] AuditQueryParameters q, IQueryHandler<SearchAuditQuery, PagedResult<AuditLogItem>> h, CancellationToken ct) =>
                SearchAsync(AuditScope.Own, q, h, ct))
            .WithMetadata(new HasPermissionAttribute(Permissions.Audit.ViewOwn))
            .WithSummary("My activity.").Produces<PagedResult<AuditLogItem>>().ProducesProblem(400);
        group.MapGet("/supervised", ([AsParameters] AuditQueryParameters q, IQueryHandler<SearchAuditQuery, PagedResult<AuditLogItem>> h, CancellationToken ct) =>
                SearchAsync(AuditScope.Supervised, q, h, ct))
            .WithMetadata(new AnyAuthenticatedUserAttribute())
            .WithSummary("Activity of the employees I supervise (empty when I supervise nobody).")
            .Produces<PagedResult<AuditLogItem>>().ProducesProblem(400);
        group.MapGet("/supervised/employees", SupervisedEmployeesAsync).WithMetadata(new AnyAuthenticatedUserAttribute())
            .WithSummary("Employees I supervise.").Produces<IReadOnlyList<UserReference>>();

        group.MapGet("/settings", GetSettingsAsync).WithMetadata(configure)
            .WithSummary("Events, alert recipients, retention and supervisors.").Produces<AuditSettingsDto>();
        group.MapPut("/settings/events/{action}", SetEnabledAsync).WithMetadata(configure)
            .WithSummary("Turn an event on / off (security events are locked on).").Produces(204).ProducesProblem(404).ProducesProblem(409);
        group.MapPut("/settings/events/{action}/recipients", SetRecipientsAsync).WithMetadata(configure)
            .WithSummary("Alert recipients of an event (≤ 20).").Produces(204).ProducesProblem(400).ProducesProblem(404);
        group.MapPut("/settings/retention/{module}", SetRetentionAsync).WithMetadata(configure)
            .WithSummary("Retention of a module in days (null = keep forever).").Produces(204).ProducesProblem(400).ProducesProblem(404);
        group.MapGet("/settings/supervisions", GetSupervisionsAsync).WithMetadata(configure)
            .WithSummary("Audit supervisors and their employees.").Produces<IReadOnlyList<AuditSupervisionDto>>();
        group.MapPut("/settings/supervisions/{supervisorId:guid}", SetSupervisionAsync).WithMetadata(configure)
            .WithSummary("Replace the employees of a supervisor (empty removes).").Produces(204).ProducesProblem(400);
        group.MapPost("/settings/test-alert", TestAlertAsync).WithMetadata(configure)
            .WithSummary("Send a test alert email to me.").Produces(202).ProducesProblem(500);
    }

    private static async Task<IResult> SearchAsync(
        AuditScope scope, [AsParameters] AuditQueryParameters query, IQueryHandler<SearchAuditQuery, PagedResult<AuditLogItem>> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SearchAuditQuery(scope, query), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> GetAsync(Guid id, IQueryHandler<GetAuditLogQuery, AuditLogDetail> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetAuditLogQuery(id), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> ExportAsync(
        [AsParameters] AuditQueryParameters query, IQueryHandler<CheckAuditExportQuery, bool> check, IAuditQueryService audit, HttpContext http, CancellationToken ct)
    {
        var checkResult = await check.HandleAsync(new CheckAuditExportQuery(query), ct);
        if (checkResult.IsFailure)
            return checkResult.ToProblem();

        var name = $"audit-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv";
        return Results.Stream(async body =>
        {
            await audit.ExportAsync(query, body, http.RequestAborted);
        }, "text/csv; charset=utf-8", name);
    }

    private static async Task<IResult> SupervisedEmployeesAsync(IQueryHandler<GetSupervisedEmployeesQuery, IReadOnlyList<UserReference>> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetSupervisedEmployeesQuery(), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> GetSettingsAsync(IQueryHandler<GetAuditSettingsQuery, AuditSettingsDto> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetAuditSettingsQuery(), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> SetEnabledAsync(
        string action, [FromBody] SetEventEnabledRequest request, ICommandHandler<SetAuditEventEnabledCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SetAuditEventEnabledCommand(action, request.IsEnabled), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> SetRecipientsAsync(
        string action, [FromBody] SetEventRecipientsRequest request, ICommandHandler<SetAuditEventRecipientsCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SetAuditEventRecipientsCommand(action, request), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> SetRetentionAsync(
        string module, [FromBody] SetRetentionRequest request, ICommandHandler<SetAuditRetentionCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SetAuditRetentionCommand(module, request.RetentionDays), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> GetSupervisionsAsync(IQueryHandler<GetAuditSupervisionsQuery, IReadOnlyList<AuditSupervisionDto>> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetAuditSupervisionsQuery(), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> SetSupervisionAsync(
        Guid supervisorId, [FromBody] SetSupervisionRequest request, ICommandHandler<SetAuditSupervisionCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SetAuditSupervisionCommand(supervisorId, request.EmployeeIds), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> TestAlertAsync(ICommandHandler<SendAuditTestAlertCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SendAuditTestAlertCommand(), ct);
        return result.IsSuccess ? Results.Accepted() : result.ToProblem();
    }
}
