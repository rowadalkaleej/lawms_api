using System.Text.Json;
using Application.Abstractions.Notifications;
using Application.Interfaces;
using Infrastructure.Persistence;
using Infrastructure.Routings;
using Infrastructure.WorkItems;

namespace Infrastructure.Correspondence;

/// <summary>
/// Letter visibility (09 §1; feature 11, 09 §2–§3): only assigned people, and the department manager. On a restricted work item those
/// are the item's people; otherwise the responsible person, the creator, the current approver and forward recipients.
/// </summary>
internal sealed class CorrespondenceAccess(ApplicationDbContext db, IWorkItemAccess items, PermissionHolders holders) : ICorrespondenceAccess
{
    public IQueryable<Letter> Visible(IQueryable<Letter> letters, WorkItemViewer viewer)
    {
        if (viewer.FullAccess) return letters;
        var me = viewer.UserId;
        // One set for all letters, not a lookup per letter: the lookup made PostgreSQL overestimate and compile every query.
        var strictItems = db.WorkItems.Where(w => w.Confidentiality != Confidentiality.Internal).Select(w => w.Id);
        if (!viewer.Has(Permissions.Correspondence.Read))   // assigned without the permission: fine, unless it was denied (RR2, RR4)
        {
            var denied = holders.Denials(Permissions.Correspondence.Read);
            letters = letters.Where(_ => !denied.Any(o => o.UserId == me));
        }
        var myStrictItems = db.WorkItems.Where(w => w.Confidentiality != Confidentiality.Internal
            && db.WorkItemPeople.Any(p => p.WorkItemId == w.Id && p.UserId == me)).Select(w => (Guid?)w.Id);
        var forwarded = Forwards().Where(r => r.ToUserId == me).Select(r => r.SubjectId);
        return letters.Where(l => myStrictItems.Contains(l.WorkItemId)
            || ((l.ResponsibleId == me || l.CreatedById == me || l.ApproverId == me || forwarded.Contains(l.Id))
                && (l.WorkItemId == null || !strictItems.Contains(l.WorkItemId.Value))));
    }

    /// <summary>Forwards that give access: not the ones taken back by the sender or handed back by the recipient.</summary>
    private IQueryable<Routing> Forwards() => db.Routings.Where(r => r.SubjectKind == RoutingSubjectKinds.Correspondence
        && r.Status != RoutingStatuses.Cancelled && r.Status != RoutingStatuses.Returned);

    public async Task<IReadOnlySet<Guid>> WhoCanSeeAsync(Guid letterId, IEnumerable<Guid> userIds, CancellationToken ct = default)
    {
        var letter = await db.Letters.AsNoTracking().Where(l => l.Id == letterId)
            .Select(l => new { l.WorkItemId, l.ResponsibleId, l.CreatedById, l.ApproverId }).FirstOrDefaultAsync(ct);
        if (letter is null) return new HashSet<Guid>();
        var asked = userIds.Distinct().ToList();
        var able = await WhoCanBeAssignedAsync(letter.WorkItemId, asked, ct);
        if (able.Count == 0 || await IsStrictAsync(letter.WorkItemId, ct)) return able;
        var manager = await holders.FullAccessAmongAsync(asked, ct);
        var ids = able.ToList();
        var assigned = await Forwards().AsNoTracking().Where(r => r.SubjectId == letterId && ids.Contains(r.ToUserId)).Select(r => r.ToUserId).ToListAsync(ct);
        return ids.Where(u => u == letter.ResponsibleId || u == letter.CreatedById || u == letter.ApproverId || assigned.Contains(u)
            || manager.Contains(u)).ToHashSet();
    }

    private Task<bool> IsStrictAsync(Guid? workItemId, CancellationToken ct) =>
        db.WorkItems.AnyAsync(w => w.Id == workItemId && w.Confidentiality != Confidentiality.Internal, ct);

    public async Task<IReadOnlySet<Guid>> WhoCanBeAssignedAsync(Guid? workItemId, IEnumerable<Guid> userIds, CancellationToken ct = default)
    {
        // Every letter is restricted, so nobody needs the module's permission to be named on one. An internal item adds no condition.
        var able = await holders.AssignableAmongAsync(Permissions.Correspondence.Read, true, [.. userIds.Distinct()], ct);
        return workItemId is { } itemId && await IsStrictAsync(itemId, ct) ? await items.WhoCanSeeAsync(itemId, able, ct) : able;
    }
}

/// <summary>Notification recipients of a letter must still be able to see it at dispatch.</summary>
internal sealed class CorrespondenceNotificationSubjectAccess(ICorrespondenceAccess access) : INotificationSubjectAccess
{
    public string Kind => CorrespondenceTexts.SubjectKind;

    public async Task<IReadOnlySet<Guid>> WhoCanSeeAsync(string subjectId, IReadOnlyCollection<Guid> userIds, CancellationToken ct = default) =>
        Guid.TryParse(subjectId, out var id) ? await access.WhoCanSeeAsync(id, userIds, ct) : new HashSet<Guid>();
}

/// <summary>One counter per year (Q8). Runs inside the register transaction, so a failed registration leaves no gap.</summary>
internal sealed class CorrespondenceReferenceGenerator(ApplicationDbContext db)
{
    public async Task<int> NextAsync(int year, CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""
            INSERT INTO lawms.correspondence_counters (year, last_value) VALUES ({year}, 1)
            ON CONFLICT (year) DO UPDATE SET last_value = lawms.correspondence_counters.last_value + 1
            RETURNING last_value AS "Value"
            """).ToListAsync(ct)).Single();
}

/// <summary>Row locks. Always in id order (an original is older than its replies), so two commands never wait for each other.</summary>
internal static class LetterLocks
{
    public static Task LockAsync(ApplicationDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToArray();
        return db.Database.ExecuteSqlAsync($"SELECT id FROM lawms.correspondence WHERE id = ANY({list}) ORDER BY id FOR UPDATE", ct);
    }
}

/// <summary>Texts and payload helpers shared by the correspondence services.</summary>
internal static class CorrespondenceTexts
{
    public const string SubjectKind = "correspondence";
    public const string EntityName = "Correspondence";
    public const string AttachmentEntityName = "CorrespondenceAttachment";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Link(string reference) => $"/correspondence/{reference}";

    public static NotificationSubject Subject(Letter letter) => new(SubjectKind, letter.Id.ToString(), letter.Reference, Link(letter.Reference));

    /// <summary>Template values: the reference, never the subject (09 §3).</summary>
    public static Dictionary<string, string> Params(Letter letter, string level, params (string Key, string Value)[] extra)
    {
        var p = new Dictionary<string, string> { ["ref"] = letter.Reference, ["conf"] = level };
        if (letter.AwaitsReply && letter.ReplyDueDate is { } due)
            p["due"] = Date(due);
        foreach (var (k, v) in extra)
            p[k] = v;
        return p;
    }

    /// <summary>Pending action titles appear in reminder emails: reference only.</summary>
    public static (string En, string Ar) PendingTitle(Letter letter) =>
        ($"Restricted letter {letter.Reference}", $"مراسلة مقيدة {letter.Reference}");

    public static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public static string Data(object value) => JsonSerializer.Serialize(value, Json);

    /// <summary>What counts as changing a letter or its files: such a person never approves it (Q11).</summary>
    private static readonly string[] ChangeKinds = [CorrespondenceActivityKinds.DetailsChanged, CorrespondenceActivityKinds.AttachmentAdded, CorrespondenceActivityKinds.AttachmentRenamed,
        CorrespondenceActivityKinds.AttachmentRemoved, CorrespondenceActivityKinds.AttachmentRestored];

    public static IQueryable<Guid> WhoChanged(ApplicationDbContext db, Guid letterId) => db.LetterActivities.AsNoTracking()
        .Where(a => a.LetterId == letterId && a.ActorId != null && ChangeKinds.Contains(a.Kind)).Select(a => a.ActorId!.Value).Distinct();

    /// <summary>Only an approver with a letter in front of them needs to know whether they changed it.</summary>
    public static async Task<CorrespondenceFacts> FactsAsync(ApplicationDbContext db, Letter l, Guid me, bool itemArchived, CancellationToken ct)
    {
        var facts = Facts(l, me, itemArchived);
        return facts is { ViewerIsApprover: true, Status: CorrespondenceStatuses.InApproval } && await WhoChanged(db, l.Id).ContainsAsync(me, ct)
            ? facts with { ViewerChangedIt = true } : facts;
    }

    public static CorrespondenceFacts Facts(Letter l, Guid me, bool itemArchived) => new(l.Type, l.Direction, l.Status, l.IsArchived,
        l.WorkItemId is not null, l.ResponsibleId == me, l.CreatedById == me, l.ApproverId == me, l.SubmittedById == me, itemArchived);
}

/// <summary>
/// What happens to the routings of a letter when the letter changes (03-design §8, §10). Runs inside the letter command's unit
/// of work and never saves. A closed or cancelled work item does not end them (V2).
/// </summary>
internal sealed class LetterRoutings(ApplicationDbContext db, RoutingSubjects subjects, RoutingEffects effects, ICorrespondenceAccess access)
{
    private IQueryable<Routing> Open(IReadOnlyCollection<Guid> letterIds) => db.Routings.Where(r =>
        r.SubjectKind == RoutingSubjectKinds.Correspondence && letterIds.Contains(r.SubjectId)
        && (r.Status == RoutingStatuses.Received || r.Status == RoutingStatuses.InAction));

    /// <summary>Closed: action routings end; response and information stay answerable (F07 rule).</summary>
    public async Task OnClosedAsync(Letter letter, string? reason, CancellationToken ct) =>
        await CancelAsync(await Open([letter.Id]).Where(r => RoutingPurposes.EndWithRecord.Contains(r.Purpose)).ToListAsync(ct),
            RoutingCancelCauses.RecordClosed, reason, ct);

    public async Task OnCancelledAsync(Letter letter, string reason, CancellationToken ct) =>
        await CancelAsync(await Open([letter.Id]).ToListAsync(ct), RoutingCancelCauses.RecordCancelled, reason, ct);

    public async Task OnArchivedAsync(Letter letter, string reason, CancellationToken ct) =>
        await CancelAsync(await Open([letter.Id]).ToListAsync(ct), RoutingCancelCauses.RecordArchived, reason, ct);

    /// <summary>
    /// The letters moved to a work item (C13): their routings, sends and KPI facts follow, routings of people who can't see the
    /// item end. The item's new members must be saved before.
    /// </summary>
    public async Task OnLinkedAsync(IReadOnlyCollection<Guid> letterIds, WorkItem item, CancellationToken ct)
    {
        Guid? itemId = item.Id;
        await db.Routings.Where(r => r.SubjectKind == RoutingSubjectKinds.Correspondence && letterIds.Contains(r.SubjectId))
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.WorkItemId, itemId), ct);
        await db.RoutingSends.Where(s => s.SubjectKind == RoutingSubjectKinds.Correspondence && letterIds.Contains(s.SubjectId))
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.WorkItemId, itemId), ct);
        const string level = Confidentiality.OfLetters;
        await db.KpiFacts.Where(f => f.SubjectKind == KpiSubjectKinds.Correspondence && letterIds.Contains(f.SubjectId))
            .ExecuteUpdateAsync(u => u.SetProperty(f => f.WorkItemId, itemId).SetProperty(f => f.Level, level), ct);
        var routingIds = db.Routings.Where(r => r.SubjectKind == RoutingSubjectKinds.Correspondence && letterIds.Contains(r.SubjectId)).Select(r => r.Id);
        await db.KpiFacts.Where(f => f.SubjectKind == KpiSubjectKinds.Routing && routingIds.Contains(f.SubjectId))
            .ExecuteUpdateAsync(u => u.SetProperty(f => f.WorkItemId, itemId).SetProperty(f => f.Level, level), ct);

        var open = await Open(letterIds).ToListAsync(ct);
        if (open.Count == 0) return;
        var seers = await access.WhoCanBeAssignedAsync(item.Id, open.Select(r => r.ToUserId), ct);
        await CancelAsync([.. open.Where(r => !seers.Contains(r.ToUserId))], RoutingCancelCauses.AccessRemoved, null, ct);
    }

    private async Task CancelAsync(List<Routing> open, string cause, string? reason, CancellationToken ct)
    {
        if (open.Count == 0) return;
        var loaded = await subjects.LoadManyAsync(open.Select(r => (r.SubjectKind, r.SubjectId)), ct);
        var text = reason is { Length: > RoutingLimits.ReasonMax } ? reason[..RoutingLimits.ReasonMax] : reason;
        foreach (var r in open)
            if (loaded.TryGetValue((r.SubjectKind, r.SubjectId), out var s))
                await effects.CancelByRecordAsync(r, s, cause, text, ct);
    }
}
