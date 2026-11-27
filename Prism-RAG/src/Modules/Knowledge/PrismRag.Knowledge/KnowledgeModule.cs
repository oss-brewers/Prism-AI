using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Endpoints;
using PrismRag.Knowledge.Infrastructure;

namespace PrismRag.Knowledge;

/// <summary>
/// The Knowledge module as a host sees it: datasets (WP-3.1), and with the later work packages of Phase 3 their documents,
/// files and chunks. The API host registers its routes; a worker that serves the queue <c>ingestion</c> runs its purge jobs.
/// </summary>
public static class KnowledgeModule
{
    /// <summary>
    /// Registers the module: its context, the handlers, the resolver of a dataset for the permission filter, the mapping
    /// of its events, the purge job, and the routes.
    /// </summary>
    public static IServiceCollection AddKnowledgeModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<KnowledgeDbContext>();
        services.AddPrismRagDispatching();
        services.AddRequestHandlersFrom(typeof(KnowledgeModule).Assembly);
        services.AddSingleton<IIntegrationEventMapper, KnowledgeEventMapper>();
        services.AddJobHandler<DatasetPurgeJob, DatasetPurgeJobHandler>();
        services.AddPrismRagEndpointSecurity();
        services.AddScoped<IResourceRefResolver, DatasetRefResolver>();
        services.AddEndpointModule<KnowledgeEndpointModule>();
        return services;
    }
}
