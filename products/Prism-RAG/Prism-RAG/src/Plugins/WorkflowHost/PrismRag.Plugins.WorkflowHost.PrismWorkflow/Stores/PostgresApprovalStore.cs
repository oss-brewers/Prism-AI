using System.Text.Json;
using Npgsql;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;

/// <summary>
/// Prism Workflow's approvals on PostgreSQL (tables <c>prism_workflow.approvals</c> and <c>prism_workflow.approval_decisions</c>). A vote
/// is recorded under a lock on its approval: one vote a decider, none once the approval has left Pending, and the
/// decision that closes it is taken once.
/// </summary>
public sealed class PostgresApprovalStore(PrismWorkflowDatabase database) : IApprovalStore
{
    /// <inheritdoc />
    public async ValueTask<ApprovalRequest> CreateAsync(ApprovalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var connection = await database.OpenAsync(cancellationToken, request.TenantId).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = PrismWorkflowDatabase.Command(
                connection,
                """
                INSERT INTO prism_workflow.approvals (approval_id, instance_id, tenant_id, state, created_at, expires_at, request_json)
                VALUES (@id, @instance, @tenant, @state, @created, @expires, @json)
                """,
                ("id", request.ApprovalId),
                ("instance", request.InstanceId),
                ("tenant", request.TenantId),
                ("state", request.State.ToString()),
                ("created", request.CreatedAt),
                ("expires", request.ExpiresAt),
                ("json", JsonSerializer.Serialize(request)));
            await using (command.ConfigureAwait(false))
            {
                try
                {
                    await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
                {
                    throw new InvalidOperationException($"Approval '{request.ApprovalId}' already exists.", exception);
                }
            }
        }

        return request;
    }

    /// <inheritdoc />
    public async ValueTask<ApprovalRequest?> GetAsync(string approvalId, CancellationToken cancellationToken) =>
        (await RequestsAsync("approval_id = @id", null, cancellationToken, ("id", approvalId)).ConfigureAwait(false)).SingleOrDefault();

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ApprovalRequest>> ListForInstanceAsync(string instanceId, CancellationToken cancellationToken) =>
        await RequestsAsync("instance_id = @instance", "created_at, approval_id", cancellationToken, ("instance", instanceId)).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ApprovalRequest>> QueryPendingAsync(string? tenantId, IReadOnlyList<string>? assignees, int limit, CancellationToken cancellationToken)
    {
        var pending = tenantId is { Length: > 0 }
            ? await RequestsAsync("state = 'Pending' AND tenant_id = @tenant", "expires_at, approval_id", cancellationToken, ("tenant", tenantId)).ConfigureAwait(false)
            : await RequestsAsync("state = 'Pending'", "expires_at, approval_id", cancellationToken).ConfigureAwait(false);
        IEnumerable<ApprovalRequest> matching = pending;
        if (assignees is { Count: > 0 })
        {
            matching = matching.Where(request => request.Assignees.Count == 0 || request.Assignees.Any(assignees.Contains));
        }

        return [.. matching.Take(Math.Clamp(limit, 1, 500))];
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ApprovalRequest>> ClaimExpiredAsync(DateTimeOffset now, int max, CancellationToken cancellationToken) =>
        [.. (await RequestsAsync("state = 'Pending' AND expires_at <= @now", "expires_at, approval_id", cancellationToken, ("now", now)).ConfigureAwait(false)).Take(Math.Max(0, max))];

    /// <inheritdoc />
    public async ValueTask<bool> TryRecordDecisionAsync(string approvalId, ApprovalDecision decision, ApprovalState? newState, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                ApprovalRequest? current = null;
                string? tenant = null;
                var read = PrismWorkflowDatabase.Command(connection, "SELECT request_json, tenant_id FROM prism_workflow.approvals WHERE approval_id = @id FOR UPDATE", ("id", approvalId));
                await using (read.ConfigureAwait(false))
                {
                    var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    await using (reader.ConfigureAwait(false))
                    {
                        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            current = JsonSerializer.Deserialize<ApprovalRequest>(reader.GetString(0));
                            tenant = reader.GetString(1);
                        }
                    }
                }

                if (current is not { State: ApprovalState.Pending })
                {
                    return false;
                }

                var vote = PrismWorkflowDatabase.Command(
                    connection,
                    """
                    INSERT INTO prism_workflow.approval_decisions (approval_id, decider_key, tenant_id, decision_json)
                    VALUES (@id, @decider, @tenant, @json)
                    ON CONFLICT (approval_id, decider_key) DO NOTHING
                    """,
                    ("id", approvalId),
                    ("decider", decision.DeciderId.ToUpperInvariant()),
                    ("tenant", tenant),
                    ("json", JsonSerializer.Serialize(decision)));
                await using (vote.ConfigureAwait(false))
                {
                    if (await vote.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
                    {
                        return false;
                    }
                }

                if (newState is { } state)
                {
                    await WriteAsync(connection, current with { State = state }, cancellationToken).ConfigureAwait(false);
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ApprovalDecision>> GetDecisionsAsync(string approvalId, CancellationToken cancellationToken)
    {
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = PrismWorkflowDatabase.Command(connection, "SELECT decision_json FROM prism_workflow.approval_decisions WHERE approval_id = @id ORDER BY position", ("id", approvalId));
            await using (command.ConfigureAwait(false))
            {
                var decisions = new List<ApprovalDecision>();
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        decisions.Add(JsonSerializer.Deserialize<ApprovalDecision>(reader.GetString(0))!);
                    }
                }

                return decisions;
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> TrySetStateAsync(string approvalId, ApprovalState state, CancellationToken cancellationToken) =>
        await ChangeAsync(approvalId, current => current with { State = state, EscalatedOnce = current.EscalatedOnce || state == ApprovalState.Pending }, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask CancelForInstanceAsync(string instanceId, CancellationToken cancellationToken)
    {
        foreach (var request in await ListForInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false))
        {
            if (request.State == ApprovalState.Pending)
            {
                // Pending ones only, checked again under the lock: one decided meanwhile keeps its decision.
                await ChangeAsync(request.ApprovalId, current => current.State == ApprovalState.Pending ? current with { State = ApprovalState.Cancelled } : null, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<bool> ChangeAsync(string approvalId, Func<ApprovalRequest, ApprovalRequest?> change, CancellationToken cancellationToken)
    {
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                ApprovalRequest? current = null;
                var read = PrismWorkflowDatabase.Command(connection, "SELECT request_json FROM prism_workflow.approvals WHERE approval_id = @id FOR UPDATE", ("id", approvalId));
                await using (read.ConfigureAwait(false))
                {
                    if (await read.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is string json)
                    {
                        current = JsonSerializer.Deserialize<ApprovalRequest>(json);
                    }
                }

                if (current is null || change(current) is not { } changed)
                {
                    return false;
                }

                await WriteAsync(connection, changed, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
        }
    }

    private static async Task WriteAsync(NpgsqlConnection connection, ApprovalRequest request, CancellationToken cancellationToken)
    {
        var write = PrismWorkflowDatabase.Command(
            connection,
            "UPDATE prism_workflow.approvals SET state = @state, request_json = @json WHERE approval_id = @id",
            ("state", request.State.ToString()),
            ("json", JsonSerializer.Serialize(request)),
            ("id", request.ApprovalId));
        await using (write.ConfigureAwait(false))
        {
            await write.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<List<ApprovalRequest>> RequestsAsync(string filter, string? order, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = PrismWorkflowDatabase.Command(connection, $"SELECT request_json FROM prism_workflow.approvals WHERE {filter}{(order is null ? string.Empty : " ORDER BY " + order)}", parameters);
            await using (command.ConfigureAwait(false))
            {
                var requests = new List<ApprovalRequest>();
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        requests.Add(JsonSerializer.Deserialize<ApprovalRequest>(reader.GetString(0))!);
                    }
                }

                return requests;
            }
        }
    }
}
