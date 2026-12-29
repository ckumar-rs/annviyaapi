using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;

namespace ECommerce.Services;

/// <summary>
/// Used when Redis connection string is not configured. Keeps OTP / cache-dependent code
/// working via process-local MemoryCache (L1 only) with the same GetOrSet single-flight API.
/// </summary>
public class NoOpRedisService : IRedisService
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> LocalGates = new();

    private readonly IMemoryCache _memory;
    private readonly ILogger<NoOpRedisService> _logger;

    public NoOpRedisService(IMemoryCache memory, ILogger<NoOpRedisService> logger)
    {
        _memory = memory;
        _logger = logger;
    }

    public Task<string?> GetAsync(string key)
    {
        if (_memory.TryGetValue(key, out string? value))
        {
            return Task.FromResult(value);
        }

        return Task.FromResult<string?>(null);
    }

    public Task SetAsync(string key, string value, TimeSpan? expiry = null)
    {
        var ttl = expiry.HasValue ? CacheAlgorithms.Jitter(expiry.Value) : CacheAlgorithms.DefaultL1Ttl;
        _memory.Set(key, value, ttl);
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(string key)
    {
        _memory.Remove(key);
        return Task.FromResult(true);
    }

    public Task<bool> ExistsAsync(string key)
    {
        return Task.FromResult(_memory.TryGetValue(key, out _));
    }

    public Task SetHashAsync(string key, string field, string value)
    {
        _memory.Set($"{key}:{field}", value, CacheAlgorithms.DefaultL1Ttl);
        return Task.CompletedTask;
    }

    public Task<string?> GetHashAsync(string key, string field)
    {
        if (_memory.TryGetValue($"{key}:{field}", out string? value))
        {
            return Task.FromResult(value);
        }

        return Task.FromResult<string?>(null);
    }

    public Task<T?> GetAsync<T>(string key) where T : class
    {
        if (_memory.TryGetValue(key, out T? value))
        {
            return Task.FromResult(value);
        }

        return Task.FromResult<T?>(null);
    }

    public Task SetAsync<T>(string key, T value, TimeSpan? expiry = null) where T : class
    {
        var ttl = expiry.HasValue ? CacheAlgorithms.Jitter(expiry.Value) : CacheAlgorithms.DefaultL1Ttl;
        _memory.Set(key, value, ttl);
        return Task.CompletedTask;
    }

    public Task DeleteByPatternAsync(string pattern)
    {
        _logger.LogDebug("Redis disabled: DeleteByPattern({Pattern}) is a no-op for process memory", pattern);
        return Task.CompletedTask;
    }

    public async Task<T> GetOrSetAsync<T>(
        string key,
        Func<Task<T>> factory,
        TimeSpan? expiry = null,
        bool useL1 = true) where T : class
    {
        if (_memory.TryGetValue(key, out T? hot) && hot != null)
        {
            return hot;
        }

        var gate = LocalGates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (_memory.TryGetValue(key, out T? again) && again != null)
            {
                return again;
            }

            var value = await factory()
                ?? throw new InvalidOperationException($"Cache factory for '{key}' returned null.");
            var ttl = expiry.HasValue ? CacheAlgorithms.Jitter(expiry.Value) : CacheAlgorithms.DefaultL1Ttl;
            _memory.Set(key, value, ttl);
            return value;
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

    public Task<bool> TryAcquireLockAsync(string lockKey, TimeSpan ttl)
    {
        // Single-process lock via memory entry.
        if (_memory.TryGetValue(lockKey, out _))
        {
            return Task.FromResult(false);
        }

        _memory.Set(lockKey, true, ttl);
        return Task.FromResult(true);
    }

    public Task ReleaseLockAsync(string lockKey)
    {
        _memory.Remove(lockKey);
        return Task.CompletedTask;
    }
}
