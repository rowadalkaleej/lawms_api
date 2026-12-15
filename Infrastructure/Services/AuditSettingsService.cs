using Application.Abstractions.Notifications;
using Application.Abstractions.Authentication;
using Application.Abstractions.Email;
using Application.DTOs.Admin;
using Application.DTOs.Auths;
using Application.DTOs.Employees;
using Application.Interfaces;
using Domain.Errors;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

/// <summary>
/// Audit configuration (03-design §7.2, §7.7): events on / off (security events locked), alert recipients,
/// retention per module (minimums in code) and audit supervisors. Every change writes AuditSettingsChanged or
/// AuditSupervisionChanged (security, always on) and drops the settings cache.
/// </summary>
internal sealed class AuditSettingsService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IAuditService audit,
    AuditSettingsCache cache,
    INotificationPublisher notifications,
    IEmailSender email,
    ILogger<AuditSettingsService> logger) : IAuditSettingsService
{
    public const int MaxRecipients = 20;
    public const int MaxEmployeesPerSupervisor = 200;
    private const int MaxRetentionDays = 36500;
    private const string Entity = "AuditSettings";

    public async Task<AuditSettingsDto> GetAsync(CancellationToken ct = default)
    {
        var settings = await db.AuditEventSettings.AsNoTracking().ToDictionaryAsync(s => s.Action, StringComparer.Ordinal, ct);
        var recipients = await db.AuditEventRecipients.AsNoTracking().ToListAsync(ct);
        var roles = await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => new RoleSummary(r.Id, r.Name!, r.NameEn, r.NameAr), ct);
        var userIds = recipients.Where(r => r.UserId != null).Select(r => r.UserId!.Value).Distinct().ToList();
        var users = await UserRefsAsync(userIds, ct);
        var adminRole = roles.Values.FirstOrDefault(r => r.Name == DefaultRoles.Admin);

        var events = AuditEventCatalog.All.Select(d =>
        {
            var key = d.Action.ToString();
            var s = settings.GetValueOrDefault(key);
            AuditRecipients to;
            if (s is { AlertsCustomized: true })
            {
                var mine = recipients.Where(r => r.Action == key).ToList();
                to = new AuditRecipients(
                    [.. mine.Where(r => r.RoleId != null && roles.ContainsKey(r.RoleId.Value)).Select(r => roles[r.RoleId!.Value])],
                    [.. mine.Where(r => r.UserId != null && users.ContainsKey(r.UserId.Value)).Select(r => users[r.UserId!.Value])],
                    s.NotifyActorSupervisors);
            }
            else
            {
                to = new AuditRecipients(d.IsCritical && adminRole is not null ? [adminRole] : [], [], false);
            }
            return new AuditEventSettingDto(key, d.Module, d.NameEn, d.NameAr, d.IsSecurity, d.IsCritical,
                d.IsSecurity || s is null || s.IsEnabled, to, s is not { AlertsCustomized: true });
        }).ToList();

        var retention = await db.AuditRetention.AsNoTracking().ToDictionaryAsync(r => r.Module, StringComparer.Ordinal, ct);
        var modules = AuditModules.All.Select(m => new AuditRetentionDto(m, AuditModules.LabelEn(m), AuditModules.LabelAr(m),
            retention.TryGetValue(m, out var r) ? r.RetentionDays : AuditEventCatalog.DefaultRetentionDays,
            AuditEventCatalog.MinimumRetentionFor(m))).ToList();

        return new AuditSettingsDto(events, modules, await GetSupervisionsAsync(ct));
    }

    public async Task<Result> SetEnabledAsync(string action, bool isEnabled, CancellationToken ct = default)
    {
        if (!AuditEventCatalog.TryParse(action, out var d))
            return AuditErrors.UnknownEvent;
        if (d.IsSecurity && !isEnabled)
            return AuditErrors.EventLocked;

        var s = await db.AuditEventSettings.FirstOrDefaultAsync(x => x.Action == action, ct);
        var old = s?.IsEnabled ?? true;
        if (old == isEnabled)
            return Result.Success();
        if (s is null)
            db.AuditEventSettings.Add(s = AuditEventSetting.Create(action, currentUser.UserId));
        s.SetEnabled(isEnabled, currentUser.UserId);
        await db.SaveChangesAsync(ct);
        cache.Invalidate();

        await audit.LogAsync(AuditAction.AuditSettingsChanged, AuditOutcome.Success, Entity, action,
            $"Audit of {action} turned {(isEnabled ? "on" : "off")}.", new { Event = action, IsEnabled = old }, new { Event = action, IsEnabled = isEnabled }, ct: ct);
        return Result.Success();
    }

    public async Task<Result> SetRecipientsAsync(string action, SetEventRecipientsRequest request, CancellationToken ct = default)
    {
        if (!AuditEventCatalog.TryParse(action, out _))
            return AuditErrors.UnknownEvent;
        var roleIds = request.RoleIds?.Distinct().ToList() ?? [];
        var userIds = request.UserIds?.Distinct().ToList() ?? [];
        if (roleIds.Count + userIds.Count > MaxRecipients)
            return AuditErrors.TooManyRecipients;
        if (await db.Roles.CountAsync(r => roleIds.Contains(r.Id), ct) != roleIds.Count
            || await db.Users.CountAsync(u => userIds.Contains(u.Id) && u.IsActive, ct) != userIds.Count)
            return AuditErrors.RecipientInvalid;

        var s = await db.AuditEventSettings.FirstOrDefaultAsync(x => x.Action == action, ct);
        var current = await db.AuditEventRecipients.Where(r => r.Action == action).ToListAsync(ct);
        var old = new
        {
            Event = action, Customized = s?.AlertsCustomized ?? false, ActorSupervisors = s?.NotifyActorSupervisors ?? false,
            Roles = current.Where(r => r.RoleId != null).Select(r => r.RoleId), Users = current.Where(r => r.UserId != null).Select(r => r.UserId),
        };

        if (s is null)
            db.AuditEventSettings.Add(s = AuditEventSetting.Create(action, currentUser.UserId));
        s.SetAlerts(request.ActorSupervisors, currentUser.UserId);
        db.AuditEventRecipients.RemoveRange(current);
        foreach (var id in roleIds)
            db.AuditEventRecipients.Add(AuditEventRecipient.ForRole(action, id));
        foreach (var id in userIds)
            db.AuditEventRecipients.Add(AuditEventRecipient.ForUser(action, id));
        await db.SaveChangesAsync(ct);
        cache.Invalidate();

        await audit.LogAsync(AuditAction.AuditSettingsChanged, AuditOutcome.Success, Entity, action,
            $"Alert recipients of {action} changed.", old,
            new { Event = action, Customized = true, request.ActorSupervisors, Roles = roleIds, Users = userIds }, ct: ct);
        return Result.Success();
    }

    public async Task<Result> SetRetentionAsync(string module, int? retentionDays, CancellationToken ct = default)
    {
        if (!AuditModules.All.Contains(module))
            return AuditErrors.UnknownModule;
        var minimum = AuditEventCatalog.MinimumRetentionFor(module);
        if (retentionDays is { } days && (days < minimum || days > MaxRetentionDays))
            return AuditErrors.RetentionTooShort(minimum);

        var row = await db.AuditRetention.FirstOrDefaultAsync(r => r.Module == module, ct);
        var old = row is null ? AuditEventCatalog.DefaultRetentionDays : row.RetentionDays;
        if (row is not null && row.RetentionDays == retentionDays)
            return Result.Success();
        if (row is null)
            db.AuditRetention.Add(AuditRetention.Create(module, retentionDays, currentUser.UserId));
        else
            row.Set(retentionDays, currentUser.UserId);
        await db.SaveChangesAsync(ct);

        await audit.LogAsync(AuditAction.AuditSettingsChanged, AuditOutcome.Success, Entity, module,
            $"Audit retention of {module} changed.", new { Module = module, RetentionDays = old }, new { Module = module, RetentionDays = retentionDays }, ct: ct);
        return Result.Success();
    }

    public async Task<IReadOnlyList<AuditSupervisionDto>> GetSupervisionsAsync(CancellationToken ct = default)
    {
        var rows = await db.AuditSupervisions.AsNoTracking().ToListAsync(ct);
        var users = await UserRefsAsync([.. rows.Select(r => r.SupervisorUserId).Concat(rows.Select(r => r.EmployeeUserId)).Distinct()], ct);
        return [.. rows.GroupBy(r => r.SupervisorUserId)
            .Where(g => users.ContainsKey(g.Key))
            .Select(g => new AuditSupervisionDto(users[g.Key],
                [.. g.Where(r => users.ContainsKey(r.EmployeeUserId)).Select(r => users[r.EmployeeUserId]).OrderBy(u => u.FullNameEn)]))
            .OrderBy(s => s.Supervisor.FullNameEn)];
    }

    public async Task<Result> SetSupervisionAsync(Guid supervisorId, IReadOnlyList<Guid> employeeIds, CancellationToken ct = default)
    {
        var wanted = employeeIds.Distinct().ToList();
        var current = await db.AuditSupervisions.Where(s => s.SupervisorUserId == supervisorId).ToListAsync(ct);
        // S2: no self-supervision, active people only, at most 200 employees per supervisor.
        if (wanted.Contains(supervisorId) || wanted.Count > MaxEmployeesPerSupervisor)
            return AuditErrors.SupervisionInvalid;
        if (!await db.Users.AnyAsync(u => u.Id == supervisorId && (u.IsActive || wanted.Count == 0), ct))
            return AuditErrors.SupervisionInvalid;
        var before = current.Select(s => s.EmployeeUserId).ToHashSet();
        var added = wanted.Where(id => !before.Contains(id)).ToList();   // people kept may since have been deactivated
        if (await db.Users.CountAsync(u => added.Contains(u.Id) && u.IsActive, ct) != added.Count)
            return AuditErrors.SupervisionInvalid;

        if (before.SetEquals(wanted))
            return Result.Success();
        db.AuditSupervisions.RemoveRange(current.Where(s => !wanted.Contains(s.EmployeeUserId)));
        foreach (var id in added)
            db.AuditSupervisions.Add(AuditSupervision.Create(supervisorId, id, currentUser.UserId));
        if (added.Count > 0)
            notifications.Publish(new NotificationRequest(NotificationTypes.SupervisionAssigned, RecipientSpec.User(supervisorId),
                currentUser.UserId, new NotificationSubject("user", supervisorId.ToString()),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["count"] = added.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                }));
        await db.SaveChangesAsync(ct);

        await audit.LogAsync(AuditAction.AuditSupervisionChanged, AuditOutcome.Success, "User", supervisorId.ToString(),
            "Audit supervision changed.", new { Employees = before }, new { Employees = wanted }, ct: ct);
        return Result.Success();
    }

    public async Task<Result> SendTestAlertAsync(CancellationToken ct = default)
    {
        var me = await db.Users.AsNoTracking().Where(u => u.Id == currentUser.UserId)
            .Select(u => new { u.Email, u.PreferredLanguage }).FirstOrDefaultAsync(ct);
        if (me?.Email is null)
            return UserErrors.NotFound;
        var ar = me.PreferredLanguage == Languages.Arabic;
        var message = ar
            ? new EmailMessage(me.Email, "[Rowad Legal] تنبيه تجريبي", "<p dir=\"rtl\">هذا تنبيه تدقيق تجريبي. إذا وصلك فالتنبيهات تعمل.</p>")
            : new EmailMessage(me.Email, "[Rowad Legal] Test alert", "<p>This is a test audit alert. If you received it, alerts work.</p>");
        try
        {
            await email.SendAsync(message, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Test audit alert could not be sent");
            return Error.Unexpected("The test email could not be sent.");
        }
        return Result.Success();
    }

    private async Task<Dictionary<Guid, UserReference>> UserRefsAsync(List<Guid> ids, CancellationToken ct)
    {
        var rows = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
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

/// <summary>
/// Daily retention purge (03-design §7.6): per module, rows older than its retention are deleted in batches of
/// 5,000. Minimums are enforced here too, so a database edit cannot purge younger rows. Writes one AuditPurged row.
/// </summary>
internal sealed class AuditPurger(ApplicationDbContext db, IAuditService audit, TimeProvider time, ILogger<AuditPurger> logger)
{
    private const int BatchSize = 5000;

    public async Task<IReadOnlyDictionary<string, int>> PurgeAsync(CancellationToken ct = default)
    {
        var settings = await db.AuditRetention.AsNoTracking().ToDictionaryAsync(r => r.Module, r => r.RetentionDays, StringComparer.Ordinal, ct);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var module in AuditModules.All)
        {
            var days = settings.TryGetValue(module, out var d) ? d : AuditEventCatalog.DefaultRetentionDays;
            if (days is null)
                continue;   // keep forever
            var cutoff = time.GetUtcNow().UtcDateTime.AddDays(-Math.Max(days.Value, AuditEventCatalog.MinimumRetentionFor(module)));
            var total = 0;
            while (true)
            {
                var batch = db.AuditLogs.Where(a => a.Module == module && a.TimestampUtc < cutoff).OrderBy(a => a.TimestampUtc).Select(a => a.Id).Take(BatchSize);
                var deleted = await db.AuditLogs.Where(a => batch.Contains(a.Id)).ExecuteDeleteAsync(ct);
                total += deleted;
                if (deleted < BatchSize)
                    break;
            }
            if (total > 0)
                counts[module] = total;
        }

        if (counts.Count > 0)
        {
            logger.LogInformation("Audit purge removed {Counts}", string.Join(", ", counts.Select(kv => $"{kv.Key}={kv.Value}")));
            await audit.LogAsync(AuditAction.AuditPurged, AuditOutcome.Success, "AuditLog", null,
                $"Old audit entries removed: {counts.Values.Sum()}.", newValues: counts, ct: ct);
        }
        return counts;
    }
}
