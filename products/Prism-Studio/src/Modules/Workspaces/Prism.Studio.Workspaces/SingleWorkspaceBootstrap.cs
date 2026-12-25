using Microsoft.Extensions.Hosting;
using Prism.Studio.Workspaces.Lifecycle;

namespace Prism.Studio.Workspaces;

/// <summary>In single mode, creates the one workspace with the implicit owner as its member before the host serves a request, as any workspace is
/// created (T4.5): Studio's rows at once, and the components by the saga, which makes it active once the gateway and Prism-Agents have it.
/// Idempotent: a second start changes nothing.</summary>
public sealed class SingleWorkspaceBootstrap(StudioTenancyOptions tenancy, WorkspaceLifecycle lifecycle) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (tenancy.Mode != TenancyMode.Single || tenancy.SingleWorkspace is not { } workspace)
        {
            return;
        }

        await lifecycle.CreateAsync(workspace, workspace.Value, StudioTenancyOptions.ImplicitOwnerId, StudioTenancyOptions.ImplicitOwner, cancellationToken);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
