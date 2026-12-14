namespace Domain.Entities;

/// <summary>Per-event audit setting; a row exists only once an administrator changes the catalog default.</summary>
public sealed class AuditEventSetting
{
    public string Action { get; private set; } = string.Empty;
    public bool IsEnabled { get; private set; } = true;
    /// <summary>Also alert the supervisors of the person who did it (03-design §7.7 S5).</summary>
    public bool NotifyActorSupervisors { get; private set; }
    /// <summary>True once recipients were edited; then the "critical → administrators" default no longer applies.</summary>
    public bool AlertsCustomized { get; private set; }
    public Guid UpdatedById { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private AuditEventSetting() { }

    public static AuditEventSetting Create(string action, Guid updatedById) =>
        new() { Action = action, IsEnabled = true, UpdatedById = updatedById, UpdatedAtUtc = DateTime.UtcNow };

    public void SetEnabled(bool enabled, Guid by) { IsEnabled = enabled; Stamp(by); }

    public void SetAlerts(bool notifyActorSupervisors, Guid by)
    {
        NotifyActorSupervisors = notifyActorSupervisors;
        AlertsCustomized = true;
        Stamp(by);
    }

    private void Stamp(Guid by) { UpdatedById = by; UpdatedAtUtc = DateTime.UtcNow; }
}

/// <summary>Alert recipient of one event: a role (its active members) or one user.</summary>
public sealed class AuditEventRecipient
{
    public Guid Id { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public Guid? RoleId { get; private set; }
    public Guid? UserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private AuditEventRecipient() { }

    public static AuditEventRecipient ForRole(string action, Guid roleId) =>
        new() { Id = Guid.CreateVersion7(), Action = action, RoleId = roleId, CreatedAtUtc = DateTime.UtcNow };

    public static AuditEventRecipient ForUser(string action, Guid userId) =>
        new() { Id = Guid.CreateVersion7(), Action = action, UserId = userId, CreatedAtUtc = DateTime.UtcNow };
}

/// <summary>Retention of one module's audit rows; null days = keep forever. No row = catalog default.</summary>
public sealed class AuditRetention
{
    public string Module { get; private set; } = string.Empty;
    public int? RetentionDays { get; private set; }
    public Guid UpdatedById { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private AuditRetention() { }

    public static AuditRetention Create(string module, int? days, Guid by) =>
        new() { Module = module, RetentionDays = days, UpdatedById = by, UpdatedAtUtc = DateTime.UtcNow };

    public void Set(int? days, Guid by) { RetentionDays = days; UpdatedById = by; UpdatedAtUtc = DateTime.UtcNow; }
}

/// <summary>An audit supervisor sees the activity of an employee (03-design §7.7, Q13).</summary>
public sealed class AuditSupervision
{
    public Guid SupervisorUserId { get; private set; }
    public Guid EmployeeUserId { get; private set; }
    public Guid CreatedById { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private AuditSupervision() { }

    public static AuditSupervision Create(Guid supervisorUserId, Guid employeeUserId, Guid createdById) => new()
    {
        SupervisorUserId = supervisorUserId,
        EmployeeUserId = employeeUserId,
        CreatedById = createdById,
        CreatedAtUtc = DateTime.UtcNow,
    };
}

/// <summary>Delivery record of one alert email (retries and throttling).</summary>
public sealed class AuditAlert
{
    public const string Queued = "queued";
    public const string Sent = "sent";
    public const string Failed = "failed";

    public Guid Id { get; private set; }
    public Guid AuditLogId { get; private set; }
    public Guid RecipientUserId { get; private set; }
    public string Status { get; private set; } = Queued;
    public short Attempts { get; private set; }
    public string? LastError { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? SentAtUtc { get; private set; }

    private AuditAlert() { }

    public static AuditAlert Create(Guid auditLogId, Guid recipientUserId) => new()
    {
        Id = Guid.CreateVersion7(),
        AuditLogId = auditLogId,
        RecipientUserId = recipientUserId,
        CreatedAtUtc = DateTime.UtcNow,
    };

    public void MarkSent() { Status = Sent; Attempts++; SentAtUtc = DateTime.UtcNow; LastError = null; }

    public void MarkFailed(string error, bool final)
    {
        Attempts++;
        LastError = error.Length > 500 ? error[..500] : error;
        if (final)
            Status = Failed;
    }
}
