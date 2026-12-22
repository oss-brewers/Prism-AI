using System.Globalization;
using System.Runtime.CompilerServices;
using Npgsql;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;

/// <summary>
/// Prism Workflow's event log on PostgreSQL (table <c>prism_workflow.events</c>), keyed by instance and sequence. A batch is
/// appended in one transaction under an advisory lock on its instance, so concurrent appends never interleave inside
/// one. An event whose sequence is already taken — two replicas writing for one instance at once, a run and a cancel —
/// is stored after the last one rather than lost or refused, so the log of an instance stays gap-free and unique.
/// </summary>
public sealed class PostgresEventStore(PrismWorkflowDatabase database) : IEventStore
{
    private const string Columns = "instance_id, sequence, tenant_id, event_type, executor_id, superstep, payload_json, trace_id, workflow_name, occurred_at";

    /// <inheritdoc />
    public async ValueTask AppendBatchAsync(IReadOnlyList<EventEnvelope> events, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (events.Count == 0)
        {
            return;
        }

        var connection = await database.OpenAsync(cancellationToken, events[0].TenantId).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                foreach (var instance in events.Select(envelope => envelope.InstanceId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                {
                    var lockCommand = PrismWorkflowDatabase.Command(connection, "SELECT pg_advisory_xact_lock(hashtextextended('prism_workflow.events:' || @instance, 0))", ("instance", instance));
                    await using (lockCommand.ConfigureAwait(false))
                    {
                        await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }
                }

                foreach (var envelope in events)
                {
                    var insert = PrismWorkflowDatabase.Command(
                        connection,
                        $"""
                        INSERT INTO prism_workflow.events ({Columns})
                        VALUES (@instance, @sequence, @tenant, @type, @executor, @superstep, @payload, @trace, @workflow, @at)
                        ON CONFLICT (instance_id, sequence) DO NOTHING
                        """,
                        Parameters(envelope, envelope.Sequence));
                    await using (insert.ConfigureAwait(false))
                    {
                        if (await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0)
                        {
                            continue;
                        }
                    }

                    var after = PrismWorkflowDatabase.Command(
                        connection,
                        $"""
                        INSERT INTO prism_workflow.events ({Columns})
                        SELECT @instance, COALESCE(MAX(sequence), 0) + 1, @tenant, @type, @executor, @superstep, @payload, @trace, @workflow, @at
                        FROM prism_workflow.events WHERE instance_id = @instance
                        """,
                        Parameters(envelope, envelope.Sequence));
                    await using (after.ConfigureAwait(false))
                    {
                        await after.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<Page<EventEnvelope>> QueryAsync(EventQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var filters = "instance_id = @instance AND sequence > @from";
        var parameters = new List<(string, object?)> { ("instance", query.InstanceId), ("from", query.FromExclusive) };
        if (query.ToInclusive is { } to)
        {
            filters += " AND sequence <= @to";
            parameters.Add(("to", to));
        }

        if (query.Types is { Count: > 0 } types)
        {
            filters += " AND event_type = ANY(@types)";
            parameters.Add(("types", types.ToArray()));
        }

        var limit = Math.Clamp(query.Limit, 1, 1000);
        parameters.Add(("limit", limit));
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            int total;
            var count = PrismWorkflowDatabase.Command(connection, $"SELECT count(*) FROM prism_workflow.events WHERE {filters}", [.. parameters]);
            await using (count.ConfigureAwait(false))
            {
                total = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            var page = PrismWorkflowDatabase.Command(connection, $"SELECT {Columns} FROM prism_workflow.events WHERE {filters} ORDER BY sequence LIMIT @limit", [.. parameters]);
            await using (page.ConfigureAwait(false))
            {
                var items = await ReadAsync(page, cancellationToken).ConfigureAwait(false);
                var cursor = items.Count < total ? items[^1].Sequence.ToString(CultureInfo.InvariantCulture) : null;
                return new Page<EventEnvelope>(items, total, cursor);
            }
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<EventEnvelope> ReadAsync(string instanceId, long fromExclusive, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var after = fromExclusive;
        while (true)
        {
            var page = await QueryAsync(new EventQuery(instanceId, after, Limit: 500), cancellationToken).ConfigureAwait(false);
            foreach (var envelope in page.Items)
            {
                yield return envelope;
                after = envelope.Sequence;
            }

            if (page.NextCursor is null)
            {
                yield break;
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<long> MaxSequenceAsync(string instanceId, CancellationToken cancellationToken)
    {
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = PrismWorkflowDatabase.Command(connection, "SELECT COALESCE(MAX(sequence), 0) FROM prism_workflow.events WHERE instance_id = @instance", ("instance", instanceId));
            await using (command.ConfigureAwait(false))
            {
                return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }
        }
    }

    private static (string, object?)[] Parameters(EventEnvelope envelope, long sequence) =>
    [
        ("instance", envelope.InstanceId),
        ("sequence", sequence),
        ("tenant", envelope.TenantId),
        ("type", envelope.EventType),
        ("executor", envelope.ExecutorId),
        ("superstep", envelope.Superstep),
        ("payload", envelope.PayloadJson),
        ("trace", envelope.TraceId),
        ("workflow", envelope.WorkflowName),
        ("at", envelope.OccurredAt),
    ];

    private static async Task<List<EventEnvelope>> ReadAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        var events = new List<EventEnvelope>();
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                events.Add(new EventEnvelope
                {
                    InstanceId = reader.GetString(0),
                    Sequence = reader.GetInt64(1),
                    TenantId = await reader.IsDBNullAsync(2, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(2),
                    EventType = reader.GetString(3),
                    ExecutorId = await reader.IsDBNullAsync(4, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(4),
                    Superstep = await reader.IsDBNullAsync(5, cancellationToken).ConfigureAwait(false) ? null : reader.GetInt32(5),
                    PayloadJson = reader.GetString(6),
                    TraceId = await reader.IsDBNullAsync(7, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(7),
                    WorkflowName = await reader.IsDBNullAsync(8, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(8),
                    OccurredAt = await reader.GetFieldValueAsync<DateTimeOffset>(9, cancellationToken).ConfigureAwait(false),
                });
            }
        }

        return events;
    }
}
