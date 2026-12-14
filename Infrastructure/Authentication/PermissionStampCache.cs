using Microsoft.Extensions.Caching.Memory;

namespace Infrastructure.Authentication;

public sealed record UserStamp(string SecurityStamp, bool IsActive);

/// <summary>
/// Caches each user's security stamp for the freshness check (03-design §4.3): 60 s TTL, entry
/// removed whenever the user's roles, overrides, status or password change.
/// </summary>
public interface IPermissionStampCache
{
    Task<UserStamp?> GetAsync(Guid userId, CancellationToken ct = default);
    void Evict(Guid userId);
}

internal sealed class PermissionStampCache(IMemoryCache cache, IServiceScopeFactory scopes) : IPermissionStampCache
{
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);

    public async Task<UserStamp?> GetAsync(Guid userId, CancellationToken ct = default)
    {
        if (cache.TryGetValue(Key(userId), out UserStamp? cached))
            return cached;

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Persistence.ApplicationDbContext>();
        var stamp = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new UserStamp(u.SecurityStamp ?? string.Empty, u.IsActive))
            .FirstOrDefaultAsync(ct);

        if (stamp is not null)
            cache.Set(Key(userId), stamp, Ttl);
        return stamp;
    }

    public void Evict(Guid userId) => cache.Remove(Key(userId));

    private static string Key(Guid userId) => $"sstamp:{userId:N}";
}
