using Microsoft.Extensions.Caching.Distributed;
using StackExchange.Redis;

namespace PrismRag.Plugins.Cache.Redis;

/// <summary>
/// The distributed cache on Redis: an entry is a hash of its value, its sliding window and its absolute end, and the
/// server removes it when it expires. A read of an entry with a sliding window moves its expiry, never past its
/// absolute end; each operation is one script, so a read and its refresh are atomic.
/// </summary>
internal sealed class RedisDistributedCache(RedisConnection connection, TimeProvider clock) : IDistributedCache
{
    private const string GetScript = """
        local v = redis.call('HMGET', KEYS[1], 'data', 'sliding', 'absolute')
        if not v[1] then return nil end
        local sliding = tonumber(v[2])
        if sliding > 0 then
          local ttl = sliding
          local absolute = tonumber(v[3])
          if absolute > 0 and absolute - tonumber(ARGV[1]) < ttl then ttl = absolute - tonumber(ARGV[1]) end
          if ttl > 0 then redis.call('PEXPIRE', KEYS[1], ttl) end
        end
        if ARGV[2] == '1' then return v[1] end
        return 1
        """;

    private const string SetScript = """
        redis.call('DEL', KEYS[1])
        redis.call('HSET', KEYS[1], 'data', ARGV[1], 'sliding', ARGV[2], 'absolute', ARGV[3])
        if tonumber(ARGV[4]) > 0 then redis.call('PEXPIRE', KEYS[1], ARGV[4]) end
        return 1
        """;

    public byte[]? Get(string key) => GetAsync(key).GetAwaiter().GetResult();

    public Task<byte[]?> GetAsync(string key, CancellationToken token = default) =>
        RedisConnection.CallAsync(
            async cancel =>
            {
                var database = await connection.DatabaseAsync(cancel).ConfigureAwait(false);
                var result = await database.ScriptEvaluateAsync(GetScript, [Key(key)], [Now(), "1"]).ConfigureAwait(false);
                return result.IsNull ? null : (byte[]?)result;
            },
            "read the cache",
            token);

    public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => SetAsync(key, value, options).GetAwaiter().GetResult();

    public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);
        var now = clock.GetUtcNow();
        var absolute = options.AbsoluteExpiration ?? (options.AbsoluteExpirationRelativeToNow is { } relative ? now + relative : null);
        if (absolute is { } end && end <= now)
        {
            throw new ArgumentOutOfRangeException(nameof(options), absolute, "The absolute expiry is in the past.");
        }

        var sliding = (long)(options.SlidingExpiration?.TotalMilliseconds ?? 0);
        var left = absolute is { } until ? (long)(until - now).TotalMilliseconds : 0;
        var ttl = sliding > 0 && left > 0 ? Math.Min(sliding, left) : Math.Max(sliding, left);
        return RedisConnection.CallAsync(
            async cancel =>
            {
                var database = await connection.DatabaseAsync(cancel).ConfigureAwait(false);
                return await database.ScriptEvaluateAsync(SetScript, [Key(key)], [value, sliding, absolute?.ToUnixTimeMilliseconds() ?? 0, ttl]).ConfigureAwait(false);
            },
            "write the cache",
            token);
    }

    public void Refresh(string key) => RefreshAsync(key).GetAwaiter().GetResult();

    public Task RefreshAsync(string key, CancellationToken token = default) =>
        RedisConnection.CallAsync(
            async cancel =>
            {
                var database = await connection.DatabaseAsync(cancel).ConfigureAwait(false);
                return await database.ScriptEvaluateAsync(GetScript, [Key(key)], [Now(), "0"]).ConfigureAwait(false);
            },
            "refresh the cache",
            token);

    public void Remove(string key) => RemoveAsync(key).GetAwaiter().GetResult();

    public Task RemoveAsync(string key, CancellationToken token = default) =>
        RedisConnection.CallAsync(
            async cancel =>
            {
                var database = await connection.DatabaseAsync(cancel).ConfigureAwait(false);
                return await database.KeyDeleteAsync(Key(key)).ConfigureAwait(false);
            },
            "remove from the cache",
            token);

    private RedisKey Key(string key) => connection.Prefix + "cache:" + key;

    private long Now() => clock.GetUtcNow().ToUnixTimeMilliseconds();
}
