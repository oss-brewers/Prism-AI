using System.Globalization;
using System.Text;
using Npgsql;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;

/// <summary>
/// Prism Workflow's instances on PostgreSQL (table <c>prism_workflow.instances</c>). A transition is a compare-and-set on the status;
/// a claim takes claimable rows with <c>FOR UPDATE SKIP LOCKED</c>, so two claimers never take one instance; a lease is
/// renewed and released only by its owner; a terminal status is final unless the operator's revive asks otherwise.
/// </summary>
public sealed class PostgresInstanceStore(PrismWorkflowDatabase database, TimeProvider clock) : IInstanceStore
{
    private const string Columns = """
        instance_id, tenant_id, workflow_name, workflow_version, status, context_json, result_json, terminal_reason,
        attempt_count, max_attempts, next_retry_at, latest_checkpoint_id, lease_owner, lease_expires_at, correlation_id,
        idempotency_key, rerun_of_instance_id, cancellation_requested, created_at, started_at, completed_at, updated_at, version
        """;

    private const string Terminal = "('Completed', 'Failed', 'DeadStopped', 'Cancelled')";

    /// <inheritdoc />
    public async ValueTask<WorkflowInstance> CreateAsync(CreateInstanceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = clock.GetUtcNow();
        var connection = await database.OpenAsync(cancellationToken, request.TenantId).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = PrismWorkflowDatabase.Command(
                connection,
                $"""
                INSERT INTO prism_workflow.instances (instance_id, tenant_id, workflow_name, workflow_version, status, context_json, correlation_id,
                    idempotency_key, rerun_of_instance_id, max_attempts, created_at, updated_at, version)
                VALUES (@id, @tenant, @name, @version, 'Pending', @context, @correlation, @key, @rerun, @attempts, @now, @now, 1)
                RETURNING {Columns}
                """,
                ("id", request.InstanceId),
                ("tenant", request.TenantId),
                ("name", request.WorkflowName),
                ("version", request.WorkflowVersion),
                ("context", request.ContextJson),
                ("correlation", request.CorrelationId),
                ("key", request.IdempotencyKey),
                ("rerun", request.RerunOfInstanceId),
                ("attempts", request.MaxAttempts),
                ("now", now));
            await using (command.ConfigureAwait(false))
            {
                try
                {
                    return (await ReadAsync(command, cancellationToken).ConfigureAwait(false)).Single();
                }
                catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
                {
                    throw new InvalidOperationException(
                        $"Instance '{request.InstanceId}' already exists, or tenant '{request.TenantId}' already has an instance with idempotency key '{request.IdempotencyKey}'.",
                        exception);
                }
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<WorkflowInstance?> GetAsync(string instanceId, CancellationToken cancellationToken) =>
        (await QueryRowsAsync($"SELECT {Columns} FROM prism_workflow.instances WHERE instance_id = @id", cancellationToken, ("id", instanceId)).ConfigureAwait(false))
            .SingleOrDefault();

    /// <inheritdoc />
    public async ValueTask<WorkflowInstance?> FindByIdempotencyKeyAsync(string tenantId, string idempotencyKey, CancellationToken cancellationToken) =>
        (await QueryRowsAsync(
            $"SELECT {Columns} FROM prism_workflow.instances WHERE tenant_id = @tenant AND idempotency_key = @key",
            cancellationToken,
            ("tenant", tenantId),
            ("key", idempotencyKey)).ConfigureAwait(false)).SingleOrDefault();

    /// <inheritdoc />
    public async ValueTask<Page<WorkflowInstance>> QueryAsync(InstanceQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var filters = new List<string>();
        var parameters = new List<(string, object?)>();
        if (query.TenantId is { Length: > 0 } tenant)
        {
            filters.Add("tenant_id = @tenant");
            parameters.Add(("tenant", tenant));
        }

        if (query.Statuses is { Count: > 0 } statuses)
        {
            filters.Add("status = ANY(@statuses)");
            parameters.Add(("statuses", statuses.Select(status => status.ToString()).ToArray()));
        }

        if (query.WorkflowName is { Length: > 0 } name)
        {
            filters.Add("lower(workflow_name) = lower(@name)");
            parameters.Add(("name", name));
        }

        if (query.WorkflowVersion is { Length: > 0 } version)
        {
            filters.Add("lower(workflow_version) = lower(@version)");
            parameters.Add(("version", version));
        }

        if (query.CorrelationId is { Length: > 0 } correlation)
        {
            filters.Add("correlation_id = @correlation");
            parameters.Add(("correlation", correlation));
        }

        if (query.CreatedAfter is { } after)
        {
            filters.Add("created_at >= @after");
            parameters.Add(("after", after));
        }

        if (query.CreatedBefore is { } before)
        {
            filters.Add("created_at <= @before");
            parameters.Add(("before", before));
        }

        var where = filters.Count == 0 ? string.Empty : "WHERE " + string.Join(" AND ", filters);
        parameters.Add(("offset", Math.Max(0, query.Offset)));
        parameters.Add(("limit", Math.Max(0, query.Limit)));
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            long total;
            var count = PrismWorkflowDatabase.Command(connection, $"SELECT count(*) FROM prism_workflow.instances {where}", [.. parameters]);
            await using (count.ConfigureAwait(false))
            {
                total = Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            var page = PrismWorkflowDatabase.Command(
                connection,
                $"SELECT {Columns} FROM prism_workflow.instances {where} ORDER BY created_at DESC, instance_id OFFSET @offset LIMIT @limit",
                [.. parameters]);
            await using (page.ConfigureAwait(false))
            {
                return new Page<WorkflowInstance>(await ReadAsync(page, cancellationToken).ConfigureAwait(false), (int)total);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryTransitionAsync(string instanceId, InstanceStatus from, InstanceStatus to, Action<InstanceMutation>? mutate, CancellationToken cancellationToken)
    {
        var mutation = new InstanceMutation { Status = to };
        mutate?.Invoke(mutation);
        var (set, parameters) = SetClause(mutation, clock.GetUtcNow());
        parameters.Add(("id", instanceId));
        parameters.Add(("from", from.ToString()));
        return await database.ExecuteAsync(
            $"UPDATE prism_workflow.instances SET {set} WHERE instance_id = @id AND status = @from AND status NOT IN {Terminal}",
            cancellationToken,
            [.. parameters]).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public async ValueTask<bool> UpdateAsync(string instanceId, Action<InstanceMutation> mutate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        var mutation = new InstanceMutation();
        mutate(mutation);
        var (set, parameters) = SetClause(mutation, clock.GetUtcNow());
        parameters.Add(("id", instanceId));
        var guard = string.Empty;

        // Terminal states are final: a late writer may not move one, unless the operator's revive asks to.
        if (mutation.Status is { } target && !mutation.AllowTerminalTransition)
        {
            guard = $" AND (status NOT IN {Terminal} OR status = @target)";
            parameters.Add(("target", target.ToString()));
        }

        return await database.ExecuteAsync($"UPDATE prism_workflow.instances SET {set} WHERE instance_id = @id{guard}", cancellationToken, [.. parameters]).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<WorkflowInstance>> ClaimAsync(string replicaId, int max, TimeSpan leaseDuration, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (max <= 0)
        {
            return [];
        }

        // An active instance whose lease ran out or was handed back is unowned and recoverable; a parked one only when a
        // replica died holding it, since a decision or an answer wakes it to Dispatchable first.
        var claimed = await QueryRowsAsync(
            $"""
            WITH candidates AS (
                SELECT instance_id FROM prism_workflow.instances
                WHERE status NOT IN {Terminal}
                  AND (lease_expires_at IS NULL OR lease_expires_at <= @now)
                  AND (status IN ('Pending', 'Dispatchable', 'Running')
                       OR (status = 'RetryScheduled' AND (next_retry_at IS NULL OR next_retry_at <= @now))
                       OR (status IN ('AwaitingInput', 'AwaitingApproval', 'Suspended') AND lease_expires_at IS NOT NULL))
                ORDER BY created_at, instance_id
                LIMIT @max
                FOR UPDATE SKIP LOCKED)
            UPDATE prism_workflow.instances i SET
                lease_owner = @replica,
                lease_expires_at = @until,
                status = CASE WHEN i.status IN ('Pending', 'RetryScheduled', 'Dispatchable') THEN 'Running' ELSE i.status END,
                next_retry_at = CASE WHEN i.status IN ('RetryScheduled', 'Dispatchable') THEN NULL ELSE i.next_retry_at END,
                started_at = COALESCE(i.started_at, @now),
                updated_at = @now,
                version = i.version + 1
            FROM candidates c
            WHERE i.instance_id = c.instance_id
            RETURNING {Prefixed("i")}
            """,
            cancellationToken,
            ("now", now),
            ("max", max),
            ("replica", replicaId),
            ("until", now + leaseDuration)).ConfigureAwait(false);
        return [.. claimed.OrderBy(instance => instance.CreatedAt).ThenBy(instance => instance.InstanceId, StringComparer.Ordinal)];
    }

    /// <inheritdoc />
    public async ValueTask<bool> RenewLeaseAsync(string instanceId, string replicaId, TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return await database.ExecuteAsync(
            "UPDATE prism_workflow.instances SET lease_expires_at = @until, updated_at = @now, version = version + 1 WHERE instance_id = @id AND lease_owner = @replica",
            cancellationToken,
            ("until", now + leaseDuration),
            ("now", now),
            ("id", instanceId),
            ("replica", replicaId)).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc />
    public async ValueTask ReleaseLeaseAsync(string instanceId, string replicaId, CancellationToken cancellationToken) =>
        await database.ExecuteAsync(
            "UPDATE prism_workflow.instances SET lease_owner = NULL, lease_expires_at = NULL, updated_at = @now, version = version + 1 WHERE instance_id = @id AND lease_owner = @replica",
            cancellationToken,
            ("now", clock.GetUtcNow()),
            ("id", instanceId),
            ("replica", replicaId)).ConfigureAwait(false);

    // The columns, each prefixed with the alias, for a RETURNING after a join.
    private static string Prefixed(string alias) =>
        string.Join(", ", Columns.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(column => $"{alias}.{column}"));

    // The SET list of a mutation: a null field is left as it is, as the in-memory store applies one.
    private static (string Set, List<(string Name, object? Value)> Parameters) SetClause(InstanceMutation mutation, DateTimeOffset now)
    {
        var set = new StringBuilder("updated_at = @now, version = version + 1");
        var parameters = new List<(string Name, object? Value)> { ("now", now) };

        void Add(string column, string name, object? value)
        {
            set.Append(CultureInfo.InvariantCulture, $", {column} = @{name}");
            parameters.Add((name, value));
        }

        if (mutation.Status is { } status)
        {
            Add("status", "status", status.ToString());
        }

        if (mutation.ResultJson is { } result)
        {
            Add("result_json", "result", result);
        }

        if (mutation.TerminalReason is { } reason)
        {
            Add("terminal_reason", "reason", reason);
        }

        if (mutation.AttemptCount is { } attempts)
        {
            Add("attempt_count", "attempts", attempts);
        }

        if (mutation.ClearNextRetryAt)
        {
            set.Append(", next_retry_at = NULL");
        }
        else if (mutation.NextRetryAt is { } retry)
        {
            Add("next_retry_at", "retry", retry);
        }

        if (mutation.LatestCheckpointId is { } checkpoint)
        {
            Add("latest_checkpoint_id", "checkpoint", checkpoint);
        }

        if (mutation.ClearLease)
        {
            set.Append(", lease_owner = NULL, lease_expires_at = NULL");
        }
        else
        {
            if (mutation.LeaseOwner is { } owner)
            {
                Add("lease_owner", "owner", owner);
            }

            if (mutation.LeaseExpiresAt is { } expires)
            {
                Add("lease_expires_at", "expires", expires);
            }
        }

        if (mutation.StartedAt is { } started)
        {
            Add("started_at", "started", started);
        }

        if (mutation.ClearCompletedAt)
        {
            set.Append(", completed_at = NULL");
        }
        else if (mutation.CompletedAt is { } completed)
        {
            Add("completed_at", "completed", completed);
        }

        if (mutation.CancellationRequested is { } cancellation)
        {
            Add("cancellation_requested", "cancellation", cancellation);
        }

        return (set.ToString(), parameters);
    }

    private async Task<List<WorkflowInstance>> QueryRowsAsync(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = PrismWorkflowDatabase.Command(connection, sql, parameters);
            await using (command.ConfigureAwait(false))
            {
                return await ReadAsync(command, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task<List<WorkflowInstance>> ReadAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        var instances = new List<WorkflowInstance>();
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                instances.Add(new WorkflowInstance
                {
                    InstanceId = reader.GetString(0),
                    TenantId = reader.GetString(1),
                    WorkflowName = reader.GetString(2),
                    WorkflowVersion = reader.GetString(3),
                    Status = Enum.Parse<InstanceStatus>(reader.GetString(4)),
                    ContextJson = await TextAsync(reader, 5, cancellationToken).ConfigureAwait(false),
                    ResultJson = await TextAsync(reader, 6, cancellationToken).ConfigureAwait(false),
                    TerminalReason = await TextAsync(reader, 7, cancellationToken).ConfigureAwait(false),
                    AttemptCount = reader.GetInt32(8),
                    MaxAttempts = reader.GetInt32(9),
                    NextRetryAt = await AtAsync(reader, 10, cancellationToken).ConfigureAwait(false),
                    LatestCheckpointId = await TextAsync(reader, 11, cancellationToken).ConfigureAwait(false),
                    LeaseOwner = await TextAsync(reader, 12, cancellationToken).ConfigureAwait(false),
                    LeaseExpiresAt = await AtAsync(reader, 13, cancellationToken).ConfigureAwait(false),
                    CorrelationId = await TextAsync(reader, 14, cancellationToken).ConfigureAwait(false),
                    IdempotencyKey = await TextAsync(reader, 15, cancellationToken).ConfigureAwait(false),
                    RerunOfInstanceId = await TextAsync(reader, 16, cancellationToken).ConfigureAwait(false),
                    CancellationRequested = reader.GetBoolean(17),
                    CreatedAt = await reader.GetFieldValueAsync<DateTimeOffset>(18, cancellationToken).ConfigureAwait(false),
                    StartedAt = await AtAsync(reader, 19, cancellationToken).ConfigureAwait(false),
                    CompletedAt = await AtAsync(reader, 20, cancellationToken).ConfigureAwait(false),
                    UpdatedAt = await reader.GetFieldValueAsync<DateTimeOffset>(21, cancellationToken).ConfigureAwait(false),
                    Version = reader.GetInt64(22),
                });
            }
        }

        return instances;
    }

    private static async Task<string?> TextAsync(NpgsqlDataReader reader, int ordinal, CancellationToken cancellationToken) =>
        await reader.IsDBNullAsync(ordinal, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(ordinal);

    private static async Task<DateTimeOffset?> AtAsync(NpgsqlDataReader reader, int ordinal, CancellationToken cancellationToken) =>
        await reader.IsDBNullAsync(ordinal, cancellationToken).ConfigureAwait(false) ? null : await reader.GetFieldValueAsync<DateTimeOffset>(ordinal, cancellationToken).ConfigureAwait(false);
}
