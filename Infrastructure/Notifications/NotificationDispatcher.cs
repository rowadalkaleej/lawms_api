using System.Text.Json;
using Application.Abstractions.Notifications;
using Application.DTOs.Admin;
using Application.DTOs.Notifications;
using Infrastructure.Email;
using Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.Notifications;

/// <summary>Organisation defaults / locks, cached 60 s in process and dropped on change (like the audit settings cache).</summary>
internal sealed class NotificationSettingsCache(TimeProvider time)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);
    private sealed record Holder(IReadOnlyDictionary<(string Type, string Channel), OrganisationSetting> Settings, DateTimeOffset ExpiresAt);
    private volatile Holder? _holder;

    public async Task<IReadOnlyDictionary<(string Type, string Channel), OrganisationSetting>> GetAsync(ApplicationDbContext db, CancellationToken ct)
    {
        var holder = _holder;
        if (holder is not null && holder.ExpiresAt > time.GetUtcNow())
            return holder.Settings;
        var rows = await db.NotificationTypeSettings.AsNoTracking().ToListAsync(ct);
        var settings = rows.ToDictionary(r => (r.Type, r.Channel), r => new OrganisationSetting(r.IsEnabled, r.IsLocked));
        _holder = new Holder(settings, time.GetUtcNow() + Lifetime);
        return settings;
    }

    public void Invalidate() => _holder = null;
}

/// <summary>One place for "who" (02-architecture §2): users, role members, permission holders, the actor's audit supervisors.</summary>
internal sealed class RecipientResolver(ApplicationDbContext db, TimeProvider time)
{
    public async Task<HashSet<Guid>> ResolveAsync(RecipientSpec spec, Guid? actorId, CancellationToken ct)
    {
        var ids = new HashSet<Guid>(spec.UserIds);
        if (spec.RoleIds.Count > 0)
        {
            var roleIds = spec.RoleIds.ToList();
            ids.UnionWith(await db.UserRoles.Where(ur => roleIds.Contains(ur.RoleId)).Select(ur => ur.UserId).ToListAsync(ct));
        }
        if (spec.Permission is { Length: > 0 } permission)
            ids.UnionWith(await PermissionHoldersAsync(permission, ct));
        if (spec.ActorSupervisors && actorId is { } actor)
            ids.UnionWith(await db.AuditSupervisions.Where(s => s.EmployeeUserId == actor).Select(s => s.SupervisorUserId).ToListAsync(ct));
        return ids;
    }

    /// <summary>Holders through an active role, plus effective personal grants, minus effective personal denials.</summary>
    public async Task<HashSet<Guid>> PermissionHoldersAsync(string permission, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var viaRoles = await (
            from ur in db.UserRoles
            join r in db.Roles on ur.RoleId equals r.Id
            where r.IsActive && db.RoleClaims.Any(rc => rc.RoleId == r.Id && rc.ClaimType == Permissions.ClaimType && rc.ClaimValue == permission)
            select ur.UserId).Distinct().ToListAsync(ct);
        var overrides = await db.UserPermissionOverrides.AsNoTracking()
            .Where(o => o.Permission == permission && o.IsActive && (o.ExpiresAtUtc == null || o.ExpiresAtUtc > now))
            .Select(o => new { o.UserId, o.IsGranted }).ToListAsync(ct);
        var holders = new HashSet<Guid>(viaRoles);
        holders.UnionWith(overrides.Where(o => o.IsGranted).Select(o => o.UserId));
        holders.ExceptWith(overrides.Where(o => !o.IsGranted).Select(o => o.UserId));
        return holders;
    }
}

/// <summary>
/// Turns outbox rows into in-app notifications and queued emails (03-design §6). One transaction per event, claimed
/// with FOR UPDATE SKIP LOCKED so several API instances can run. Pushes live updates after commit.
/// </summary>
internal sealed class NotificationDispatchProcessor(
    ApplicationDbContext db,
    RecipientResolver recipients,
    NotificationSettingsCache settingsCache,
    INotificationRealtime realtime,
    OutboxSignal signal,
    IOptions<FrontendOptions> frontend,
    IEnumerable<INotificationSubjectAccess> subjectAccess,
    TimeProvider time,
    ILogger<NotificationDispatchProcessor> logger)
{
    private const int BatchSize = 50;
    private const int MaxRecipients = 200;

    private sealed record Recipient(Guid Id, string? Email, string Language, string NameEn, string NameAr);

    /// <summary>Processes pending events; returns how many were handled.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var ids = await db.NotificationEvents.AsNoTracking()
            .Where(e => e.ProcessedAtUtc == null)
            .OrderBy(e => e.CreatedAtUtc)
            .Select(e => e.Id)
            .Take(BatchSize)
            .ToListAsync(ct);

        var handled = 0;
        foreach (var id in ids)
        {
            if (await ProcessAsync(id, ct))
                handled++;
        }
        return handled;
    }

    private async Task<bool> ProcessAsync(Guid id, CancellationToken ct)
    {
        List<(Guid UserId, NotificationItem Item)> pushed = [];
        var emails = false;
        db.ChangeTracker.Clear();
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var ev = (await db.NotificationEvents
                .FromSql($"SELECT * FROM lawms.notification_events WHERE id = {id} AND processed_at_utc IS NULL FOR UPDATE SKIP LOCKED")
                .ToListAsync(ct)).FirstOrDefault();
            if (ev is null)
                return false;   // another instance has it, or it is done

            try
            {
                (pushed, emails) = await DispatchAsync(ev, ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await tx.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                await RecordFailureAsync(id, ex, ct);
                return false;
            }
        }

        if (emails)
            signal.WakeEmail();
        foreach (var group in pushed.GroupBy(p => p.UserId))
        {
            var unread = await db.Notifications.CountAsync(n => n.RecipientUserId == group.Key && n.ReadAtUtc == null && n.DeletedAtUtc == null, ct);
            foreach (var (_, item) in group)
                await realtime.NotificationCreatedAsync(group.Key, item, unread, ct);
        }
        return true;
    }

    private async Task RecordFailureAsync(Guid id, Exception ex, CancellationToken ct)
    {
        var ev = await db.NotificationEvents.FirstOrDefaultAsync(e => e.Id == id, ct);
        if (ev is null)
            return;
        ev.MarkFailed(ex.Message, time.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        if (ev.ProcessedAtUtc is not null)
            logger.LogError(ex, "Notification event {EventId} ({Type}) failed {Attempts} times and was dropped", ev.Id, ev.Type, ev.Attempts);
        else
            logger.LogWarning(ex, "Notification event {EventId} ({Type}) failed; it will be retried", ev.Id, ev.Type);
    }

    private async Task<(List<(Guid, NotificationItem)> Pushed, bool Emails)> DispatchAsync(NotificationEvent ev, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        if (!NotificationCatalog.TryGet(ev.Type, out var type))
        {
            logger.LogWarning("Notification event {EventId} has unknown type {Type}; skipped", ev.Id, ev.Type);
            ev.MarkProcessed(0, now);
            return ([], false);
        }

        var payload = JsonSerializer.Deserialize<NotificationPayload>(ev.Payload, NotificationPayload.Json)
            ?? throw new InvalidOperationException("Empty notification payload.");

        var ids = await recipients.ResolveAsync(payload.Recipients, ev.ActorUserId, ct);
        if (!type.NotifyActor && ev.ActorUserId is { } actor)
            ids.Remove(actor);
        if (ids.Count > MaxRecipients)
        {
            logger.LogError("Notification event {EventId} ({Type}) has {Count} recipients; only the first {Max} are notified", ev.Id, ev.Type, ids.Count, MaxRecipients);
            ids = [.. ids.Take(MaxRecipients)];
        }

        var idList = ids.ToList();
        var users = await db.Users.AsNoTracking()
            .Where(u => idList.Contains(u.Id) && u.IsActive)
            .Select(u => new Recipient(u.Id, u.Email, u.PreferredLanguage, u.FirstNameEn + " " + u.LastNameEn, u.FirstNameAr + " " + u.LastNameAr))
            .ToListAsync(ct);
        IReadOnlySet<Guid>? allowed = null;
        // People who may no longer see the subject (e.g. removed from a restricted work item) get nothing (feature 05 C2).
        if (payload.Subject is { } subject && users.Count > 0
            && subjectAccess.FirstOrDefault(a => a.Kind == subject.Kind) is { } guard)
        {
            allowed = await guard.WhoCanSeeAsync(subject.Id, [.. users.Select(u => u.Id)], ct);
            // "Your access ended" is for the people who just lost it: they get the reference, without a link.
            if (!NotificationTypes.AccessEnded.Contains(ev.Type))
                users = [.. users.Where(u => allowed.Contains(u.Id))];
        }
        if (users.Count == 0)
        {
            ev.MarkProcessed(0, now);
            return ([], false);
        }

        var userIds = users.Select(u => u.Id).ToList();
        var organisation = await settingsCache.GetAsync(db, ct);
        var choices = await db.UserNotificationPreferences.AsNoTracking()
            .Where(p => p.Type == type.Key && userIds.Contains(p.UserId))
            .ToListAsync(ct);
        var paused = await db.UserNotificationSettings.AsNoTracking()
            .Where(s => s.PauseAllEmail && userIds.Contains(s.UserId))
            .Select(s => s.UserId).ToListAsync(ct);

        ActorInfo? actorInfo = null;
        if (ev.ActorUserId is { } actorId)
            actorInfo = await db.Users.AsNoTracking().Where(u => u.Id == actorId)
                .Select(u => new ActorInfo(u.Id, u.FirstNameEn + " " + u.LastNameEn, u.FirstNameAr + " " + u.LastNameAr, u.Gender,
                    db.UserPhotos.Where(p => p.UserId == u.Id).Select(p => p.Version).FirstOrDefault()))
                .FirstOrDefaultAsync(ct);

        var pushed = new List<(Guid, NotificationItem)>();
        var emails = false;
        var delivered = 0;
        foreach (var user in users)
        {
            var opens = allowed?.Contains(user.Id) != false;
            var c = new TemplateContext(type, user.Language == Languages.Arabic, payload.Parameters,
                actorInfo?.NameEn, actorInfo?.NameAr, opens ? payload.Subject?.Link : null, payload.Subject?.Reference, ev.CreatedAtUtc, frontend.Value.Origin);
            RenderedNotification? rendered = null;
            var got = false;

            foreach (var channel in NotificationChannels.Each)
            {
                var code = NotificationChannels.ToCode(channel);
                bool? choice = choices.FirstOrDefault(p => p.UserId == user.Id && p.Channel == code)?.IsEnabled;
                OrganisationSetting? org = organisation.TryGetValue((type.Key, code), out var o) ? o : null;
                var decision = PreferenceResolver.Resolve(type, channel, org, choice, paused.Contains(user.Id));
                if (!decision.Enabled)
                    continue;
                if (channel == NotificationChannel.Email && string.IsNullOrWhiteSpace(user.Email))
                    continue;

                var key = ev.DedupeKey is { } baseKey ? $"{baseKey}:{user.Id:N}:{code}" : null;
                if (key is not null && await IsDuplicateAsync(channel, key, type, now, ct))
                    continue;

                rendered ??= NotificationTemplates.Render(c);
                if (channel == NotificationChannel.InApp)
                {
                    var n = Notification.Create(user.Id, ev.Id, type, rendered.Title, rendered.Body, rendered.Link,
                        payload.Subject?.Kind, payload.Subject?.Id, ev.ActorUserId, key, now);
                    db.Notifications.Add(n);
                    pushed.Add((user.Id, ToItem(n, actorInfo)));
                }
                else
                {
                    db.EmailDeliveries.Add(EmailDelivery.Create(user.Id, ev.Id, type.Key, user.Email!, user.Language,
                        rendered.EmailSubject, rendered.EmailHtml, key, now));
                    emails = true;
                }
                got = true;
            }
            if (got)
                delivered++;
        }

        ev.MarkProcessed(delivered, now);
        return (pushed, emails);
    }

    /// <summary>Same key already delivered: ever (no throttle) or within the type's throttle window (N10).</summary>
    private Task<bool> IsDuplicateAsync(NotificationChannel channel, string key, NotificationTypeDefinition type, DateTime now, CancellationToken ct)
    {
        var since = type.Throttle is { } window ? now - window : DateTime.MinValue;
        return channel == NotificationChannel.InApp
            ? db.Notifications.AnyAsync(n => n.DedupeKey == key && n.CreatedAtUtc > since, ct)
            : db.EmailDeliveries.AnyAsync(d => d.DedupeKey == key && d.CreatedAtUtc > since, ct);
    }

    internal sealed record ActorInfo(Guid Id, string NameEn, string NameAr, Gender? Gender, string? PhotoVersion);

    internal static NotificationItem ToItem(Notification n, ActorInfo? actor) => new(
        n.Id, n.Type, n.Category, n.Title, n.Body, n.Link, n.IsHighPriority, n.IsRead, n.CreatedAtUtc, n.ReadAtUtc,
        actor is null ? null : new UserReference(actor.Id, actor.NameEn, actor.NameAr, Genders.ToApi(actor.Gender), actor.PhotoVersion));
}

/// <summary>Runs the dispatcher when signalled after a commit, and every poll interval as a backup (A2).</summary>
internal sealed class NotificationDispatcher(
    IServiceScopeFactory scopes,
    OutboxSignal signal,
    IOptions<NotificationOptions> options,
    ILogger<NotificationDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var poll = TimeSpan.FromMilliseconds(Math.Max(50, options.Value.DispatcherPollMs));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                int handled;
                do
                {
                    await using var scope = scopes.CreateAsyncScope();
                    handled = await scope.ServiceProvider.GetRequiredService<NotificationDispatchProcessor>().RunOnceAsync(stoppingToken);
                }
                while (handled > 0 && !stoppingToken.IsCancellationRequested);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Notification dispatcher round failed; retrying after the poll interval");
            }

            try
            {
                await signal.WaitDispatcherAsync(poll, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
