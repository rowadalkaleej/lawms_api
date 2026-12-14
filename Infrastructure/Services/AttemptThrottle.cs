using Microsoft.Extensions.Caching.Memory;

namespace Infrastructure.Services;

/// <summary>
/// Per-account limits that the per-IP rate limiter cannot see (R19): login 5/min per account,
/// forgot / reset 3 per 15 min per account. Fixed windows in memory (single instance; a
/// distributed store is needed when the API is scaled out).
/// </summary>
public interface IAttemptThrottle
{
    /// <summary>Counts one attempt; returns the wait time when the limit is exceeded.</summary>
    TimeSpan? TryAcquire(string scope, string account, int limit, TimeSpan window);
}

internal sealed class AttemptThrottle(IMemoryCache cache, TimeProvider time) : IAttemptThrottle
{
    private sealed class Window(DateTimeOffset resetsAt)
    {
        public DateTimeOffset ResetsAt { get; } = resetsAt;
        public int Count;
    }

    private readonly Lock _gate = new();

    public TimeSpan? TryAcquire(string scope, string account, int limit, TimeSpan window)
    {
        var now = time.GetUtcNow();
        var key = $"throttle:{scope}:{account.Trim().ToUpperInvariant()}";
        lock (_gate)
        {
            if (!cache.TryGetValue(key, out Window? w) || w is null || w.ResetsAt <= now)
            {
                w = new Window(now.Add(window));
                cache.Set(key, w, w.ResetsAt);
            }

            w.Count++;
            return w.Count > limit ? w.ResetsAt - now : null;
        }
    }
}
