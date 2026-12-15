using System.Collections.Concurrent;
using Application.DTOs.Notifications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Infrastructure.Notifications;

/// <summary>
/// Live notification channel (03-design §9, Q5). Server → client only. Each connection joins "user:{id}" so every
/// tab and device of the user gets the push. Authentication is the normal bearer token (query string only on this
/// path, see the API's JWT setup); the permission-stamp check runs on connect like on any request.
/// </summary>
[Authorize]
public sealed class NotificationsHub(HubConnectionRegistry registry) : Hub
{
    public const string Route = "/hubs/notifications";

    public static string UserGroup(Guid userId) => $"user:{userId:D}";

    public override async Task OnConnectedAsync()
    {
        if (Guid.TryParse(Context.UserIdentifier, out var userId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(userId));
            registry.Add(userId, Context);
        }
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        if (Guid.TryParse(Context.UserIdentifier, out var userId))
            registry.Remove(userId, Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>Open hub connections per user, so a deactivated / signed-out-everywhere user's sockets can be closed.</summary>
public sealed class HubConnectionRegistry
{
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, HubCallerContext>> _byUser = new();

    public void Add(Guid userId, HubCallerContext context) =>
        _byUser.GetOrAdd(userId, _ => new())[context.ConnectionId] = context;

    public void Remove(Guid userId, string connectionId)
    {
        if (_byUser.TryGetValue(userId, out var connections))
            connections.TryRemove(connectionId, out _);
    }

    /// <summary>Closes every connection of the user (their token is no longer valid; the client reconnects after refresh).</summary>
    public int Abort(Guid userId)
    {
        if (!_byUser.TryRemove(userId, out var connections))
            return 0;
        foreach (var context in connections.Values)
            context.Abort();
        return connections.Count;
    }

    public int Count(Guid userId) => _byUser.TryGetValue(userId, out var c) ? c.Count : 0;
}

/// <summary>Pushes to connected clients after commit. Failures only log: the database row is the truth (reference pattern).</summary>
internal interface INotificationRealtime
{
    Task NotificationCreatedAsync(Guid userId, NotificationItem item, int unreadCount, CancellationToken ct = default);
    Task NotificationsReadAsync(Guid userId, IReadOnlyList<Guid>? ids, int unreadCount, CancellationToken ct = default);
    Task PreferencesChangedAsync(Guid userId, CancellationToken ct = default);
    Task ActionsChangedAsync(Guid userId, int openCount, CancellationToken ct = default);
}

internal sealed class NotificationRealtime(IHubContext<NotificationsHub> hub, ILogger<NotificationRealtime> logger) : INotificationRealtime
{
    public Task NotificationCreatedAsync(Guid userId, NotificationItem item, int unreadCount, CancellationToken ct = default) =>
        SendAsync(userId, "notificationCreated", new { notification = item, unreadCount }, ct);

    public Task NotificationsReadAsync(Guid userId, IReadOnlyList<Guid>? ids, int unreadCount, CancellationToken ct = default) =>
        SendAsync(userId, "notificationsRead", new { ids, unreadCount }, ct);

    public Task PreferencesChangedAsync(Guid userId, CancellationToken ct = default) =>
        SendAsync(userId, "preferencesChanged", new { }, ct);

    public Task ActionsChangedAsync(Guid userId, int openCount, CancellationToken ct = default) =>
        SendAsync(userId, "actionsChanged", new { openCount }, ct);

    private async Task SendAsync(Guid userId, string method, object payload, CancellationToken ct)
    {
        try
        {
            await hub.Clients.Group(NotificationsHub.UserGroup(userId)).SendAsync(method, payload, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Live push {Method} to user {UserId} failed; the client will catch up on reconnect", method, userId);
        }
    }
}

/// <summary>Our tokens carry the user id in "sub" (inbound claim mapping is off).</summary>
internal sealed class SubjectUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) => connection.User?.FindFirst("sub")?.Value;
}
