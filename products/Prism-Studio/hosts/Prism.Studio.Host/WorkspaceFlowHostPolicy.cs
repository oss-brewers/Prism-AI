using Prism.Studio.Runtime.Flows;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Host;

/// <summary>The runtime pack's question of a host (<see cref="IFlowHostPolicy"/>) answered by the workspace's policy in force (L08, section 4.4):
/// the runtime pack references no module, so the host that composes both fills it. Registered wherever this host runs the runtime role; the
/// runtime pack's own default, which allows every host, is left only to a host of another product that loads the pack without Studio's
/// policy.</summary>
internal sealed class WorkspaceFlowHostPolicy(WorkspaceHostPolicy hosts) : IFlowHostPolicy
{
    /// <inheritdoc />
    public ValueTask<bool> AllowsAsync(WorkspaceId workspace, string host, CancellationToken ct) => hosts.AllowsAsync(workspace, host, ct);
}
