using Infrastructure.Persistence;

namespace Infrastructure.Services;

/// <summary>Effective settings of one event (database row merged with the catalog default).</summary>
internal sealed record AuditEventSnapshot(
    bool IsEnabled, bool NotifyActorSupervisors, bool AlertsCustomized, IReadOnlyList<Guid> RoleIds, IReadOnlyList<Guid> UserIds);

/// <summary>
/// In-process cache of the audit settings (03-design §7.3): dropped on any change in this process and
/// reloaded at most every 60 seconds, so a change made by another instance applies within a minute.
/// </summary>
internal sealed class AuditSettingsCache(TimeProvider time)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);
    private sealed record Holder(IReadOnlyDictionary<string, AuditEventSnapshot> Events, DateTimeOffset ExpiresAt);
    private volatile Holder? _holder;

    public async Task<IReadOnlyDictionary<string, AuditEventSnapshot>> GetAsync(ApplicationDbContext db, CancellationToken ct)
    {
        var holder = _holder;
        if (holder is not null && holder.ExpiresAt > time.GetUtcNow())
            return holder.Events;

        var settings = await db.AuditEventSettings.AsNoTracking().ToListAsync(ct);
        var recipients = await db.AuditEventRecipients.AsNoTracking().ToListAsync(ct);
        var events = settings.ToDictionary(s => s.Action, s => new AuditEventSnapshot(
            s.IsEnabled, s.NotifyActorSupervisors, s.AlertsCustomized,
            [.. recipients.Where(r => r.Action == s.Action && r.RoleId != null).Select(r => r.RoleId!.Value)],
            [.. recipients.Where(r => r.Action == s.Action && r.UserId != null).Select(r => r.UserId!.Value)]), StringComparer.Ordinal);
        _holder = new Holder(events, time.GetUtcNow() + Lifetime);
        return events;
    }

    public void Invalidate() => _holder = null;
}

/// <summary>Who gets an alert for an event: configured recipients, or administrators for critical events by default.</summary>
internal sealed record AlertRecipients(IReadOnlyList<Guid> RoleIds, IReadOnlyList<Guid> UserIds, bool ActorSupervisors, bool DefaultAdministrators)
{
    public bool Any => RoleIds.Count > 0 || UserIds.Count > 0 || ActorSupervisors || DefaultAdministrators;

    public static AlertRecipients For(AuditEventDefinition definition, AuditEventSnapshot? snapshot) =>
        snapshot is { AlertsCustomized: true }
            ? new(snapshot.RoleIds, snapshot.UserIds, snapshot.NotifyActorSupervisors, false)
            : new([], [], false, definition.IsCritical);
}
