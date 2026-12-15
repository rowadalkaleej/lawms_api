using System.Text.Json;
using System.Threading.Channels;
using Application.Abstractions.Notifications;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using System.Runtime.CompilerServices;

namespace Infrastructure.Notifications;

public sealed class NotificationOptions
{
    public const string SectionName = "Notifications";

    /// <summary>Runs the dispatcher, email worker and reminder job in this process.</summary>
    public bool WorkersEnabled { get; init; } = true;
    public int DispatcherPollMs { get; init; } = 5000;
    public int ReminderIntervalMinutes { get; init; } = 15;
    public EmailSettings Email { get; init; } = new();
    public RetentionSettings Retention { get; init; } = new();

    public sealed class EmailSettings
    {
        public bool Enabled { get; init; } = true;
        public int MaxPerMinute { get; init; } = 60;
        public int MaxAttempts { get; init; } = 5;
    }

    public sealed class RetentionSettings
    {
        public int ReadDays { get; init; } = 90;
        public int AllDays { get; init; } = 180;
        public int EventDays { get; init; } = 30;
        public int EmailBodyDays { get; init; } = 30;
        public int EmailDays { get; init; } = 180;
        public int ResolvedActionDays { get; init; } = 180;
    }
}

/// <summary>Wakes the background workers right after a commit instead of waiting for their poll (A2).</summary>
internal sealed class OutboxSignal
{
    private readonly Channel<bool> _dispatch = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly Channel<bool> _email = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public void WakeDispatcher() => _dispatch.Writer.TryWrite(true);
    public void WakeEmail() => _email.Writer.TryWrite(true);

    public Task WaitDispatcherAsync(TimeSpan max, CancellationToken ct) => WaitAsync(_dispatch, max, ct);
    public Task WaitEmailAsync(TimeSpan max, CancellationToken ct) => WaitAsync(_email, max, ct);

    private static async Task WaitAsync(Channel<bool> channel, TimeSpan max, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(max);
        try
        {
            await channel.Reader.ReadAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // poll interval passed
        }
    }
}

/// <summary>Payload stored in <c>notification_events.payload</c> (04-schema §2).</summary>
internal sealed record NotificationPayload(
    RecipientSpec Recipients,
    NotificationSubject? Subject,
    Dictionary<string, string> Parameters)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

/// <summary>Adds an outbox row to the current unit of work (03-design §5). No I/O.</summary>
internal sealed class NotificationPublisher(ApplicationDbContext db, TimeProvider time, ILogger<NotificationPublisher> logger) : INotificationPublisher
{
    private const int MaxPayloadBytes = 8192;

    public void Publish(NotificationRequest request)
    {
        if (!NotificationCatalog.TryGet(request.Type, out _))
            throw new ArgumentException($"Unknown notification type '{request.Type}'.", nameof(request));

        var payload = JsonSerializer.Serialize(
            new NotificationPayload(request.Recipients, request.Subject, new(request.Parameters ?? new Dictionary<string, string>())),
            NotificationPayload.Json);
        if (System.Text.Encoding.UTF8.GetByteCount(payload) > MaxPayloadBytes)
        {
            logger.LogError("Notification {Type} skipped: payload larger than {Max} bytes", request.Type, MaxPayloadBytes);
            return;
        }

        db.NotificationEvents.Add(NotificationEvent.Create(
            request.Type, request.ActorId, payload, request.DedupeKey, time.GetUtcNow().UtcDateTime));
    }
}

/// <summary>
/// Signals the dispatcher after a commit that added outbox rows, and the email worker after one that added emails.
/// Inside an explicit transaction it waits for the commit.
/// </summary>
internal sealed class OutboxInterceptor(OutboxSignal signal) : SaveChangesInterceptor, IDbTransactionInterceptor
{
    private sealed class Pending { public bool Events; public bool Emails; }

    private readonly ConditionalWeakTable<DbContext, Pending> _pending = new();

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Note(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Note(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        FlushIfCommitted(eventData.Context);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        FlushIfCommitted(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Flush(eventData.Context);

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Flush(eventData.Context);
        return Task.CompletedTask;
    }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData)
    {
        if (eventData.Context is { } c)
            _pending.Remove(c);
    }

    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        TransactionRolledBack(transaction, eventData);
        return Task.CompletedTask;
    }

    private void Note(DbContext? context)
    {
        if (context is null)
            return;
        var events = context.ChangeTracker.Entries<NotificationEvent>().Any(e => e.State == EntityState.Added);
        var emails = context.ChangeTracker.Entries<EmailDelivery>().Any(e => e.State is EntityState.Added or EntityState.Modified);
        if (!events && !emails)
            return;
        var pending = _pending.GetOrCreateValue(context);
        pending.Events |= events;
        pending.Emails |= emails;
    }

    private void FlushIfCommitted(DbContext? context)
    {
        if (context is not null && context.Database.CurrentTransaction is null)
            Flush(context);
    }

    private void Flush(DbContext? context)
    {
        if (context is null || !_pending.TryGetValue(context, out var pending))
            return;
        _pending.Remove(context);
        if (pending.Events)
            signal.WakeDispatcher();
        if (pending.Emails)
            signal.WakeEmail();
    }
}
