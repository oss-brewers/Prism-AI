using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Resilience;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Contracts;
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
    public static IServiceCollection AddKnowledgeModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<KnowledgeDbContext>();
        services.AddPrismRagDispatching();
        services.AddRequestHandlersFrom(typeof(KnowledgeModule).Assembly);
        services.AddSingleton<IIntegrationEventMapper, KnowledgeEventMapper>();
        services.AddJobHandler<DatasetPurgeJob, DatasetPurgeJobHandler>();
        services.AddOptions<UploadOptions>().Bind(configuration.GetSection(UploadOptions.Section))
            .Validate(options => options.MaxFileBytes > 0 && options.MaxFilesPerRequest > 0, $"{UploadOptions.Section}: a file and a request hold at least one byte and one file.")
            .Validate(options => options.MaxArchiveEntries > 0 && options.MaxArchiveExpandedBytes > 0 && options.MaxCompressionRatio > 0 && options.MaxArchiveDepth > 0 && options.MaxImagePixels > 0, $"{UploadOptions.Section}: the limits of containers and images are more than zero.")
            .ValidateOnStart();
        services.AddOptions<ContentScanningOptions>().Bind(configuration.GetSection(ContentScanningOptions.Section))
            .Validate(options => options.Timeout > TimeSpan.Zero && options.QuarantineRetention > TimeSpan.Zero, $"{ContentScanningOptions.Section}: the timeout and the retention are more than zero.").ValidateOnStart();
        services.AddScoped<UploadInspector>();
        services.AddScoped<ContentScanning>();
        services.AddOptions<BlobCollectorOptions>().Bind(configuration.GetSection(BlobCollectorOptions.Section))
            .Validate(options => options.GracePeriod >= TimeSpan.Zero && options.Interval > TimeSpan.Zero && options.BatchSize > 0, $"{BlobCollectorOptions.Section}: the grace period is not negative, and the interval and batch are more than zero.").ValidateOnStart();
        services.AddScoped<ContentStore>();
        services.AddScoped<DocumentUploader>();
        services.AddScoped<DocumentRemover>();
        services.AddScoped<IDocumentSink, DocumentSink>();

        // Document access lists from source permissions (FR-CON-011, WP-10.2): the writer behind the sink, and the check
        // the routes of one document ask.
        services.AddScoped<DocumentAccessWriter>();
        services.AddScoped<DocumentReadAccess>();
        services.AddScoped<IDocumentReadCheck>(provider => provider.GetRequiredService<DocumentReadAccess>());
        services.AddScoped<IDocumentAccessDirectory, DocumentAccessDirectory>();
        services.AddScoped<IDocumentLifecycle, DocumentLifecycle>();
        services.AddScoped<DatasetTemplates>();
        services.AddScoped<PrismRag.Abstractions.Functions.IReferenceData, ReferenceData>();
        services.AddScoped<PrismRag.Templates.Contracts.ITemplateDatasets>(provider => provider.GetRequiredService<DatasetTemplates>());
        services.AddSingleton<IIngestionTemplateModes, IngestionTemplateModes>();
        services.AddOptions<TransitionSetOptions>().Bind(configuration.GetSection(TransitionSetOptions.Section))
            .Validate(options => options.CacheLifetime > TimeSpan.Zero, $"{TransitionSetOptions.Section}: the cache lifetime is more than zero.").ValidateOnStart();
        services.AddSingleton<ITransitionSetProvider, TransitionSetProvider>();
        services.AddScoped<IChunkStore, ChunkStore>();
        services.AddScoped<ChunkEditor>();
        services.AddScoped<MetadataCatalog>();
        services.AddScoped<EmbeddingCompatibilityChecker>();
        services.AddScoped<FileManager>();
        services.AddScoped<UrlImporter>();
        services.AddScoped<PreviewRenderer>();
        services.AddOptions<UrlImportOptions>().Bind(configuration.GetSection(UrlImportOptions.Section))
            .Validate(options => options.Timeout > TimeSpan.Zero && options.MaxRedirects >= 0, $"{UrlImportOptions.Section}: the timeout is more than zero and the redirects are not negative.").ValidateOnStart();

        // The import's client reaches the address it checked, on every connection, redirects included (design document 07,
        // threat T4). It has none of the hosts' standard resilience: an address refused is refused again, and the retries
        // would spend the import's time limit on it.
#pragma warning disable EXTEXP0001 // For evaluation only, and the only way to drop that resilience. Here and not in .editorconfig because the mutation tool compiles this file without reading that (D-R1-75).
        services.AddHttpClient(UrlImporter.ClientName).ConfigurePrimaryHttpMessageHandler(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<UrlImportOptions>>().Value;
            var guard = new ProviderHttpOptions { AllowPrivateNetworks = settings.AllowPrivateNetworks };
            foreach (var host in settings.AllowedHosts)
            {
                guard.AllowedHosts.Add(host);
            }

            var handler = new SsrfGuard(guard, "an import", UrlImportOptions.Section).CreatePrimaryHandler();
            handler.AllowAutoRedirect = settings.MaxRedirects > 0;
            handler.MaxAutomaticRedirections = Math.Max(1, settings.MaxRedirects);
            return handler;
        }).RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

        services.AddScoped<IDatasetCatalog, DatasetCatalog>();
        services.AddScoped<IKnowledgeBrowser, KnowledgeBrowser>();

        // The folders of the file manager for other modules: the skill spaces read theirs (WP-10.6).
        services.AddScoped<IFileTree, FileTree>();
        services.AddScoped<TagSetService>();
        services.TryAddScoped<IDatasetRowQueries, DatasetRowQueries>();
        services.AddScoped<ResumableUploadService>();
        services.AddScoped<QuarantineQueries>();
        services.AddSingleton<QuarantinePurger>();
        services.AddSingleton<BlobCollector>();
        services.AddHostedService<BlobCollectorService>();
        services.AddPrismRagEndpointSecurity();
        services.AddScoped<IResourceRefResolver, DatasetRefResolver>();
        services.AddScoped<IResourceRefResolver, DocumentRefResolver>();
        services.AddScoped<DocumentWorkspace>();
        // A tenant's erasure (C6.5): the index records of its datasets, then its rows, the referring tables first.
        services.AddScoped<PrismRag.Abstractions.Operations.ITenantDataEraser, KnowledgeIndexEraser>();
        services.AddTenantRowEraser(
            "knowledge",
            "chunk_overrides",
            "dataset_rows",
            "dataset_templates",
            "document_generations",
            "documents",
            "files",
            "folders",
            "quarantined_uploads",
            "upload_sessions",
            "blobs",
            "datasets");

        // Quotas, deletion checks and export (WP-9.3): storage and documents measured, what a deletion left looked for,
        // and the datasets of a tenant's export.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<PrismRag.Abstractions.Operations.IQuotaMeasure, KnowledgeQuotaMeasure>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<PrismRag.Abstractions.Operations.IDeletionProbe, KnowledgeDeletionProbe>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<PrismRag.Abstractions.Operations.ITenantExportContributor, KnowledgeExportContributor>());
        services.AddEndpointModule<KnowledgeEndpointModule>();
        services.AddEndpointModule<FileEndpointModule>();
        return services;
    }
}
