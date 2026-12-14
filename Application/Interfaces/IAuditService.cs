using Domain.Enums;

namespace Application.Interfaces;

public interface IAuditService
{
    /// <summary>Adds an audit row to the current unit of work and saves it.</summary>
    Task LogAsync(
        AuditAction action,
        AuditOutcome outcome,
        string entityName,
        string? entityId,
        string? description = null,
        object? oldValues = null,
        object? newValues = null,
        string? failureReason = null,
        Guid? actorUserId = null,
        CancellationToken ct = default);
}
