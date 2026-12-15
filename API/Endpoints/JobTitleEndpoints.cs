using Application.DTOs.Admin;
using Application.DTOs.Employees;
using Application.Features.JobTitles;
using Domain.Constants;
using Infrastructure.Authorization;

namespace API.Endpoints;

/// <summary>/api/job-titles (feature 03, 05-api §1).</summary>
internal sealed class JobTitleEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/job-titles").WithTags("Job titles").RequireAuthorization();
        var manage = new HasPermissionAttribute(Permissions.JobTitles.Manage);

        group.MapGet("/", ListAsync).WithMetadata(new AnyAuthenticatedUserAttribute())
            .WithSummary("Job titles for pickers (active); ?includeInactive=true with job_titles.read.")
            .Produces<IReadOnlyList<JobTitleListItem>>();
        group.MapGet("/{id:guid}", GetAsync).WithMetadata(new HasPermissionAttribute(Permissions.JobTitles.Read))
            .WithSummary("One job title.").Produces<JobTitleDetail>().ProducesProblem(404);
        group.MapGet("/{id:guid}/holders", HoldersAsync)
            .WithMetadata(new HasPermissionAttribute(Permissions.JobTitles.Read), new HasPermissionAttribute(Permissions.Users.Read))
            .WithSummary("People holding the title.").Produces<IReadOnlyList<UserReference>>().ProducesProblem(404);
        group.MapPost("/", CreateAsync).WithMetadata(manage)
            .WithSummary("Create a job title (roles need roles.assign_to_user + roles.remove_from_user).")
            .Produces<CreatedResponse>(201).ProducesProblem(400).ProducesProblem(403).ProducesProblem(409);
        group.MapPut("/order", ReorderAsync).WithMetadata(manage)
            .WithSummary("Set the order of all job titles.").Produces(204).ProducesProblem(400);
        group.MapPut("/{id:guid}", UpdateAsync).WithMetadata(manage)
            .WithSummary("Update names / descriptions (no effect on roles).").Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        group.MapPut("/{id:guid}/roles", SetRolesAsync)
            .WithMetadata(manage, new HasPermissionAttribute(Permissions.Roles.AssignToUser), new HasPermissionAttribute(Permissions.Roles.RemoveFromUser))
            .WithSummary("Replace the title's roles and re-sync every holder.")
            .Produces<JobTitleSyncResult>().ProducesProblem(400).ProducesProblem(404).ProducesProblem(409);
        group.MapPost("/{id:guid}/roles/preview", PreviewAsync).WithMetadata(new HasPermissionAttribute(Permissions.JobTitles.Read))
            .WithSummary("Who would gain / lose which roles (nothing saved).").Produces<JobTitleSyncResult>().ProducesProblem(400).ProducesProblem(404);
        group.MapPost("/{id:guid}/activate", (Guid id, ICommandHandler<SetJobTitleActiveCommand> h, CancellationToken ct) => SetActiveAsync(id, true, h, ct))
            .WithMetadata(manage).WithSummary("Activate a job title.").Produces(204).ProducesProblem(404);
        group.MapPost("/{id:guid}/deactivate", (Guid id, ICommandHandler<SetJobTitleActiveCommand> h, CancellationToken ct) => SetActiveAsync(id, false, h, ct))
            .WithMetadata(manage).WithSummary("Deactivate a job title nobody holds.").Produces(204).ProducesProblem(404).ProducesProblem(409);
    }

    private static async Task<IResult> ListAsync(
        IQueryHandler<GetJobTitlesQuery, IReadOnlyList<JobTitleListItem>> handler, CancellationToken ct, bool includeInactive = false)
    {
        var result = await handler.HandleAsync(new GetJobTitlesQuery(includeInactive), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> GetAsync(Guid id, IQueryHandler<GetJobTitleQuery, JobTitleDetail> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetJobTitleQuery(id), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> HoldersAsync(Guid id, IQueryHandler<GetJobTitleHoldersQuery, IReadOnlyList<UserReference>> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new GetJobTitleHoldersQuery(id), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> CreateAsync(
        [FromBody] CreateJobTitleRequest request, ICommandHandler<CreateJobTitleCommand, CreatedResponse> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new CreateJobTitleCommand(request), ct);
        return result.IsSuccess ? Results.Created($"/api/job-titles/{result.Value.Id}", result.Value) : result.ToProblem();
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, [FromBody] UpdateJobTitleRequest request, ICommandHandler<UpdateJobTitleCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new UpdateJobTitleCommand(id, request), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> SetRolesAsync(
        Guid id, [FromBody] RoleIdsRequest request, ICommandHandler<SetJobTitleRolesCommand, JobTitleSyncResult> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SetJobTitleRolesCommand(id, request.RoleIds), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> PreviewAsync(
        Guid id, [FromBody] RoleIdsRequest request, IQueryHandler<PreviewJobTitleRolesQuery, JobTitleSyncResult> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new PreviewJobTitleRolesQuery(id, request.RoleIds), ct);
        return result.IsSuccess ? Results.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<IResult> SetActiveAsync(Guid id, bool isActive, ICommandHandler<SetJobTitleActiveCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new SetJobTitleActiveCommand(id, isActive), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }

    private static async Task<IResult> ReorderAsync([FromBody] OrderRequest request, ICommandHandler<ReorderJobTitlesCommand> handler, CancellationToken ct)
    {
        var result = await handler.HandleAsync(new ReorderJobTitlesCommand(request.Ids), ct);
        return result.IsSuccess ? Results.NoContent() : result.ToProblem();
    }
}
