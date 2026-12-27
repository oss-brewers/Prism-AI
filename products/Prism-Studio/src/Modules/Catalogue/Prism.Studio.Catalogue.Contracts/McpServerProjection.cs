using Prism.Studio.Planes;

namespace Prism.Studio.Catalogue;

/// <summary>Reads the MCP servers a workspace's tenant in Prism-Agents must hold (L06, section 5; T8.3): every enabled server whose tool list an
/// administrator accepted, with the accepted hash as its pin, so that the runtime's builder finds the registration a plan names. A server not yet
/// accepted is not projected: it offers nothing.</summary>
public interface IMcpServerProjectionReader
{
    /// <summary>The servers, in slug order, read in the workspace named.</summary>
    ValueTask<IReadOnlyList<AgentMcpServer>> ReadAsync(WorkspaceId workspace, CancellationToken ct);
}
