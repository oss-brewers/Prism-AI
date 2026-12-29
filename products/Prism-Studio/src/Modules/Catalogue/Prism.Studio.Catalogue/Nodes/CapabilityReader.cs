using System.Collections.Frozen;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Nodes;
using Prism.Studio.Planes;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Catalogue.Nodes;

/// <summary>The deployment's capabilities and the workspace's (T5.3). The deployment has <c>context</c> and <c>memory</c> when a context plane
/// is available, and <c>sandbox</c> unless <c>Studio:Capabilities:Sandbox</c> is false. The workspace has what its policy in force allows of
/// those. Its bindings are its context bindings that the policy in force allows, when it may use context layers (T10.1).</summary>
public sealed class CapabilityReader(IServiceProvider services, IConfiguration configuration, IPolicyReader policies, Workspaces.IWorkspaceContext? context = null)
    : ICapabilityReader
{
    /// <summary>The deployment's capabilities.</summary>
    public IReadOnlySet<string> Deployment()
    {
        var capabilities = new HashSet<string>(StringComparer.Ordinal);
        if (services.GetService<IContextPlane>() is { IsAvailable: true })
        {
            capabilities.Add(NodeCapabilities.Context);
            capabilities.Add(NodeCapabilities.Memory);
        }

        if (configuration.GetValue("Studio:Capabilities:Sandbox", defaultValue: true))
        {
            capabilities.Add(NodeCapabilities.Sandbox);
        }

        return capabilities.ToFrozenSet(StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public async ValueTask<CapabilitySet> ReadAsync(CancellationToken ct)
    {
        var deployment = Deployment();
        var policy = await policies.GetEffectiveAsync(ct);
        var allowed = deployment.Where(c => c switch
        {
            NodeCapabilities.Sandbox => policy.SandboxAllowed,
            NodeCapabilities.Context or NodeCapabilities.Memory => policy.ContextAllowed,
            _ => true,
        }).ToFrozenSet(StringComparer.Ordinal);
        IReadOnlyList<string> bindings = [];
        if (allowed.Contains(NodeCapabilities.Context) && context?.Current is { } current && services.GetService<IContextBindingSource>() is { } source)
        {
            bindings = [.. (await source.ListAsync(current, ct)).Select(b => b.Slug).Where(b => Workspaces.Policy.Patterns.Allows(policy.AllowedBindings, b))];
        }

        return new CapabilitySet(deployment, allowed, bindings);
    }
}
