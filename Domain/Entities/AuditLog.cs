namespace Domain.Entities;

/// <summary>Append-only security audit entry (same shape as the reference).</summary>
public sealed class AuditLog : Entity
{
    public Guid? UserId { get; private set; }
    public string? UserName { get; private set; }
    public string? UserEmail { get; private set; }
    public string? IpAddress { get; private set; }
    public string? UserAgent { get; private set; }
    public AuditAction Action { get; private set; }
    public string EntityName { get; private set; } = string.Empty;
    public string? EntityId { get; private set; }
    public string? Module { get; private set; }
    public string? Description { get; private set; }
    public string? OldValues { get; private set; }
    public string? NewValues { get; private set; }
    public string? ChangedColumns { get; private set; }
    public AuditOutcome Outcome { get; private set; }
    public string? FailureReason { get; private set; }
    public string? RequestPath { get; private set; }
    public string? RequestMethod { get; private set; }
    public long? DurationMs { get; private set; }
    public DateTime TimestampUtc { get; private set; }

    private AuditLog() { }

    public static AuditLog Create(
        AuditAction action,
        AuditOutcome outcome,
        string entityName,
        string? entityId,
        string module,
        string? description,
        Guid? userId,
        string? userName,
        string? userEmail,
        string? ipAddress,
        string? userAgent,
        string? requestPath,
        string? requestMethod,
        string? oldValuesJson = null,
        string? newValuesJson = null,
        string? failureReason = null) =>
        new()
        {
            Action = action,
            Outcome = outcome,
            EntityName = entityName,
            EntityId = entityId,
            Module = module,
            Description = AuditActions.Critical.Contains(action) ? $"[Critical] {description}" : description,
            UserId = userId,
            UserName = userName,
            UserEmail = userEmail,
            IpAddress = ipAddress,
            UserAgent = userAgent is { Length: > 500 } ? userAgent[..500] : userAgent,
            RequestPath = requestPath,
            RequestMethod = requestMethod,
            OldValues = oldValuesJson,
            NewValues = newValuesJson,
            FailureReason = failureReason,
            TimestampUtc = DateTime.UtcNow,
        };
}
