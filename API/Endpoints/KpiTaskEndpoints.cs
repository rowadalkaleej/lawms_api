using API.Security;
using Application.DTOs.Kpis;
using Application.Interfaces;
using Domain.Constants;
using Infrastructure.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace API.Endpoints;

/// <summary>
/// Per-task KPI inputs (feature 08): /api/tasks/{id}/delay-excuse (X11), /time-entries and /timer (X12), /evaluation (Q22),
/// /self-assessment (X13), and /api/me/timer. Needs <c>tasks.read</c>; the service applies task visibility (hidden ⇒ 404).
/// </summary>
internal sealed class KpiTaskEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var read = new HasPermissionAttribute(Permissions.Tasks.Read);
        app.MapGet("/api/me/timer", async (ITaskKpiService s, CancellationToken ct) =>
                await s.MyTimerAsync(ct) is { } t ? Results.Ok(t) : Results.NoContent())
            .WithTags("Time tracking").RequireAuthorization().WithMetadata(read)
            .WithSummary("My running timer, or 204.").Produces<RunningTimer>().Produces(204);

        var t = app.MapGroup("/api/tasks/{id:guid}").WithTags("Task KPIs").RequireAuthorization().WithMetadata(read);

        t.MapGet("/delay-excuse", async (Guid id, ITaskKpiService s, CancellationToken ct) => Ok(await s.GetExcuseAsync(id, ct)))
            .WithSummary("Whether the task is late, the excuse request if any, and what the caller may do.").Produces<DelayExcuseState>();
        t.MapPost("/delay-excuse", async (Guid id, [FromBody] DelayExcuseRequest body, ITaskKpiService s, CancellationToken ct) =>
                Ok(await s.RequestExcuseAsync(id, body, ct))).RequireRateLimiting(RateLimitPolicies.KpiWrite)
            .WithSummary("Ask to excuse the delay (assignee, up to 30 days after done).").Produces<DelayExcuseState>().ProducesProblem(409);
        t.MapPost("/delay-excuse/decision", async (Guid id, [FromBody] DelayExcuseDecisionRequest body, ITaskKpiService s, CancellationToken ct) =>
                Ok(await s.DecideExcuseAsync(id, body, ct))).RequireRateLimiting(RateLimitPolicies.KpiWrite)
            .WithSummary("Approve or reject (supervisor on the item or tasks.extend_deadline).").Produces<DelayExcuseState>().ProducesProblem(403);

        t.MapGet("/time-entries", async (Guid id, ITaskKpiService s, CancellationToken ct) => Ok(await s.ListTimeAsync(id, ct)))
            .WithSummary("Time logged on the task.").Produces<TimeEntryList>();
        t.MapPost("/time-entries", async (Guid id, [FromBody] TimeEntryRequest body, ITaskKpiService s, CancellationToken ct) =>
                Ok(await s.AddTimeAsync(id, body, ct))).RequireRateLimiting(RateLimitPolicies.KpiWrite)
            .WithSummary("Log time (assignee, delegate, participants).").Produces<TimeEntryDto>().ProducesProblem(400).ProducesProblem(403);
        t.MapPatch("/time-entries/{entryId:guid}", async (Guid id, Guid entryId, [FromBody] TimeEntryRequest body, ITaskKpiService s,
                CancellationToken ct) => Ok(await s.EditTimeAsync(id, entryId, body, ct))).RequireRateLimiting(RateLimitPolicies.KpiWrite)
            .WithSummary("Change my entry (7 days) or correct one (tasks.assign, audited).").Produces<TimeEntryDto>().ProducesProblem(409);
        t.MapDelete("/time-entries/{entryId:guid}", async (Guid id, Guid entryId, ITaskKpiService s, CancellationToken ct) =>
            {
                var r = await s.RemoveTimeAsync(id, entryId, ct);
                return r.IsSuccess ? Results.NoContent() : r.ToProblem();
            }).RequireRateLimiting(RateLimitPolicies.KpiWrite).WithSummary("Remove a time entry.").Produces(204).ProducesProblem(409);
        t.MapPost("/timer/start", async (Guid id, ITaskKpiService s, CancellationToken ct) => Ok(await s.StartTimerAsync(id, ct)))
            .RequireRateLimiting(RateLimitPolicies.KpiWrite).WithSummary("Start my timer (one at a time).").Produces<TimeEntryDto>().ProducesProblem(409);
        t.MapPost("/timer/stop", async (Guid id, ITaskKpiService s, CancellationToken ct) => Ok(await s.StopTimerAsync(id, ct)))
            .RequireRateLimiting(RateLimitPolicies.KpiWrite).WithSummary("Stop my timer on this task.").Produces<TimeEntryDto>().ProducesProblem(409);

        t.MapGet("/evaluation", async (Guid id, ITaskKpiService s, CancellationToken ct) => Ok(await s.GetEvaluationAsync(id, ct)))
            .WithSummary("Evaluation and self-assessment as the caller may see them (blind rules).").Produces<TaskEvaluationDto>();
        t.MapPut("/evaluation", async (Guid id, [FromBody] EvaluationRequest body, ITaskKpiService s, CancellationToken ct) =>
                Ok(await s.EvaluateAsync(id, body, ct))).RequireRateLimiting(RateLimitPolicies.KpiWrite)
            .WithSummary("Rate a done task (tasks.evaluate, not the assignee); edit within the edit days.")
            .Produces<TaskEvaluationDto>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(409);
        t.MapDelete("/evaluation", async (Guid id, [FromBody] EvaluationRemoveRequest body, ITaskKpiService s, CancellationToken ct) =>
            {
                var r = await s.RemoveEvaluationAsync(id, body, ct);
                return r.IsSuccess ? Results.NoContent() : r.ToProblem();
            }).RequireRateLimiting(RateLimitPolicies.KpiWrite)
            .WithSummary("Remove an evaluation (evaluator in time, or performance.view_team with a reason).").Produces(204).ProducesProblem(403);
        t.MapPut("/self-assessment", async (Guid id, [FromBody] EvaluationRequest body, ITaskKpiService s, CancellationToken ct) =>
                Ok(await s.AssessSelfAsync(id, body, ct))).RequireRateLimiting(RateLimitPolicies.KpiWrite)
            .WithSummary("Rate my own done task once, within 7 days.").Produces<TaskEvaluationDto>().ProducesProblem(409);
    }

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();
}
