using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Identity.Contracts;

namespace PrismRag.Infrastructure.Tenancy;

/// <summary>Registers the workspace scope.</summary>
public static class TenancyServiceCollectionExtensions
{
    /// <summary>Registers the workspace context, the system scope and its auditor, and the resolution middleware, which a host adds to its pipeline.</summary>
    public static IServiceCollection AddPrismRagTenancy(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IWorkspaceContext, WorkspaceContext>();
        services.TryAddSingleton<ISystemScopeAuditor, LoggingSystemScopeAuditor>();
        services.TryAddSingleton<SystemScope>();
        services.TryAddSingleton<WorkspaceResolutionMiddleware>();
        return services;
    }
}
