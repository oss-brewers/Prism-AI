namespace Prism.Studio.Effects;

/// <summary>A timer of a flow's node that waits for a time (T7.3; L05, section 9): the delay node's, and a wait's limit.</summary>
/// <param name="Workspace">The workspace the flow runs in.</param>
/// <param name="Instance">The workflow instance that waits.</param>
/// <param name="Node">The node that waits.</param>
/// <param name="Step">The node's step in its run, so that a node in a loop has a timer for each activation.</param>
/// <param name="Due">When it fires.</param>
public sealed record RuntimeTimer(WorkspaceId Workspace, string Instance, string Node, int Step, DateTimeOffset Due);

/// <summary>The timers of the runtime pack, until Prism AI Workflow has a timer service that fires (STU-DEP-1; table <c>runtime_timers</c>): a
/// node writes its timer before it waits, and the job <c>runtime-timers</c> claims those due and wakes the instances.</summary>
public interface IRuntimeTimerStore
{
    /// <summary>Writes a timer; writing the same node's step again changes nothing.</summary>
    ValueTask ScheduleAsync(RuntimeTimer timer, CancellationToken ct);

    /// <summary>Claims up to <paramref name="max"/> timers due by <paramref name="now"/>, across workspaces: a claimed timer is not claimed again.</summary>
    ValueTask<IReadOnlyList<RuntimeTimer>> ClaimDueAsync(DateTimeOffset now, int max, CancellationToken ct);
}
