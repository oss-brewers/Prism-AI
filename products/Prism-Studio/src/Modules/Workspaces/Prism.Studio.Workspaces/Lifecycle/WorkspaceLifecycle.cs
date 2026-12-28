using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Workspaces.Lifecycle;

/// <summary>The targets of a workspace in the components (L06, section 6), each a row of <c>workspace_provisioning</c>.</summary>
public static class ProvisioningTargets
{
    /// <summary>Prism Gateway: the tenant's model settings.</summary>
    public const string Gateway = "gateway";

    /// <summary>Prism-Agents: the tenant and its settings.</summary>
    public const string Agents = "agents";

    /// <summary>Prism-Agents: the tenant's approval policy.</summary>
    public const string AgentsApprovals = "agents-approvals";

    /// <summary>Prism AI Workflow: the gate overrides of the workspace's live flows.</summary>
    public const string Workflow = "workflow";

    /// <summary>The targets every workspace has; a context binding adds its own, <c>context:&lt;slug&gt;</c>.</summary>
    public static IReadOnlyList<string> All { get; } = [Gateway, Agents, AgentsApprovals, Workflow];

    /// <summary>The prefix of a context binding's target: the workspace's tenant in that binding's Prism-RAG, with its limits (T10.1).</summary>
    public const string ContextPrefix = "context:";

    /// <summary>The target of a context binding.</summary>
    public static string OfContextBinding(string binding) => ContextPrefix + binding;

    /// <summary>The binding of a context binding's target, or null for another target.</summary>
    public static string? ContextBinding(string target) =>
        target is { Length: > 8 } && target.StartsWith(ContextPrefix, StringComparison.Ordinal) ? target[ContextPrefix.Length..] : null;
}

/// <summary>A step of an operation and its outcome.</summary>
/// <param name="Step">The step: <c>studio</c>, <c>gateway</c>, <c>agents</c>, <c>runs</c>, …</param>
/// <param name="Outcome"><c>done</c>, <c>requested</c>, <c>waiting</c> or <c>failed</c>.</param>
/// <param name="At">When.</param>
public sealed record OperationStep(string Step, string Outcome, DateTimeOffset At)
{
    /// <summary>What a person reads: an error's code and message, a component's operation.</summary>
    public string? Detail { get; init; }

    /// <summary>What the component reported: what it removed, by kind of record.</summary>
    public IReadOnlyDictionary<string, long>? Report { get; init; }
}

/// <summary>An operation on a workspace, as its caller follows it (L06, section 6).</summary>
public sealed record WorkspaceOperationView(Guid Id, string Workspace, string Kind, string State, IReadOnlyList<OperationStep> Steps, DateTimeOffset CreatedAt)
{
    /// <summary>When it ended.</summary>
    public DateTimeOffset? CompletedAt { get; init; }
}

/// <summary>Where one target stands.</summary>
public sealed record ProvisioningTargetView(string Target, string State, int WantedVersion, int AppliedVersion, int Attempts)
{
    /// <summary>When it is tried again, when it is not applied.</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }

    /// <summary>The last error.</summary>
    public string? LastError { get; init; }
}

/// <summary>Where a workspace stands in the components: <c>GET /provisioning</c>.</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="State"><c>provisioning</c>, <c>active</c>, <c>suspended</c>, <c>deleting</c>, or <c>deleted</c> once its rows are gone.</param>
public sealed record ProvisioningView(string Workspace, string State)
{
    /// <summary>Each target.</summary>
    public IReadOnlyList<ProvisioningTargetView> Targets { get; init; } = [];

    /// <summary>The latest operation.</summary>
    public WorkspaceOperationView? Operation { get; init; }
}

/// <summary>Starts the operations of a workspace's life (L06, section 6) and reads where they stand. Each operation's first step is Studio's own,
/// in one transaction; the job <c>workspace-saga</c> carries out the rest in the components.</summary>
public sealed class WorkspaceLifecycle(StudioDataSource source, IJobQueue jobs, SystemScope system, TimeProvider time)
{
    /// <summary>The queue of the saga's jobs.</summary>
    public const string Queue = "workspaces";

    /// <summary>The kind of the saga's job.</summary>
    public const string JobKind = "workspace-saga";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Creates a workspace (step 1): its row in <c>provisioning</c>, the owner's membership, the default policy, a provisioning row for each
    /// target and the operation, in one transaction; then the saga's job. A workspace that exists is left as it is, and its latest creation is
    /// returned with <c>Created</c> false.</summary>
    public async Task<(WorkspaceOperationView Operation, bool Created)> CreateAsync(WorkspaceId workspace, string name, Guid owner, string requestedBy, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var now = time.GetUtcNow();
        WorkspaceOperationView? operation = null;
        await using (var tx = await source.BeginForAsync(workspace, ct))
        {
            await using (var insert = tx.Command("""
                INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES (@w, @name, 'provisioning', @owner, @now, @now)
                ON CONFLICT (id) DO NOTHING
                """))
            {
                insert.Parameters.AddWithValue("w", workspace.Value);
                insert.Parameters.AddWithValue("name", name);
                insert.Parameters.AddWithValue("owner", owner);
                insert.Parameters.AddWithValue("now", now);
                if (await insert.ExecuteNonQueryAsync(ct) > 0)
                {
                    operation = await InsertRestAsync(tx, workspace, owner, requestedBy, now, ct);
                    await tx.CommitAsync(ct);
                }
            }
        }

        if (operation is null)
        {
            return (await LatestAsync(workspace, "create", ct) ?? throw new InvalidOperationException($"The workspace {workspace} exists without a creation."), false);
        }

        await KickAsync(workspace, ct);
        return (operation, true);
    }

    private async Task<WorkspaceOperationView> InsertRestAsync(StudioTransaction tx, WorkspaceId workspace, Guid owner, string requestedBy, DateTimeOffset now, CancellationToken ct)
    {
        await using (var rows = tx.Command("""
            INSERT INTO prism_studio.workspace_members (workspace_id, user_id, role, joined_at) VALUES (@w, @owner, 'owner', @now) ON CONFLICT DO NOTHING;
            INSERT INTO prism_studio.workspace_provisioning (workspace_id, target, next_attempt_at, updated_at) SELECT @w, t, @now, @now FROM unnest(@targets) AS t;
            """))
        {
            rows.Parameters.AddWithValue("w", workspace.Value);
            rows.Parameters.AddWithValue("owner", owner);
            rows.Parameters.AddWithValue("now", now);
            rows.Parameters.AddWithValue("targets", ProvisioningTargets.All.ToArray());
            await rows.ExecuteNonQueryAsync(ct);
        }

        await PostgreSqlPolicyStore.InsertDefaultAsync(tx, workspace, requestedBy, now, ct);
        return await InsertOperationAsync(tx, workspace, "create", requestedBy, new OperationStep("studio", "done", now), ct);
    }

    /// <summary>Deletes a workspace (step 1): the state <c>deleting</c>, its apps disabled so that they stop accepting requests, and the operation;
    /// then the saga's job. A deletion already under way is returned as it stands.</summary>
    public async Task<Result<WorkspaceOperationView>> DeleteAsync(WorkspaceId workspace, string requestedBy, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        WorkspaceOperationView? operation = null;
        await using (var tx = await source.BeginForAsync(workspace, ct))
        {
            await using var state = tx.Command("UPDATE prism_studio.workspaces SET state = 'deleting', state_changed_at = @now WHERE id = @w AND state IN ('provisioning', 'active', 'suspended')");
            state.Parameters.AddWithValue("w", workspace.Value);
            state.Parameters.AddWithValue("now", now);
            if (await state.ExecuteNonQueryAsync(ct) > 0)
            {
                await using (var apps = tx.Command("UPDATE prism_studio.apps SET state = 'disabled', updated_at = @now WHERE workspace_id = @w AND state = 'enabled'"))
                {
                    apps.Parameters.AddWithValue("w", workspace.Value);
                    apps.Parameters.AddWithValue("now", now);
                    await apps.ExecuteNonQueryAsync(ct);
                }

                operation = await InsertOperationAsync(tx, workspace, "delete", requestedBy, new OperationStep("stop", "done", now) { Detail = "The workspace's apps were disabled." }, ct);
                await tx.CommitAsync(ct);
            }
        }

        if (operation is null)
        {
            return await LatestAsync(workspace, "delete", ct) is { State: "running" } running
                ? running
                : StudioErrors.Create(StudioErrors.NotFound, "There is no such workspace.");
        }

        await KickAsync(workspace, ct);
        return operation;
    }
    /// <summary>Suspends an active workspace, by an operator: the state <c>suspended</c>, and the saga suspends its tenant in Prism-Agents.</summary>
    public Task<Result<WorkspaceOperationView>> SuspendAsync(WorkspaceId workspace, string reason, string requestedBy, CancellationToken ct) =>
        ChangeStateAsync(workspace, "active", "suspended", "suspend", reason, requestedBy, ct);

    /// <summary>Resumes a suspended workspace, by an operator.</summary>
    public Task<Result<WorkspaceOperationView>> ResumeAsync(WorkspaceId workspace, string requestedBy, CancellationToken ct) =>
        ChangeStateAsync(workspace, "suspended", "active", "resume", null, requestedBy, ct);

    private async Task<Result<WorkspaceOperationView>> ChangeStateAsync(WorkspaceId workspace, string from, string to, string kind, string? reason, string requestedBy, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using (var state = tx.Command("UPDATE prism_studio.workspaces SET state = @to, state_changed_at = @now WHERE id = @w AND state = @from"))
        {
            state.Parameters.AddWithValue("w", workspace.Value);
            state.Parameters.AddWithValue("from", from);
            state.Parameters.AddWithValue("to", to);
            state.Parameters.AddWithValue("now", now);
            if (await state.ExecuteNonQueryAsync(ct) == 0)
            {
                return StudioErrors.Create(StudioErrors.WorkspaceNotActive, $"The workspace is not {from}.");
            }
        }

        var operation = await InsertOperationAsync(tx, workspace, kind, requestedBy, new OperationStep("studio", "done", now) { Detail = reason }, ct);
        await tx.CommitAsync(ct);
        await KickAsync(workspace, ct);
        return operation;
    }

    /// <summary>Where the workspace stands: its state, each target and its latest operation. A deleted workspace answers <c>deleted</c> with the
    /// operation that deleted it.</summary>
    public async Task<ProvisioningView?> GetAsync(WorkspaceId workspace, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        string? state;
        await using (var read = tx.Command("SELECT state FROM prism_studio.workspaces WHERE id = @w"))
        {
            read.Parameters.AddWithValue("w", workspace.Value);
            state = (string?)await read.ExecuteScalarAsync(ct);
        }

        var targets = new List<ProvisioningTargetView>();
        await using (var read = tx.Command("""
            SELECT target, state, wanted_version, applied_version, attempts, next_attempt_at, last_error FROM prism_studio.workspace_provisioning
             WHERE workspace_id = @w ORDER BY target
            """))
        {
            read.Parameters.AddWithValue("w", workspace.Value);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var applied = reader.GetString(1) == "applied";
                targets.Add(new ProvisioningTargetView(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4))
                {
                    NextAttemptAt = applied ? null : reader.GetFieldValue<DateTimeOffset>(5),
                    LastError = reader.IsDBNull(6) ? null : reader.GetString(6),
                });
            }
        }

        var operation = await LatestAsync(tx, workspace, kind: null, ct);
        return state is null && operation is null ? null : new ProvisioningView(workspace.Value, state ?? "deleted") { Targets = targets, Operation = operation };
    }

    /// <summary>The latest operation of a kind, or of any kind.</summary>
    public async Task<WorkspaceOperationView?> LatestAsync(WorkspaceId workspace, string? kind, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        return await LatestAsync(tx, workspace, kind, ct);
    }

    /// <summary>Asks the saga to carry the workspace's operations on now: its job, in the system scope, so that it outlives the workspace.</summary>
    public async Task KickAsync(WorkspaceId workspace, CancellationToken ct, DateTimeOffset? at = null)
    {
        using (system.Begin(JobKind))
        {
            await jobs.EnqueueAsync(new JobRequest(Queue, JobKind, JsonSerializer.SerializeToElement(new { workspace = workspace.Value }))
            {
                AvailableAt = at,
                FairKey = workspace.Value,
                TraceParent = System.Diagnostics.Activity.Current?.Id,
            }, ct);
        }
    }

    internal static async Task<WorkspaceOperationView?> LatestAsync(StudioTransaction tx, WorkspaceId workspace, string? kind, CancellationToken ct)
    {
        await using var read = tx.Command("""
            SELECT id, kind, state, steps, created_at, completed_at FROM prism_studio.workspace_operations
             WHERE workspace_id = @w AND (@kind::text IS NULL OR kind = @kind) ORDER BY seq DESC LIMIT 1
            """);
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.Add(new NpgsqlParameter("kind", NpgsqlDbType.Text) { Value = (object?)kind ?? DBNull.Value });
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadOperation(reader, workspace) : null;
    }

    internal static WorkspaceOperationView ReadOperation(NpgsqlDataReader reader, WorkspaceId workspace) =>
        new(reader.GetGuid(0), workspace.Value, reader.GetString(1), reader.GetString(2),
            JsonSerializer.Deserialize<List<OperationStep>>(reader.GetString(3), Json) ?? [], reader.GetFieldValue<DateTimeOffset>(4))
        {
            CompletedAt = reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
        };

    private async Task<WorkspaceOperationView> InsertOperationAsync(StudioTransaction tx, WorkspaceId workspace, string kind, string requestedBy, OperationStep first, CancellationToken ct)
    {
        var id = Guid.CreateVersion7(time.GetUtcNow());
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.workspace_operations (id, workspace_id, kind, steps, requested_by, created_at, updated_at) VALUES (@id, @w, @kind, @steps, @by, @at, @at)
            """);
        insert.Parameters.AddWithValue("id", id);
        insert.Parameters.AddWithValue("w", workspace.Value);
        insert.Parameters.AddWithValue("kind", kind);
        insert.Parameters.Add(new NpgsqlParameter("steps", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(new[] { first }, Json) });
        insert.Parameters.AddWithValue("by", requestedBy);
        insert.Parameters.AddWithValue("at", first.At);
        try
        {
            await insert.ExecuteNonQueryAsync(ct);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new InvalidOperationException($"An operation '{kind}' of the workspace {workspace} is already running.", exception);
        }

        return new WorkspaceOperationView(id, workspace.Value, kind, "running", [first], first.At);
    }
}
