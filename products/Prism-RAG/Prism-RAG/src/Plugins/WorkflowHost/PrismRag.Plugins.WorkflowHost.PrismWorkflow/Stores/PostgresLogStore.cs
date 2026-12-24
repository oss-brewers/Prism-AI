using Npgsql;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;

/// <summary>
/// Prism Workflow's instance logs on PostgreSQL (table <c>prism_workflow.logs</c>): oldest first, entries logged in one instant in
/// the order they were written, at most a thousand a query.
/// </summary>
public sealed class PostgresLogStore(PrismWorkflowDatabase database) : ILogStore
{
    /// <inheritdoc />
    public async ValueTask AppendAsync(InstanceLogEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await database.ExecuteAsync(
            """
            INSERT INTO prism_workflow.logs (instance_id, tenant_id, sequence, level, executor_id, superstep, message, exception_type, stack_trace, trace_id, logged_at)
            SELECT @instance, (SELECT tenant_id FROM prism_workflow.instances WHERE instance_id = @instance), @sequence, @level, @executor, @superstep, @message, @type, @stack, @trace, @at
            """,
            cancellationToken,
            ("instance", entry.InstanceId),
            ("sequence", entry.Sequence),
            ("level", entry.Level),
            ("executor", entry.ExecutorId),
            ("superstep", entry.Superstep),
            ("message", entry.Message),
            ("type", entry.ExceptionType),
            ("stack", entry.StackTrace),
            ("trace", entry.TraceId),
            ("at", entry.LoggedAt)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<InstanceLogEntry>> QueryAsync(string instanceId, string? level, string? executorId, int limit, CancellationToken cancellationToken)
    {
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = PrismWorkflowDatabase.Command(
                connection,
                """
                SELECT instance_id, sequence, level, executor_id, superstep, message, exception_type, stack_trace, trace_id, logged_at
                FROM prism_workflow.logs
                WHERE instance_id = @instance AND (@level IS NULL OR lower(level) = lower(@level)) AND (@executor IS NULL OR executor_id = @executor)
                ORDER BY logged_at, id
                LIMIT @limit
                """,
                ("instance", instanceId),
                ("level", string.IsNullOrEmpty(level) ? null : level),
                ("executor", string.IsNullOrEmpty(executorId) ? null : executorId),
                ("limit", Math.Clamp(limit, 1, 1000)));
            command.Parameters["level"].NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text;
            command.Parameters["executor"].NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text;
            await using (command.ConfigureAwait(false))
            {
                var entries = new List<InstanceLogEntry>();
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        entries.Add(new InstanceLogEntry
                        {
                            InstanceId = reader.GetString(0),
                            Sequence = reader.GetInt64(1),
                            Level = reader.GetString(2),
                            ExecutorId = await TextAsync(reader, 3, cancellationToken).ConfigureAwait(false),
                            Superstep = await reader.IsDBNullAsync(4, cancellationToken).ConfigureAwait(false) ? null : reader.GetInt32(4),
                            Message = reader.GetString(5),
                            ExceptionType = await TextAsync(reader, 6, cancellationToken).ConfigureAwait(false),
                            StackTrace = await TextAsync(reader, 7, cancellationToken).ConfigureAwait(false),
                            TraceId = await TextAsync(reader, 8, cancellationToken).ConfigureAwait(false),
                            LoggedAt = await reader.GetFieldValueAsync<DateTimeOffset>(9, cancellationToken).ConfigureAwait(false),
                        });
                    }
                }

                return entries;
            }
        }
    }

    private static async Task<string?> TextAsync(NpgsqlDataReader reader, int ordinal, CancellationToken cancellationToken) =>
        await reader.IsDBNullAsync(ordinal, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(ordinal);
}

/// <summary>Prism Workflow's audit trail on PostgreSQL (table <c>prism_workflow.audit</c>): newest first, the instance filtered before the limit.</summary>
public sealed class PostgresAuditStore(PrismWorkflowDatabase database) : IAuditStore
{
    /// <inheritdoc />
    public async ValueTask WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await database.ExecuteAsync(
            """
            INSERT INTO prism_workflow.audit (instance_id, tenant_id, action, approval_id, actor_id, reason, detail, occurred_at)
            SELECT @instance, (SELECT tenant_id FROM prism_workflow.instances WHERE instance_id = @instance), @action, @approval, @actor, @reason, @detail, @at
            """,
            cancellationToken,
            ("instance", entry.InstanceId),
            ("action", entry.Action),
            ("approval", entry.ApprovalId),
            ("actor", entry.ActorId),
            ("reason", entry.Reason),
            ("detail", entry.Detail),
            ("at", entry.OccurredAt)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<AuditEntry>> QueryAsync(string? instanceId, int limit, CancellationToken cancellationToken)
    {
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = PrismWorkflowDatabase.Command(
                connection,
                """
                SELECT action, instance_id, approval_id, actor_id, reason, detail, occurred_at
                FROM prism_workflow.audit
                WHERE (@instance IS NULL OR instance_id = @instance)
                ORDER BY occurred_at DESC, id DESC
                LIMIT @limit
                """,
                ("instance", string.IsNullOrEmpty(instanceId) ? null : instanceId),
                ("limit", Math.Clamp(limit, 1, 1000)));
            command.Parameters["instance"].NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text;
            await using (command.ConfigureAwait(false))
            {
                var entries = new List<AuditEntry>();
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        entries.Add(new AuditEntry
                        {
                            Action = reader.GetString(0),
                            InstanceId = await reader.IsDBNullAsync(1, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(1),
                            ApprovalId = await reader.IsDBNullAsync(2, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(2),
                            ActorId = reader.GetString(3),
                            Reason = await reader.IsDBNullAsync(4, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(4),
                            Detail = await reader.IsDBNullAsync(5, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(5),
                            OccurredAt = await reader.GetFieldValueAsync<DateTimeOffset>(6, cancellationToken).ConfigureAwait(false),
                        });
                    }
                }

                return entries;
            }
        }
    }
}
