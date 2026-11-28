using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.AI.Runs;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Endpoints;
using PrismRag.Ingestion.Infrastructure;
using PrismRag.Knowledge.Contracts;

namespace PrismRag.Ingestion;

/// <summary>
/// The Ingestion module as a host sees it: the API host serves its routes and its progress streams; a worker that serves
/// the queue <c>ingestion</c> runs its jobs through the workflow run service, which the module registers.
/// </summary>
public static class IngestionModule
{
    /// <summary>
    /// Registers the module: its context, the run services with the built-in pipelines as the definitions of pipeline
    /// runs, the ingestion service and queries, the job handler, the progress relay and hub, the log retention, the
    /// reactions to uploads and deletions of documents, and the routes.
    /// </summary>
    public static IServiceCollection AddIngestionModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<IngestionDbContext>();
        services.AddPrismRagRuns(configuration);
        services.TryAddSingleton<IPipelineCatalog, BuiltInPipelineCatalog>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRunDefinitionSource, PipelineDefinitionSource>());
        services.TryAddSingleton(configuration.GetSection(CancellationOptions.Section).Get<CancellationOptions>() ?? new CancellationOptions());
        services.TryAddSingleton(configuration.GetSection(IngestionLogRetentionOptions.Section).Get<IngestionLogRetentionOptions>() ?? new IngestionLogRetentionOptions());
        services.TryAddSingleton<CancellationRegistry>();
        services.TryAddSingleton<IngestionProgressPublisher>();
        services.TryAddSingleton<IngestionProgressHub>();
        services.AddHostedService<IngestionProgressRelay>();
        services.AddSingleton<IngestionLogRetentionJob>();
        services.AddHostedService(provider => provider.GetRequiredService<IngestionLogRetentionJob>());
        services.AddScoped<IngestionRecorder>();
        services.AddScoped<IIngestionService, IngestionService>();
        services.AddScoped<IngestionQueries>();
        services.AddJobHandler<IngestionJob, IngestionJobHandler>();
        services.AddSingleton<IIntegrationEventMapper, IngestionEventMapper>();
        services.AddIntegrationEventHandler<DocumentsUploaded, AutoParseOnUpload, IngestionDbContext>(AutoParseOnUpload.Consumer);
        services.AddIntegrationEventHandler<DocumentsDeleted, CancelOnDelete, IngestionDbContext>(CancelOnDelete.Consumer);
        services.AddSetting(IngestionSettings.LogRetentionDays);
        services.AddPrismRagEndpointSecurity();
        services.AddEndpointModule<IngestionEndpointModule>();
        return services;
    }
}
