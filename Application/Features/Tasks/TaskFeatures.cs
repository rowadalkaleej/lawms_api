using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using Application.Interfaces;
using Domain.Constants;
using Domain.Entities;

namespace Application.Features.Tasks;

// Feature 06 tasks, board and calendar (05-api). Validators check shape (03-design §16); services check state, people and visibility.

internal static class TaskRules
{
    public static bool Text(string? value, int min, int max) => value is not null && value.Trim().Length >= min && value.Trim().Length <= max;
    public static bool OptionalText(string? value, int max) => value is null || value.Trim().Length <= max;
    public static bool Unique(IReadOnlyList<Guid>? ids) => ids is null || ids.Distinct().Count() == ids.Count;
    public static readonly string[] Sorts = ["due", "priority", "reference", "updated"];
    public static readonly string[] Groups = ["none", "status", "assignee", "work_item"];
}

// ── queries ──

public sealed record GetTaskMetaQuery : IQuery<TaskMeta>;

internal sealed class GetTaskMetaQueryHandler(ITaskQueryService q) : IQueryHandler<GetTaskMetaQuery, TaskMeta>
{
    public async Task<Result<TaskMeta>> HandleAsync(GetTaskMetaQuery query, CancellationToken ct = default) => await q.MetaAsync(ct);
}

public sealed record ListTasksQuery(TaskListQuery Query) : IQuery<PagedResult<TaskListItem>>;

internal sealed class ListTasksQueryValidator : AbstractValidator<ListTasksQuery>
{
    public ListTasksQueryValidator()
    {
        RuleFor(x => x.Query.Scope).Must(s => s is null || TaskScopes.IsValid(s)).WithMessage("Unknown scope.");
        RuleFor(x => x.Query.Sort).Must(s => s is null || TaskRules.Sorts.Contains(s)).WithMessage("Unknown sort.");
        RuleFor(x => x.Query.GroupBy).Must(s => s is null || TaskRules.Groups.Contains(s)).WithMessage("Unknown grouping.");
        RuleFor(x => x.Query.Q).MaximumLength(100);
        RuleFor(x => x.Query.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Query.PageSize).InclusiveBetween(1, 100);
        RuleForEach(x => x.Query.Status).Must(TaskStatuses.IsValid).WithMessage("Unknown status.");
        RuleForEach(x => x.Query.Priority).Must(Priorities.IsValid).WithMessage("Unknown priority.");
        RuleForEach(x => x.Query.Complexity).Must(TaskComplexities.IsValid).WithMessage("Unknown complexity.");
        RuleFor(x => x.Query.DueWithin).InclusiveBetween(0, TaskLimits.DueWithinMax);
    }
}

internal sealed class ListTasksQueryHandler(ITaskQueryService q) : IQueryHandler<ListTasksQuery, PagedResult<TaskListItem>>
{
    public Task<Result<PagedResult<TaskListItem>>> HandleAsync(ListTasksQuery query, CancellationToken ct = default) => q.ListAsync(query.Query, ct);
}

public sealed record CountTasksQuery(TaskListQuery Query) : IQuery<TaskCounts>;

internal sealed class CountTasksQueryValidator : AbstractValidator<CountTasksQuery>
{
    public CountTasksQueryValidator() => RuleFor(x => x.Query.DueWithin).InclusiveBetween(0, TaskLimits.DueWithinMax);
}

internal sealed class CountTasksQueryHandler(ITaskQueryService q) : IQueryHandler<CountTasksQuery, TaskCounts>
{
    public async Task<Result<TaskCounts>> HandleAsync(CountTasksQuery query, CancellationToken ct = default) => await q.CountsAsync(query.Query, ct);
}

public sealed record GetTaskBoardQuery(TaskBoardQuery Query) : IQuery<TaskBoard>;

internal sealed class GetTaskBoardQueryValidator : AbstractValidator<GetTaskBoardQuery>
{
    public GetTaskBoardQueryValidator()
    {
        RuleFor(x => x.Query.Scope).Must(s => s is null || TaskScopes.IsValid(s)).WithMessage("Unknown scope.");
        RuleFor(x => x.Query.PerColumn).InclusiveBetween(10, 100);
        RuleFor(x => x.Query.After).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Query.Q).MaximumLength(100);
        RuleFor(x => x.Query.Column).Must(c => c is null || TaskStatuses.Board.Contains(c)).WithMessage("Unknown column.");
        RuleForEach(x => x.Query.Priority).Must(Priorities.IsValid).WithMessage("Unknown priority.");
    }
}

internal sealed class GetTaskBoardQueryHandler(ITaskQueryService q) : IQueryHandler<GetTaskBoardQuery, TaskBoard>
{
    public Task<Result<TaskBoard>> HandleAsync(GetTaskBoardQuery query, CancellationToken ct = default) => q.BoardAsync(query.Query, ct);
}

public sealed record GetTaskQuery(string Reference) : IQuery<TaskDetail>;

internal sealed class GetTaskQueryHandler(ITaskQueryService q) : IQueryHandler<GetTaskQuery, TaskDetail>
{
    public Task<Result<TaskDetail>> HandleAsync(GetTaskQuery query, CancellationToken ct = default) => q.GetAsync(query.Reference, ct);
}

public sealed record GetSubtasksQuery(Guid Id) : IQuery<IReadOnlyList<TaskListItem>>;

internal sealed class GetSubtasksQueryHandler(ITaskQueryService q) : IQueryHandler<GetSubtasksQuery, IReadOnlyList<TaskListItem>>
{
    public Task<Result<IReadOnlyList<TaskListItem>>> HandleAsync(GetSubtasksQuery query, CancellationToken ct = default) => q.SubtasksAsync(query.Id, ct);
}

public sealed record GetTaskActivityQuery(Guid Id, int Page, int PageSize) : IQuery<PagedResult<ActivityItem>>;

internal sealed class GetTaskActivityQueryHandler(ITaskQueryService q) : IQueryHandler<GetTaskActivityQuery, PagedResult<ActivityItem>>
{
    public Task<Result<PagedResult<ActivityItem>>> HandleAsync(GetTaskActivityQuery query, CancellationToken ct = default) =>
        q.ActivityAsync(query.Id, query.Page, query.PageSize, ct);
}

public sealed record GetTaskUpdatesQuery(Guid Id, int Page, int PageSize) : IQuery<PagedResult<UpdateItem>>;

internal sealed class GetTaskUpdatesQueryHandler(ITaskQueryService q) : IQueryHandler<GetTaskUpdatesQuery, PagedResult<UpdateItem>>
{
    public Task<Result<PagedResult<UpdateItem>>> HandleAsync(GetTaskUpdatesQuery query, CancellationToken ct = default) =>
        q.UpdatesAsync(query.Id, query.Page, query.PageSize, ct);
}

public sealed record GetTaskCommentsQuery(Guid Id, int Page, int PageSize) : IQuery<PagedResult<CommentItem>>;

internal sealed class GetTaskCommentsQueryHandler(ITaskQueryService q) : IQueryHandler<GetTaskCommentsQuery, PagedResult<CommentItem>>
{
    public Task<Result<PagedResult<CommentItem>>> HandleAsync(GetTaskCommentsQuery query, CancellationToken ct = default) =>
        q.CommentsAsync(query.Id, query.Page, query.PageSize, ct);
}

public sealed record GetTaskMentionableQuery(Guid Id, string? Q) : IQuery<IReadOnlyList<PersonOption>>;

internal sealed class GetTaskMentionableQueryHandler(ITaskQueryService q) : IQueryHandler<GetTaskMentionableQuery, IReadOnlyList<PersonOption>>
{
    public Task<Result<IReadOnlyList<PersonOption>>> HandleAsync(GetTaskMentionableQuery query, CancellationToken ct = default) =>
        q.MentionableAsync(query.Id, query.Q, ct);
}

public sealed record GetTaskReviewersQuery(Guid Id) : IQuery<TaskReviewersDto>;

internal sealed class GetTaskReviewersQueryHandler(ITaskQueryService q) : IQueryHandler<GetTaskReviewersQuery, TaskReviewersDto>
{
    public Task<Result<TaskReviewersDto>> HandleAsync(GetTaskReviewersQuery query, CancellationToken ct = default) => q.ReviewersAsync(query.Id, ct);
}

public sealed record GetWorkItemTasksQuery(Guid WorkItemId, IReadOnlyList<string>? Status) : IQuery<IReadOnlyList<TaskListItem>>;

internal sealed class GetWorkItemTasksQueryHandler(ITaskQueryService q) : IQueryHandler<GetWorkItemTasksQuery, IReadOnlyList<TaskListItem>>
{
    public Task<Result<IReadOnlyList<TaskListItem>>> HandleAsync(GetWorkItemTasksQuery query, CancellationToken ct = default) =>
        q.ForWorkItemAsync(query.WorkItemId, query.Status, ct);
}

public sealed record PreviewRaiseQuery(Guid WorkItemId, string Level) : IQuery<IReadOnlyList<UserReference>>;

internal sealed class PreviewRaiseQueryValidator : AbstractValidator<PreviewRaiseQuery>
{
    public PreviewRaiseQueryValidator() => RuleFor(x => x.Level).Must(Confidentiality.IsValid).WithMessage("Unknown confidentiality.");
}

internal sealed class PreviewRaiseQueryHandler(ITaskQueryService q) : IQueryHandler<PreviewRaiseQuery, IReadOnlyList<UserReference>>
{
    public Task<Result<IReadOnlyList<UserReference>>> HandleAsync(PreviewRaiseQuery query, CancellationToken ct = default) =>
        q.RaisePreviewAsync(query.WorkItemId, query.Level, ct);
}

public sealed record GetTaskSettingsQuery : IQuery<TaskSettingsDto>;

internal sealed class GetTaskSettingsQueryHandler(ITaskSettingsService s) : IQueryHandler<GetTaskSettingsQuery, TaskSettingsDto>
{
    public async Task<Result<TaskSettingsDto>> HandleAsync(GetTaskSettingsQuery query, CancellationToken ct = default) => await s.GetAsync(ct);
}

// ── task commands ──

public sealed record CreateTaskCommand(CreateTaskRequest Request) : ICommand<CreateTaskResponse>;

internal sealed class CreateTaskCommandValidator : AbstractValidator<CreateTaskCommand>
{
    public CreateTaskCommandValidator()
    {
        RuleFor(x => x.Request.Title).Must(t => TaskRules.Text(t, TaskLimits.TitleMin, TaskLimits.TitleMax))
            .WithMessage("The title must be 3 to 300 characters.");
        RuleFor(x => x.Request.Description).Must(d => TaskRules.OptionalText(d, TaskLimits.DescriptionMax));
        RuleFor(x => x.Request.TypeId).NotEmpty();
        RuleFor(x => x.Request.Priority).Must(Priorities.IsValid).WithMessage("Unknown priority.");
        RuleFor(x => x.Request.Complexity).Must(TaskComplexities.IsValid).WithMessage("Unknown complexity.");
        RuleFor(x => x.Request.ParticipantIds).Must(TaskRules.Unique).Must(p => p is null || p.Count <= TaskLimits.MaxParticipants);
        RuleFor(x => x.Request.Checklist).Must(c => c is null || c.Count <= TaskLimits.MaxChecklist);
        RuleForEach(x => x.Request.Checklist).Must(t => TaskRules.OptionalText(t, TaskLimits.ChecklistTextMax));
        RuleFor(x => x.Request.EstimatedHours).Must(TaskLimits.ValidHours).WithMessage("Hours go from 0 to 999.5 in half hours.");
    }
}

internal sealed class CreateTaskCommandHandler(ITaskService s) : ICommandHandler<CreateTaskCommand, CreateTaskResponse>
{
    public Task<Result<CreateTaskResponse>> HandleAsync(CreateTaskCommand c, CancellationToken ct = default) => s.CreateAsync(c.Request, ct);
}

public sealed record UpdateTaskCommand(Guid Id, UpdateTaskRequest Request) : ICommand<TaskVersionResponse>;

internal sealed class UpdateTaskCommandValidator : AbstractValidator<UpdateTaskCommand>
{
    public UpdateTaskCommandValidator()
    {
        RuleFor(x => x.Request.Title).Must(t => TaskRules.Text(t, TaskLimits.TitleMin, TaskLimits.TitleMax))
            .WithMessage("The title must be 3 to 300 characters.");
        RuleFor(x => x.Request.Description).Must(d => TaskRules.OptionalText(d, TaskLimits.DescriptionMax));
        RuleFor(x => x.Request.Priority).Must(Priorities.IsValid);
        RuleFor(x => x.Request.Complexity).Must(TaskComplexities.IsValid);
    }
}

internal sealed class UpdateTaskCommandHandler(ITaskService s) : ICommandHandler<UpdateTaskCommand, TaskVersionResponse>
{
    public Task<Result<TaskVersionResponse>> HandleAsync(UpdateTaskCommand c, CancellationToken ct = default) => s.UpdateAsync(c.Id, c.Request, ct);
}

/// <summary>Status moves with no other input than a reason / hours: start, complete, withdraw-review, resume, hold, cancel, reopen, release.</summary>
public sealed record ChangeTaskStatusCommand(Guid Id, string Action, string? Reason, decimal? ActualHours, uint Version) : ICommand<TaskVersionResponse>;

internal sealed class ChangeTaskStatusCommandValidator : AbstractValidator<ChangeTaskStatusCommand>
{
    public static readonly string[] Actions =
        [TaskActions.Start, TaskActions.Complete, TaskActions.WithdrawReview, TaskActions.Resume, TaskActions.Hold, TaskActions.Cancel,
         TaskActions.Reopen, TaskActions.Release];

    public ChangeTaskStatusCommandValidator()
    {
        RuleFor(x => x.Action).Must(a => Actions.Contains(a));
        RuleFor(x => x.Reason).Must(r => TaskRules.Text(r, TaskLimits.ReasonMin, TaskLimits.ReasonMax))
            .When(x => x.Action is TaskActions.Hold or TaskActions.Cancel or TaskActions.Reopen)
            .WithMessage("Give a reason (3 to 1,000 characters).");
        RuleFor(x => x.ActualHours).Must(TaskLimits.ValidHours).WithMessage("Hours go from 0 to 999.5 in half hours.");
    }
}

internal sealed class ChangeTaskStatusCommandHandler(ITaskService s) : ICommandHandler<ChangeTaskStatusCommand, TaskVersionResponse>
{
    public Task<Result<TaskVersionResponse>> HandleAsync(ChangeTaskStatusCommand c, CancellationToken ct = default) => c.Action switch
    {
        TaskActions.Start => s.StartAsync(c.Id, c.Version, ct),
        TaskActions.Complete => s.CompleteAsync(c.Id, new CompleteTaskRequest(c.ActualHours, c.Version), ct),
        TaskActions.WithdrawReview => s.WithdrawReviewAsync(c.Id, c.Version, ct),
        TaskActions.Resume => s.ResumeAsync(c.Id, c.Version, ct),
        TaskActions.Hold => s.HoldAsync(c.Id, new ReasonRequest(c.Reason, c.Version), ct),
        TaskActions.Cancel => s.CancelAsync(c.Id, new ReasonRequest(c.Reason, c.Version), ct),
        TaskActions.Release => s.ReleaseAsync(c.Id, c.Version, ct),
        _ => s.ReopenAsync(c.Id, new ReasonRequest(c.Reason, c.Version), ct),
    };
}

public sealed record SubmitTaskReviewCommand(Guid Id, SubmitReviewRequest Request) : ICommand<TaskVersionResponse>;

internal sealed class SubmitTaskReviewCommandValidator : AbstractValidator<SubmitTaskReviewCommand>
{
    public SubmitTaskReviewCommandValidator() => RuleFor(x => x.Request.Note).Must(n => TaskRules.OptionalText(n, TaskLimits.ReasonMax));
}

internal sealed class SubmitTaskReviewCommandHandler(ITaskService s) : ICommandHandler<SubmitTaskReviewCommand, TaskVersionResponse>
{
    public Task<Result<TaskVersionResponse>> HandleAsync(SubmitTaskReviewCommand c, CancellationToken ct = default) => s.SubmitReviewAsync(c.Id, c.Request, ct);
}

public sealed record DecideTaskReviewCommand(Guid Id, ReviewDecisionRequest Request) : ICommand<TaskVersionResponse>;

internal sealed class DecideTaskReviewCommandValidator : AbstractValidator<DecideTaskReviewCommand>
{
    public DecideTaskReviewCommandValidator()
    {
        RuleFor(x => x.Request.Decision).Must(d => d is ReviewDecisions.Approve or ReviewDecisions.Changes).WithMessage("Choose approve or changes.");
        RuleFor(x => x.Request.Note).Must(n => TaskRules.Text(n, TaskLimits.ReasonMin, TaskLimits.ReasonMax))
            .When(x => x.Request.Decision == ReviewDecisions.Changes).WithMessage("Say what needs to change (3 to 1,000 characters).");
        RuleFor(x => x.Request.Note).Must(n => TaskRules.OptionalText(n, TaskLimits.ReasonMax));
    }
}

internal sealed class DecideTaskReviewCommandHandler(ITaskService s) : ICommandHandler<DecideTaskReviewCommand, TaskVersionResponse>
{
    public Task<Result<TaskVersionResponse>> HandleAsync(DecideTaskReviewCommand c, CancellationToken ct = default) => s.ReviewAsync(c.Id, c.Request, ct);
}

public sealed record AssignTaskCommand(Guid Id, AssignTaskRequest Request) : ICommand<TaskVersionResponse>;

internal sealed class AssignTaskCommandValidator : AbstractValidator<AssignTaskCommand>
{
    public AssignTaskCommandValidator() => RuleFor(x => x.Request.Reason).Must(r => TaskRules.OptionalText(r, TaskLimits.ReasonMax));
}

internal sealed class AssignTaskCommandHandler(ITaskService s) : ICommandHandler<AssignTaskCommand, TaskVersionResponse>
{
    public Task<Result<TaskVersionResponse>> HandleAsync(AssignTaskCommand c, CancellationToken ct = default) => s.AssignAsync(c.Id, c.Request, ct);
}

public sealed record SetTaskReviewerCommand(Guid Id, SetReviewerRequest Request) : ICommand<TaskVersionResponse>;

internal sealed class SetTaskReviewerCommandHandler(ITaskService s) : ICommandHandler<SetTaskReviewerCommand, TaskVersionResponse>
{
    public Task<Result<TaskVersionResponse>> HandleAsync(SetTaskReviewerCommand c, CancellationToken ct = default) => s.SetReviewerAsync(c.Id, c.Request, ct);
}

public sealed record SetTaskDeadlineCommand(Guid Id, DeadlineRequest Request) : ICommand<TaskVersionResponse>;

internal sealed class SetTaskDeadlineCommandValidator : AbstractValidator<SetTaskDeadlineCommand>
{
    public SetTaskDeadlineCommandValidator() => RuleFor(x => x.Request.Reason).Must(r => TaskRules.OptionalText(r, TaskLimits.ReasonMax));
}

internal sealed class SetTaskDeadlineCommandHandler(ITaskService s) : ICommandHandler<SetTaskDeadlineCommand, TaskVersionResponse>
{
    public Task<Result<TaskVersionResponse>> HandleAsync(SetTaskDeadlineCommand c, CancellationToken ct = default) => s.SetDeadlineAsync(c.Id, c.Request, ct);
}

public sealed record SetTaskParticipantsCommand(Guid Id, ParticipantsRequest Request) : ICommand<TaskVersionResponse>;

internal sealed class SetTaskParticipantsCommandValidator : AbstractValidator<SetTaskParticipantsCommand>
{
    public SetTaskParticipantsCommandValidator() =>
        RuleFor(x => x.Request.UserIds).Must(TaskRules.Unique).Must(p => p is null || p.Count <= TaskLimits.MaxParticipants);
}

internal sealed class SetTaskParticipantsCommandHandler(ITaskService s) : ICommandHandler<SetTaskParticipantsCommand, TaskVersionResponse>
{
    public Task<Result<TaskVersionResponse>> HandleAsync(SetTaskParticipantsCommand c, CancellationToken ct = default) =>
        s.SetParticipantsAsync(c.Id, c.Request, ct);
}

public sealed record SetTaskEffortCommand(Guid Id, EffortRequest Request) : ICommand<TaskVersionResponse>;

internal sealed class SetTaskEffortCommandValidator : AbstractValidator<SetTaskEffortCommand>
{
    public SetTaskEffortCommandValidator()
    {
        RuleFor(x => x.Request.EstimatedHours).Must(TaskLimits.ValidHours);
        RuleFor(x => x.Request.ActualHours).Must(TaskLimits.ValidHours);
    }
}

internal sealed class SetTaskEffortCommandHandler(ITaskService s) : ICommandHandler<SetTaskEffortCommand, TaskVersionResponse>
{
    public Task<Result<TaskVersionResponse>> HandleAsync(SetTaskEffortCommand c, CancellationToken ct = default) => s.SetEffortAsync(c.Id, c.Request, ct);
}

public sealed record AddChecklistLineCommand(Guid Id, ChecklistAddRequest Request) : ICommand<ChecklistItemDto>;

internal sealed class AddChecklistLineCommandValidator : AbstractValidator<AddChecklistLineCommand>
{
    public AddChecklistLineCommandValidator() =>
        RuleFor(x => x.Request.Text).Must(t => TaskRules.Text(t, 1, TaskLimits.ChecklistTextMax)).WithMessage("Write 1 to 300 characters.");
}

internal sealed class AddChecklistLineCommandHandler(ITaskService s) : ICommandHandler<AddChecklistLineCommand, ChecklistItemDto>
{
    public Task<Result<ChecklistItemDto>> HandleAsync(AddChecklistLineCommand c, CancellationToken ct = default) => s.AddChecklistAsync(c.Id, c.Request, ct);
}

public sealed record UpdateChecklistLineCommand(Guid Id, Guid ItemId, ChecklistUpdateRequest Request) : ICommand<ChecklistItemDto>;

internal sealed class UpdateChecklistLineCommandValidator : AbstractValidator<UpdateChecklistLineCommand>
{
    public UpdateChecklistLineCommandValidator()
    {
        RuleFor(x => x.Request.Text).Must(t => t is null || TaskRules.Text(t, 1, TaskLimits.ChecklistTextMax)).WithMessage("Write 1 to 300 characters.");
        RuleFor(x => x.Request).Must(r => r.Text is not null || r.Done is not null).WithMessage("Send a text or a done value.");
    }
}

internal sealed class UpdateChecklistLineCommandHandler(ITaskService s) : ICommandHandler<UpdateChecklistLineCommand, ChecklistItemDto>
{
    public Task<Result<ChecklistItemDto>> HandleAsync(UpdateChecklistLineCommand c, CancellationToken ct = default) =>
        s.UpdateChecklistAsync(c.Id, c.ItemId, c.Request, ct);
}

public sealed record RemoveChecklistLineCommand(Guid Id, Guid ItemId) : ICommand;

internal sealed class RemoveChecklistLineCommandHandler(ITaskService s) : ICommandHandler<RemoveChecklistLineCommand>
{
    public Task<Result> HandleAsync(RemoveChecklistLineCommand c, CancellationToken ct = default) => s.RemoveChecklistAsync(c.Id, c.ItemId, ct);
}

public sealed record ReorderChecklistCommand(Guid Id, ChecklistOrderRequest Request) : ICommand;

internal sealed class ReorderChecklistCommandValidator : AbstractValidator<ReorderChecklistCommand>
{
    public ReorderChecklistCommandValidator() =>
        RuleFor(x => x.Request.ItemIds).NotNull().Must(i => i is null || (i.Count <= TaskLimits.MaxChecklist && i.Distinct().Count() == i.Count));
}

internal sealed class ReorderChecklistCommandHandler(ITaskService s) : ICommandHandler<ReorderChecklistCommand>
{
    public Task<Result> HandleAsync(ReorderChecklistCommand c, CancellationToken ct = default) => s.ReorderChecklistAsync(c.Id, c.Request, ct);
}

public sealed record PostTaskUpdateCommand(Guid Id, PostUpdateRequest Request) : ICommand<UpdateItem>;

internal sealed class PostTaskUpdateCommandValidator : AbstractValidator<PostTaskUpdateCommand>
{
    public PostTaskUpdateCommandValidator()
    {
        RuleFor(x => x.Request.Kind).Must(WorkItemUpdateKinds.IsValid).WithMessage("Unknown update kind.");
        RuleFor(x => x.Request.Body).Must(b => TaskRules.Text(b, TaskLimits.ReasonMin, TaskLimits.UpdateMax)).WithMessage("Write 3 to 2,000 characters.");
    }
}

internal sealed class PostTaskUpdateCommandHandler(ITaskService s) : ICommandHandler<PostTaskUpdateCommand, UpdateItem>
{
    public Task<Result<UpdateItem>> HandleAsync(PostTaskUpdateCommand c, CancellationToken ct = default) => s.PostUpdateAsync(c.Id, c.Request, ct);
}

public sealed record AddTaskCommentCommand(Guid Id, CommentRequest Request) : ICommand<CommentItem>;

internal sealed class AddTaskCommentCommandValidator : AbstractValidator<AddTaskCommentCommand>
{
    public AddTaskCommentCommandValidator()
    {
        RuleFor(x => x.Request.Body).Must(b => TaskRules.Text(b, 1, TaskLimits.CommentMax)).WithMessage("Write 1 to 4,000 characters.");
        RuleFor(x => x.Request.MentionedUserIds).Must(TaskRules.Unique).Must(m => m is null || m.Count <= TaskLimits.MaxMentions);
    }
}

internal sealed class AddTaskCommentCommandHandler(ITaskService s) : ICommandHandler<AddTaskCommentCommand, CommentItem>
{
    public Task<Result<CommentItem>> HandleAsync(AddTaskCommentCommand c, CancellationToken ct = default) => s.AddCommentAsync(c.Id, c.Request, ct);
}

public sealed record EditTaskCommentCommand(Guid Id, Guid CommentId, CommentRequest Request) : ICommand<CommentItem>;

internal sealed class EditTaskCommentCommandValidator : AbstractValidator<EditTaskCommentCommand>
{
    public EditTaskCommentCommandValidator()
    {
        RuleFor(x => x.Request.Body).Must(b => TaskRules.Text(b, 1, TaskLimits.CommentMax)).WithMessage("Write 1 to 4,000 characters.");
        RuleFor(x => x.Request.MentionedUserIds).Must(TaskRules.Unique).Must(m => m is null || m.Count <= TaskLimits.MaxMentions);
    }
}

internal sealed class EditTaskCommentCommandHandler(ITaskService s) : ICommandHandler<EditTaskCommentCommand, CommentItem>
{
    public Task<Result<CommentItem>> HandleAsync(EditTaskCommentCommand c, CancellationToken ct = default) => s.EditCommentAsync(c.Id, c.CommentId, c.Request, ct);
}

public sealed record DeleteTaskCommentCommand(Guid Id, Guid CommentId) : ICommand;

internal sealed class DeleteTaskCommentCommandHandler(ITaskService s) : ICommandHandler<DeleteTaskCommentCommand>
{
    public Task<Result> HandleAsync(DeleteTaskCommentCommand c, CancellationToken ct = default) => s.DeleteCommentAsync(c.Id, c.CommentId, ct);
}

public sealed record SetTaskSeriesCommand(Guid Id, SeriesRequest Request) : ICommand<SeriesResponse>;

internal sealed class SetTaskSeriesCommandValidator : AbstractValidator<SetTaskSeriesCommand>
{
    public SetTaskSeriesCommandValidator()
    {
        RuleFor(x => x.Request.Frequency).Must(RecurrenceFrequencies.IsValid).WithMessage("Choose weekly or monthly.");
        RuleFor(x => x.Request).Must(r => RecurrenceFrequencies.IsValidDay(r.Frequency, r.DayValue)).WithMessage("Choose a valid day.");
    }
}

internal sealed class SetTaskSeriesCommandHandler(ITaskService s) : ICommandHandler<SetTaskSeriesCommand, SeriesResponse>
{
    public Task<Result<SeriesResponse>> HandleAsync(SetTaskSeriesCommand c, CancellationToken ct = default) => s.SetSeriesAsync(c.Id, c.Request, ct);
}

public sealed record StopTaskSeriesCommand(Guid Id) : ICommand;

internal sealed class StopTaskSeriesCommandHandler(ITaskService s) : ICommandHandler<StopTaskSeriesCommand>
{
    public Task<Result> HandleAsync(StopTaskSeriesCommand c, CancellationToken ct = default) => s.StopSeriesAsync(c.Id, ct);
}

public sealed record ArchiveTaskCommand(Guid Id, bool Archive, string? Reason, uint Version) : ICommand<TaskVersionResponse>;

internal sealed class ArchiveTaskCommandValidator : AbstractValidator<ArchiveTaskCommand>
{
    public ArchiveTaskCommandValidator() =>
        RuleFor(x => x.Reason).Must(r => TaskRules.Text(r, TaskLimits.ReasonMin, TaskLimits.ReasonMax)).WithMessage("Give a reason (3 to 1,000 characters).");
}

internal sealed class ArchiveTaskCommandHandler(ITaskService s) : ICommandHandler<ArchiveTaskCommand, TaskVersionResponse>
{
    public Task<Result<TaskVersionResponse>> HandleAsync(ArchiveTaskCommand c, CancellationToken ct = default) => c.Archive
        ? s.ArchiveAsync(c.Id, new ReasonRequest(c.Reason, c.Version), ct)
        : s.UnarchiveAsync(c.Id, new ReasonRequest(c.Reason, c.Version), ct);
}

public sealed record DeleteTaskCommand(Guid Id, DeleteTaskRequest Request) : ICommand;

internal sealed class DeleteTaskCommandValidator : AbstractValidator<DeleteTaskCommand>
{
    public DeleteTaskCommandValidator()
    {
        RuleFor(x => x.Request.Reason).Must(r => TaskRules.Text(r, TaskLimits.ReasonMin, TaskLimits.ReasonMax)).WithMessage("Give a reason (3 to 1,000 characters).");
        RuleFor(x => x.Request.ConfirmReference).NotEmpty().MaximumLength(30).WithMessage("Type the task's reference to confirm.");
        RuleFor(x => x.Request.Password).NotEmpty().MaximumLength(256).WithMessage("Enter your password.");
    }
}

internal sealed class DeleteTaskCommandHandler(ITaskService s) : ICommandHandler<DeleteTaskCommand>
{
    public Task<Result> HandleAsync(DeleteTaskCommand c, CancellationToken ct = default) => s.DeleteAsync(c.Id, c.Request, ct);
}

public sealed record UpdateTaskSettingsCommand(UpdateTaskSettingsRequest Request) : ICommand<TaskSettingsDto>;

internal sealed class UpdateTaskSettingsCommandHandler(ITaskSettingsService s) : ICommandHandler<UpdateTaskSettingsCommand, TaskSettingsDto>
{
    public Task<Result<TaskSettingsDto>> HandleAsync(UpdateTaskSettingsCommand c, CancellationToken ct = default) => s.UpdateAsync(c.Request, ct);
}

// ── calendar ──

public sealed record GetCalendarQuery(CalendarQuery Query) : IQuery<CalendarRange>;

internal sealed class GetCalendarQueryValidator : AbstractValidator<GetCalendarQuery>
{
    public GetCalendarQueryValidator()
    {
        RuleFor(x => x.Query.Scope).Must(s => s is null or "mine" or "everyone").WithMessage("Scope is mine or everyone.");
        RuleForEach(x => x.Query.Kinds).Must(k => CalendarEntryKinds.All.Contains(k)).WithMessage("Unknown kind.");
    }
}

internal sealed class GetCalendarQueryHandler(ICalendarQueryService q) : IQueryHandler<GetCalendarQuery, CalendarRange>
{
    public Task<Result<CalendarRange>> HandleAsync(GetCalendarQuery query, CancellationToken ct = default) => q.RangeAsync(query.Query, ct);
}

public sealed record GetCalendarEventQuery(Guid Id) : IQuery<CalendarEventDetail>;

internal sealed class GetCalendarEventQueryHandler(ICalendarQueryService q) : IQueryHandler<GetCalendarEventQuery, CalendarEventDetail>
{
    public Task<Result<CalendarEventDetail>> HandleAsync(GetCalendarEventQuery query, CancellationToken ct = default) => q.GetEventAsync(query.Id, ct);
}

public sealed record GetLegalDateVerifiersQuery(Guid? WorkItemId) : IQuery<IReadOnlyList<PersonOption>>;

internal sealed class GetLegalDateVerifiersQueryHandler(ICalendarQueryService q) : IQueryHandler<GetLegalDateVerifiersQuery, IReadOnlyList<PersonOption>>
{
    public async Task<Result<IReadOnlyList<PersonOption>>> HandleAsync(GetLegalDateVerifiersQuery query, CancellationToken ct = default) =>
        Result.Success(await q.VerifiersAsync(query.WorkItemId, ct));
}

public sealed record CreateCalendarEventCommand(CreateEventRequest Request) : ICommand<CreateEventResponse>;

internal sealed class CreateCalendarEventCommandValidator : AbstractValidator<CreateCalendarEventCommand>
{
    public CreateCalendarEventCommandValidator()
    {
        RuleFor(x => x.Request.Type).Must(CalendarEventTypes.IsValid).WithMessage("Choose meeting, follow-up or legal date.");
        RuleFor(x => x.Request.Title).Must(t => TaskRules.Text(t, CalendarLimits.TitleMin, CalendarLimits.TitleMax)).WithMessage("The title must be 3 to 200 characters.");
        RuleFor(x => x.Request.InviteeIds).Must(TaskRules.Unique).Must(i => i is null || i.Count <= CalendarLimits.MaxInvitees);
        RuleFor(x => x.Request.LocationNote).Must(n => TaskRules.OptionalText(n, CalendarLimits.NoteMax));
        RuleFor(x => x.Request.SourceNote).Must(n => TaskRules.OptionalText(n, CalendarLimits.SourceNoteMax));
    }
}

internal sealed class CreateCalendarEventCommandHandler(ICalendarEventService s) : ICommandHandler<CreateCalendarEventCommand, CreateEventResponse>
{
    public Task<Result<CreateEventResponse>> HandleAsync(CreateCalendarEventCommand c, CancellationToken ct = default) => s.CreateAsync(c.Request, ct);
}

public sealed record UpdateCalendarEventCommand(Guid Id, UpdateEventRequest Request) : ICommand<UpdateEventResponse>;

internal sealed class UpdateCalendarEventCommandValidator : AbstractValidator<UpdateCalendarEventCommand>
{
    public UpdateCalendarEventCommandValidator()
    {
        RuleFor(x => x.Request.Title).Must(t => TaskRules.Text(t, CalendarLimits.TitleMin, CalendarLimits.TitleMax)).WithMessage("The title must be 3 to 200 characters.");
        RuleFor(x => x.Request.InviteeIds).Must(TaskRules.Unique).Must(i => i is null || i.Count <= CalendarLimits.MaxInvitees);
        RuleFor(x => x.Request.LocationNote).Must(n => TaskRules.OptionalText(n, CalendarLimits.NoteMax));
        RuleFor(x => x.Request.SourceNote).Must(n => TaskRules.OptionalText(n, CalendarLimits.SourceNoteMax));
    }
}

internal sealed class UpdateCalendarEventCommandHandler(ICalendarEventService s) : ICommandHandler<UpdateCalendarEventCommand, UpdateEventResponse>
{
    public Task<Result<UpdateEventResponse>> HandleAsync(UpdateCalendarEventCommand c, CancellationToken ct = default) => s.UpdateAsync(c.Id, c.Request, ct);
}

public sealed record CancelCalendarEventCommand(Guid Id, ReasonRequest Request) : ICommand<UpdateEventResponse>;

internal sealed class CancelCalendarEventCommandHandler(ICalendarEventService s) : ICommandHandler<CancelCalendarEventCommand, UpdateEventResponse>
{
    public Task<Result<UpdateEventResponse>> HandleAsync(CancelCalendarEventCommand c, CancellationToken ct = default) => s.CancelAsync(c.Id, c.Request, ct);
}

public sealed record VerifyCalendarEventCommand(Guid Id, VerifyEventRequest Request) : ICommand<UpdateEventResponse>;

internal sealed class VerifyCalendarEventCommandHandler(ICalendarEventService s) : ICommandHandler<VerifyCalendarEventCommand, UpdateEventResponse>
{
    public Task<Result<UpdateEventResponse>> HandleAsync(VerifyCalendarEventCommand c, CancellationToken ct = default) => s.VerifyAsync(c.Id, c.Request, ct);
}
