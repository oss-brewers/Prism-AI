using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Workspaces.Lifecycle;

namespace Prism.Studio.Workspaces.Credentials;

/// <summary>Removes a workspace's secret values from every provider Studio writes, before its rows go (L06, section 6, step 6).</summary>
public sealed class SecretErasure(IEnumerable<ISecretWriter> writers) : IWorkspaceErasure
{
    /// <inheritdoc />
    public string Name => "secretValues";

    /// <inheritdoc />
    public async ValueTask<long> EraseAsync(WorkspaceId workspace, CancellationToken ct)
    {
        var removed = 0L;
        foreach (var writer in writers.Where(w => w.CanWrite))
        {
            removed += await writer.EraseAsync(workspace, ct);
        }

        return removed;
    }
}
