using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Prism.Studio.Workspaces;

/// <summary>Registers the Workspaces module.</summary>
public static class WorkspacesServiceCollectionExtensions
{
    /// <summary>Adds the workspace context, the tenancy options, the development keys (T3.5, until T4.7) and, in single mode, the bootstrap
    /// workspace.</summary>
    public static IServiceCollection AddPrismStudioWorkspaces(this IServiceCollection services, StudioTenancyOptions tenancy, DevelopmentKeys? development = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(tenancy);
        services.TryAddSingleton(tenancy);
        services.TryAddSingleton(development ?? DevelopmentKeys.None);
        services.TryAddSingleton<IWorkspaceContext, WorkspaceContext>();
        if (tenancy.Mode == TenancyMode.Single)
        {
            services.AddHostedService<SingleWorkspaceBootstrap>();
        }

        return services;
    }

    /// <summary>Takes the workspace of each request from its path.</summary>
    public static IApplicationBuilder UsePrismStudioWorkspaces(this IApplicationBuilder app) => app.UseMiddleware<WorkspaceRequestMiddleware>();
}
