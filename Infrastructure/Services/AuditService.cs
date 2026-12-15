using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Abstractions.Notifications;
using Application.Interfaces;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

/// <summary>
/// The single funnel for audit rows (03-design §7.3). Reads the cached settings: a disabled, non-security event
/// writes nothing; otherwise the row is written with its module from <see cref="AuditEventCatalog"/>, and an
/// <c>audit.alert</c> notification is added to the same save when the event has recipients (feature 04). Never receives tokens or passwords.
/// </summary>
internal sealed class AuditService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IClientContext client,
    AuditSettingsCache settings,
    INotificationPublisher notifications) : IAuditService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task LogAsync(
        AuditAction action,
        AuditOutcome outcome,
        string entityName,
        string? entityId,
        string? description = null,
        object? oldValues = null,
        object? newValues = null,
        string? failureReason = null,
        Guid? actorUserId = null,
        CancellationToken ct = default)
    {
        var definition = AuditEventCatalog.Get(action);
        var snapshot = (await settings.GetAsync(db, ct)).GetValueOrDefault(action.ToString());
        if (!definition.IsSecurity && snapshot is { IsEnabled: false })
        {
            // No audit row, but a notification the caller added to this unit of work must still be committed.
            if (db.ChangeTracker.HasChanges())
                await db.SaveChangesAsync(ct);
            return;
        }

        var actorId = actorUserId ?? (currentUser.IsAuthenticated ? currentUser.UserId : null);
        string? actorName = null, actorEmail = null;
        if (actorId is { } id)
        {
            var actor = await db.Users.AsNoTracking()
                .Where(u => u.Id == id)
                .Select(u => new { u.UserName, u.Email })
                .FirstOrDefaultAsync(ct);
            actorName = actor?.UserName;
            actorEmail = actor?.Email;
        }

        var entry = AuditLog.Create(
            action, outcome, entityName, entityId, definition.Module, description,
            actorId, actorName, actorEmail,
            client.IpAddress, client.UserAgent, client.RequestPath, client.RequestMethod,
            oldValues is null ? null : JsonSerializer.Serialize(oldValues, Json),
            newValues is null ? null : JsonSerializer.Serialize(newValues, Json),
            failureReason);
        db.AuditLogs.Add(entry);

        var recipients = AlertRecipients.For(definition, snapshot);
        if (recipients.Any)
        {
            var roleIds = recipients.RoleIds.ToList();
            if (recipients.DefaultAdministrators)
                roleIds.AddRange(await db.Roles.AsNoTracking().Where(r => r.Name == DefaultRoles.Admin).Select(r => r.Id).ToListAsync(ct));
            var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["eventEn"] = definition.NameEn,
                ["eventAr"] = definition.NameAr,
                ["outcome"] = outcome.ToString(),
                ["record"] = entityId is null ? entityName : $"{entityName} {entityId}",
            };
            if (actorEmail is not null)
                parameters["actorEmail"] = actorEmail;
            notifications.Publish(new NotificationRequest(
                NotificationTypes.AuditAlert,
                new RecipientSpec([.. recipients.UserIds], [.. roleIds.Distinct()], null, recipients.ActorSupervisors),
                actorId,
                new NotificationSubject("audit_entry", entry.Id.ToString(), null, $"/admin/audit/{entry.Id}"),
                parameters,
                $"audit:{action}:{entityName}:{entityId}"));
        }

        await db.SaveChangesAsync(ct);
    }
}
