using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Gateway.Hosting;

namespace Prism.Studio.Planes.InProcess;

/// <summary>Puts Studio's authorisers in place of the components' denying defaults, and reads Prism-Agents' tenant from <c>tenant_id</c>.</summary>
public static class ComponentIdentityServiceCollectionExtensions
{
    /// <summary>Registers the authorisers and the tenant resolver. Call after the components are added.</summary>
    public static PrismAgentsBuilder UseStudioComponentIdentity(this PrismAgentsBuilder agents)
    {
        ArgumentNullException.ThrowIfNull(agents);
        agents.Services.Replace(ServiceDescriptor.Singleton<IPermissionAuthorizer, StudioAgentsAuthorizer>());
        agents.Services.Replace(ServiceDescriptor.Singleton<IGatewayAuthorizer, StudioGatewayAuthorizer>());
        agents.UseTenantResolver(TenantResolvers.FromClaim(ComponentCallers.TenantClaim));
        return agents;
    }

    /// <summary>Registers the in-process model, agent and run planes (L06, section 2.1). Call where the three components are loaded.</summary>
    public static IServiceCollection AddStudioInProcessPlanes(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new AgentServices(
            sp.GetRequiredService<ITenantAdministration>(), sp.GetRequiredService<IAgentRunner>(), sp.GetRequiredService<Prism.Agents.Hosting.IRunHost>(),
            sp.GetRequiredService<IRunControl>(), sp.GetRequiredService<IRunReader>(), sp.GetRequiredService<Prism.Agents.Audit.IAuditWriter>(),
            sp.GetRequiredService<Prism.Agents.Audit.IAuditReader>(), sp.GetServices<Prism.Agents.Sandbox.ISandboxProvider>())
        {
            Mcp = sp.GetService<Prism.Agents.Mcp.McpConnectionPool>(),
        });
        services.TryAddSingleton(sp => new WorkflowServices(
            sp.GetRequiredService<Prism.Workflows.Api.IInstanceLauncher>(), sp.GetRequiredService<Prism.Workflows.Api.IInstanceControl>(),
            sp.GetRequiredService<Prism.Workflows.Core.IApprovalService>(), sp.GetRequiredService<Prism.Workflows.Core.IApprovalStore>(),
            sp.GetRequiredService<Prism.Workflows.Core.IInstanceStore>(), sp.GetRequiredService<Prism.Workflows.Core.IEventStore>(),
            sp.GetRequiredService<Prism.Workflows.Api.IInstanceEraser>(), sp.GetRequiredService<Prism.Workflows.Abstractions.IDomainEventBroker>())
        {
            Requests = sp.GetService<Prism.Workflows.Core.IExternalRequestStore>(),
        });
        services.TryAddSingleton<IModelPlane, InProcessModelPlane>();
        services.TryAddSingleton<IAgentPlane, InProcessAgentPlane>();
        services.TryAddSingleton<IRunPlane, InProcessRunPlane>();
        return services;
    }
}
