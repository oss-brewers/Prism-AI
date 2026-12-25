using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Apps.Stores;

namespace Prism.Studio.Apps;

/// <summary>The registration of the Apps module.</summary>
public static class AppsServiceCollectionExtensions
{
    /// <summary>Adds the module's stores, over the store's data source.</summary>
    public static IServiceCollection AddPrismStudioApps(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IAppStore, PostgreSqlAppStore>();
        services.TryAddSingleton<ISessionStore, PostgreSqlSessionStore>();
        services.TryAddSingleton<IRunLinkStore, PostgreSqlRunLinkStore>();
        services.TryAddSingleton<IRunIdempotency, PostgreSqlRunIdempotency>();
        services.TryAddSingleton<Running.IWorkspaceStates, PostgreSqlWorkspaceStates>();
        services.TryAddSingleton<Running.IAppRunner, Running.AppRunner>();
        return services;
    }
}
