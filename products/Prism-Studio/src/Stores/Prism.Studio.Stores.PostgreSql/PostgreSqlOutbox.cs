using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NpgsqlTypes;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Messaging;
using Prism.Studio.Infrastructure.Tenancy;

namespace Prism.Studio.Stores.PostgreSql;

/// <summary>Writes an integration event in the transaction of the change it announces: it is delivered if and only if that transaction commits.</summary>
public sealed class OutboxWriter(TimeProvider time)
{
    /// <summary>Writes the event into <paramref name="transaction"/>, for the ambient workspace, or the transaction's own when no scope names one. Returns its identifier.</summary>
    public async ValueTask<Guid> WriteAsync(StudioTransaction transaction, string type, JsonElement payload, string? traceParent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        var id = Guid.CreateVersion7(time.GetUtcNow());
        var now = time.GetUtcNow();
        await using var insert = transaction.Command("""
            INSERT INTO prism_studio.outbox_messages (id, workspace_id, type, payload, occurred_at, trace_parent, available_at)
            VALUES (@id, coalesce(@workspace::text, prism_studio.current_workspace()), @type, @payload, @now, @trace, @now)
            """);
        insert.Parameters.AddWithValue("id", id);
        insert.Parameters.AddWithValue("workspace", (object?)WorkspaceScope.CurrentWorkspace?.Value ?? DBNull.Value);
        insert.Parameters.AddWithValue("type", type);
        insert.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, payload.GetRawText());
        insert.Parameters.AddWithValue("now", now);
        insert.Parameters.AddWithValue("trace", (object?)traceParent ?? DBNull.Value);
        await insert.ExecuteNonQueryAsync(ct);
        return id;
    }
}

/// <summary>Delivers pending integration events to their handlers, under the lease <c>outbox-dispatch</c> so that one instance delivers at a
/// time (L11, section 3). An event is marked delivered after every handler returned; a failure is retried with backoff.</summary>
public sealed partial class OutboxDispatcher(
    StudioDataSource source, ILeaseStore leases, IEnumerable<IIntegrationEventHandler> handlers, TimeProvider time, ILogger<OutboxDispatcher> logger) : BackgroundService
{
    /// <summary>The lease's name.</summary>
    public const string LeaseName = "outbox-dispatch";

    private readonly string _holder = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";
    private readonly IReadOnlyList<IIntegrationEventHandler> _handlers = [.. handlers];

    /// <summary>How long to wait between passes when nothing was pending.</summary>
    public TimeSpan Period { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Delivers one batch of pending events, if this instance holds the lease. Returns how many were delivered.</summary>
    public async Task<int> DispatchOnceAsync(CancellationToken ct)
    {
        if (!await leases.TryAcquireAsync(LeaseName, _holder, Period * 3, ct))
        {
            return 0;
        }

        var delivered = 0;
        var now = time.GetUtcNow();
        await using var tx = await source.BeginInfrastructureAsync(ct);
        var batch = new List<OutboxMessage>();
        await using (var read = tx.Command("""
            SELECT id, type, payload::text, workspace_id, occurred_at, trace_parent FROM prism_studio.outbox_messages
             WHERE delivered_at IS NULL AND available_at <= @now ORDER BY occurred_at, id LIMIT 100 FOR UPDATE SKIP LOCKED
            """))
        {
            read.Parameters.AddWithValue("now", now);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var payload = JsonElement.Parse(reader.GetString(2));
                batch.Add(new OutboxMessage(reader.GetGuid(0), reader.GetString(1), payload, reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.GetFieldValue<DateTimeOffset>(4))
                { TraceParent = reader.IsDBNull(5) ? null : reader.GetString(5) });
            }
        }

        foreach (var message in batch)
        {
            try
            {
                foreach (var handler in _handlers.Where(h => h.Types.Contains(message.Type)))
                {
                    await handler.HandleAsync(message, ct);
                }

                await using var done = tx.Command("UPDATE prism_studio.outbox_messages SET delivered_at = @now WHERE id = @id");
                done.Parameters.AddWithValue("now", time.GetUtcNow());
                done.Parameters.AddWithValue("id", message.Id);
                await done.ExecuteNonQueryAsync(ct);
                delivered++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, message.Type, message.Id, exception.GetType().Name);
                await using var retry = tx.Command("""
                    UPDATE prism_studio.outbox_messages
                       SET attempts = attempts + 1, last_error = @error,
                           available_at = @now + make_interval(secs => least(300, power(2, attempts + 1)))
                     WHERE id = @id
                    """);
                retry.Parameters.AddWithValue("error", exception.GetType().Name);
                retry.Parameters.AddWithValue("now", time.GetUtcNow());
                retry.Parameters.AddWithValue("id", message.Id);
                await retry.ExecuteNonQueryAsync(ct);
            }
        }

        await tx.CommitAsync(ct);
        return delivered;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            int delivered;
            try
            {
                delivered = await DispatchOnceAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogPassFailed(logger, exception.GetType().Name);
                delivered = 0;
            }

            if (delivered == 0)
            {
                await Task.Delay(Period, time, stoppingToken);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Delivering the outbox message {Type} {Id} failed ({Error}); it will be retried.")]
    private static partial void LogFailed(ILogger logger, string type, Guid id, string error);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "An outbox pass failed ({Error}).")]
    private static partial void LogPassFailed(ILogger logger, string error);
}

/// <summary>The inbox on <c>prism_studio.inbox_messages</c>: the consumer's record and its work commit together, or neither does.</summary>
public sealed class PostgreSqlInbox(StudioDataSource source, TimeProvider time) : IInbox
{
    /// <inheritdoc />
    public async ValueTask<bool> ProcessOnceAsync(string consumer, Guid messageId, Func<CancellationToken, ValueTask> work, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);
        ArgumentNullException.ThrowIfNull(work);
        await using var tx = await source.BeginAsync(ct);
        int rows;
        await using (var insert = tx.Command("""
            INSERT INTO prism_studio.inbox_messages (consumer, message_id, workspace_id, processed_at) VALUES (@consumer, @id, @workspace, @now)
            ON CONFLICT (consumer, message_id) DO NOTHING
            """))
        {
            insert.Parameters.AddWithValue("consumer", consumer);
            insert.Parameters.AddWithValue("id", messageId);
            insert.Parameters.AddWithValue("workspace", (object?)WorkspaceScope.CurrentWorkspace?.Value ?? DBNull.Value);
            insert.Parameters.AddWithValue("now", time.GetUtcNow());
            rows = await insert.ExecuteNonQueryAsync(ct);
        }

        if (rows == 0)
        {
            return false;
        }

        await work(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
