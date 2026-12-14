using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Threading.Channels;
using Application.Abstractions.Email;
using Infrastructure.Email;
using Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;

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

internal sealed record AuditAlertRequest(Guid AuditLogId, AuditAction Action, string? EntityId, Guid? ActorId, AlertRecipients Recipients);

/// <summary>Unbounded in-memory queue between <see cref="AuditService"/> and <see cref="AuditAlertSender"/>.</summary>
internal sealed class AuditAlertQueue(IConfiguration configuration)
{
    private readonly Channel<AuditAlertRequest> _channel = Channel.CreateUnbounded<AuditAlertRequest>(new() { SingleReader = true });
    private readonly bool _enabled = configuration.GetValue("Audit:AlertsEnabled", true);

    /// <summary>No-op when <c>Audit:AlertsEnabled</c> is false (no sender runs then).</summary>
    public void Enqueue(AuditAlertRequest request)
    {
        if (_enabled)
            _channel.Writer.TryWrite(request);
    }

    public IAsyncEnumerable<AuditAlertRequest> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

/// <summary>
/// Sends alert emails (03-design §7.4): no old / new values in the mail, a link to the entry, the same event for
/// the same record to the same person at most once per 10 minutes, 3 tries with back-off, then a log warning.
/// </summary>
internal sealed class AuditAlertSender(
    AuditAlertQueue queue,
    IServiceScopeFactory scopes,
    IEmailSender email,
    IOptions<FrontendOptions> frontend,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<AuditAlertSender> logger) : BackgroundService
{
    private static readonly TimeSpan Throttle = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastSent = new(StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var request in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await HandleAsync(request, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Audit alert for entry {AuditLogId} could not be processed", request.AuditLogId);
            }
        }
    }

    private async Task HandleAsync(AuditAlertRequest request, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var recipients = await ResolveAsync(db, request, ct);
        if (recipients.Count == 0)
            return;

        var entry = await db.AuditLogs.AsNoTracking().FirstOrDefaultAsync(a => a.Id == request.AuditLogId, ct);
        if (entry is null)
            return;

        var now = time.GetUtcNow();
        foreach (var r in recipients)
        {
            var key = $"{request.Action}|{entry.EntityName}|{request.EntityId}|{r.Id}";
            if (_lastSent.TryGetValue(key, out var last) && now - last < Throttle)
                continue;
            _lastSent[key] = now;

            var alert = AuditAlert.Create(entry.Id, r.Id);
            db.AuditAlerts.Add(alert);
            await db.SaveChangesAsync(ct);
            await SendWithRetriesAsync(db, alert, Compose(entry, r), ct);
        }

        foreach (var stale in _lastSent.Where(kv => now - kv.Value > Throttle).Select(kv => kv.Key).ToList())
            _lastSent.TryRemove(stale, out _);
    }

    private async Task SendWithRetriesAsync(ApplicationDbContext db, AuditAlert alert, EmailMessage message, CancellationToken ct)
    {
        var delay = TimeSpan.FromMilliseconds(configuration.GetValue("Audit:AlertRetryDelayMs", 2000));
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                await email.SendAsync(message, ct);
                alert.MarkSent();
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                alert.MarkFailed(ex.Message, final: attempt == 3);
                await db.SaveChangesAsync(ct);
                if (attempt == 3)
                {
                    // A log line, not an audit row, so a broken mail server cannot cause an alert loop.
                    logger.LogWarning(ex, "Audit alert {AlertId} failed after 3 attempts", alert.Id);
                    return;
                }
                await Task.Delay(delay * attempt, time, ct);
            }
        }
    }

    private sealed record Recipient(Guid Id, string Email, string Language);

    private static async Task<List<Recipient>> ResolveAsync(ApplicationDbContext db, AuditAlertRequest request, CancellationToken ct)
    {
        var r = request.Recipients;
        var roleIds = r.RoleIds.ToList();
        if (r.DefaultAdministrators)
            roleIds.AddRange(await db.Roles.Where(x => x.Name == DefaultRoles.Admin).Select(x => x.Id).ToListAsync(ct));
        var userIds = r.UserIds.ToList();
        if (r.ActorSupervisors && request.ActorId is { } actor)
            userIds.AddRange(await db.AuditSupervisions.Where(s => s.EmployeeUserId == actor).Select(s => s.SupervisorUserId).ToListAsync(ct));

        return await db.Users.AsNoTracking()
            .Where(u => u.IsActive && u.Email != null
                && (userIds.Contains(u.Id) || db.UserRoles.Any(ur => ur.UserId == u.Id && roleIds.Contains(ur.RoleId))))
            .Select(u => new Recipient(u.Id, u.Email!, u.PreferredLanguage))
            .ToListAsync(ct);
    }

    private EmailMessage Compose(AuditLog entry, Recipient to)
    {
        var d = AuditEventCatalog.Get(entry.Action);
        var ar = to.Language == Languages.Arabic;
        var label = ar ? d.NameAr : d.NameEn;
        var html = HtmlEncoder.Default;
        var when = BusinessClock.ToLocal(new DateTimeOffset(DateTime.SpecifyKind(entry.TimestampUtc, DateTimeKind.Utc)))
            .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var origin = new Uri(frontend.Value.ResetPasswordUrl).GetLeftPart(UriPartial.Authority);
        var link = html.Encode($"{origin}/admin/audit/{entry.Id}");
        var who = html.Encode(entry.UserEmail ?? (ar ? "النظام" : "System"));
        var record = html.Encode(entry.EntityId is null ? entry.EntityName : $"{entry.EntityName} {entry.EntityId}");
        var outcome = entry.Outcome == AuditOutcome.Success ? (ar ? "نجاح" : "Success") : (ar ? "فشل" : "Failure");
        var ip = html.Encode(entry.IpAddress ?? "-");

        var body = ar
            ? $"<div dir=\"rtl\"><p>تنبيه تدقيق: <b>{html.Encode(label)}</b></p><ul><li>المستخدم: {who}</li><li>النتيجة: {outcome}</li>"
              + $"<li>الوقت (الرياض): {when}</li><li>السجل: {record}</li><li>عنوان IP: {ip}</li></ul><p><a href=\"{link}\">عرض السجل</a></p></div>"
            : $"<p>Audit alert: <b>{html.Encode(label)}</b></p><ul><li>By: {who}</li><li>Outcome: {outcome}</li>"
              + $"<li>When (Riyadh): {when}</li><li>Record: {record}</li><li>IP: {ip}</li></ul><p><a href=\"{link}\">Open the entry</a></p>";
        return new EmailMessage(to.Email, $"[Rowad Legal] {label}", body);
    }
}
