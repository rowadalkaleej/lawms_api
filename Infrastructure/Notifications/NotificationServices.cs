using Application.Abstractions.Authentication;
using Application.Abstractions.Pagination;
using Application.DTOs.Admin;
using Application.DTOs.Auths;
using Application.DTOs.Notifications;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Persistence;

namespace Infrastructure.Notifications;

/// <summary>Person references with gender and photo version (feature 03 D9).</summary>
internal static class People
{
    public static async Task<Dictionary<Guid, UserReference>> RefsAsync(ApplicationDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        if (list.Count == 0)
            return [];
        var rows = await db.Users.AsNoTracking().Where(u => list.Contains(u.Id))
            .Select(u => new
            {
                u.Id,
                En = u.FirstNameEn + " " + u.LastNameEn,
                Ar = u.FirstNameAr + " " + u.LastNameAr,
                u.Gender,
                Photo = db.UserPhotos.Where(p => p.UserId == u.Id).Select(p => p.Version).FirstOrDefault(),
            })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.Id, r => new UserReference(r.Id, r.En, r.Ar, Genders.ToApi(r.Gender), r.Photo));
    }
}

/// <summary>The caller's own notifications (05-api §1). Every query is filtered by the caller's id.</summary>
internal sealed class NotificationInboxService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    INotificationRealtime realtime,
    WorkingTimeStore workingTime,
    TimeProvider time) : INotificationInbox
{
    private Guid Me => currentUser.UserId;
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    private IQueryable<Notification> Mine => db.Notifications.Where(n => n.RecipientUserId == Me && n.DeletedAtUtc == null);

    public async Task<PagedResult<NotificationItem>> ListAsync(NotificationListQuery query, CancellationToken ct = default)
    {
        var q = Mine.AsNoTracking();
        if (query.UnreadOnly)
            q = q.Where(n => n.ReadAtUtc == null);
        if (!string.IsNullOrWhiteSpace(query.Category))
            q = q.Where(n => n.Category == query.Category);

        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(n => n.CreatedAtUtc)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(ct);
        var actors = await People.RefsAsync(db, rows.Where(r => r.ActorUserId != null).Select(r => r.ActorUserId!.Value), ct);
        var items = rows.Select(n => new NotificationItem(n.Id, n.Type, n.Category, n.Title, n.Body, n.Link, n.IsHighPriority,
            n.IsRead, n.CreatedAtUtc, n.ReadAtUtc, n.ActorUserId is { } a ? actors.GetValueOrDefault(a) : null)).ToList();
        return new PagedResult<NotificationItem>(items, query.Page, query.PageSize, total);
    }

    public async Task<UnreadCountResponse> UnreadCountAsync(CancellationToken ct = default) => new(
        await Mine.CountAsync(n => n.ReadAtUtc == null, ct),
        await db.PendingActions.CountAsync(a => a.AssigneeUserId == Me && a.ResolvedAtUtc == null, ct));

    public async Task<Result> MarkReadAsync(Guid id, bool read, CancellationToken ct = default)
    {
        var n = await Mine.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (n is null)
            return NotificationErrors.NotFound;
        if (read)
            n.MarkRead(Now);
        else
            n.MarkUnread();
        await db.SaveChangesAsync(ct);
        await PushReadAsync(read ? [id] : [], ct);
        return Result.Success();
    }

    public async Task<Result> MarkAllReadAsync(string? category, CancellationToken ct = default)
    {
        var q = Mine.Where(n => n.ReadAtUtc == null);
        if (!string.IsNullOrWhiteSpace(category))
            q = q.Where(n => n.Category == category);
        var now = Now;
        await q.ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAtUtc, now), ct);
        await PushReadAsync(null, ct);
        return Result.Success();
    }

    public async Task<ReadByLinkResponse> ReadByLinkAsync(string link, CancellationToken ct = default)
    {
        var now = Now;
        var ids = await Mine.Where(n => n.ReadAtUtc == null && n.Link == link).Select(n => n.Id).ToListAsync(ct);
        if (ids.Count == 0)
            return new ReadByLinkResponse(0);
        await db.Notifications.Where(n => ids.Contains(n.Id)).ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAtUtc, now), ct);
        await PushReadAsync(ids, ct);
        return new ReadByLinkResponse(ids.Count);
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var n = await Mine.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (n is null)
            return NotificationErrors.NotFound;
        n.Delete(Now);
        await db.SaveChangesAsync(ct);
        await PushReadAsync([id], ct);
        return Result.Success();
    }

    public async Task<IReadOnlyList<PendingActionItem>> MyActionsAsync(IReadOnlyList<string>? kinds = null, CancellationToken ct = default)
    {
        var arabic = await db.Users.Where(u => u.Id == Me).Select(u => u.PreferredLanguage).FirstOrDefaultAsync(ct) != Languages.English;
        var q = db.PendingActions.AsNoTracking().Where(a => a.AssigneeUserId == Me && a.ResolvedAtUtc == null);
        if (kinds is { Count: > 0 })
        {
            var list = kinds.ToList();
            q = q.Where(a => list.Contains(a.Kind));
        }
        var rows = await q.ToListAsync(ct);
        var calendar = await workingTime.CalendarAsync(ct);
        var by = await People.RefsAsync(db, rows.Where(r => r.AssignedByUserId != null).Select(r => r.AssignedByUserId!.Value), ct);
        var now = Now;
        return [.. rows.OrderBy(a => Priorities.Rank(a.Priority)).ThenBy(a => a.ClockStartUtc)
            .Select(a => new PendingActionItem(a.Id, a.Kind, a.Reference, arabic ? a.TitleAr : a.TitleEn, a.Link, a.Priority, a.DueDate,
                a.OpenedAtUtc, calendar.WorkingMinutesBetween(a.ClockStartUtc, now), a.EscalationLevel > 0,
                a.AssignedByUserId is { } id ? by.GetValueOrDefault(id) : null))];
    }

    private async Task PushReadAsync(IReadOnlyList<Guid>? ids, CancellationToken ct)
    {
        var unread = await Mine.CountAsync(n => n.ReadAtUtc == null, ct);
        await realtime.NotificationsReadAsync(Me, ids, unread, ct);
    }
}

/// <summary>Preferences of the caller or (admin, Q9) of another user (05-api §2, §4; 03-design §3).</summary>
internal sealed class NotificationPreferenceService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IEffectivePermissionService permissions,
    NotificationSettingsCache settingsCache,
    IAuditService audit,
    INotificationRealtime realtime,
    TimeProvider time) : INotificationPreferenceService
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public async Task<Result<PreferencesView>> GetAsync(Guid? userId, CancellationToken ct = default)
    {
        var target = await TargetAsync(userId, ct);
        return target is null ? NotificationErrors.UserNotFound : await ViewAsync(target.Value.Id, target.Value.HasEmail, ct);
    }

    public async Task<Result<PreferencesView>> SetAsync(Guid? userId, IReadOnlyList<PreferenceChange> changes, CancellationToken ct = default)
    {
        var target = await TargetAsync(userId, ct);
        if (target is null)
            return NotificationErrors.UserNotFound;
        var id = target.Value.Id;

        var organisation = await settingsCache.GetAsync(db, ct);
        var parsed = new List<(NotificationTypeDefinition Type, NotificationChannel Channel, string Code, bool Enabled)>();
        foreach (var change in changes)
        {
            if (!NotificationCatalog.TryGet(change.Type, out var type))
                return NotificationErrors.UnknownType;
            if (!NotificationChannels.TryParse(change.Channel, out var channel))
                return NotificationErrors.UnknownChannel;
            if (!type.Supports(channel))
                return NotificationErrors.ChannelNotSupported;
            if (type.IsMandatory(channel))
                return NotificationErrors.ChannelMandatory;
            if (organisation.TryGetValue((type.Key, change.Channel), out var org) && org.Locked)
                return NotificationErrors.ChannelLocked;
            parsed.Add((type, channel, change.Channel, change.Enabled));
        }

        var rows = await db.UserNotificationPreferences.Where(p => p.UserId == id).ToListAsync(ct);
        var before = Snapshot(rows);
        foreach (var (type, channel, code, enabled) in parsed)
        {
            OrganisationSetting? org = organisation.TryGetValue((type.Key, code), out var o) ? o : null;
            var isDefault = enabled == PreferenceResolver.DefaultFor(type, channel, org);
            var row = rows.FirstOrDefault(p => p.Type == type.Key && p.Channel == code);
            if (isDefault)
            {
                if (row is not null)
                {
                    db.UserNotificationPreferences.Remove(row);
                    rows.Remove(row);
                }
            }
            else if (row is null)
            {
                row = UserNotificationPreference.Create(id, type.Key, channel, enabled, currentUser.UserId, Now);
                db.UserNotificationPreferences.Add(row);
                rows.Add(row);
            }
            else
            {
                row.Set(enabled, currentUser.UserId, Now);
            }
        }
        await db.SaveChangesAsync(ct);
        await AuditAsync(id, "Notification preferences changed.", before, Snapshot(rows), ct);
        await realtime.PreferencesChangedAsync(id, ct);
        return await ViewAsync(id, target.Value.HasEmail, ct);
    }

    public async Task<Result<PreferencesView>> SetEmailPauseAsync(Guid? userId, bool paused, CancellationToken ct = default)
    {
        var target = await TargetAsync(userId, ct);
        if (target is null)
            return NotificationErrors.UserNotFound;
        var id = target.Value.Id;
        var row = await db.UserNotificationSettings.FirstOrDefaultAsync(s => s.UserId == id, ct);
        var was = row?.PauseAllEmail ?? false;
        if (was != paused)
        {
            if (row is null)
                db.UserNotificationSettings.Add(UserNotificationSettings.Create(id, paused, currentUser.UserId, Now));
            else
                row.SetPause(paused, currentUser.UserId, Now);
            await db.SaveChangesAsync(ct);
            await AuditAsync(id, paused ? "All email paused." : "Email resumed.", new { PauseAllEmail = was }, new { PauseAllEmail = paused }, ct);
            await realtime.PreferencesChangedAsync(id, ct);
        }
        return await ViewAsync(id, target.Value.HasEmail, ct);
    }

    public async Task<Result<PreferencesView>> ResetAsync(Guid? userId, CancellationToken ct = default)
    {
        var target = await TargetAsync(userId, ct);
        if (target is null)
            return NotificationErrors.UserNotFound;
        var id = target.Value.Id;
        var rows = await db.UserNotificationPreferences.Where(p => p.UserId == id).ToListAsync(ct);
        var settings = await db.UserNotificationSettings.FirstOrDefaultAsync(s => s.UserId == id, ct);
        if (rows.Count > 0 || settings is { PauseAllEmail: true })
        {
            var before = new { Preferences = Snapshot(rows), PauseAllEmail = settings?.PauseAllEmail ?? false };
            db.UserNotificationPreferences.RemoveRange(rows);
            settings?.SetPause(false, currentUser.UserId, Now);
            await db.SaveChangesAsync(ct);
            await AuditAsync(id, "Notification preferences reset to defaults.", before, new { Preferences = new Dictionary<string, bool>(), PauseAllEmail = false }, ct);
            await realtime.PreferencesChangedAsync(id, ct);
        }
        return await ViewAsync(id, target.Value.HasEmail, ct);
    }

    private async Task<(Guid Id, bool HasEmail)?> TargetAsync(Guid? userId, CancellationToken ct)
    {
        var id = userId ?? currentUser.UserId;
        var user = await db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => new { u.Id, u.Email }).FirstOrDefaultAsync(ct);
        return user is null ? null : (user.Id, !string.IsNullOrWhiteSpace(user.Email));
    }

    private async Task<PreferencesView> ViewAsync(Guid userId, bool hasEmail, CancellationToken ct)
    {
        var organisation = await settingsCache.GetAsync(db, ct);
        var rows = await db.UserNotificationPreferences.AsNoTracking().Where(p => p.UserId == userId).ToListAsync(ct);
        var paused = await db.UserNotificationSettings.AsNoTracking().AnyAsync(s => s.UserId == userId && s.PauseAllEmail, ct);
        var seesAudit = await ReceivesAuditAlertsAsync(userId, ct);

        var categories = new List<PreferenceCategoryView>();
        foreach (var category in NotificationCategories.All.OrderBy(c => c.Order))
        {
            var types = NotificationCatalog.All
                .Where(t => t.Category == category.Key && (t.Audience != NotificationAudience.AuditReaders || seesAudit))
                .Select(t => new PreferenceTypeView(t.Key, t.NameEn, t.NameAr, t.DescriptionEn, t.DescriptionAr,
                    State(t, NotificationChannel.InApp), State(t, NotificationChannel.Email)))
                .ToList();
            if (types.Count > 0)
                categories.Add(new PreferenceCategoryView(category.Key, category.NameEn, category.NameAr, types));
        }
        return new PreferencesView(paused, hasEmail, categories);

        ChannelState? State(NotificationTypeDefinition t, NotificationChannel channel)
        {
            if (!t.Supports(channel))
                return null;
            var code = NotificationChannels.ToCode(channel);
            OrganisationSetting? org = organisation.TryGetValue((t.Key, code), out var o) ? o : null;
            bool? mine = rows.FirstOrDefault(r => r.Type == t.Key && r.Channel == code)?.IsEnabled;
            var d = PreferenceResolver.Resolve(t, channel, org, mine, paused);
            return new ChannelState(d.Enabled, ReasonCode(d.Reason), d.Editable, t.IsMandatory(channel) || PreferenceResolver.DefaultFor(t, channel, org));
        }
    }

    /// <summary>Audit alerts are listed only for people who can get them (05-api §2).</summary>
    private async Task<bool> ReceivesAuditAlertsAsync(Guid userId, CancellationToken ct)
    {
        if ((await permissions.ResolveAsync(userId, ct)).Contains(Permissions.Audit.Read))
            return true;
        if (await db.AuditSupervisions.AnyAsync(s => s.SupervisorUserId == userId, ct))
            return true;
        return await db.AuditEventRecipients.AnyAsync(r => r.UserId == userId
            || (r.RoleId != null && db.UserRoles.Any(ur => ur.UserId == userId && ur.RoleId == r.RoleId)), ct);
    }

    public static string ReasonCode(PreferenceReason reason) => reason switch
    {
        PreferenceReason.Mandatory => "mandatory",
        PreferenceReason.Locked => "locked",
        PreferenceReason.EmailPaused => "email_paused",
        PreferenceReason.Mine => "mine",
        PreferenceReason.OrganisationDefault => "organisation_default",
        PreferenceReason.CatalogDefault => "catalog_default",
        _ => "not_supported",
    };

    private static Dictionary<string, bool> Snapshot(IEnumerable<UserNotificationPreference> rows) =>
        rows.OrderBy(r => r.Type).ThenBy(r => r.Channel).ToDictionary(r => $"{r.Type}:{r.Channel}", r => r.IsEnabled);

    private Task AuditAsync(Guid userId, string description, object before, object after, CancellationToken ct)
    {
        var own = userId == currentUser.UserId;
        return audit.LogAsync(own ? AuditAction.NotificationPreferencesChanged : AuditAction.UserNotificationPreferencesChanged,
            AuditOutcome.Success, "User", userId.ToString(), description, before, after, ct: ct);
    }
}

/// <summary>Organisation defaults and locks, action-required policies and working time (05-api §3, 09 §8).</summary>
internal sealed class NotificationSettingsService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    NotificationSettingsCache settingsCache,
    ActionPolicyStore policies,
    WorkingTimeStore workingTime,
    IAuditService audit,
    TimeProvider time) : INotificationSettingsService
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    public NotificationCatalogResponse Catalog() => new(
        [.. NotificationCategories.All.OrderBy(c => c.Order).Select(c => new CatalogCategory(c.Key, c.NameEn, c.NameAr, c.Order))],
        [.. NotificationCatalog.All.Select(t => new CatalogType(t.Key, t.Category, t.NameEn, t.NameAr, t.DescriptionEn, t.DescriptionAr,
            [.. NotificationChannels.Each.Where(t.Supports).Select(NotificationChannels.ToCode)], t.IsHighPriority))]);

    // ── organisation defaults ──
    public async Task<IReadOnlyList<TypeSettingsView>> GetTypesAsync(CancellationToken ct = default)
    {
        var rows = await db.NotificationTypeSettings.AsNoTracking().ToListAsync(ct);
        var counts = await db.UserNotificationPreferences.AsNoTracking()
            .GroupBy(p => new { p.Type, p.Channel }).Select(g => new { g.Key.Type, g.Key.Channel, Count = g.Count() }).ToListAsync(ct);
        return [.. NotificationCatalog.All
            .OrderBy(t => NotificationCategories.Get(t.Category).Order)
            .Select(t => View(t, rows, counts.Select(c => (c.Type, c.Channel, c.Count))))];
    }

    public async Task<Result<TypeSettingsView>> SetTypeAsync(string type, TypeSettingsRequest request, CancellationToken ct = default)
    {
        if (!NotificationCatalog.TryGet(type, out var definition))
            return NotificationErrors.UnknownType;
        var changes = new List<(NotificationChannel Channel, AdminChannelChange Change)>();
        if (request.InApp is { } inApp) changes.Add((NotificationChannel.InApp, inApp));
        if (request.Email is { } email) changes.Add((NotificationChannel.Email, email));
        foreach (var (channel, change) in changes)
        {
            if (!definition.Supports(channel))
                return NotificationErrors.ChannelNotSupported;
            if (definition.IsMandatory(channel) && (!change.Enabled || change.Locked))
                return NotificationErrors.ChannelMandatory;
        }

        var rows = await db.NotificationTypeSettings.Where(s => s.Type == type).ToListAsync(ct);
        var before = Snapshot(rows);
        foreach (var (channel, change) in changes)
        {
            if (definition.IsMandatory(channel))
                continue;
            var code = NotificationChannels.ToCode(channel);
            var row = rows.FirstOrDefault(r => r.Channel == code);
            var isCatalogDefault = change.Enabled == definition.IsDefaultOn(channel) && !change.Locked;
            if (isCatalogDefault)
            {
                if (row is not null)
                {
                    db.NotificationTypeSettings.Remove(row);
                    rows.Remove(row);
                }
            }
            else if (row is null)
            {
                row = NotificationTypeSetting.Create(type, channel, change.Enabled, change.Locked, currentUser.UserId, Now);
                db.NotificationTypeSettings.Add(row);
                rows.Add(row);
            }
            else
            {
                row.Set(change.Enabled, change.Locked, currentUser.UserId, Now);
            }
        }
        await db.SaveChangesAsync(ct);
        settingsCache.Invalidate();
        await audit.LogAsync(AuditAction.NotificationSettingsChanged, AuditOutcome.Success, "NotificationType", type,
            $"Organisation defaults of '{type}' changed.", before, Snapshot(rows), ct: ct);
        return (await GetTypesAsync(ct)).First(t => t.Type == type);
    }

    public async Task<Result<TypeSettingsView>> ResetTypeAsync(string type, CancellationToken ct = default)
    {
        if (!NotificationCatalog.TryGet(type, out _))
            return NotificationErrors.UnknownType;
        var rows = await db.NotificationTypeSettings.Where(s => s.Type == type).ToListAsync(ct);
        if (rows.Count > 0)
        {
            var before = Snapshot(rows);
            db.NotificationTypeSettings.RemoveRange(rows);
            await db.SaveChangesAsync(ct);
            settingsCache.Invalidate();
            await audit.LogAsync(AuditAction.NotificationSettingsChanged, AuditOutcome.Success, "NotificationType", type,
                $"Organisation defaults of '{type}' reset.", before, new Dictionary<string, object>(), ct: ct);
        }
        return (await GetTypesAsync(ct)).First(t => t.Type == type);
    }

    private static TypeSettingsView View(
        NotificationTypeDefinition t, IReadOnlyList<NotificationTypeSetting> rows, IEnumerable<(string Type, string Channel, int Count)> counts)
    {
        var category = NotificationCategories.Get(t.Category);
        var countList = counts.ToList();
        AdminChannel? Channel(NotificationChannel channel)
        {
            if (!t.Supports(channel))
                return null;
            var code = NotificationChannels.ToCode(channel);
            var row = rows.FirstOrDefault(r => r.Type == t.Key && r.Channel == code);
            var mandatory = t.IsMandatory(channel);
            return new AdminChannel(mandatory || (row?.IsEnabled ?? t.IsDefaultOn(channel)), !mandatory && (row?.IsLocked ?? false), mandatory,
                mandatory || t.IsDefaultOn(channel));
        }
        int Count(string code) => countList.FirstOrDefault(c => c.Type == t.Key && c.Channel == code).Count;
        return new TypeSettingsView(t.Key, t.Category, category.NameEn, category.NameAr, t.NameEn, t.NameAr, t.DescriptionEn, t.DescriptionAr,
            Channel(NotificationChannel.InApp), Channel(NotificationChannel.Email),
            new OverrideCounts(Count(NotificationChannels.InAppCode), Count(NotificationChannels.EmailCode)));
    }

    private static Dictionary<string, object> Snapshot(IEnumerable<NotificationTypeSetting> rows) =>
        rows.ToDictionary(r => r.Channel, r => (object)new { r.IsEnabled, r.IsLocked });

    // ── action-required policies (09 §8) ──
    public async Task<IReadOnlyList<ActionPolicyView>> GetPoliciesAsync(CancellationToken ct = default)
    {
        var effective = await policies.LoadAsync(ct);
        var roleIds = effective.Values.SelectMany(e => e.Step1RoleIds.Concat(e.Step2RoleIds)).Distinct().ToList();
        var roles = await db.Roles.AsNoTracking().Where(r => roleIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => new RoleSummary(r.Id, r.Name!, r.NameEn, r.NameAr), ct);
        return [.. Priorities.All.Reverse().Select(p =>
        {
            var e = effective[p];
            var x = e.Policy;
            return new ActionPolicyView(p, x.IsEnabled, x.Timing, x.FirstAfterMinutes, x.RepeatEveryMinutes, x.EscalateAfterMinutes,
                [.. e.Step1RoleIds.Where(roles.ContainsKey).Select(id => roles[id])],
                [.. e.Step2RoleIds.Where(roles.ContainsKey).Select(id => roles[id])],
                x.NotifyAssigner, x.IsDefault);
        })];
    }

    public async Task<Result<ActionPolicyView>> SetPolicyAsync(string priority, ActionPolicyRequest r, CancellationToken ct = default)
    {
        if (!Priorities.IsValid(priority))
            return ActionPolicyErrors.UnknownPriority;
        if (!ReminderTimings.IsValid(r.Timing))
            return ActionPolicyErrors.TimingInvalid;
        if (r.FirstAfterMinutes < 30 || r.RepeatEveryMinutes < 60 || (r.EscalateAfterMinutes is { } e && e < r.FirstAfterMinutes))
            return ActionPolicyErrors.TimesInvalid;
        var allRoles = r.EscalationRoleIds.Concat(r.SecondEscalationRoleIds).Distinct().ToList();
        if (await db.Roles.CountAsync(x => allRoles.Contains(x.Id), ct) != allRoles.Count)
            return ActionPolicyErrors.RoleInvalid;

        var before = (await GetPoliciesAsync(ct)).First(p => p.Priority == priority);
        var row = await db.ActionReminderPolicies.FirstOrDefaultAsync(x => x.Priority == priority, ct);
        Guid[] step1 = [.. r.EscalationRoleIds.Distinct()];
        Guid[] step2 = [.. r.SecondEscalationRoleIds.Distinct()];
        if (row is null)
            db.ActionReminderPolicies.Add(ActionReminderPolicy.Create(priority, r.Enabled, r.Timing, r.FirstAfterMinutes, r.RepeatEveryMinutes,
                r.EscalateAfterMinutes, step1, step2, r.NotifyAssigner, currentUser.UserId, Now));
        else
            row.Set(r.Enabled, r.Timing, r.FirstAfterMinutes, r.RepeatEveryMinutes, r.EscalateAfterMinutes, step1, step2, r.NotifyAssigner,
                currentUser.UserId, Now);
        await db.SaveChangesAsync(ct);
        var after = (await GetPoliciesAsync(ct)).First(p => p.Priority == priority);
        await audit.LogAsync(AuditAction.NotificationSettingsChanged, AuditOutcome.Success, "ActionReminderPolicy", priority,
            $"Action-required policy for '{priority}' changed.", Plain(before), Plain(after), ct: ct);
        return after;
    }

    private static object Plain(ActionPolicyView v) => new
    {
        v.Enabled, v.Timing, v.FirstAfterMinutes, v.RepeatEveryMinutes, v.EscalateAfterMinutes,
        EscalationRoles = v.EscalationRoles.Select(r => r.Name), SecondEscalationRoles = v.SecondEscalationRoles.Select(r => r.Name), v.NotifyAssigner,
    };

    public async Task<IReadOnlyList<AdminPendingActionItem>> OpenActionsAsync(string? priority, bool? escalated, Guid? assigneeId, CancellationToken ct = default)
    {
        var q = db.PendingActions.AsNoTracking().Where(a => a.ResolvedAtUtc == null);
        if (Priorities.IsValid(priority))
            q = q.Where(a => a.Priority == priority);
        if (escalated is true)
            q = q.Where(a => a.EscalationLevel > 0);
        if (escalated is false)
            q = q.Where(a => a.EscalationLevel == 0);
        if (assigneeId is { } who)
            q = q.Where(a => a.AssigneeUserId == who);
        var rows = await q.OrderBy(a => a.OpenedAtUtc).Take(500).ToListAsync(ct);
        var people = await People.RefsAsync(db, rows.Select(r => r.AssigneeUserId), ct);
        var calendar = await workingTime.CalendarAsync(ct);
        var now = Now;
        return [.. rows.OrderBy(a => Priorities.Rank(a.Priority)).ThenBy(a => a.ClockStartUtc)
            .Select(a => new AdminPendingActionItem(a.Id, a.Kind, a.Reference, a.TitleEn, a.TitleAr, a.Link, a.Priority, a.DueDate, a.OpenedAtUtc,
                calendar.WorkingMinutesBetween(a.ClockStartUtc, now), a.ReminderCount, a.EscalationLevel, people[a.AssigneeUserId]))];
    }

    // ── working time (09 §3, Q18) ──
    public async Task<WorkingTimeView> GetWorkingTimeAsync(CancellationToken ct = default)
    {
        var (row, days) = await workingTime.LoadAsync(ct);
        var calendar = await workingTime.CalendarAsync(ct);
        var now = Now;
        var open = calendar.IsOpen(now);
        return new WorkingTimeView(
            row?.TimeZone ?? WorkingTime.DefaultTimeZone,
            [.. (row?.Week ?? WorkingTime.DefaultWeek).OrderBy(d => d.Day).Select(d => new WorkingDayDto(d.Day, d.On, d.Start.ToString("HH:mm"), d.End.ToString("HH:mm")))],
            [.. days.Select(d => new NonWorkingDayDto(d.Date, d.LabelEn, d.LabelAr))],
            open, open ? null : calendar.NextOpen(now), row is null);
    }

    public async Task<Result<WorkingTimeView>> SetWorkingTimeAsync(WorkingTimeRequest request, CancellationToken ct = default)
    {
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(request.TimeZone);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return WorkingTimeErrors.TimeZoneInvalid;
        }

        var week = new List<WorkingDay>();
        foreach (var d in request.Week)
        {
            if (!TimeOnly.TryParseExact(d.Start, "HH:mm", out var start) || !TimeOnly.TryParseExact(d.End, "HH:mm", out var end))
                return WorkingTimeErrors.WeekInvalid;
            week.Add(new WorkingDay(d.Day, d.On, start, end));
        }
        if (week.Count != 7 || week.Select(w => w.Day).Distinct().Count() != 7 || week.Any(w => w.Day is < 0 or > 6)
            || !week.Any(w => w.On) || week.Any(w => w.On && (w.End <= w.Start || (w.End - w.Start) < TimeSpan.FromHours(1))))
            return WorkingTimeErrors.WeekInvalid;

        var before = await GetWorkingTimeAsync(ct);
        var row = await db.WorkingTimeSettings.FirstOrDefaultAsync(w => w.Id == 1, ct);
        if (row is null)
            db.WorkingTimeSettings.Add(WorkingTimeSettings.Create(request.TimeZone, week, currentUser.UserId, Now));
        else
            row.Set(request.TimeZone, week, currentUser.UserId, Now);
        await db.SaveChangesAsync(ct);
        var after = await GetWorkingTimeAsync(ct);
        await audit.LogAsync(AuditAction.NotificationSettingsChanged, AuditOutcome.Success, "WorkingTime", "1", "Working time changed.",
            new { before.TimeZone, before.Week }, new { after.TimeZone, after.Week }, ct: ct);
        return after;
    }

    public async Task<Result<WorkingTimeView>> AddNonWorkingDayAsync(NonWorkingDayRequest request, CancellationToken ct = default)
    {
        var calendar = await workingTime.CalendarAsync(ct);
        var today = calendar.LocalDate(Now);
        if (request.Date < today || request.Date > today.AddYears(2))
            return WorkingTimeErrors.DateInvalid;
        if (await db.NonWorkingDays.AnyAsync(d => d.Date == request.Date, ct))
            return WorkingTimeErrors.DateExists;
        db.NonWorkingDays.Add(NonWorkingDay.Create(request.Date, request.LabelEn, request.LabelAr, currentUser.UserId, Now));
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(AuditAction.NotificationSettingsChanged, AuditOutcome.Success, "NonWorkingDay", request.Date.ToString("yyyy-MM-dd"),
            "Non-working day added.", null, new { request.Date, request.LabelEn, request.LabelAr }, ct: ct);
        return await GetWorkingTimeAsync(ct);
    }

    public async Task<Result<WorkingTimeView>> RemoveNonWorkingDayAsync(DateOnly date, CancellationToken ct = default)
    {
        var row = await db.NonWorkingDays.FirstOrDefaultAsync(d => d.Date == date, ct);
        if (row is null)
            return WorkingTimeErrors.DateNotFound;
        db.NonWorkingDays.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(AuditAction.NotificationSettingsChanged, AuditOutcome.Success, "NonWorkingDay", date.ToString("yyyy-MM-dd"),
            "Non-working day removed.", new { row.Date, row.LabelEn, row.LabelAr }, null, ct: ct);
        return await GetWorkingTimeAsync(ct);
    }
}

/// <summary>Email delivery log for administrators (05-api §5). The body is never returned.</summary>
internal sealed class EmailDeliveryService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IAuditService audit,
    TimeProvider time) : IEmailDeliveryService
{
    public async Task<Result<PagedResult<EmailDeliveryItem>>> ListAsync(EmailDeliveryQuery query, CancellationToken ct = default)
    {
        var to = query.To ?? time.GetUtcNow().UtcDateTime;
        var from = query.From ?? to.AddDays(-30);
        if (to < from || (to - from).TotalDays > 92)
            return Error.BadRequest("EmailDelivery.RangeInvalid", "The date range must be at most 92 days.");

        var q = db.EmailDeliveries.AsNoTracking().Where(d => d.CreatedAtUtc >= from && d.CreatedAtUtc <= to);
        if (!string.IsNullOrWhiteSpace(query.Status))
            q = q.Where(d => d.Status == query.Status);
        if (!string.IsNullOrWhiteSpace(query.Type))
            q = q.Where(d => d.Type == query.Type);
        if (query.RecipientId is { } rid)
            q = q.Where(d => d.RecipientUserId == rid);

        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(d => d.CreatedAtUtc).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
            .Select(d => new { d.Id, d.Type, d.RecipientUserId, d.ToAddress, d.Subject, d.Status, d.Attempts, d.CreatedAtUtc, d.SentAtUtc, d.NextAttemptAtUtc, d.LastError })
            .ToListAsync(ct);
        var people = await People.RefsAsync(db, rows.Where(r => r.RecipientUserId != null).Select(r => r.RecipientUserId!.Value), ct);
        var items = rows.Select(r =>
        {
            var label = NotificationCatalog.TryGet(r.Type, out var t) ? t : null;
            return new EmailDeliveryItem(r.Id, r.Type, label?.NameEn ?? r.Type, label?.NameAr ?? r.Type,
                r.RecipientUserId is { } u ? people.GetValueOrDefault(u) : null, r.ToAddress, r.Subject, r.Status, r.Attempts,
                r.CreatedAtUtc, r.SentAtUtc, r.Status is EmailDelivery.Queued or EmailDelivery.Retrying ? r.NextAttemptAtUtc : null, r.LastError);
        }).ToList();
        return new PagedResult<EmailDeliveryItem>(items, query.Page, query.PageSize, total);
    }

    public async Task<EmailDeliverySummary> SummaryAsync(CancellationToken ct = default)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var weekAgo = now.AddDays(-7);
        var dayAgo = now.AddDays(-1);
        return new EmailDeliverySummary(
            await db.EmailDeliveries.CountAsync(d => d.Status == EmailDelivery.Queued || d.Status == EmailDelivery.Sending, ct),
            await db.EmailDeliveries.CountAsync(d => d.Status == EmailDelivery.Retrying, ct),
            await db.EmailDeliveries.CountAsync(d => d.Status == EmailDelivery.Failed && d.CreatedAtUtc >= weekAgo, ct),
            await db.EmailDeliveries.CountAsync(d => d.Status == EmailDelivery.Sent && d.SentAtUtc >= dayAgo, ct));
    }

    public async Task<Result> ResendAsync(Guid id, CancellationToken ct = default)
    {
        var delivery = await db.EmailDeliveries.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (delivery is null)
            return EmailDeliveryErrors.NotFound;
        if (delivery.Status != EmailDelivery.Failed)
            return EmailDeliveryErrors.NotFailed;
        if (delivery.HtmlBody is null)
            return Error.Conflict("EmailDelivery.BodyExpired", "This email is too old to send again.");
        if (delivery.RecipientUserId is { } userId
            && !await db.Users.AnyAsync(u => u.Id == userId && u.IsActive && u.Email != null, ct))
            return EmailDeliveryErrors.RecipientInactive;

        delivery.Resend(currentUser.UserId, time.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(AuditAction.EmailDeliveryResent, AuditOutcome.Success, "EmailDelivery", id.ToString(),
            $"Email '{delivery.Type}' to {delivery.ToAddress} queued again.", ct: ct);
        return Result.Success();
    }
}
