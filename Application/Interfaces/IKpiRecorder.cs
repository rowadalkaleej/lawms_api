using Domain.Entities;

namespace Application.Interfaces;

/// <summary>
/// Writes KPI facts (feature 08, 02-architecture A1–A2) inside the caller's unit of work: it adds / changes tracked rows and
/// never saves. Every method is a no-op when the event has nobody to credit.
/// </summary>
public interface IKpiRecorder
{
    /// <summary>A task became the person's work (created with an assignee, released, reassigned, made by a series).</summary>
    Task TaskAssignedAsync(WorkTask task, CancellationToken ct = default);

    /// <summary>The task is done or cancelled (status already changed): one <c>task_finished</c> fact for the assignee.</summary>
    Task TaskFinishedAsync(WorkTask task, CancellationToken ct = default);

    /// <summary>The task was reopened: its completion (and evaluation) facts leave the KPIs until it is done again (K11, E6).</summary>
    Task TaskReopenedAsync(WorkTask task, CancellationToken ct = default);

    /// <summary>A reviewer decided (approve / changes) on a task submitted for review.</summary>
    Task ReviewDecidedAsync(WorkTask task, Guid reviewerId, string decision, CancellationToken ct = default);

    /// <summary>A routing was completed or returned by its recipient (Q24).</summary>
    Task RoutingFinishedAsync(Routing routing, CancellationToken ct = default);

    /// <summary>The work item was closed or cancelled (status already changed).</summary>
    Task WorkItemFinishedAsync(WorkItem item, CancellationToken ct = default);

    /// <summary>The work item was reopened: its result fact goes.</summary>
    Task WorkItemReopenedAsync(WorkItem item, CancellationToken ct = default);

    /// <summary>The evaluation of a task was saved or removed (Q22).</summary>
    Task EvaluationChangedAsync(TaskEvaluation? evaluation, Guid taskId, CancellationToken ct = default);

    /// <summary>X11: an approved excuse marks the task's completion fact as excused / on time.</summary>
    Task DelayExcusedAsync(Guid taskId, CancellationToken ct = default);

    /// <summary>X1 contract for the Reports feature (Q31): a report was submitted by its author.</summary>
    Task ReportSubmittedAsync(Guid reportId, Guid authorId, Guid? workItemId, DateOnly? dueDate, CancellationToken ct = default);

    /// <summary>X1: a report was approved (or sent back) after <paramref name="rounds"/> change requests.</summary>
    Task ReportDecidedAsync(Guid reportId, Guid authorId, Guid? workItemId, bool approved, short rounds, CancellationToken ct = default);

    /// <summary>Q8 "remove": deletes the facts of a work item and of everything under it. Returns how many went.</summary>
    Task<int> RemoveForWorkItemAsync(Guid workItemId, CancellationToken ct = default);

    /// <summary>Q8 "remove" for standalone tasks (and their routings). Returns how many went.</summary>
    Task<int> RemoveForTasksAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken ct = default);

    /// <summary>How many facts and people a delete would touch (delete preview, Q8).</summary>
    Task<(int Facts, int People)> CountForWorkItemAsync(Guid workItemId, CancellationToken ct = default);

    Task<(int Facts, int People)> CountForTasksAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken ct = default);
}
