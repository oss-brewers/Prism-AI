using PrismRag.Abstractions.Messaging;

namespace PrismRag.Plugins.Queue.Postgres;

/// <summary>
/// Leases in the table <c>leases</c>, one row per resource. A grant takes a free or expired row in one statement,
/// so that under contention exactly one caller wins; every grant draws its fencing token from one sequence, so
/// tokens grow across grants and resources. Times come from the <see cref="TimeProvider"/>.
/// </summary>
internal sealed class PostgresLeaseProvider(QueueDatabase database, TimeProvider timeProvider) : ILeaseProvider
{
    private const string Acquire = """
        INSERT INTO leases (resource, owner, fencing_token, expires_at)
        VALUES (@resource, @owner, nextval('lease_fencing_tokens'), @expires_at)
        ON CONFLICT (resource) DO UPDATE
            SET owner = EXCLUDED.owner, fencing_token = EXCLUDED.fencing_token, expires_at = EXCLUDED.expires_at
            WHERE leases.expires_at <= @now
        RETURNING fencing_token
        """;

    /// <inheritdoc />
    public async Task<ILease?> TryAcquireAsync(string resource, TimeSpan ttl, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);

        var now = timeProvider.GetUtcNow();
        var owner = Guid.CreateVersion7(now);
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = QueueDatabase.Command(connection, Acquire, ("resource", resource), ("owner", owner), ("expires_at", now + ttl), ("now", now));
            await using (command.ConfigureAwait(false))
            {
                var token = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                return token is long fencing ? new Lease(this, resource, owner, fencing, now + ttl) : null;
            }
        }
    }

    private sealed class Lease(PostgresLeaseProvider provider, string resource, Guid owner, long fencingToken, DateTimeOffset expiresAt) : ILease
    {
        private const string Renew = "UPDATE leases SET expires_at = @expires_at WHERE resource = @resource AND owner = @owner AND expires_at > @now";

        private const string Release = "DELETE FROM leases WHERE resource = @resource AND owner = @owner";

        private DateTimeOffset _expiresAt = expiresAt;
        private bool _released;

        public string Resource { get; } = resource;

        public long FencingToken { get; } = fencingToken;

        // What this holder knows: the lease is held until it runs out or is released. No one else can take it before then.
        public bool IsHeld => !_released && _expiresAt > provider.Now;

        public async Task<bool> RenewAsync(TimeSpan ttl, CancellationToken cancellationToken)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
            if (_released)
            {
                return false;
            }

            var now = provider.Now;
            var renewed = await provider.Database.ExecuteAsync(Renew, cancellationToken, ("resource", Resource), ("owner", owner), ("expires_at", now + ttl), ("now", now)).ConfigureAwait(false) == 1;
            _expiresAt = renewed ? now + ttl : DateTimeOffset.MinValue;
            return renewed;
        }

        public async Task ReleaseAsync(CancellationToken cancellationToken)
        {
            if (_released)
            {
                return;
            }

            _released = true;
            await provider.Database.ExecuteAsync(Release, cancellationToken, ("resource", Resource), ("owner", owner)).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync() => await ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private DateTimeOffset Now => timeProvider.GetUtcNow();

    private QueueDatabase Database => database;
}
