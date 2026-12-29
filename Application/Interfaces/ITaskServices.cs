using Application.Abstractions.Pagination;
using Application.DTOs.Tasks;
using Application.DTOs.WorkItems;
using Domain.Entities;
using Domain.Services;

namespace Application.Interfaces;

/// <summary>
/// Task visibility (feature 06, 03-design §4, 09 SC3): the work item rule through <see cref="IWorkItemAccess.VisibleIds"/>
/// (standalone tasks are internal), and scheduled tasks only for their managers and the item's supervisors.
/// </summary>
public interface ITaskAccess
{
    IQueryable<WorkTask> Visible(IQueryable<WorkTask> tasks, WorkItemViewer viewer);

    /// <summary>The people among <paramref name="userIds"/> who are active, hold tasks.read and may see the task.</summary>
    Task<IReadOnlySet<Guid>> WhoCanSeeAsync(Guid taskId, IEnumerable<Guid> userIds, CancellationToken ct = default);
}

/// <summary>
/// Work item events that later modules react to (02-architecture A6). Called by the work item service inside its unit of
/// work, before it saves. Tasks register one; reports and documents may later.
/// </summary>
public interface IWorkItemLifecycleHook
{
    /// <summary>The item was closed or cancelled: finish the module's open work (tasks: cancel them).</summary>
    Task OnFinishedAsync(WorkItem item, string reason, CancellationToken ct = default);

    /// <summary>People are about to leave the item. Returns references that block it (Q6), or none.</summary>
    Task<IReadOnlyList<string>> BlockingPeopleRemovalAsync(WorkItem item, IReadOnlyCollection<Guid> leaving, CancellationToken ct = default);

    /// <summary>People who will have to join the item when its confidentiality is raised to <paramref name="level"/> (Q5).</summary>
    Task<IReadOnlyList<Guid>> PeopleToAddOnRaiseAsync(WorkItem item, string level, CancellationToken ct = default);

    /// <summary>The item was archived (series stop) or confidentiality changed (pending action titles).</summary>
    Task OnChangedAsync(WorkItem item, CancellationToken ct = default);

    /// <summary>Counts for the tombstone summary, read before the item is deleted.</summary>
    Task<IReadOnlyDictionary<string, object>> DeleteSummaryAsync(Guid workItemId, CancellationToken ct = default);

    /// <summary>
    /// Inside the delete transaction, before the item row goes: remove the module's pending actions and notifications.
    /// <paramref name="reason"/>: why the item is deleted (feature 11: its documents get their own tombstones).
    /// </summary>
    Task OnDeletingAsync(Guid workItemId, string reason, CancellationToken ct = default);

    /// <summary>Files of the module under the item, deleted after the item's delete commits.</summary>
    Task<IReadOnlyList<string>> StorageKeysAsync(Guid workItemId, CancellationToken ct = default);

    /// <summary>
    /// People left the item (feature 07 C1, C17): in the same unit of work, before it saves. Never blocks; the inbox cancels
    /// their open routings on a restricted item.
    /// </summary>
    Task OnPeopleRemovedAsync(WorkItem item, IReadOnlyCollection<Guid> removed, CancellationToken ct = default);

    /// <summary>
    /// The people or the level of the item changed, or it was archived (feature 11, LK6): after that is saved, in the same transaction, for a module that has to
    /// ask who can still see its records. May save.
    /// </summary>
    Task OnAccessChangedAsync(WorkItem item, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>
/// Task events that later modules react to (feature 07, C5). Called by the task services inside their unit of work, before
/// they save; implementations add to the unit of work and never save.
/// </summary>
public interface ITaskLifecycleHook
{
    /// <summary>The task is done or cancelled (status already changed).</summary>
    Task OnFinishedAsync(WorkTask task, CancellationToken ct = default);

    /// <summary>The task was archived (status unchanged; it is done or cancelled).</summary>
    Task OnArchivedAsync(WorkTask task, CancellationToken ct = default);

    /// <summary>The task was given to someone else (<paramref name="viaRouting"/>: by an inbox transfer).</summary>
    Task OnReassignedAsync(WorkTask task, Guid? previousAssignee, bool viaRouting, CancellationToken ct = default);

    /// <summary>Inside the delete transaction, before the task rows go. <paramref name="reason"/>: why the task is deleted.</summary>
    Task OnDeletingAsync(IReadOnlyCollection<Guid> taskIds, string reason, CancellationToken ct = default);
}

/// <summary>Task writes (03-design §5–§10). One commit per call: change → activity → publish → track → audit last.</summary>
public interface ITaskService
{
    Task<Result<CreateTaskResponse>> CreateAsync(CreateTaskRequest request, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> UpdateAsync(Guid id, UpdateTaskRequest request, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> StartAsync(Guid id, uint version, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> CompleteAsync(Guid id, CompleteTaskRequest request, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> SubmitReviewAsync(Guid id, SubmitReviewRequest request, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> WithdrawReviewAsync(Guid id, uint version, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> ReviewAsync(Guid id, ReviewDecisionRequest request, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> HoldAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> ResumeAsync(Guid id, uint version, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> ReopenAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> CancelAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> ReleaseAsync(Guid id, uint version, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> AssignAsync(Guid id, AssignTaskRequest request, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> SetReviewerAsync(Guid id, SetReviewerRequest request, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> SetDeadlineAsync(Guid id, DeadlineRequest request, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> SetParticipantsAsync(Guid id, ParticipantsRequest request, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> SetEffortAsync(Guid id, EffortRequest request, CancellationToken ct = default);
    Task<Result<ChecklistItemDto>> AddChecklistAsync(Guid id, ChecklistAddRequest request, CancellationToken ct = default);
    Task<Result<ChecklistItemDto>> UpdateChecklistAsync(Guid id, Guid itemId, ChecklistUpdateRequest request, CancellationToken ct = default);
    Task<Result> RemoveChecklistAsync(Guid id, Guid itemId, CancellationToken ct = default);
    Task<Result> ReorderChecklistAsync(Guid id, ChecklistOrderRequest request, CancellationToken ct = default);
    Task<Result<UpdateItem>> PostUpdateAsync(Guid id, PostUpdateRequest request, CancellationToken ct = default);
    Task<Result<CommentItem>> AddCommentAsync(Guid id, CommentRequest request, CancellationToken ct = default);
    Task<Result<CommentItem>> EditCommentAsync(Guid id, Guid commentId, CommentRequest request, CancellationToken ct = default);
    Task<Result> DeleteCommentAsync(Guid id, Guid commentId, CancellationToken ct = default);
    Task<Result<SeriesResponse>> SetSeriesAsync(Guid id, SeriesRequest request, CancellationToken ct = default);
    Task<Result> StopSeriesAsync(Guid id, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> ArchiveAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<TaskVersionResponse>> UnarchiveAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result> DeleteAsync(Guid id, DeleteTaskRequest request, CancellationToken ct = default);
}

/// <summary>Task reads (05-api). Every query starts from <see cref="ITaskAccess.Visible"/>.</summary>
public interface ITaskQueryService
{
    Task<TaskMeta> MetaAsync(CancellationToken ct = default);
    Task<Result<PagedResult<TaskListItem>>> ListAsync(TaskListQuery query, CancellationToken ct = default);
    Task<TaskCounts> CountsAsync(TaskListQuery query, CancellationToken ct = default);
    Task<Result<TaskBoard>> BoardAsync(TaskBoardQuery query, CancellationToken ct = default);
    Task<Result<TaskDetail>> GetAsync(string reference, CancellationToken ct = default);
    Task<Result<IReadOnlyList<TaskListItem>>> SubtasksAsync(Guid id, CancellationToken ct = default);
    Task<Result<PagedResult<ActivityItem>>> ActivityAsync(Guid id, int page, int pageSize, CancellationToken ct = default);
    Task<Result<PagedResult<UpdateItem>>> UpdatesAsync(Guid id, int page, int pageSize, CancellationToken ct = default);
    Task<Result<PagedResult<CommentItem>>> CommentsAsync(Guid id, int page, int pageSize, CancellationToken ct = default);
    Task<Result<IReadOnlyList<PersonOption>>> MentionableAsync(Guid id, string? q, CancellationToken ct = default);
    Task<Result<TaskReviewersDto>> ReviewersAsync(Guid id, CancellationToken ct = default);
    Task<Result<IReadOnlyList<TaskListItem>>> ForWorkItemAsync(Guid workItemId, IReadOnlyList<string>? status, CancellationToken ct = default);
    Task<WorkItemTaskCounts> WorkItemCountsAsync(Guid workItemId, CancellationToken ct = default);

    /// <summary>Q5: who would be added to the item as members if its confidentiality were raised to <paramref name="level"/>.</summary>
    Task<Result<IReadOnlyList<Application.DTOs.Admin.UserReference>>> RaisePreviewAsync(Guid workItemId, string level, CancellationToken ct = default);
}

public interface ITaskSettingsService
{
    Task<TaskSettingsDto> GetAsync(CancellationToken ct = default);
    Task<Result<TaskSettingsDto>> UpdateAsync(UpdateTaskSettingsRequest request, CancellationToken ct = default);
}

/// <summary>The scheduled job's steps (02-architecture §3.4, 09 §6), callable from tests.</summary>
public interface ITaskJobRunner
{
    Task<int> ReleaseDueAsync(CancellationToken ct = default);
    Task<int> DueSoonAsync(CancellationToken ct = default);
    Task<int> OverdueAsync(CancellationToken ct = default);
    Task<int> RecurrenceAsync(CancellationToken ct = default);
}

/// <summary>One source of calendar entries (02-architecture A11). Each returns entries already filtered by visibility.</summary>
public interface ICalendarSource
{
    string Kind { get; }
    Task<IReadOnlyList<CalendarEntry>> GetAsync(DateOnly from, DateOnly to, bool everyone, Guid? workItemId, DateOnly today, CancellationToken ct = default);
}

public interface ICalendarQueryService
{
    Task<Result<CalendarRange>> RangeAsync(CalendarQuery query, CancellationToken ct = default);
    Task<Result<CalendarEventDetail>> GetEventAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<PersonOption>> VerifiersAsync(Guid? workItemId, CancellationToken ct = default);
}

public interface ICalendarEventService
{
    Task<Result<CreateEventResponse>> CreateAsync(CreateEventRequest request, CancellationToken ct = default);
    Task<Result<UpdateEventResponse>> UpdateAsync(Guid id, UpdateEventRequest request, CancellationToken ct = default);
    Task<Result<UpdateEventResponse>> CancelAsync(Guid id, ReasonRequest request, CancellationToken ct = default);
    Task<Result<UpdateEventResponse>> VerifyAsync(Guid id, VerifyEventRequest request, CancellationToken ct = default);
}

/// <summary>Task attachments (10): same rules and pipeline as work item files, owned by a task.</summary>
public interface ITaskAttachmentService
{
    Task<Result<AttachmentList>> ListAsync(Guid taskId, bool includeRemoved, CancellationToken ct = default);
    Task<Result<UploadSession>> StartUploadAsync(Guid taskId, CancellationToken ct = default);
    Task AddFileAsync(UploadSession session, string fileName, Stream content, CancellationToken ct = default);
    Task<Result<UploadResult>> FinishUploadAsync(UploadSession session, IReadOnlyList<string?> descriptions, CancellationToken ct = default);
    void Abandon(UploadSession session);
    Task<Result<AttachmentItem>> RenameAsync(Guid taskId, Guid attachmentId, RenameAttachmentRequest request, CancellationToken ct = default);
    Task<Result> RemoveAsync(Guid taskId, Guid attachmentId, string reason, CancellationToken ct = default);
    Task<Result<AttachmentItem>> RestoreAsync(Guid taskId, Guid attachmentId, CancellationToken ct = default);
    Task<Result<AttachmentContent>> ContentAsync(Guid taskId, Guid attachmentId, bool inline, CancellationToken ct = default);

    /// <summary>Files of the item's tasks the caller may see (10 TA8), for the item's Files tab "From tasks".</summary>
    Task<IReadOnlyList<TaskFileItem>> ForWorkItemAsync(Guid workItemId, CancellationToken ct = default);
}

public sealed record TaskFileItem(Guid TaskId, string TaskReference, AttachmentItem File);
