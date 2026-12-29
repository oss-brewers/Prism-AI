using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.ParserHosting;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Endpoints;
using PrismRag.Ingestion.Infrastructure;
using PrismRag.Ingestion.Stages;
using PrismRag.Knowledge.Contracts;

namespace PrismRag.Ingestion;

/// <summary>
/// The Ingestion module as a host sees it: the API host serves its routes and its progress streams; a worker that serves
/// the queue <c>ingestion</c> runs its jobs with the stage runner.
/// </summary>
public static class IngestionModule
{
    /// <summary>
    /// Registers the module: its context, the stages and the stage runner, the ingestion service and queries, the job handler, the progress relay and hub, the log retention, the
    /// reactions to uploads and deletions of documents, and the routes.
    /// </summary>
    public static IServiceCollection AddIngestionModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<PrismRag.Abstractions.Operations.IQuotaMeasure, IngestionQuotaMeasure>());
        services.AddModuleDbContext<IngestionDbContext>();
        services.AddTenantRowEraser("ingestion", "ingestion_messages", "ingestion_stage_runs", "ingestion_runs", "embedding_cache", "enrichment_cache", "search_operations", "search_migrations");
        services.TryAddSingleton<IPipelineCatalog, BuiltInPipelineCatalog>();

        // The stages (C1.4, C3.2): the stage runner runs a dataset's stages with them.
        services.AddSingleton<IIngestionStage>(new BeginStage());
        services.AddSingleton<IIngestionStage>(new ParseStage());
        services.AddSingleton<IIngestionStage>(new ChunkStage(IngestionStageTypes.TokenChunker, "token"));
        services.AddSingleton<IIngestionStage>(new ChunkStage(IngestionStageTypes.TitleChunker, "title"));
        services.AddSingleton<IIngestionStage>(new EnrichStage());
        services.AddSingleton<IIngestionStage>(new ExtractStage());
        services.AddSingleton<IIngestionStage>(new CompileStage());
        services.AddSingleton<IIngestionStage>(new IndexStage());
        services.TryAddSingleton(provider => new Stages.IngestionStageRegistry(provider.GetServices<Stages.IIngestionStage>()));
        services.TryAddSingleton(configuration.GetSection(Stages.StageRunnerOptions.Section).Get<Stages.StageRunnerOptions>() ?? new Stages.StageRunnerOptions());
        services.TryAddSingleton<Stages.StageRunner>();
        services.AddScoped<PrismRag.Templates.Contracts.ITemplateTrialRunner, Application.IngestionTrial>();
        // The parser host (WP-5.1): parsers that ask for isolation run in a pool of supervised child processes.
        services.AddParserHosting(configuration);
        services.TryAddSingleton(configuration.GetSection(CancellationOptions.Section).Get<CancellationOptions>() ?? new CancellationOptions());
        services.TryAddSingleton(configuration.GetSection(IngestionLogRetentionOptions.Section).Get<IngestionLogRetentionOptions>() ?? new IngestionLogRetentionOptions());
        // The Indexer stage (WP-3.12): the embedding cache, the embedder, the generation switch.
        services.TryAddSingleton(configuration.GetSection(Indexing.IndexingOptions.Section).Get<Indexing.IndexingOptions>() ?? new Indexing.IndexingOptions());
        services.TryAddSingleton(configuration.GetSection(Stages.ImageLimits.Section).Get<Stages.ImageLimits>() ?? new Stages.ImageLimits());
        services.TryAddSingleton(configuration.GetSection(Indexing.EmbeddingCacheOptions.Section).Get<Indexing.EmbeddingCacheOptions>() ?? new Indexing.EmbeddingCacheOptions());
        services.AddScoped<Indexing.IEmbeddingCache, Indexing.EmbeddingCache>();
        services.AddScoped<IEnrichmentCache, EnrichmentCache>();
        services.AddScoped(provider => new Indexing.ChunkEmbedder(provider.GetRequiredService<IModelResolver>(), provider.GetRequiredService<Indexing.IEmbeddingCache>(), provider.GetService<ITokenCounterProvider>()));
        services.AddScoped<Indexing.GenerationSwitcher>();
        services.AddScoped<IChunkIndexer, Indexing.ChunkIndexer>();
        services.AddSingleton<Indexing.EmbeddingCacheEvictionJob>();
        services.AddHostedService(provider => provider.GetRequiredService<Indexing.EmbeddingCacheEvictionJob>());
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
        services.AddJobHandler<ThumbnailJob, ThumbnailGenerator>();
        // The search store's maintenance (WP-5.13): migration, verification, rebuild and re-embedding, as operations.
        services.AddScoped<Maintenance.SearchMaintenanceStarter>();
        services.AddScoped<Maintenance.SearchMaintenance>();
        services.AddJobHandler<Maintenance.SearchMaintenanceJob, Maintenance.SearchMaintenanceJobHandler>();
        services.AddSingleton<IIntegrationEventMapper, IngestionEventMapper>();
        services.AddIntegrationEventHandler<DocumentsUploaded, AutoParseOnUpload, IngestionDbContext>(AutoParseOnUpload.Consumer);
        services.AddIntegrationEventHandler<DatasetReapplyRequested, ReapplyOnRequest, IngestionDbContext>(ReapplyOnRequest.Consumer);
        services.AddIntegrationEventHandler<DocumentsUploaded, ThumbnailOnUpload, IngestionDbContext>(ThumbnailOnUpload.Consumer);
        services.AddIntegrationEventHandler<DocumentsDeleted, CancelOnDelete, IngestionDbContext>(CancelOnDelete.Consumer);
        services.AddIntegrationEventHandler<DocumentsDeleted, DeletedDocumentCaches, IngestionDbContext>(DeletedDocumentCaches.Consumer);
        services.AddIntegrationEventHandler<DatasetDeleted, DeletedDatasetCaches, IngestionDbContext>(DeletedDatasetCaches.Consumer);
        services.AddSetting(IngestionSettings.LogRetentionDays);
        services.AddPrismRagEndpointSecurity();
        services.AddEndpointModule<IngestionEndpointModule>();

        return services;
    }
}
