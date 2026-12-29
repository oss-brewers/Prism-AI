using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Connectors.Application;
using PrismRag.Connectors.Endpoints;
using PrismRag.Connectors.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;

namespace PrismRag.Connectors;

/// <summary>
/// The Connectors module as a host sees it (WP-8.1): data sources and their links, the connector catalogue the plugins
/// bring, the OAuth flow and the sync job. The API host maps its routes; the workers serve the <c>connectors</c> queue.
/// </summary>
public static class ConnectorsModule
{
    /// <summary>Registers the module: its context, the catalogue, the credentials, the data sources, the OAuth flow, the sync job and the routes.</summary>
    public static IServiceCollection AddConnectorsModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<ConnectorsDbContext>();
        services.AddScoped<PrismRag.Abstractions.Operations.ITenantDataEraser, ConnectorSecretEraser>();
        services.AddTenantRowEraser("connectors", "source_items", "sync_runs", "data_source_links", "data_sources");
        services.TryAddEnumerable(ServiceDescriptor.Scoped<PrismRag.Abstractions.Operations.ITenantExportContributor, ConnectorsExportContributor>());
        services.AddSingleton<IIntegrationEventMapper, ConnectorsEventMapper>();
        services.AddPrismRagEndpointSecurity();
        services.AddScoped<ConnectorCatalog>();
        services.AddScoped<DataSourceCredentials>();
        services.AddScoped<DataSources>();
        services.AddScoped<OAuthFlowService>();
        services.AddJobHandler<SyncJob, SyncJobHandler>();
        services.AddJobHandler<PruneJob, PruneJobHandler>();
        services.AddScoped<SyncLogQueries>();
        services.AddOptions<SyncSchedulerOptions>().Bind(configuration.GetSection(SyncSchedulerOptions.Section));
        services.AddSingleton<SyncScheduler>();
        services.AddHostedService(provider => provider.GetRequiredService<SyncScheduler>());
        services.AddEndpointModule<ConnectorsEndpointModule>();
        return services;
    }
}
