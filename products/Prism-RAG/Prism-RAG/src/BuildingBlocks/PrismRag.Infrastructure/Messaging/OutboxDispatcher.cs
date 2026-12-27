using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using PrismRag.Abstractions.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Messaging;

/// <summary>How the outbox dispatcher works through the outbox.</summary>
public sealed class OutboxOptions
{
    /// <summary>How many messages one claim takes.</summary>
    public int BatchSize { get; init; } = 50;

    /// <summary>How long the dispatcher waits for a notification before it looks anyway.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The wait after the first failed attempt; it doubles with every further one.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait between attempts.</summary>
    public TimeSpan MaximumRetryDelay { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>After this many failed attempts a message is set aside as dead.</summary>
    public int MaximumAttempts { get; init; } = 20;
}

/// <summary>
/// Sends what the outbox holds: events to the bus, jobs to the queue, audit records to the audit sink (design document
/// 02, section 8.1; L09, section 8). Every
/// host runs one. A claim locks the oldest waiting message of each ordering key and skips what another
/// dispatcher has locked, so two dispatchers never send the same message at once and the messages of one
/// aggregate leave in order. A message is marked sent in the transaction that claimed it; if the process dies
/// after sending and before marking, the message is sent again, and consumers de-duplicate it.
/// </summary>
public sealed partial class OutboxDispatcher(
    PersistenceOptions persistence,
    IEventBus bus,
    IJobQueue queue,
    OutboxOptions options,
    TimeProvider timeProvider,
    ILogger<OutboxDispatcher> logger,
    PrismRag.Abstractions.Hosting.IKnowledgeAuditSink? audit = null) : BackgroundService
{
    private const string Claim = """
        SELECT o.id, o.kind, o.type, o.destination, o.payload::text, o.workspace_id, o.trace_parent, o.occurred_at, o.attempts
        FROM outbox_messages o
        WHERE o.dispatched_at IS NULL AND o.dead_at IS NULL AND o.next_attempt_at <= @now
          AND NOT EXISTS (
            SELECT FROM outbox_messages e
            WHERE e.ordering_key = o.ordering_key AND e.dispatched_at IS NULL AND e.dead_at IS NULL AND e.sequence < o.sequence)
        ORDER BY o.sequence
        LIMIT @batch
        FOR UPDATE SKIP LOCKED
        """;

    private const string MarkSent = "UPDATE outbox_messages SET dispatched_at = @now, attempts = attempts + 1 WHERE id = @id";

    private const string MarkFailed = """
        UPDATE outbox_messages
        SET attempts = attempts + 1, next_attempt_at = @next, last_error = @error,
            dead_at = CASE WHEN attempts + 1 >= @maximum THEN @now END
        WHERE id = @id
        """;

    /// <summary>A step between sending a message and marking it sent, for tests that stop the process there.</summary>
    internal Func<Guid, Task>? AfterSend { get; set; }

    /// <summary>Claims one batch and sends it. Returns how many messages were claimed.</summary>
    public async Task<int> DispatchOnceAsync(CancellationToken cancellationToken)
    {
        var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                var now = timeProvider.GetUtcNow();
                var claimed = await ClaimAsync(connection, transaction, now, cancellationToken).ConfigureAwait(false);
                foreach (var message in claimed)
                {
                    try
                    {
                        await SendAsync(message, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        var delay = Backoff(message.Attempts + 1);
                        LogFailed(logger, message.Id, message.Type, message.Attempts + 1, exception);
                        await ExecuteAsync(connection, transaction, MarkFailed, cancellationToken,
                            ("id", message.Id), ("next", now + delay), ("error", Truncate(exception.Message)), ("maximum", options.MaximumAttempts), ("now", now)).ConfigureAwait(false);
                        continue;
                    }

                    if (AfterSend is { } afterSend)
                    {
                        await afterSend(message.Id).ConfigureAwait(false);
                    }

                    await ExecuteAsync(connection, transaction, MarkSent, cancellationToken, ("id", message.Id), ("now", timeProvider.GetUtcNow())).ConfigureAwait(false);
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return claimed.Count;
            }
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var listener = new NpgsqlConnection(persistence.ConnectionString);
                await using (listener.ConfigureAwait(false))
                {
                    await listener.OpenAsync(stoppingToken).ConfigureAwait(false);
                    var listen = new NpgsqlCommand($"LISTEN {PlatformTables.OutboxChannel}", listener);
                    await using (listen.ConfigureAwait(false))
                    {
                        await listen.ExecuteNonQueryAsync(stoppingToken).ConfigureAwait(false);
                    }

                    while (!stoppingToken.IsCancellationRequested)
                    {
                        while (await DispatchOnceAsync(stoppingToken).ConfigureAwait(false) == options.BatchSize)
                        {
                        }

                        // A notification ends the wait at once; without one the dispatcher looks again after the interval.
                        await listener.WaitAsync(options.PollInterval, stoppingToken).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or TimeoutException)
            {
                LogUnavailable(logger, exception);
            }

            if (!await PauseAsync(stoppingToken).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    // The wait before trying the database again. False when the host stops during it, which ends the service
    // normally rather than as cancelled.
    private async Task<bool> PauseAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(options.PollInterval, timeProvider, stoppingToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(persistence.ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(persistence.ApplicationRole))
        {
            var role = new NpgsqlCommand($"SET ROLE {SqlIdentifier.Require(persistence.ApplicationRole, nameof(persistence.ApplicationRole))}", connection);
            await using (role.ConfigureAwait(false))
            {
                await role.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return connection;
    }

    private async Task<List<ClaimedMessage>> ClaimAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var command = new NpgsqlCommand(Claim, connection, transaction);
        await using (command.ConfigureAwait(false))
        {
            command.Parameters.AddWithValue("now", now);
            command.Parameters.AddWithValue("batch", options.BatchSize);
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                var claimed = new List<ClaimedMessage>();
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    claimed.Add(new ClaimedMessage(
                        reader.GetGuid(0),
                        reader.GetString(1),
                        reader.GetString(2),
                        await reader.IsDBNullAsync(3, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(3),
                        reader.GetString(4),
                        await reader.IsDBNullAsync(5, cancellationToken).ConfigureAwait(false) ? null : WorkspaceId.FromGuid(reader.GetGuid(5)),
                        await reader.IsDBNullAsync(6, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(6),
                        await reader.GetFieldValueAsync<DateTimeOffset>(7, cancellationToken).ConfigureAwait(false),
                        reader.GetInt32(8)));
                }

                return claimed;
            }
        }
    }

    private Task SendAsync(ClaimedMessage message, CancellationToken cancellationToken)
    {
        if (message.Kind == OutboxMessage.AuditKind)
        {
            var record = JsonSerializer.Deserialize<PrismRag.Abstractions.Hosting.KnowledgeAuditRecord>(message.Payload, OutboxJson.Options)
                ?? throw new InvalidDataException($"Outbox message {message.Id} holds no audit record.");
            // A dispatcher made without a sink, as some tests make one, has nowhere to write: the record is let go.
            return audit is null ? Task.CompletedTask : audit.WriteAsync(record, cancellationToken).AsTask();
        }

        if (message.Kind == OutboxMessage.JobKind)
        {
            var scheduled = JsonSerializer.Deserialize<ScheduledJob>(message.Payload, OutboxJson.Options)
                ?? throw new InvalidDataException($"Outbox message {message.Id} holds no job.");
            return queue.EnqueueAsync(scheduled.Job, scheduled.Options, cancellationToken);
        }

        return bus.PublishAsync(
            new IntegrationEvent
            {
                Id = message.Id.ToString(),
                Type = message.Type,
                OccurredAt = message.OccurredAt,
                Payload = message.Payload,
                Workspace = message.Workspace,
                TraceParent = message.TraceParent,
            },
            cancellationToken);
    }

    private TimeSpan Backoff(int attempt)
    {
        var delay = options.RetryDelay * Math.Pow(2, Math.Min(attempt - 1, 30));
        return delay < options.MaximumRetryDelay ? delay : options.MaximumRetryDelay;
    }

    private static string Truncate(string text) => text.Length <= 2000 ? text : text[..2000];

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        await using (command.ConfigureAwait(false))
        {
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Outbox message {MessageId} ({Type}) could not be sent, attempt {Attempt}")]
    private static partial void LogFailed(ILogger logger, Guid messageId, string type, int attempt, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "The outbox dispatcher cannot reach the database; it tries again after the poll interval")]
    private static partial void LogUnavailable(ILogger logger, Exception exception);

    private sealed record ClaimedMessage(Guid Id, string Kind, string Type, string? Destination, string Payload, WorkspaceId? Workspace, string? TraceParent, DateTimeOffset OccurredAt, int Attempts);
}
