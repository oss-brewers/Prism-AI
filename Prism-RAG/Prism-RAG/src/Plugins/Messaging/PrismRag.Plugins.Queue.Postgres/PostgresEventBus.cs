using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Messaging;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Queue.Postgres;

/// <summary>
/// An event bus on three tables. A subscription is a row of <c>bus_subscriptions</c>, kept across restarts, so a
/// consumer that is down receives what was published meanwhile. Publishing writes the event once to
/// <c>bus_events</c> and one row per subscription to <c>bus_deliveries</c>, and notifies the subscriptions. The
/// handlers of one subscription, in any number of hosts, claim deliveries with <c>SKIP LOCKED</c>, so each event
/// goes to one of them; a delivery that fails is tried again after a delay that doubles, and is set aside after
/// the maximum number of tries. Delivery is at least once.
/// </summary>
internal sealed partial class PostgresEventBus(QueueDatabase database, TimeProvider timeProvider, ILogger<PostgresEventBus> logger) : IEventBus
{
    private const string Publish = $"""
        WITH event AS (
            INSERT INTO bus_events (id, type, occurred_at, payload, workspace_id, trace_parent, published_at)
            VALUES (@id, @type, @occurred_at, @payload, @workspace_id, @trace_parent, @now)
            RETURNING sequence),
        delivered AS (
            INSERT INTO bus_deliveries (subscription, event_sequence, available_at)
            SELECT s.name, event.sequence, @now FROM bus_subscriptions s CROSS JOIN event
            RETURNING subscription)
        SELECT pg_notify('{QueueDatabase.BusChannel}', subscription) FROM (SELECT DISTINCT subscription FROM delivered) notified
        """;

    private const string Register = "INSERT INTO bus_subscriptions (name, created_at) VALUES (@name, @now) ON CONFLICT (name) DO NOTHING";

    private const string Claim = """
        WITH claimed AS (
            UPDATE bus_deliveries d
            SET lease_until = @until, attempts = d.attempts + 1
            FROM (
                SELECT subscription, event_sequence
                FROM bus_deliveries
                WHERE subscription = @subscription AND dead_at IS NULL AND available_at <= @now AND (lease_until IS NULL OR lease_until <= @now)
                ORDER BY event_sequence
                LIMIT @count
                FOR UPDATE SKIP LOCKED) due
            WHERE d.subscription = due.subscription AND d.event_sequence = due.event_sequence
            RETURNING d.event_sequence, d.attempts)
        SELECT e.sequence, e.id, e.type, e.occurred_at, e.payload, e.workspace_id, e.trace_parent, claimed.attempts
        FROM claimed JOIN bus_events e ON e.sequence = claimed.event_sequence
        ORDER BY e.sequence
        """;

    private const string Delivered = "DELETE FROM bus_deliveries WHERE subscription = @subscription AND event_sequence = @sequence";

    private const string Failed = """
        UPDATE bus_deliveries
        SET lease_until = NULL, available_at = @available_at, last_error = @error,
            dead_at = CASE WHEN attempts >= @maximum THEN @now END
        WHERE subscription = @subscription AND event_sequence = @sequence
        """;

    /// <inheritdoc />
    public async Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = QueueDatabase.Command(
                connection,
                Publish,
                ("id", integrationEvent.Id),
                ("type", integrationEvent.Type),
                ("occurred_at", integrationEvent.OccurredAt),
                ("payload", integrationEvent.Payload),
                ("workspace_id", integrationEvent.Workspace?.Value),
                ("trace_parent", integrationEvent.TraceParent),
                ("now", timeProvider.GetUtcNow()));
            await using (command.ConfigureAwait(false))
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await reader.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public IAsyncDisposable Subscribe(string subscription, Func<IntegrationEvent, CancellationToken, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subscription);
        ArgumentNullException.ThrowIfNull(handler);

        // The row exists before this returns, so an event published next reaches the subscription.
        using (var connection = database.Open())
        using (var command = QueueDatabase.Command(connection, Register, ("name", subscription), ("now", timeProvider.GetUtcNow())))
        {
            command.ExecuteNonQuery();
        }

        return new Consumer(this, subscription, handler);
    }

    private async Task<int> ConsumeAsync(string subscription, Func<IntegrationEvent, CancellationToken, Task> handler, CancellationToken cancellationToken)
    {
        var options = database.Options;
        var now = timeProvider.GetUtcNow();
        var claimed = new List<(long Sequence, IntegrationEvent Event, int Attempts)>();
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = QueueDatabase.Command(
                connection,
                Claim,
                ("subscription", subscription),
                ("now", now),
                ("until", now + options.EventVisibilityTimeout),
                ("count", 10));
            await using (command.ConfigureAwait(false))
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        claimed.Add((
                            reader.GetInt64(0),
                            new IntegrationEvent
                            {
                                Id = reader.GetString(1),
                                Type = reader.GetString(2),
                                OccurredAt = await reader.GetFieldValueAsync<DateTimeOffset>(3, cancellationToken).ConfigureAwait(false),
                                Payload = reader.GetString(4),
                                Workspace = await reader.IsDBNullAsync(5, cancellationToken).ConfigureAwait(false) ? null : WorkspaceId.FromGuid(reader.GetGuid(5)),
                                TraceParent = await reader.IsDBNullAsync(6, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(6),
                            },
                            reader.GetInt32(7)));
                    }
                }
            }
        }

        foreach (var (sequence, integrationEvent, attempts) in claimed)
        {
            try
            {
                await handler(integrationEvent, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                LogFailed(logger, subscription, integrationEvent.Id, attempts, exception);
                var retryAt = timeProvider.GetUtcNow() + Backoff(attempts);
                await database.ExecuteAsync(
                    Failed,
                    CancellationToken.None,
                    ("subscription", subscription),
                    ("sequence", sequence),
                    ("available_at", retryAt),
                    ("error", exception.Message.Length <= 2000 ? exception.Message : exception.Message[..2000]),
                    ("maximum", options.EventMaximumDeliveries),
                    ("now", timeProvider.GetUtcNow())).ConfigureAwait(false);
                continue;
            }

            await database.ExecuteAsync(Delivered, CancellationToken.None, ("subscription", subscription), ("sequence", sequence)).ConfigureAwait(false);
        }

        return claimed.Count;
    }

    private TimeSpan Backoff(int attempts)
    {
        var options = database.Options;
        var delay = options.EventRetryDelay * Math.Pow(2, Math.Min(attempts - 1, 30));
        return delay < options.EventMaximumRetryDelay ? delay : options.EventMaximumRetryDelay;
    }

    private QueueDatabase Database => database;

    private TimeProvider Clock => timeProvider;

    private ILogger Logger => logger;

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The subscription {Subscription} failed to handle event {EventId}, delivery {Attempt}")]
    private static partial void LogFailed(ILogger logger, string subscription, string eventId, int attempt, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "The subscription {Subscription} cannot reach the database; it tries again after the poll interval")]
    private static partial void LogUnavailable(ILogger logger, string subscription, Exception exception);

    /// <summary>One handler of a subscription: a loop that claims and handles deliveries until it is disposed.</summary>
    private sealed class Consumer : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;

        public Consumer(PostgresEventBus bus, string subscription, Func<IntegrationEvent, CancellationToken, Task> handler) =>
            _loop = Task.Run(() => RunAsync(bus, subscription, handler, _stop.Token));

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopping is what was asked for.
            }

            _stop.Dispose();
        }

        private static async Task RunAsync(PostgresEventBus bus, string subscription, Func<IntegrationEvent, CancellationToken, Task> handler, CancellationToken stop)
        {
            var interval = bus.Database.Options.PollInterval;
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    var listener = await Listening.StartAsync(bus.Database, QueueDatabase.BusChannel, stop).ConfigureAwait(false);
                    await using (listener.ConfigureAwait(false))
                    {
                        while (!stop.IsCancellationRequested)
                        {
                            if (await bus.ConsumeAsync(subscription, handler, stop).ConfigureAwait(false) == 0)
                            {
                                await listener.WaitAsync(subscription, interval, stop).ConfigureAwait(false);
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception) when (exception is Npgsql.NpgsqlException or Abstractions.Errors.TransientPortException or InvalidOperationException or TimeoutException)
                {
                    LogUnavailable(bus.Logger, subscription, exception);
                    try
                    {
                        await Task.Delay(interval, bus.Clock, stop).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested)
                    {
                        return;
                    }
                }
            }
        }
    }
}
