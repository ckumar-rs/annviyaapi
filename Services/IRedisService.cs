namespace ECommerce.Services;

public interface IRedisService
{
    Task<string?> GetAsync(string key);
    Task SetAsync(string key, string value, TimeSpan? expiry = null);
    Task<bool> DeleteAsync(string key);
    Task<bool> ExistsAsync(string key);
    Task SetHashAsync(string key, string field, string value);
    Task<string?> GetHashAsync(string key, string field);

    // Generic methods for object serialization
    Task<T?> GetAsync<T>(string key) where T : class;
    Task SetAsync<T>(string key, T value, TimeSpan? expiry = null) where T : class;
    Task DeleteByPatternAsync(string pattern);

    /// <summary>
    /// Cache-aside with single-flight: one caller loads the factory; others wait briefly then re-read.
    /// Uses L1 (memory) + L2 (Redis) when available, jittered TTL, and a short NX lock.
    /// </summary>
    Task<T> GetOrSetAsync<T>(
        string key,
        Func<Task<T>> factory,
        TimeSpan? expiry = null,
        bool useL1 = true) where T : class;

    /// <summary>Distributed lock via SET NX PX. Returns true if acquired.</summary>
    Task<bool> TryAcquireLockAsync(string lockKey, TimeSpan ttl);

    Task ReleaseLockAsync(string lockKey);
}
