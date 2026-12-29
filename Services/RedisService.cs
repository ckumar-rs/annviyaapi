using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using StackExchange.Redis;
using System.Text.Json;

namespace ECommerce.Services;

/// <summary>
/// Hybrid cache: L1 in-process MemoryCache + L2 Redis.
/// Algorithms: cache-aside, single-flight lock (SET NX), TTL jitter, SCAN-based invalidation.
/// </summary>
public class RedisService : IRedisService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Process-local single-flight so parallel requests in the same process share one factory.</summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> LocalGates = new();

    private readonly IDatabase _database;
    private readonly IConnectionMultiplexer _mux;
    private readonly IMemoryCache _memory;
    private readonly ILogger<RedisService> _logger;

    public RedisService(
        IConnectionMultiplexer redis,
        IMemoryCache memory,
        ILogger<RedisService> logger)
    {
        _mux = redis;
        _database = redis.GetDatabase();
        _memory = memory;
        _logger = logger;
    }

    public async Task<string?> GetAsync(string key)
    {
        try
        {
            if (_memory.TryGetValue(key, out string? local) && local != null)
            {
                return local;
            }

            var value = await _database.StringGetAsync(key);
            if (!value.HasValue)
            {
                return null;
            }

            var str = value.ToString();
            _memory.Set(key, str, CacheAlgorithms.DefaultL1Ttl);
            return str;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting key {Key} from Redis", key);
            return null;
        }
    }

    public async Task SetAsync(string key, string value, TimeSpan? expiry = null)
    {
        try
        {
            var ttl = expiry.HasValue ? CacheAlgorithms.Jitter(expiry.Value) : (TimeSpan?)null;
            await _database.StringSetAsync(key, value, ttl);
            _memory.Set(key, value, CacheAlgorithms.L1Ttl(ttl));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error setting key {Key} in Redis", key);
        }
    }

    public async Task<bool> DeleteAsync(string key)
    {
        try
        {
            _memory.Remove(key);
            return await _database.KeyDeleteAsync(key);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting key {Key} from Redis", key);
            return false;
        }
    }

    public async Task<bool> ExistsAsync(string key)
    {
        try
        {
            if (_memory.TryGetValue(key, out _))
            {
                return true;
            }

            return await _database.KeyExistsAsync(key);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking key {Key} in Redis", key);
            return false;
        }
    }

    public async Task SetHashAsync(string key, string field, string value)
    {
        try
        {
            await _database.HashSetAsync(key, field, value);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error setting hash {Key}.{Field} in Redis", key, field);
        }
    }

    public async Task<string?> GetHashAsync(string key, string field)
    {
        try
        {
            var value = await _database.HashGetAsync(key, field);
            return value.HasValue ? value.ToString() : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting hash {Key}.{Field} from Redis", key, field);
            return null;
        }
    }

    public async Task<T?> GetAsync<T>(string key) where T : class
    {
        try
        {
            if (_memory.TryGetValue(key, out T? local) && local != null)
            {
                return local;
            }

            var value = await _database.StringGetAsync(key);
            if (!value.HasValue)
            {
                return null;
            }

            var obj = JsonSerializer.Deserialize<T>(value.ToString()!, JsonOptions);
            if (obj != null)
            {
                _memory.Set(key, obj, CacheAlgorithms.DefaultL1Ttl);
            }

            return obj;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting object {Key} from Redis", key);
            return null;
        }
    }

    public async Task SetAsync<T>(string key, T value, TimeSpan? expiry = null) where T : class
    {
        try
        {
            var json = JsonSerializer.Serialize(value, JsonOptions);
            var ttl = expiry.HasValue ? CacheAlgorithms.Jitter(expiry.Value) : (TimeSpan?)null;
            await _database.StringSetAsync(key, json, ttl);
            _memory.Set(key, value, CacheAlgorithms.L1Ttl(ttl));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error setting object {Key} in Redis", key);
        }
    }

    public async Task DeleteByPatternAsync(string pattern)
    {
        try
        {
            var deleted = 0;
            foreach (var endpoint in _mux.GetEndPoints())
            {
                var server = _mux.GetServer(endpoint);
                if (!server.IsConnected || server.IsReplica)
                {
                    continue;
                }

                // SCAN via Keys(..., pageSize) — avoids KEYS blocking the Redis event loop.
                await foreach (var key in server.KeysAsync(pattern: pattern, pageSize: 250))
                {
                    _memory.Remove(key.ToString());
                    if (await _database.KeyDeleteAsync(key))
                    {
                        deleted++;
                    }
                }
            }

            if (deleted > 0)
            {
                _logger.LogInformation("Deleted {Count} keys matching pattern {Pattern}", deleted, pattern);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting keys by pattern {Pattern}", pattern);
        }
    }

    public async Task<T> GetOrSetAsync<T>(
        string key,
        Func<Task<T>> factory,
        TimeSpan? expiry = null,
        bool useL1 = true) where T : class
    {
        if (useL1 && _memory.TryGetValue(key, out T? hot) && hot != null)
        {
            return hot;
        }

        var cached = await GetAsync<T>(key);
        if (cached != null)
        {
            return cached;
        }

        var gate = LocalGates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (useL1 && _memory.TryGetValue(key, out T? again) && again != null)
            {
                return again;
            }

            cached = await GetAsync<T>(key);
            if (cached != null)
            {
                return cached;
            }

            var lockKey = CacheAlgorithms.LockKey(key);
            var gotLock = await TryAcquireLockAsync(lockKey, CacheAlgorithms.DefaultLockTtl);
            if (!gotLock)
            {
                // Another node is loading — brief wait then re-read (or fall through to factory).
                for (var i = 0; i < 8; i++)
                {
                    await Task.Delay(40 + (i * 15));
                    cached = await GetAsync<T>(key);
                    if (cached != null)
                    {
                        return cached;
                    }
                }
            }

            try
            {
                var value = await factory()
                    ?? throw new InvalidOperationException($"Cache factory for '{key}' returned null.");
                await SetAsync(key, value, expiry);
                return value;
            }
            finally
            {
                if (gotLock)
                {
                    await ReleaseLockAsync(lockKey);
                }
            }
        }
        finally
        {
            gate.Release();
            if (gate.CurrentCount == 1)
            {
                LocalGates.TryRemove(key, out _);
            }
        }
    }

    public async Task<bool> TryAcquireLockAsync(string lockKey, TimeSpan ttl)
    {
        try
        {
            return await _database.StringSetAsync(
                lockKey,
                Environment.MachineName,
                ttl,
                When.NotExists);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to acquire lock {LockKey}", lockKey);
            return false;
        }
    }

    public async Task ReleaseLockAsync(string lockKey)
    {
        try
        {
            await _database.KeyDeleteAsync(lockKey);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to release lock {LockKey}", lockKey);
        }
    }
}
