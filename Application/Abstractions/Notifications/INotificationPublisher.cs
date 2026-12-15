namespace Application.Abstractions.Notifications;

/// <summary>
/// Who should receive a notification (feature 04, 03-design §5). Combined: the union of every part, then
/// inactive users, the actor (unless the type notifies the actor) and people not allowed to see it are removed.
/// </summary>
public sealed record RecipientSpec(
    IReadOnlyList<Guid> UserIds,
    IReadOnlyList<Guid> RoleIds,
    string? Permission = null,
    bool ActorSupervisors = false)
{
    public static RecipientSpec User(Guid userId) => new([userId], []);
    public static RecipientSpec Users(IEnumerable<Guid> userIds) => new([.. userIds.Distinct()], []);
    public static RecipientSpec Roles(IEnumerable<Guid> roleIds) => new([], [.. roleIds.Distinct()]);
}

/// <summary>The record a notification is about: drives the link and "read when opened" (A10).</summary>
public sealed record NotificationSubject(string Kind, string Id, string? Reference = null, string? Link = null);

/// <summary>"This happened, tell these people" (03-design §5). Parameters are template values: no secrets.</summary>
public sealed record NotificationRequest(
    string Type,
    RecipientSpec Recipients,
    Guid? ActorId,
    NotificationSubject? Subject,
    IReadOnlyDictionary<string, string>? Parameters = null,
    string? DedupeKey = null);

/// <summary>
/// The only thing modules call to notify people. <see cref="Publish"/> adds an outbox row to the current unit of
/// work and does no I/O: the caller's SaveChanges commits it with the business change (N11).
/// </summary>
public interface INotificationPublisher
{
    void Publish(NotificationRequest request);
}

/// <summary>An item waiting for one person to act (09-action-required §4).</summary>
public sealed record PendingActionRequest(
    string Kind,
    string SubjectId,
    string Reference,
    string TitleEn,
    string TitleAr,
    string Link,
    Guid AssigneeUserId,
    Guid? AssignedByUserId,
    string Priority,
    DateOnly? DueDate);

public enum PendingActionOutcome { Acted, Reassigned, Cancelled }

/// <summary>
/// Modules record what waits for whom; the reminder job sends reminders / escalations (09 §4). Like the publisher,
/// it only changes the current unit of work: the caller saves.
/// </summary>
public interface IPendingActionTracker
{
    Task OpenAsync(PendingActionRequest request, CancellationToken ct = default);
    Task ResolveAsync(string kind, string subjectId, Guid assigneeUserId, PendingActionOutcome outcome, CancellationToken ct = default);
    Task ResolveAllAsync(string kind, string subjectId, PendingActionOutcome outcome, CancellationToken ct = default);
    Task ChangePriorityAsync(string kind, string subjectId, string priority, CancellationToken ct = default);
    Task ChangeDueAsync(string kind, string subjectId, DateOnly? due, CancellationToken ct = default);
}

/// <summary>
/// Removes recipients who may not see the notification's subject (feature 05 C2). One implementation per subject
/// kind; the dispatcher calls it after removing inactive users. Kinds without an implementation are not filtered.
/// </summary>
public interface INotificationSubjectAccess
{
    string Kind { get; }

    Task<IReadOnlySet<Guid>> WhoCanSeeAsync(string subjectId, IReadOnlyCollection<Guid> userIds, CancellationToken ct = default);
}
