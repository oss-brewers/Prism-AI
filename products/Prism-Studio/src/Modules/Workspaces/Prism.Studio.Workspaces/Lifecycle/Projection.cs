using Microsoft.Extensions.Logging;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Workspaces.Lifecycle;

/// <summary>Raises the wanted version of the targets a policy change affects, in the transaction of the change (L06, section 5), so that a change
/// is never committed without the projection knowing it is due.</summary>
public sealed class ProjectionVersions(TimeProvider time) : IPolicyChangeParticipant
{
    /// <summary>The targets a policy decides.</summary>
    public static IReadOnlyList<string> PolicyTargets { get; } = [ProvisioningTargets.Agents, ProvisioningTargets.AgentsApprovals, ProvisioningTargets.Workflow];

    /// <inheritdoc />
    public ValueTask OnPolicyChangedAsync(StudioTransaction transaction, WorkspaceId workspace, CancellationToken ct) => BumpAsync(transaction, workspace, PolicyTargets, ct);

    /// <summary>Raises the wanted version of <paramref name="targets"/> in the caller's transaction.</summary>
    public async ValueTask BumpAsync(StudioTransaction transaction, WorkspaceId workspace, IReadOnlyList<string> targets, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        await using var bump = transaction.Command("""
            UPDATE prism_studio.workspace_provisioning SET wanted_version = wanted_version + 1, state = 'pending', next_attempt_at = @now, updated_at = @now
             WHERE workspace_id = @w AND target = ANY(@targets)
            """);
        bump.Parameters.AddWithValue("w", workspace.Value);
        bump.Parameters.AddWithValue("targets", targets.ToArray());
        bump.Parameters.AddWithValue("now", time.GetUtcNow());
        await bump.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>Applies the targets a change affects once it is committed.</summary>
public interface IProjectionTrigger
{
    /// <summary>Applies, or asks for, the targets of a workspace.</summary>
    Task ApplyAsync(WorkspaceId workspace, IReadOnlyList<string> targets, CancellationToken ct);
}

/// <summary>The trigger of a process without the planes: the saga's job, which a process with them carries out.</summary>
public sealed class JobProjectionTrigger(WorkspaceLifecycle lifecycle) : IProjectionTrigger
{
    /// <inheritdoc />
    public Task ApplyAsync(WorkspaceId workspace, IReadOnlyList<string> targets, CancellationToken ct) => lifecycle.KickAsync(workspace, ct);
}

/// <summary>The trigger of a process with the planes: the targets are applied in the request (L06, section 5), and one that fails is left to the
/// periodic pass, which tries it again with a backoff.</summary>
public sealed partial class InProcessProjectionTrigger(WorkspaceSaga saga, ILogger<InProcessProjectionTrigger> logger) : IProjectionTrigger
{
    /// <inheritdoc />
    public async Task ApplyAsync(WorkspaceId workspace, IReadOnlyList<string> targets, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(targets);
        foreach (var target in targets)
        {
            try
            {
                await saga.ApplyAsync(workspace, target, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogDeferred(logger, workspace.Value, target, exception.GetType().Name);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The target {Target} of workspace {Workspace} was not applied in the request ({Error}); the periodic pass applies it.")]
    private static partial void LogDeferred(ILogger logger, string workspace, string target, string error);
}

/// <summary>Reads where each component stands with the ambient workspace's settings, for the screens' flag "not yet in effect" (L06, section 5).</summary>
public sealed class ProjectionStateReader(StudioDataSource source) : IProjectionStateReader
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ProjectionStateView>> ReadAsync(CancellationToken ct)
    {
        await using var tx = await source.BeginAsync(ct);
        await using var read = tx.Command("""
            SELECT target, state, last_error FROM prism_studio.workspace_provisioning
             WHERE workspace_id = prism_studio.current_workspace() AND target <> 'gateway' ORDER BY target
            """);
        await using var reader = await read.ExecuteReaderAsync(ct);
        var states = new List<ProjectionStateView>();
        while (await reader.ReadAsync(ct))
        {
            states.Add(new ProjectionStateView(reader.GetString(0), reader.GetString(1)) { LastError = reader.IsDBNull(2) ? null : reader.GetString(2) });
        }

        return states;
    }
}
