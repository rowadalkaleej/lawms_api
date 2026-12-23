using System.Text.Json;
using Application.Abstractions.Notifications;
using Application.Interfaces;
using Infrastructure.Persistence;
using Infrastructure.Routings;
using Infrastructure.WorkItems;

namespace Infrastructure.Correspondence;

/// <summary>
/// Letter visibility (03-design §4), the task rule: the letter has no work item, or its item is not hidden from the viewer.
/// Letters always point at an existing item (FK), so NOT IN the small hidden set equals "visible" (F05 / F06 perf lesson).
/// </summary>
internal sealed class CorrespondenceAccess(ApplicationDbContext db, IWorkItemAccess items, PermissionHolders holders) : ICorrespondenceAccess
{
    public IQueryable<Letter> Visible(IQueryable<Letter> letters, WorkItemViewer viewer)
    {
        if (!viewer.Has(Permissions.Correspondence.Read)) return letters.Where(_ => false);
        var hiddenItems = items.HiddenIds(viewer);
        return letters.Where(l => l.WorkItemId == null || !hiddenItems.Contains(l.WorkItemId.Value));
    }

    public async Task<IReadOnlySet<Guid>> WhoCanSeeAsync(Guid letterId, IEnumerable<Guid> userIds, CancellationToken ct = default)
    {
        var letter = await db.Letters.AsNoTracking().Where(l => l.Id == letterId).Select(l => new { l.WorkItemId }).FirstOrDefaultAsync(ct);
        return letter is null ? new HashSet<Guid>() : await WhoCanSeeOnItemAsync(letter.WorkItemId, userIds, ct);
    }

    public async Task<IReadOnlySet<Guid>> WhoCanSeeOnItemAsync(Guid? workItemId, IEnumerable<Guid> userIds, CancellationToken ct = default)
    {
        var readers = await holders.ActiveAmongAsync(Permissions.Correspondence.Read, [.. userIds.Distinct()], ct);
        return workItemId is { } itemId ? await items.WhoCanSeeAsync(itemId, readers, ct) : readers;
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

    /// <summary>Template values: the subject only travels for internal letters (03-design §8, §12).</summary>
    public static Dictionary<string, string> Params(Letter letter, string level, params (string Key, string Value)[] extra)
    {
        var p = new Dictionary<string, string> { ["ref"] = letter.Reference, ["conf"] = level };
        if (level == Confidentiality.Internal)
            p["title"] = letter.Subject;
        if (letter.AwaitsReply && letter.ReplyDueDate is { } due)
            p["due"] = Date(due);
        foreach (var (k, v) in extra)
            p[k] = v;
        return p;
    }

    /// <summary>Pending action titles appear in reminder emails: reference only for confidential / restricted letters.</summary>
    public static (string En, string Ar) PendingTitle(Letter letter, string level) =>
        level == Confidentiality.Internal
            ? (letter.Subject, letter.Subject)
            : ($"Confidential letter {letter.Reference}", $"مراسلة سرية {letter.Reference}");

    public static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public static string Data(object value) => JsonSerializer.Serialize(value, Json);

    public static CorrespondenceFacts Facts(Letter l, Guid me, bool itemArchived) => new(l.Type, l.Direction, l.Status, l.IsArchived,
        l.WorkItemId is not null, l.ResponsibleId == me, l.CreatedById == me, l.ApproverId == me, l.SubmittedById == me, itemArchived);

    /// <summary>Re-titles the open reminders of these letters for the given level. Never saves.</summary>
    public static async Task RetitlePendingAsync(ApplicationDbContext db, IReadOnlyCollection<Letter> letters, string level, CancellationToken ct)
    {
        if (letters.Count == 0) return;
        var byId = letters.ToDictionary(l => l.Id.ToString());
        var subjects = byId.Keys.ToList();
        var pending = await db.PendingActions
            .Where(p => subjects.Contains(p.SubjectId) && p.ResolvedAtUtc == null && p.Kind.StartsWith("correspondence.")).ToListAsync(ct);
        foreach (var p in pending)
        {
            var (en, ar) = PendingTitle(byId[p.SubjectId], level);
            p.Retitle(en, ar);
        }
    }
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
    /// item end, and the reminders of the others get the item's level. The item's new members must be saved before.
    /// </summary>
    public async Task OnLinkedAsync(IReadOnlyCollection<Guid> letterIds, WorkItem item, CancellationToken ct)
    {
        Guid? itemId = item.Id;
        await db.Routings.Where(r => r.SubjectKind == RoutingSubjectKinds.Correspondence && letterIds.Contains(r.SubjectId))
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.WorkItemId, itemId), ct);
        await db.RoutingSends.Where(s => s.SubjectKind == RoutingSubjectKinds.Correspondence && letterIds.Contains(s.SubjectId))
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.WorkItemId, itemId), ct);
        var routingIds = db.Routings.Where(r => r.SubjectKind == RoutingSubjectKinds.Correspondence && letterIds.Contains(r.SubjectId)).Select(r => r.Id);
        await db.KpiFacts.Where(f => f.SubjectKind == KpiSubjectKinds.Routing && routingIds.Contains(f.SubjectId))
            .ExecuteUpdateAsync(u => u.SetProperty(f => f.WorkItemId, itemId), ct);

        var open = await Open(letterIds).ToListAsync(ct);
        if (open.Count == 0) return;
        var seers = await access.WhoCanSeeOnItemAsync(item.Id, open.Select(r => r.ToUserId), ct);
        await CancelAsync([.. open.Where(r => !seers.Contains(r.ToUserId))], RoutingCancelCauses.AccessRemoved, null, ct);

        var staying = open.Where(r => seers.Contains(r.ToUserId)).ToDictionary(r => r.Id.ToString());
        var keys = staying.Keys.ToList();
        var loaded = await subjects.LoadManyAsync(staying.Values.Select(r => (r.SubjectKind, r.SubjectId)), ct);
        var pending = await db.PendingActions.Where(p => p.Kind == RoutingPendingKinds.Act && keys.Contains(p.SubjectId) && p.ResolvedAtUtc == null)
            .ToListAsync(ct);
        foreach (var p in pending)
        {
            var r = staying[p.SubjectId];
            if (!loaded.TryGetValue((r.SubjectKind, r.SubjectId), out var s)) continue;
            var (en, ar) = RoutingTexts.PendingTitle(r, s with { Confidentiality = item.Confidentiality });
            p.Retitle(en, ar);
        }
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
