using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Interfaces;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

/// <summary>
/// The single funnel for audit rows (03-design §7.3). Reads the cached settings: a disabled, non-security event
/// writes nothing; otherwise the row is written with its module from <see cref="AuditEventCatalog"/>, and an alert
/// is queued when the event has recipients. Never receives tokens or passwords.
/// </summary>
internal sealed class AuditService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IClientContext client,
    AuditSettingsCache settings,
    AuditAlertQueue alerts) : IAuditService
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
            return;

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
        await db.SaveChangesAsync(ct);

        var recipients = AlertRecipients.For(definition, snapshot);
        if (recipients.Any)
            alerts.Enqueue(new AuditAlertRequest(entry.Id, action, entityId, actorId, recipients));
    }
}
