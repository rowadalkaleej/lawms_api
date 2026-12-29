using API.Security;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using Application.Features.Tasks;
using Application.Interfaces;
using Domain.Constants;
using Infrastructure.Authorization;

namespace API.Endpoints;

/// <summary>
/// /api/tasks (feature 06, 05-api §1.1). Every route needs <c>tasks.read</c>; the service applies task visibility (the work
/// item rule, scheduled tasks for their managers) and returns 404 for hidden tasks. Writes are rate limited per user.
/// </summary>
internal sealed class TaskEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var read = new HasPermissionAttribute(Permissions.Tasks.Read);
        var g = app.MapGroup("/api/tasks").WithTags("Tasks").RequireAuthorization().WithMetadata(read);

        g.MapGet("/meta", MetaAsync).WithSummary("Statuses, priorities, complexity, types and caller flags.").Produces<TaskMeta>();
        g.MapGet("/", ListAsync).WithSummary("Tasks in a scope with filters, grouping, sort and paging.")
            .Produces<PagedResult<TaskListItem>>().ProducesProblem(400).ProducesProblem(403);
        g.MapGet("/counts", CountsAsync).WithSummary("Scope counts for the same filters.").Produces<TaskCounts>();
        g.MapGet("/board", BoardAsync).WithSummary("Board columns with cards and the moves each card allows.")
            .Produces<TaskBoard>().ProducesProblem(400).ProducesProblem(403);
        g.MapPost("/", CreateAsync).WithMetadata(new HasPermissionAttribute(Permissions.Tasks.Create)).RequireRateLimiting(RateLimitPolicies.TaskWrite)
            .WithSummary("Create a task (standalone, on a work item, or a subtask); repeat or keep hidden until the start date.")
            .Produces<CreateTaskResponse>(201).ProducesProblem(400).ProducesProblem(404);
        g.MapGet("/{reference}", GetAsync).WithSummary("One task by reference (TSK-2026-00041), with allowed actions.")
            .Produces<TaskDetail>().ProducesProblem(404);

        var t = g.MapGroup("/{id:guid}").RequireRateLimiting(RateLimitPolicies.TaskWrite);
        t.MapPut("/", UpdateAsync).WithSummary("Edit details (task manager).").Produces<TaskVersionResponse>().ProducesProblem(400).ProducesProblem(409);
        foreach (var (route, action) in new[]
                 {
                     ("start", TaskActions.Start), ("complete", TaskActions.Complete), ("withdraw-review", TaskActions.WithdrawReview),
                     ("resume", TaskActions.Resume), ("hold", TaskActions.Hold), ("cancel", TaskActions.Cancel), ("reopen", TaskActions.Reopen),
                     ("release", TaskActions.Release),
                 })
            t.MapPost("/" + route, (Guid id, [FromBody] TaskStatusBody body, ICommandHandler<ChangeTaskStatusCommand, TaskVersionResponse> h,
                    CancellationToken ct) => StatusAsync(id, action, body, h, ct))
                .WithSummary($"Status: {route}.").Produces<TaskVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(409);
        t.MapPost("/submit-review", SubmitReviewAsync).WithSummary("Send for review (assignee / manager).")
            .Produces<TaskVersionResponse>().ProducesProblem(400).ProducesProblem(409);
        t.MapPost("/review", ReviewAsync).WithSummary("Approve or request changes (a member of the review group; first decision wins).")
            .Produces<TaskVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(409);
        t.MapPost("/assign", AssignAsync).WithSummary("Assign, reassign or unassign (tasks.assign / item owner).")
            .Produces<TaskVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(409);
        t.MapPut("/reviewer", ReviewerAsync).WithSummary("Review required and the specific reviewer (manager).")
            .Produces<TaskVersionResponse>().ProducesProblem(400).ProducesProblem(409);
        t.MapPost("/deadline", DeadlineAsync).WithSummary("Set, change or remove the due date (creator / supervisors on the item).")
            .Produces<TaskVersionResponse>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(409);
        t.MapPut("/participants", ParticipantsAsync).WithSummary("Replace participants (manager).")
            .Produces<TaskVersionResponse>().ProducesProblem(400).ProducesProblem(409);
        t.MapPut("/effort", EffortAsync).WithSummary("Estimated and actual hours.").Produces<TaskVersionResponse>().ProducesProblem(400);
        t.MapPost("/checklist", AddLineAsync).WithSummary("Add a checklist line.").Produces<ChecklistItemDto>(201).ProducesProblem(400);
        t.MapPut("/checklist/order", ReorderAsync).WithSummary("Reorder the checklist (manager).").Produces(204).ProducesProblem(400);
        t.MapPut("/checklist/{itemId:guid}", UpdateLineAsync).WithSummary("Edit text (manager) or tick (assignee / manager).")
            .Produces<ChecklistItemDto>().ProducesProblem(400).ProducesProblem(403);
        t.MapDelete("/checklist/{itemId:guid}", RemoveLineAsync).WithSummary("Remove a checklist line (manager).").Produces(204).ProducesProblem(403);
        t.MapGet("/subtasks", SubtasksAsync).WithSummary("Subtasks.").Produces<IReadOnlyList<TaskListItem>>().ProducesProblem(404);
        t.MapGet("/activity", ActivityAsync).WithSummary("History, newest first.").Produces<PagedResult<ActivityItem>>().ProducesProblem(404);
        t.MapGet("/updates", UpdatesAsync).WithSummary("Progress updates, newest first.").Produces<PagedResult<UpdateItem>>().ProducesProblem(404);
        t.MapPost("/updates", PostUpdateAsync).WithSummary("Post a progress update, obstacle or delay reason.")
            .Produces<UpdateItem>(201).ProducesProblem(400).ProducesProblem(403);
        t.MapGet("/comments", CommentsAsync).WithSummary("Comments, oldest first.").Produces<PagedResult<CommentItem>>().ProducesProblem(404);
        t.MapPost("/comments", AddCommentAsync).WithSummary("Comment, with mentions.").Produces<CommentItem>(201).ProducesProblem(400);
        t.MapPut("/comments/{commentId:guid}", EditCommentAsync).WithSummary("Edit my comment.").Produces<CommentItem>().ProducesProblem(403);
        t.MapDelete("/comments/{commentId:guid}", DeleteCommentAsync).WithSummary("Delete my comment.").Produces(204).ProducesProblem(403);
        t.MapGet("/mentionable", MentionableAsync).WithSummary("People who can see the task.").Produces<IReadOnlyList<PersonOption>>();
        t.MapGet("/reviewers", ReviewersAsync).WithSummary("Automatic reviewers (supervisors on the item) and who may be picked.")
            .Produces<TaskReviewersDto>().ProducesProblem(403);
        t.MapPut("/series", SeriesAsync).WithSummary("Make the task repeat, or change the rule (future occurrences).")
            .Produces<SeriesResponse>().ProducesProblem(400);
        t.MapPost("/series/stop", StopSeriesAsync).WithSummary("Stop repeating.").Produces(204).ProducesProblem(409);
        t.MapPost("/archive", (Guid id, [FromBody] ReasonRequest body, ICommandHandler<ArchiveTaskCommand, TaskVersionResponse> h, CancellationToken ct) =>
                ArchiveAsync(id, true, body, h, ct))
            .WithMetadata(new HasPermissionAttribute(Permissions.Tasks.Archive))
            .WithSummary("Archive a finished standalone task.").Produces<TaskVersionResponse>().ProducesProblem(400).ProducesProblem(409);
        t.MapPost("/unarchive", (Guid id, [FromBody] ReasonRequest body, ICommandHandler<ArchiveTaskCommand, TaskVersionResponse> h, CancellationToken ct) =>
                ArchiveAsync(id, false, body, h, ct))
            .WithMetadata(new HasPermissionAttribute(Permissions.Tasks.Archive))
            .WithSummary("Restore a standalone task from the archive.").Produces<TaskVersionResponse>().ProducesProblem(400).ProducesProblem(409);
        g.MapPost("/{id:guid}/delete", DeleteAsync).WithMetadata(new HasPermissionAttribute(Permissions.Tasks.Delete))
            .RequireRateLimiting(RateLimitPolicies.WorkItemDelete)
            .WithSummary("Permanently delete an archived standalone task: reason, typed reference and password.")
            .Produces(204).ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(423);

        // work item integration (05-api §1.3)
        var wi = app.MapGroup("/api/work-items/{workItemId:guid}").WithTags("Tasks").RequireAuthorization()
            .WithMetadata(new HasPermissionAttribute(Permissions.WorkItems.Read));
        wi.MapGet("/tasks", WorkItemTasksAsync).WithMetadata(read).WithSummary("Top-level tasks of the item that I can see.")
            .Produces<IReadOnlyList<TaskListItem>>().ProducesProblem(404);
        wi.MapGet("/task-files", WorkItemTaskFilesAsync).WithMetadata(read).WithSummary("Files of the item's tasks (read-only group on the item).")
            .Produces<IReadOnlyList<TaskFileItem>>();
        wi.MapGet("/confidentiality/preview", PreviewAsync).WithSummary("People who would join the item as members if raised to ?level=.")
            .Produces<IReadOnlyList<UserReference>>().ProducesProblem(404);

        var settings = app.MapGroup("/api/admin/task-settings").WithTags("Tasks").RequireAuthorization()
            .WithMetadata(new HasPermissionAttribute(Permissions.Configuration.Manage));
        settings.MapGet("/", async (IQueryHandler<GetTaskSettingsQuery, TaskSettingsDto> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new GetTaskSettingsQuery(), ct))).WithSummary("Task settings.").Produces<TaskSettingsDto>();
        settings.MapPut("/", async ([FromBody] UpdateTaskSettingsRequest body, ICommandHandler<UpdateTaskSettingsCommand, TaskSettingsDto> h,
            CancellationToken ct) => Ok(await h.HandleAsync(new UpdateTaskSettingsCommand(body), ct)))
            .WithSummary("Change task settings.").Produces<TaskSettingsDto>().ProducesProblem(400);
    }

    /// <summary>Body of the plain status moves: version, plus a reason (hold, cancel, reopen) or actual hours (complete).</summary>
    public sealed record TaskStatusBody(uint Version, string? Reason = null, decimal? ActualHours = null);

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();
    private static IResult NoContent(Result r) => r.IsSuccess ? Results.NoContent() : r.ToProblem();

    private static IReadOnlyList<string>? Csv(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IReadOnlyList<Guid>? Guids(string? value) =>
        Csv(value)?.Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty).ToList();

    private static async Task<IResult> MetaAsync(IQueryHandler<GetTaskMetaQuery, TaskMeta> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new GetTaskMetaQuery(), ct));

    private static TaskListQuery ListQuery(string? scope, string? status, string? priority, string? typeId, string? complexity, string? assigneeId,
        string? workItemId, DateOnly? dueFrom, DateOnly? dueTo, bool? noDueDate, string? q, string? groupBy, string? sort, bool includeOldDone,
        bool archived, int? page, int? pageSize, string? categoryId, bool? overdue, bool? unassigned, int? dueWithin, DateOnly? completedFrom,
        DateOnly? completedTo) =>
        new(scope, Csv(status), Csv(priority), Guids(typeId), Csv(complexity), assigneeId, workItemId, dueFrom, dueTo, noDueDate, q, groupBy, sort,
            includeOldDone, archived, page ?? 1, pageSize ?? 25, Guids(categoryId), overdue, unassigned, dueWithin, completedFrom, completedTo);

    private static async Task<IResult> ListAsync(IQueryHandler<ListTasksQuery, PagedResult<TaskListItem>> h, CancellationToken ct,
        string? scope = null, string? status = null, string? priority = null, string? typeId = null, string? complexity = null,
        string? assigneeId = null, string? workItemId = null, DateOnly? dueFrom = null, DateOnly? dueTo = null, bool? noDueDate = null,
        string? q = null, string? groupBy = null, string? sort = null, bool includeOldDone = false, bool archived = false, int? page = null,
        int? pageSize = null, string? categoryId = null, bool? overdue = null, bool? unassigned = null, int? dueWithin = null,
        DateOnly? completedFrom = null, DateOnly? completedTo = null) =>
        Ok(await h.HandleAsync(new ListTasksQuery(ListQuery(scope, status, priority, typeId, complexity, assigneeId, workItemId, dueFrom, dueTo,
            noDueDate, q, groupBy, sort, includeOldDone, archived, page, pageSize, categoryId, overdue, unassigned, dueWithin, completedFrom,
            completedTo)), ct));

    private static async Task<IResult> CountsAsync(IQueryHandler<CountTasksQuery, TaskCounts> h, CancellationToken ct,
        string? status = null, string? priority = null, string? typeId = null, string? complexity = null, string? assigneeId = null,
        string? workItemId = null, DateOnly? dueFrom = null, DateOnly? dueTo = null, bool? noDueDate = null, string? q = null,
        bool includeOldDone = false, string? categoryId = null, bool? overdue = null, bool? unassigned = null, int? dueWithin = null,
        DateOnly? completedFrom = null, DateOnly? completedTo = null) =>
        Ok(await h.HandleAsync(new CountTasksQuery(ListQuery(null, status, priority, typeId, complexity, assigneeId, workItemId, dueFrom, dueTo,
            noDueDate, q, null, null, includeOldDone, false, 1, 25, categoryId, overdue, unassigned, dueWithin, completedFrom, completedTo)), ct));

    private static async Task<IResult> BoardAsync(IQueryHandler<GetTaskBoardQuery, TaskBoard> h, CancellationToken ct,
        string? scope = null, string? assigneeId = null, string? workItemId = null, string? priority = null, string? typeId = null,
        string? q = null, bool showOnHold = false, int perColumn = 50, string? column = null, int after = 0) =>
        Ok(await h.HandleAsync(new GetTaskBoardQuery(new TaskBoardQuery(scope, assigneeId, workItemId, Csv(priority), Guids(typeId), q,
            showOnHold, perColumn, column, after)), ct));

    private static async Task<IResult> CreateAsync([FromBody] CreateTaskRequest request, ICommandHandler<CreateTaskCommand, CreateTaskResponse> h,
        CancellationToken ct)
    {
        var r = await h.HandleAsync(new CreateTaskCommand(request), ct);
        return r.IsSuccess ? Results.Created($"/api/tasks/{r.Value.Reference}", r.Value) : r.ToProblem();
    }

    private static async Task<IResult> GetAsync(string reference, IQueryHandler<GetTaskQuery, TaskDetail> h, HttpContext http, CancellationToken ct)
    {
        var r = await h.HandleAsync(new GetTaskQuery(reference), ct);
        if (r.IsFailure) return r.ToProblem();
        // Same as work items (F05 D2): the answer depends on who asks, so the ETag is a hash of this caller's answer.
        http.Response.Headers.CacheControl = "private, no-cache";
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(r.Value,
            http.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions);
        var etag = "W/\"" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(json).AsSpan(0, 16)) + "\"";
        http.Response.Headers.ETag = etag;
        if (http.Request.Headers.IfNoneMatch.Any(v => v is not null && v.Split(',').Any(x => x.Trim() == etag)))
            return Results.StatusCode(StatusCodes.Status304NotModified);
        return Results.Bytes(json, "application/json; charset=utf-8");
    }

    private static async Task<IResult> UpdateAsync(Guid id, [FromBody] UpdateTaskRequest request, ICommandHandler<UpdateTaskCommand, TaskVersionResponse> h,
        CancellationToken ct) => Ok(await h.HandleAsync(new UpdateTaskCommand(id, request), ct));

    private static async Task<IResult> StatusAsync(Guid id, string action, TaskStatusBody body,
        ICommandHandler<ChangeTaskStatusCommand, TaskVersionResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new ChangeTaskStatusCommand(id, action, body.Reason, body.ActualHours, body.Version), ct));

    private static async Task<IResult> SubmitReviewAsync(Guid id, [FromBody] SubmitReviewRequest body,
        ICommandHandler<SubmitTaskReviewCommand, TaskVersionResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new SubmitTaskReviewCommand(id, body), ct));

    private static async Task<IResult> ReviewAsync(Guid id, [FromBody] ReviewDecisionRequest body,
        ICommandHandler<DecideTaskReviewCommand, TaskVersionResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new DecideTaskReviewCommand(id, body), ct));

    private static async Task<IResult> AssignAsync(Guid id, [FromBody] AssignTaskRequest body, ICommandHandler<AssignTaskCommand, TaskVersionResponse> h,
        CancellationToken ct) => Ok(await h.HandleAsync(new AssignTaskCommand(id, body), ct));

    private static async Task<IResult> ReviewerAsync(Guid id, [FromBody] SetReviewerRequest body,
        ICommandHandler<SetTaskReviewerCommand, TaskVersionResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new SetTaskReviewerCommand(id, body), ct));

    private static async Task<IResult> DeadlineAsync(Guid id, [FromBody] DeadlineRequest body,
        ICommandHandler<SetTaskDeadlineCommand, TaskVersionResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new SetTaskDeadlineCommand(id, body), ct));

    private static async Task<IResult> ParticipantsAsync(Guid id, [FromBody] ParticipantsRequest body,
        ICommandHandler<SetTaskParticipantsCommand, TaskVersionResponse> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new SetTaskParticipantsCommand(id, body), ct));

    private static async Task<IResult> EffortAsync(Guid id, [FromBody] EffortRequest body, ICommandHandler<SetTaskEffortCommand, TaskVersionResponse> h,
        CancellationToken ct) => Ok(await h.HandleAsync(new SetTaskEffortCommand(id, body), ct));

    private static async Task<IResult> AddLineAsync(Guid id, [FromBody] ChecklistAddRequest body, ICommandHandler<AddChecklistLineCommand, ChecklistItemDto> h,
        CancellationToken ct)
    {
        var r = await h.HandleAsync(new AddChecklistLineCommand(id, body), ct);
        return r.IsSuccess ? Results.Created($"/api/tasks/{id}/checklist/{r.Value.Id}", r.Value) : r.ToProblem();
    }

    private static async Task<IResult> UpdateLineAsync(Guid id, Guid itemId, [FromBody] ChecklistUpdateRequest body,
        ICommandHandler<UpdateChecklistLineCommand, ChecklistItemDto> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new UpdateChecklistLineCommand(id, itemId, body), ct));

    private static async Task<IResult> RemoveLineAsync(Guid id, Guid itemId, ICommandHandler<RemoveChecklistLineCommand> h, CancellationToken ct) =>
        NoContent(await h.HandleAsync(new RemoveChecklistLineCommand(id, itemId), ct));

    private static async Task<IResult> ReorderAsync(Guid id, [FromBody] ChecklistOrderRequest body, ICommandHandler<ReorderChecklistCommand> h,
        CancellationToken ct) => NoContent(await h.HandleAsync(new ReorderChecklistCommand(id, body), ct));

    private static async Task<IResult> SubtasksAsync(Guid id, IQueryHandler<GetSubtasksQuery, IReadOnlyList<TaskListItem>> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new GetSubtasksQuery(id), ct));

    private static async Task<IResult> ActivityAsync(Guid id, IQueryHandler<GetTaskActivityQuery, PagedResult<ActivityItem>> h, CancellationToken ct,
        int page = 1, int pageSize = 50) => Ok(await h.HandleAsync(new GetTaskActivityQuery(id, page, pageSize), ct));

    private static async Task<IResult> UpdatesAsync(Guid id, IQueryHandler<GetTaskUpdatesQuery, PagedResult<UpdateItem>> h, CancellationToken ct,
        int page = 1, int pageSize = 20) => Ok(await h.HandleAsync(new GetTaskUpdatesQuery(id, page, pageSize), ct));

    private static async Task<IResult> PostUpdateAsync(Guid id, [FromBody] PostUpdateRequest body, ICommandHandler<PostTaskUpdateCommand, UpdateItem> h,
        CancellationToken ct)
    {
        var r = await h.HandleAsync(new PostTaskUpdateCommand(id, body), ct);
        return r.IsSuccess ? Results.Created($"/api/tasks/{id}/updates", r.Value) : r.ToProblem();
    }

    private static async Task<IResult> CommentsAsync(Guid id, IQueryHandler<GetTaskCommentsQuery, PagedResult<CommentItem>> h, CancellationToken ct,
        int page = 1, int pageSize = 100) => Ok(await h.HandleAsync(new GetTaskCommentsQuery(id, page, pageSize), ct));

    private static async Task<IResult> AddCommentAsync(Guid id, [FromBody] CommentRequest body, ICommandHandler<AddTaskCommentCommand, CommentItem> h,
        CancellationToken ct)
    {
        var r = await h.HandleAsync(new AddTaskCommentCommand(id, body), ct);
        return r.IsSuccess ? Results.Created($"/api/tasks/{id}/comments/{r.Value.Id}", r.Value) : r.ToProblem();
    }

    private static async Task<IResult> EditCommentAsync(Guid id, Guid commentId, [FromBody] CommentRequest body,
        ICommandHandler<EditTaskCommentCommand, CommentItem> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new EditTaskCommentCommand(id, commentId, body), ct));

    private static async Task<IResult> DeleteCommentAsync(Guid id, Guid commentId, ICommandHandler<DeleteTaskCommentCommand> h, CancellationToken ct) =>
        NoContent(await h.HandleAsync(new DeleteTaskCommentCommand(id, commentId), ct));

    private static async Task<IResult> MentionableAsync(Guid id, IQueryHandler<GetTaskMentionableQuery, IReadOnlyList<PersonOption>> h,
        CancellationToken ct, string? q = null) => Ok(await h.HandleAsync(new GetTaskMentionableQuery(id, q), ct));

    private static async Task<IResult> ReviewersAsync(Guid id, IQueryHandler<GetTaskReviewersQuery, TaskReviewersDto> h, CancellationToken ct) =>
        Ok(await h.HandleAsync(new GetTaskReviewersQuery(id), ct));

    private static async Task<IResult> SeriesAsync(Guid id, [FromBody] SeriesRequest body, ICommandHandler<SetTaskSeriesCommand, SeriesResponse> h,
        CancellationToken ct) => Ok(await h.HandleAsync(new SetTaskSeriesCommand(id, body), ct));

    private static async Task<IResult> StopSeriesAsync(Guid id, ICommandHandler<StopTaskSeriesCommand> h, CancellationToken ct) =>
        NoContent(await h.HandleAsync(new StopTaskSeriesCommand(id), ct));

    private static async Task<IResult> ArchiveAsync(Guid id, bool archive, ReasonRequest body, ICommandHandler<ArchiveTaskCommand, TaskVersionResponse> h,
        CancellationToken ct) => Ok(await h.HandleAsync(new ArchiveTaskCommand(id, archive, body.Reason, body.Version), ct));

    private static async Task<IResult> DeleteAsync(Guid id, [FromBody] DeleteTaskRequest body, ICommandHandler<DeleteTaskCommand> h, CancellationToken ct) =>
        NoContent(await h.HandleAsync(new DeleteTaskCommand(id, body), ct));

    private static async Task<IResult> WorkItemTasksAsync(Guid workItemId, IQueryHandler<GetWorkItemTasksQuery, IReadOnlyList<TaskListItem>> h,
        CancellationToken ct, string? status = null) => Ok(await h.HandleAsync(new GetWorkItemTasksQuery(workItemId, Csv(status)), ct));

    private static async Task<IResult> WorkItemTaskFilesAsync(Guid workItemId, ITaskAttachmentService s, CancellationToken ct) =>
        Results.Ok(await s.ForWorkItemAsync(workItemId, ct));

    private static async Task<IResult> PreviewAsync(Guid workItemId, IQueryHandler<PreviewRaiseQuery, IReadOnlyList<UserReference>> h,
        CancellationToken ct, string level = "") => Ok(await h.HandleAsync(new PreviewRaiseQuery(workItemId, level), ct));
}

/// <summary>/api/tasks/{id}/attachments (10 §4): same streaming upload and strict download as work item files.</summary>
internal sealed class TaskAttachmentEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/tasks/{id:guid}/attachments").WithTags("Task attachments").RequireAuthorization()
            .WithMetadata(new HasPermissionAttribute(Permissions.Tasks.Read));
        g.MapGet("/", async (Guid id, ITaskAttachmentService s, CancellationToken ct, bool includeRemoved = false) =>
            Ok(await s.ListAsync(id, includeRemoved, ct))).WithSummary("Files on the task, with the upload limits.").Produces<AttachmentList>().ProducesProblem(404);
        g.MapPost("/", (Guid id, HttpContext http, ITaskAttachmentService s, CancellationToken ct) =>
                AttachmentHttp.UploadAsync(http, () => s.StartUploadAsync(id, ct), s.AddFileAsync, s.FinishUploadAsync, s.Abandon, ct))
            .RequireRateLimiting(RateLimitPolicies.AttachmentUpload).DisableAntiforgery()
            .WithSummary("Upload files (multipart: files, optional descriptions in the same order).")
            .Accepts<IFormFile>("multipart/form-data").Produces<UploadResult>().ProducesProblem(400).ProducesProblem(413).ProducesProblem(503);
        g.MapPatch("/{attachmentId:guid}", async (Guid id, Guid attachmentId, [FromBody] RenameAttachmentRequest body, ITaskAttachmentService s,
                CancellationToken ct) => Ok(await s.RenameAsync(id, attachmentId, body, ct))).RequireRateLimiting(RateLimitPolicies.TaskWrite)
            .WithSummary("Rename or describe a file.").Produces<AttachmentItem>().ProducesProblem(403);
        g.MapDelete("/{attachmentId:guid}", async (Guid id, Guid attachmentId, [FromBody] RemoveAttachmentRequest body, ITaskAttachmentService s,
                CancellationToken ct) =>
            {
                var r = await s.RemoveAsync(id, attachmentId, body.Reason ?? "", ct);
                return r.IsSuccess ? Results.NoContent() : r.ToProblem();
            }).RequireRateLimiting(RateLimitPolicies.TaskWrite)
            .WithSummary("Remove a file (kept for the restore period).").Produces(204).ProducesProblem(400).ProducesProblem(403);
        g.MapPost("/{attachmentId:guid}/restore", async (Guid id, Guid attachmentId, ITaskAttachmentService s, CancellationToken ct) =>
                Ok(await s.RestoreAsync(id, attachmentId, ct))).RequireRateLimiting(RateLimitPolicies.TaskWrite)
            .WithSummary("Restore a removed file (task manager).").Produces<AttachmentItem>().ProducesProblem(409);
        g.MapGet("/{attachmentId:guid}/content", async (Guid id, Guid attachmentId, HttpContext http, ITaskAttachmentService s, CancellationToken ct,
                string? disposition = null) =>
                AttachmentHttp.File(http, await s.ContentAsync(id, attachmentId, string.Equals(disposition, "inline", StringComparison.OrdinalIgnoreCase), ct)))
            .RequireRateLimiting(RateLimitPolicies.AttachmentDownload)
            .WithSummary("Download, or ?disposition=inline to preview a PDF or image.").Produces(200).ProducesProblem(404);
    }

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();
}

/// <summary>/api/calendar (05-api §1.2, §4).</summary>
internal sealed class CalendarEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/calendar").WithTags("Calendar").RequireAuthorization().WithMetadata(new HasPermissionAttribute(Permissions.Tasks.Read));
        g.MapGet("/", async (IQueryHandler<GetCalendarQuery, CalendarRange> h, CancellationToken ct, DateOnly from, DateOnly to,
                string? scope = null, string? kinds = null, Guid? workItemId = null) =>
            Ok(await h.HandleAsync(new GetCalendarQuery(new CalendarQuery(from, to, scope,
                string.IsNullOrWhiteSpace(kinds) ? null : kinds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                workItemId)), ct)))
            .WithSummary("Tasks, work items, events and non-working days between ?from and ?to (at most 42 days).")
            .Produces<CalendarRange>().ProducesProblem(400).ProducesProblem(403);
        g.MapGet("/events/{id:guid}", async (Guid id, IQueryHandler<GetCalendarEventQuery, CalendarEventDetail> h, CancellationToken ct) =>
            Ok(await h.HandleAsync(new GetCalendarEventQuery(id), ct))).WithSummary("One event.").Produces<CalendarEventDetail>().ProducesProblem(404);
        g.MapGet("/verifiers", async (IQueryHandler<GetLegalDateVerifiersQuery, IReadOnlyList<PersonOption>> h, CancellationToken ct, Guid? workItemId = null) =>
                Ok(await h.HandleAsync(new GetLegalDateVerifiersQuery(workItemId), ct)))
            .WithMetadata(new HasPermissionAttribute(Permissions.Tasks.Create))
            .WithSummary("People who may verify a legal date.").Produces<IReadOnlyList<PersonOption>>();

        var w = g.MapGroup("/events").RequireRateLimiting(RateLimitPolicies.TaskWrite);
        w.MapPost("/", async ([FromBody] CreateEventRequest body, ICommandHandler<CreateCalendarEventCommand, CreateEventResponse> h, CancellationToken ct) =>
            {
                var r = await h.HandleAsync(new CreateCalendarEventCommand(body), ct);
                return r.IsSuccess ? Results.Created($"/api/calendar/events/{r.Value.Id}", r.Value) : r.ToProblem();
            }).WithMetadata(new HasPermissionAttribute(Permissions.Tasks.Create))
            .WithSummary("Create a meeting, follow-up or legal date.").Produces<CreateEventResponse>(201).ProducesProblem(400);
        w.MapPut("/{id:guid}", async (Guid id, [FromBody] UpdateEventRequest body, ICommandHandler<UpdateCalendarEventCommand, UpdateEventResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new UpdateCalendarEventCommand(id, body), ct)))
            .WithSummary("Change an event (creator, item owner, manage).").Produces<UpdateEventResponse>().ProducesProblem(400).ProducesProblem(409);
        w.MapPost("/{id:guid}/cancel", async (Guid id, [FromBody] ReasonRequest body, ICommandHandler<CancelCalendarEventCommand, UpdateEventResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new CancelCalendarEventCommand(id, body), ct)))
            .WithSummary("Cancel an event with a reason.").Produces<UpdateEventResponse>().ProducesProblem(400).ProducesProblem(409);
        w.MapPost("/{id:guid}/verify", async (Guid id, [FromBody] VerifyEventRequest body, ICommandHandler<VerifyCalendarEventCommand, UpdateEventResponse> h,
                CancellationToken ct) => Ok(await h.HandleAsync(new VerifyCalendarEventCommand(id, body), ct)))
            .WithSummary("Verify or reject a legal date (the chosen verifier).").Produces<UpdateEventResponse>().ProducesProblem(403).ProducesProblem(409);
    }

    private static IResult Ok<T>(Result<T> r) => r.IsSuccess ? Results.Ok(r.Value) : r.ToProblem();
}
