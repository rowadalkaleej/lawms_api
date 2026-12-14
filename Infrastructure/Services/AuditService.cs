using System.Text.Json;
using Application.Abstractions.Authentication;
using Application.Interfaces;
using Infrastructure.Persistence;

namespace Infrastructure.Services;

/// <summary>Writes security events to <c>audit_logs</c> (03-design §6). Never receives tokens or passwords.</summary>
internal sealed class AuditService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    IClientContext client) : IAuditService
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

        db.AuditLogs.Add(AuditLog.Create(
            action, outcome, entityName, entityId, AuditModules.Identity, description,
            actorId, actorName, actorEmail,
            client.IpAddress, client.UserAgent, client.RequestPath, client.RequestMethod,
            oldValues is null ? null : JsonSerializer.Serialize(oldValues, Json),
            newValues is null ? null : JsonSerializer.Serialize(newValues, Json),
            failureReason));

        await db.SaveChangesAsync(ct);
    }
}
