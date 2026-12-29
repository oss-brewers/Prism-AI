using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Workspaces.Policy;

/// <summary>A version of a workspace's policy, as the history holds it.</summary>
public sealed record PolicyVersion(int Version, WorkspacePolicy Policy, string ChangedBy, DateTimeOffset ChangedAt);

/// <summary>Something that must change in the same transaction as a workspace's policy: the projection's wanted version (T4.6).</summary>
public interface IPolicyChangeParticipant
{
    /// <summary>Called inside the transaction that saves a new version.</summary>
    ValueTask OnPolicyChangedAsync(StudioTransaction transaction, WorkspaceId workspace, CancellationToken ct);
}

/// <summary>Workspaces' policies in PostgreSQL (L08, section 4; migration <c>0008_policy</c>), in the ambient workspace scope. Also the
/// <see cref="IPolicyReader"/>: the stored policy combined with the deployment's.</summary>
public sealed class PostgreSqlPolicyStore(StudioDataSource source, DeploymentPolicy deployment, IEnumerable<IPolicyChangeParticipant> participants) : IPolicyReader
{
    /// <summary>The deployment's policy.</summary>
    public DeploymentPolicy Deployment { get; } = deployment;

    /// <inheritdoc />
    public async ValueTask<(WorkspacePolicy Policy, int Version)> GetWorkspacePolicyAsync(CancellationToken ct)
    {
        await using var tx = await source.BeginAsync(ct);
        return await ReadAsync(tx, forUpdate: false, ct) ?? (new WorkspacePolicy(), 0);
    }

    /// <inheritdoc />
    public async ValueTask<EffectivePolicy> GetEffectiveAsync(CancellationToken ct)
    {
        var (policy, version) = await GetWorkspacePolicyAsync(ct);
        return PolicyCombiner.Combine(Deployment, policy, version);
    }

    /// <summary>The policy in force in a workspace named by the caller, whatever the ambient scope: for the projection and the saga.</summary>
    public async ValueTask<EffectivePolicy> GetEffectiveAsync(WorkspaceId workspace, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        var (policy, version) = await ReadAsync(tx, forUpdate: false, ct) ?? (new WorkspacePolicy(), 0);
        return PolicyCombiner.Combine(Deployment, policy, version);
    }

    /// <summary>Saves a new version over <paramref name="expectedVersion"/> when it is given, and returns it. The caller has checked that the
    /// policy fits the deployment's.</summary>
    public async ValueTask<Result<int>> SaveAsync(WorkspaceId workspace, WorkspacePolicy policy, int? expectedVersion, string by, DateTimeOffset at, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(policy);
        await using var tx = await source.BeginForAsync(workspace, ct);
        var current = (await ReadAsync(tx, forUpdate: true, ct))?.Version ?? 0;
        if (expectedVersion is { } expected && expected != current)
        {
            return StudioErrors.Create(StudioErrors.PolicyVersionChanged, $"The policy is at version {current}, not {expected}: read it again.") with
            {
                Details = new Dictionary<string, string> { ["currentVersion"] = current.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            };
        }

        var version = current + 1;
        var json = JsonSerializer.Serialize(policy, PolicyJson.Options);
        await using (var write = tx.Command("""
            INSERT INTO prism_studio.workspace_policies (workspace_id, version, policy, updated_by, updated_at) VALUES (@w, @v, @p, @by, @at)
            ON CONFLICT (workspace_id) DO UPDATE SET version = EXCLUDED.version, policy = EXCLUDED.policy, updated_by = EXCLUDED.updated_by, updated_at = EXCLUDED.updated_at;
            INSERT INTO prism_studio.workspace_policy_history (workspace_id, version, policy, changed_by, changed_at) VALUES (@w, @v, @p, @by, @at);
            """))
        {
            write.Parameters.AddWithValue("w", workspace.Value);
            write.Parameters.AddWithValue("v", version);
            write.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Jsonb) { Value = json });
            write.Parameters.AddWithValue("by", by);
            write.Parameters.AddWithValue("at", at);
            await write.ExecuteNonQueryAsync(ct);
        }

        foreach (var participant in participants)
        {
            await participant.OnPolicyChangedAsync(tx, workspace, ct);
        }

        await tx.CommitAsync(ct);
        return version;
    }

    /// <summary>Every version, newest first.</summary>
    public async ValueTask<IReadOnlyList<PolicyVersion>> HistoryAsync(int limit, CancellationToken ct)
    {
        await using var tx = await source.BeginAsync(ct);
        await using var read = tx.Command("SELECT version, policy, changed_by, changed_at FROM prism_studio.workspace_policy_history WHERE workspace_id = prism_studio.current_workspace() ORDER BY version DESC LIMIT @limit");
        read.Parameters.AddWithValue("limit", limit);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var versions = new List<PolicyVersion>();
        while (await reader.ReadAsync(ct))
        {
            versions.Add(new PolicyVersion(reader.GetInt32(0), Deserialize(reader.GetString(1)), reader.GetString(2), reader.GetFieldValue<DateTimeOffset>(3)));
        }

        return versions;
    }

    /// <summary>Writes the default policy at version 1 when the workspace has none, in the caller's transaction: step 1 of a workspace's creation.</summary>
    public static async ValueTask InsertDefaultAsync(StudioTransaction tx, WorkspaceId workspace, string by, DateTimeOffset at, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tx);
        await using var write = tx.Command("""
            INSERT INTO prism_studio.workspace_policies (workspace_id, version, policy, updated_by, updated_at) VALUES (@w, 1, @p, @by, @at) ON CONFLICT DO NOTHING;
            INSERT INTO prism_studio.workspace_policy_history (workspace_id, version, policy, changed_by, changed_at) VALUES (@w, 1, @p, @by, @at) ON CONFLICT DO NOTHING;
            """);
        write.Parameters.AddWithValue("w", workspace.Value);
        write.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(new WorkspacePolicy(), PolicyJson.Options) });
        write.Parameters.AddWithValue("by", by);
        write.Parameters.AddWithValue("at", at);
        await write.ExecuteNonQueryAsync(ct);
    }

    private static async ValueTask<(WorkspacePolicy Policy, int Version)?> ReadAsync(StudioTransaction tx, bool forUpdate, CancellationToken ct)
    {
        await using var read = tx.Command("SELECT version, policy FROM prism_studio.workspace_policies WHERE workspace_id = prism_studio.current_workspace()" + (forUpdate ? " FOR UPDATE" : string.Empty));
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (Deserialize(reader.GetString(1)), reader.GetInt32(0)) : null;
    }

    private static WorkspacePolicy Deserialize(string json) => JsonSerializer.Deserialize<WorkspacePolicy>(json, PolicyJson.Options) ?? new WorkspacePolicy();
}
