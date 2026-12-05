using PrismRag.Abstractions.Messaging;
using StackExchange.Redis;

namespace PrismRag.Plugins.Cache.Redis;

/// <summary>
/// Leases on Redis. A lease is a key holding its grant's random token, set only when absent and with the lease's time
/// to live, so the server frees it when it runs out. Each grant also increments a counter beside the key, its fencing
/// token, which only grows. Renewing and releasing compare the token first, so a holder that lost its lease cannot
/// extend or free the lease of the one after it. Both keys of a resource share a hash slot, for a cluster.
/// </summary>
internal sealed class RedisLeaseProvider(RedisConnection connection, TimeProvider clock) : ILeaseProvider
{
    private const string AcquireScript = """
        if redis.call('SET', KEYS[1], ARGV[1], 'NX', 'PX', ARGV[2]) then
          return redis.call('INCR', KEYS[2])
        end
        return 0
        """;

    private const string RenewScript = """
        if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('PEXPIRE', KEYS[1], ARGV[2]) end
        return 0
        """;

    private const string ReleaseScript = """
        if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('DEL', KEYS[1]) end
        return 0
        """;

    private RedisConnection Connection => connection;

    private TimeProvider Clock => clock;

    public async Task<ILease?> TryAcquireAsync(string resource, TimeSpan ttl, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
        var key = connection.Prefix + "lease:{" + resource + "}";
        var grant = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

        // The lease is counted from before the call, so the holder never believes it holds the lease longer than the server does.
        var started = clock.GetUtcNow();
        var fence = await RedisConnection.CallAsync(
            async cancel =>
            {
                var database = await connection.DatabaseAsync(cancel).ConfigureAwait(false);
                return (long)await database.ScriptEvaluateAsync(AcquireScript, [key, key + ":fence"], [grant, (long)ttl.TotalMilliseconds]).ConfigureAwait(false);
            },
            "grant a lease",
            cancellationToken).ConfigureAwait(false);
        return fence == 0 ? null : new RedisLease(this, resource, key, grant, fence, started + ttl);
    }

    private sealed class RedisLease(RedisLeaseProvider provider, string resource, RedisKey key, string grant, long fence, DateTimeOffset until) : ILease
    {
        private DateTimeOffset _until = until;
        private bool _released;

        public string Resource => resource;

        public long FencingToken => fence;

        public bool IsHeld => !_released && provider.Clock.GetUtcNow() < _until;

        public async Task<bool> RenewAsync(TimeSpan ttl, CancellationToken cancellationToken)
        {
            if (_released)
            {
                return false;
            }

            var started = provider.Clock.GetUtcNow();
            var renewed = await RedisConnection.CallAsync(
                async cancel =>
                {
                    var database = await provider.Connection.DatabaseAsync(cancel).ConfigureAwait(false);
                    return (long)await database.ScriptEvaluateAsync(RenewScript, [key], [grant, (long)ttl.TotalMilliseconds]).ConfigureAwait(false);
                },
                "renew a lease",
                cancellationToken).ConfigureAwait(false);
            if (renewed == 1)
            {
                _until = started + ttl;
                return true;
            }

            _released = true;
            return false;
        }

        public async Task ReleaseAsync(CancellationToken cancellationToken)
        {
            if (_released)
            {
                return;
            }

            _released = true;
            await RedisConnection.CallAsync(
                async cancel =>
                {
                    var database = await provider.Connection.DatabaseAsync(cancel).ConfigureAwait(false);
                    return await database.ScriptEvaluateAsync(ReleaseScript, [key], [grant]).ConfigureAwait(false);
                },
                "release a lease",
                cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync() => await ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
    }
}
