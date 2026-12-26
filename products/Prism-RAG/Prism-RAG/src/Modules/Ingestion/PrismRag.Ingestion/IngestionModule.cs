using PrismRag.Abstractions.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Runs;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.ParserHosting;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Endpoints;
using PrismRag.Ingestion.Infrastructure;
using PrismRag.Ingestion.Pipeline;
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

        // The pipeline nodes (WP-3.11): they touch documents, generations and stage results, so they are the module's.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, BeginNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, ParserNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, ChunkerNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, TitleChunkerNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, IndexerNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, TransformerNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, CompilerNodeFactory>());

        // The stages (C1.4): the stage runner runs the built-in pipelines with them, without the workflow engine, unless
        // Prism:Rag:Ingestion:Engine is "workflow"; the nodes above run the same stages for the workflow engine.
        services.AddSingleton<Stages.IIngestionStage>(new BeginNodeFactory.BeginStage());
        services.AddSingleton<Stages.IIngestionStage>(new ParserNodeFactory.ParseStage());
        services.AddSingleton<Stages.IIngestionStage>(new ChunkerNodeFactory.ChunkStage(PrismRag.AI.Canvas.PipelineNodeTypes.TokenChunker, "token"));
        services.AddSingleton<Stages.IIngestionStage>(new ChunkerNodeFactory.ChunkStage(PrismRag.AI.Canvas.PipelineNodeTypes.TitleChunker, "title"));
        services.AddSingleton<Stages.IIngestionStage>(new TransformerNodeFactory.EnrichStage());
        services.AddSingleton<Stages.IIngestionStage>(new CompilerNodeFactory.CompileStage());
        services.AddSingleton<Stages.IIngestionStage>(new IndexerNodeFactory.IndexStage());
        services.TryAddSingleton(provider => new Stages.IngestionStageRegistry(provider.GetServices<Stages.IIngestionStage>()));
        services.TryAddSingleton(Stages.IngestionEngineOptions.From(configuration));
        services.TryAddSingleton(configuration.GetSection(Stages.StageRunnerOptions.Section).Get<Stages.StageRunnerOptions>() ?? new Stages.StageRunnerOptions());
        services.TryAddSingleton<Stages.StageRunner>();
        // The parser host (WP-5.1): parsers that ask for isolation run in a pool of supervised child processes.
        services.AddParserHosting(configuration);
        services.TryAddSingleton(configuration.GetSection(CancellationOptions.Section).Get<CancellationOptions>() ?? new CancellationOptions());
        services.TryAddSingleton(configuration.GetSection(IngestionLogRetentionOptions.Section).Get<IngestionLogRetentionOptions>() ?? new IngestionLogRetentionOptions());
        // The Indexer stage (WP-3.12): the embedding cache, the embedder, the generation switch.
        services.TryAddSingleton(configuration.GetSection(Indexing.IndexingOptions.Section).Get<Indexing.IndexingOptions>() ?? new Indexing.IndexingOptions());
        services.TryAddSingleton(configuration.GetSection(Pipeline.ImageLimits.Section).Get<Pipeline.ImageLimits>() ?? new Pipeline.ImageLimits());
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
        services.AddIntegrationEventHandler<DocumentsUploaded, ThumbnailOnUpload, IngestionDbContext>(ThumbnailOnUpload.Consumer);
        services.AddIntegrationEventHandler<DocumentsDeleted, CancelOnDelete, IngestionDbContext>(CancelOnDelete.Consumer);
        services.AddIntegrationEventHandler<DocumentsDeleted, DeletedDocumentCaches, IngestionDbContext>(DeletedDocumentCaches.Consumer);
        services.AddIntegrationEventHandler<DatasetDeleted, DeletedDatasetCaches, IngestionDbContext>(DeletedDatasetCaches.Consumer);
        services.AddSetting(IngestionSettings.LogRetentionDays);
        services.AddPrismRagEndpointSecurity();
        services.AddEndpointModule<IngestionEndpointModule>();

        // Custom pipelines (WP-6.13): their drafts, versions and test runs, and the versions datasets pin.
        services.AddScoped<Pipelines>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<PrismRag.Abstractions.Operations.IWorkspaceExportContributor, PipelineExportContributor>());
        services.AddScoped<PipelineTestRuns>();
        services.TryAddSingleton<PipelineTestCanvases>();
        services.AddScoped<IResourceRefResolver, PipelineRefResolver>();
        services.AddScoped<PrismRag.Knowledge.Contracts.IPipelineVersionDirectory, PipelineVersionDirectory>();
        services.AddEndpointModule<PipelineEndpointModule>();
        return services;
    }
}
