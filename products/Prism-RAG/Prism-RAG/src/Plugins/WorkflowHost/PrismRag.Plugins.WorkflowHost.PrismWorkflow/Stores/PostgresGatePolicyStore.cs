using System.Text.Json;
using Npgsql;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;

/// <summary>
/// Prism Workflow's gate policies on PostgreSQL (table <c>prism_workflow.gate_policies</c>), keyed without regard to case by tenant,
/// workflow, version, instance and executor. A host-wide policy has the empty tenant and no instance, an instance
/// override the instance's own tenant. Resolution order: the instance's override, the tenant's policy, the host-wide
/// policy.
/// </summary>
public sealed class PostgresGatePolicyStore(PrismWorkflowDatabase database) : IGatePolicyStore
{
    /// <inheritdoc />
    public async ValueTask<ApprovalGate?> FindAsync(string? tenantId, string workflowName, string workflowVersion, string executorId, string? instanceId, CancellationToken cancellationToken)
    {
        if (instanceId is { Length: > 0 }
            && await ReadAsync("lower(instance_id) = lower(@instance) AND lower(executor_id) = lower(@executor)", cancellationToken, ("instance", instanceId), ("executor", executorId)).ConfigureAwait(false) is [var (_, overridden), ..])
        {
            return overridden;
        }

        if (tenantId is { Length: > 0 }
            && await ReadAsync(ScopeFilter + " AND lower(executor_id) = lower(@executor)", cancellationToken, Scope(tenantId, workflowName, workflowVersion, ("executor", executorId))).ConfigureAwait(false) is [var (_, tenantGate), ..])
        {
            return tenantGate;
        }

        return await ReadAsync(ScopeFilter + " AND lower(executor_id) = lower(@executor)", cancellationToken, Scope(null, workflowName, workflowVersion, ("executor", executorId))).ConfigureAwait(false) is [var (_, gate), ..] ? gate : null;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<string, ApprovalGate>> ListAsync(string? tenantId, string workflowName, string workflowVersion, CancellationToken cancellationToken) =>
        (await ReadAsync(ScopeFilter, cancellationToken, Scope(tenantId, workflowName, workflowVersion)).ConfigureAwait(false))
            .ToDictionary(policy => policy.ExecutorId, policy => policy.Gate, StringComparer.Ordinal);

    /// <inheritdoc />
    public async ValueTask SetAsync(string? tenantId, string workflowName, string workflowVersion, string executorId, ApprovalGate gate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gate);
        await database.ExecuteAsync(
            """
            INSERT INTO prism_workflow.gate_policies (tenant_id, workflow_name, workflow_version, instance_id, executor_id, gate_json)
            VALUES (@tenant, @name, @version, '', @executor, @gate)
            ON CONFLICT (lower(tenant_id), lower(workflow_name), lower(workflow_version), lower(instance_id), lower(executor_id))
            DO UPDATE SET gate_json = EXCLUDED.gate_json
            """,
            cancellationToken,
            ("tenant", tenantId ?? string.Empty),
            ("name", workflowName),
            ("version", workflowVersion),
            ("executor", executorId),
            ("gate", JsonSerializer.Serialize(gate))).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<bool> RemoveAsync(string? tenantId, string workflowName, string workflowVersion, string executorId, CancellationToken cancellationToken) =>
        await database.ExecuteAsync(
            $"DELETE FROM prism_workflow.gate_policies WHERE {ScopeFilter} AND lower(executor_id) = lower(@executor)",
            cancellationToken,
            Scope(tenantId, workflowName, workflowVersion, ("executor", executorId))).ConfigureAwait(false) > 0;

    /// <inheritdoc />
    public async ValueTask SetInstanceOverrideAsync(string instanceId, string executorId, ApprovalGate gate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gate);

        // The override belongs to the instance's tenant, so that it is isolated with the instance.
        await database.ExecuteAsync(
            """
            INSERT INTO prism_workflow.gate_policies (tenant_id, workflow_name, workflow_version, instance_id, executor_id, gate_json)
            VALUES (COALESCE((SELECT tenant_id FROM prism_workflow.instances WHERE instance_id = @instance), ''), '', '', @instance, @executor, @gate)
            ON CONFLICT (lower(tenant_id), lower(workflow_name), lower(workflow_version), lower(instance_id), lower(executor_id))
            DO UPDATE SET gate_json = EXCLUDED.gate_json
            """,
            cancellationToken,
            ("instance", instanceId),
            ("executor", executorId),
            ("gate", JsonSerializer.Serialize(gate))).ConfigureAwait(false);
    }

    private const string ScopeFilter = "lower(tenant_id) = lower(@tenant) AND lower(workflow_name) = lower(@name) AND lower(workflow_version) = lower(@version) AND instance_id = ''";

    private static (string, object?)[] Scope(string? tenantId, string workflowName, string workflowVersion, params (string, object?)[] more) =>
        [("tenant", tenantId ?? string.Empty), ("name", workflowName), ("version", workflowVersion), .. more];

    private async Task<List<(string ExecutorId, ApprovalGate Gate)>> ReadAsync(string filter, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = PrismWorkflowDatabase.Command(connection, $"SELECT executor_id, gate_json FROM prism_workflow.gate_policies WHERE {filter}", parameters);
            await using (command.ConfigureAwait(false))
            {
                var policies = new List<(string, ApprovalGate)>();
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        policies.Add((reader.GetString(0), JsonSerializer.Deserialize<ApprovalGate>(reader.GetString(1))!));
                    }
                }

                return policies;
            }
        }
    }
}

/// <summary>
/// Prism Workflow's request-port requests on PostgreSQL (table <c>prism_workflow.requests</c>), keyed by instance and request id. A
/// second raise keeps the first record; an answer is a compare-and-set on the pending state, so of concurrent answers
/// exactly one is accepted.
/// </summary>
public sealed class PostgresExternalRequestStore(PrismWorkflowDatabase database) : IExternalRequestStore
{
    private const string Columns = "instance_id, request_id, tenant_id, port_id, request_json, response_type, state, response_json, answered_by, created_at, answered_at";

    /// <inheritdoc />
    public async ValueTask<ExternalRequestRecord> AddAsync(ExternalRequestRecord request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await database.ExecuteAsync(
            $"""
            INSERT INTO prism_workflow.requests ({Columns})
            VALUES (@instance, @request, @tenant, @port, @json, @type, @state, NULL, NULL, @created, NULL)
            ON CONFLICT (instance_id, request_id) DO NOTHING
            """,
            cancellationToken,
            ("instance", request.InstanceId),
            ("request", request.RequestId),
            ("tenant", request.TenantId),
            ("port", request.PortId),
            ("json", request.RequestJson),
            ("type", request.ResponseType),
            ("state", request.State.ToString()),
            ("created", request.CreatedAt)).ConfigureAwait(false);
        return await GetAsync(request.InstanceId, request.RequestId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Request '{request.RequestId}' of '{request.InstanceId}' could not be recorded.");
    }

    /// <inheritdoc />
    public async ValueTask<ExternalRequestRecord?> GetAsync(string instanceId, string requestId, CancellationToken cancellationToken) =>
        (await ReadAsync("instance_id = @instance AND request_id = @request", cancellationToken, ("instance", instanceId), ("request", requestId)).ConfigureAwait(false)).SingleOrDefault();

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ExternalRequestRecord>> ListForInstanceAsync(string instanceId, CancellationToken cancellationToken) =>
        await ReadAsync("instance_id = @instance ORDER BY created_at, request_id", cancellationToken, ("instance", instanceId)).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<bool> TryAnswerAsync(string instanceId, string requestId, string responseJson, string answeredBy, DateTimeOffset answeredAt, CancellationToken cancellationToken) =>
        await database.ExecuteAsync(
            """
            UPDATE prism_workflow.requests SET state = 'Answered', response_json = @response, answered_by = @by, answered_at = @at
            WHERE instance_id = @instance AND request_id = @request AND state = 'Pending'
            """,
            cancellationToken,
            ("response", responseJson),
            ("by", answeredBy),
            ("at", answeredAt),
            ("instance", instanceId),
            ("request", requestId)).ConfigureAwait(false) > 0;

    /// <inheritdoc />
    public async ValueTask CancelForInstanceAsync(string instanceId, CancellationToken cancellationToken) =>
        await database.ExecuteAsync(
            "UPDATE prism_workflow.requests SET state = 'Cancelled' WHERE instance_id = @instance AND state = 'Pending'",
            cancellationToken,
            ("instance", instanceId)).ConfigureAwait(false);

    private async Task<List<ExternalRequestRecord>> ReadAsync(string filter, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = PrismWorkflowDatabase.Command(connection, $"SELECT {Columns} FROM prism_workflow.requests WHERE {filter}", parameters);
            await using (command.ConfigureAwait(false))
            {
                var requests = new List<ExternalRequestRecord>();
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        requests.Add(new ExternalRequestRecord
                        {
                            InstanceId = reader.GetString(0),
                            RequestId = reader.GetString(1),
                            TenantId = reader.GetString(2),
                            PortId = reader.GetString(3),
                            RequestJson = await TextAsync(reader, 4, cancellationToken).ConfigureAwait(false),
                            ResponseType = await TextAsync(reader, 5, cancellationToken).ConfigureAwait(false),
                            State = Enum.Parse<ExternalRequestState>(reader.GetString(6)),
                            ResponseJson = await TextAsync(reader, 7, cancellationToken).ConfigureAwait(false),
                            AnsweredBy = await TextAsync(reader, 8, cancellationToken).ConfigureAwait(false),
                            CreatedAt = await reader.GetFieldValueAsync<DateTimeOffset>(9, cancellationToken).ConfigureAwait(false),
                            AnsweredAt = await reader.IsDBNullAsync(10, cancellationToken).ConfigureAwait(false) ? null : await reader.GetFieldValueAsync<DateTimeOffset>(10, cancellationToken).ConfigureAwait(false),
                        });
                    }
                }

                return requests;
            }
        }
    }

    private static async Task<string?> TextAsync(NpgsqlDataReader reader, int ordinal, CancellationToken cancellationToken) =>
        await reader.IsDBNullAsync(ordinal, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(ordinal);
}
