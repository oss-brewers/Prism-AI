using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Workspaces.Lifecycle;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Workspaces;

/// <summary>Registers the Workspaces module.</summary>
public static class WorkspacesServiceCollectionExtensions
{
    /// <summary>Adds the workspace context, the tenancy options, the development keys (T3.5, until T4.7), the policy (T4.4) and, in single mode,
    /// the bootstrap workspace.</summary>
    public static IServiceCollection AddPrismStudioWorkspaces(this IServiceCollection services, StudioTenancyOptions tenancy, DevelopmentKeys? development = null,
        DeploymentPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(tenancy);
        services.TryAddSingleton(tenancy);
        services.TryAddSingleton(development ?? DevelopmentKeys.None);
        services.TryAddSingleton<IWorkspaceContext, WorkspaceContext>();
        services.AddPrismStudioPolicy(policy);
        services.TryAddSingleton<WorkspaceLifecycle>();
        services.AddEndpointModule<LifecycleEndpoints>();
        if (tenancy.Mode == TenancyMode.Single)
        {
            services.AddHostedService<SingleWorkspaceBootstrap>();
        }

        return services;
    }

    /// <summary>Adds the deployment's policy, the store of workspaces' policies, its reader and its routes.</summary>
    public static IServiceCollection AddPrismStudioPolicy(this IServiceCollection services, DeploymentPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(policy ?? new DeploymentPolicy());
        services.TryAddSingleton<PostgreSqlPolicyStore>();
        services.TryAddSingleton<IPolicyReader>(sp => sp.GetRequiredService<PostgreSqlPolicyStore>());
        services.TryAddSingleton<PolicyService>();
        services.AddEndpointModule<PolicyEndpoints>();
        return services;
    }

    /// <summary>Adds the saga of a workspace's life (T4.5), for a process that holds the planes: the saga, its applier, the auditor over the agent
    /// plane, and the service that runs its jobs and its periodic pass.</summary>
    public static IServiceCollection AddPrismStudioWorkspaceSaga(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IProvisioningApplier, ComponentProvisioningApplier>();
        services.TryAddSingleton<IStudioAuditor, PlaneAuditor>();
        services.TryAddSingleton<WorkspaceSaga>();
        services.TryAddSingleton<WorkspaceSagaService>();
        services.AddHostedService(sp => sp.GetRequiredService<WorkspaceSagaService>());
        return services;
    }

    /// <summary>Takes the workspace of each request from its path.</summary>
    public static IApplicationBuilder UsePrismStudioWorkspaces(this IApplicationBuilder app) => app.UseMiddleware<WorkspaceRequestMiddleware>();
}
