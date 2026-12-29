namespace ECommerce.Services;

/// <summary>
/// Cache helpers: TTL jitter (anti-thundering-herd), soft/hard expiry math, lock key naming.
/// </summary>
public static class CacheAlgorithms
{
    private static readonly ThreadLocal<Random> Rng = new(() => new Random(unchecked(Environment.TickCount * 31 + Environment.CurrentManagedThreadId)));

    /// <summary>
    /// Spread expiry so many keys do not expire in the same second (cache stampede mitigation).
    /// Jitter is ±jitterPercent of the base TTL (default 10%).
    /// </summary>
    public static TimeSpan Jitter(TimeSpan ttl, double jitterPercent = 0.10)
    {
        if (ttl <= TimeSpan.Zero)
        {
            return ttl;
        }

        jitterPercent = Math.Clamp(jitterPercent, 0, 0.5);
        var ms = ttl.TotalMilliseconds;
        var delta = ms * jitterPercent;
        var jittered = ms + ((Rng.Value!.NextDouble() * 2) - 1) * delta;
        return TimeSpan.FromMilliseconds(Math.Max(1, jittered));
    }

    /// <summary>Soft TTL fraction — when remaining life drops below this, background refresh may run.</summary>
    public const double SoftTtlFraction = 0.75;

    public static string LockKey(string cacheKey) => $"lock:{cacheKey}";

    public static TimeSpan DefaultLockTtl { get; } = TimeSpan.FromSeconds(8);

    public static TimeSpan DefaultL1Ttl { get; } = TimeSpan.FromSeconds(30);

    /// <summary>Cap L1 (process memory) at the lesser of soft fraction of L2 TTL and <see cref="DefaultL1Ttl"/>.</summary>
    public static TimeSpan L1Ttl(TimeSpan? l2Ttl)
    {
        if (l2Ttl is null || l2Ttl <= TimeSpan.Zero)
        {
            return DefaultL1Ttl;
        }

        var soft = TimeSpan.FromMilliseconds(l2Ttl.Value.TotalMilliseconds * SoftTtlFraction);
        return soft < DefaultL1Ttl ? soft : DefaultL1Ttl;
    }
}
