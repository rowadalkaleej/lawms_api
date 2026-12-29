using Application.Abstractions.Authentication;
using Application.Abstractions.Notifications;
using Infrastructure.Documents;
using Infrastructure.Persistence;

namespace Infrastructure.Routings;

/// <summary>
/// Side effects shared by the routing service and the record hooks (03-design §11–§14): activity on the record, pending
/// actions, notifications. Adds to the unit of work and never saves.
/// </summary>
internal sealed class RoutingEffects(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    INotificationPublisher publisher,
    IPendingActionTracker tracker,
    RoutingCountsCache counts,
    TimeProvider time)
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;
    private Guid? Me => currentUser.IsAuthenticated ? currentUser.UserId : null;

    /// <summary>
    /// Activity row on the routed record, not on the routing (03-design §14). A document only shows that it was sent (feature 11,
    /// 03-design §12); what became of each send is in its routings.
    /// </summary>
    public void Activity(RoutingSubject s, string kind, Guid? actor, object data)
    {
        var json = RoutingTexts.Data(data);
        if (s.Kind == RoutingSubjectKinds.Task)
            db.TaskActivities.Add(TaskActivity.Create(s.Id, kind, actor, json, Now));
        else if (s.Kind == RoutingSubjectKinds.Report)
            db.ReportActivities.Add(ReportActivity.Create(s.Id, kind, actor, json, Now));
        else if (s.Kind == RoutingSubjectKinds.Correspondence)
            db.LetterActivities.Add(LetterActivity.Create(s.Id, kind, actor, json, Now));
        else if (s.Kind == RoutingSubjectKinds.Document)
        {
            if (kind == RoutingActivityKinds.Sent)
                db.DocumentActivities.Add(DocumentActivity.Create(s.Id, DocumentActivityKinds.Sent, actor, json, Now));
        }
        else if (actor is { } a)
            db.WorkItemActivities.Add(WorkItemActivity.Create(s.Id, kind, a, json, Now));
        else if (s.ItemOwnerId is { } owner)
            db.WorkItemActivities.Add(WorkItemActivity.Create(s.Id, kind, owner, json, Now));
    }

    public void Notify(Routing r, RoutingSubject s, string type, Guid to, Guid? actor, params (string Key, string Value)[] extra)
    {
        if (actor == to) return;
        // These go out to people who may no longer open the record. Someone who lost a document learns its reference, not the title it has now.
        if (s.Kind == RoutingSubjectKinds.Document && NotificationTypes.AccessEnded.Contains(type)) s = s with { Title = "" };
        publisher.Publish(new NotificationRequest(type, RecipientSpec.Users([to]), actor, RoutingTexts.Subject(r), RoutingTexts.Params(r, s, extra)));
    }

    public Task OpenPendingAsync(Routing r, RoutingSubject s, CancellationToken ct)
    {
        if (!RoutingPurposes.Get(r.Purpose).OpensPending) return Task.CompletedTask;
        var (en, ar) = RoutingTexts.PendingTitle(r, s);
        return tracker.OpenAsync(new PendingActionRequest(RoutingPendingKinds.Act, r.Id.ToString(), r.Reference, en, ar,
            RoutingTexts.Link(r.Reference), r.ToUserId, r.FromUserId, r.Priority, r.DueDate), ct);
    }

    public Task ResolvePendingAsync(Routing r, PendingActionOutcome outcome, CancellationToken ct) =>
        tracker.ResolveAsync(RoutingPendingKinds.Act, r.Id.ToString(), r.ToUserId, outcome, ct);

    /// <summary>Cancel one open routing by a record event (cause other than sender): pending cancelled, recipient told.</summary>
    public async Task<bool> CancelByRecordAsync(Routing r, RoutingSubject s, string cause, string? reason, CancellationToken ct)
    {
        if (r.Cancel(cause, reason, Me, Now).IsFailure) return false;
        await ResolvePendingAsync(r, PendingActionOutcome.Cancelled, ct);
        Notify(r, s, NotificationTypes.InboxCancelled, r.ToUserId, Me, ("cause", cause));
        Activity(s, RoutingActivityKinds.Cancelled, Me, new { reference = r.Reference, purpose = r.Purpose, toUserId = r.ToUserId, cause });
        counts.Invalidate([r.FromUserId, r.ToUserId]);
        return true;
    }
}
