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
}
