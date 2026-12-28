using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Access;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Infrastructure.Storage;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Indexing;
using PrismRag.Ingestion.Infrastructure;
using PrismRag.Ingestion.Stages;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Maintenance;

/// <summary>
/// A maintenance operation of the search store and what it was asked to do (table <c>search_operations</c>): the job
/// that runs it reads it here, as a job's envelope carries no data. An unfinished re-embedding of a dataset keeps its
/// documents from being parsed meanwhile.
/// </summary>
internal sealed class SearchOperation : ITenantOwned
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; set; }

    /// <summary>What it does, as <see cref="SearchOperationKinds"/> names it.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>The dataset of a re-embedding.</summary>
    public DatasetId? DatasetId { get; set; }

    /// <summary>The request, as JSON text.</summary>
    public string Request { get; set; } = "{}";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>When a re-embedding stopped on a failure; it stays unfinished, so that it can be carried on.</summary>
    public DateTimeOffset? FailedAt { get; set; }
}

/// <summary>
/// The cursor of a migration into a store (table <c>search_migrations</c>): the datasets copied so far, so that a
/// migration that stopped carries on where it was. It belongs to no workspace: a migration copies them all.
/// </summary>
internal sealed class SearchMigration
{
    /// <summary>The provider key of the store copied into.</summary>
    public string Target { get; set; } = string.Empty;

    /// <summary>The datasets copied so far.</summary>
    public List<Guid> Completed { get; set; } = [];

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>When the last run copied every dataset; a migration started after it copies them all again.</summary>
    public DateTimeOffset? FinishedAt { get; set; }
}

[EntityConfigurationFor(typeof(IngestionDbContext))]
internal sealed class SearchOperationConfiguration : IEntityTypeConfiguration<SearchOperation>
{
    public void Configure(EntityTypeBuilder<SearchOperation> builder)
    {
        builder.ToTable("search_operations");
        builder.HasKey(operation => operation.Id);
        builder.Property(operation => operation.Id).ValueGeneratedNever();
        builder.Property(operation => operation.Kind).HasMaxLength(40);
        builder.Property(operation => operation.Request).HasColumnType("jsonb");
        builder.HasIndex(operation => operation.DatasetId).HasFilter("finished_at IS NULL");
    }
}

[EntityConfigurationFor(typeof(IngestionDbContext))]
internal sealed class SearchMigrationConfiguration : IEntityTypeConfiguration<SearchMigration>
{
    public void Configure(EntityTypeBuilder<SearchMigration> builder)
    {
        builder.ToTable("search_migrations");
        builder.HasKey(migration => migration.Target);
        builder.Property(migration => migration.Target).HasMaxLength(100);
        builder.Property(migration => migration.Completed).HasColumnType("jsonb");
    }
}

/// <summary>The job of a maintenance operation, in the ingestion queue; its request is the operation's row.</summary>
/// <param name="Workspace">The workspace the operation was started in.</param>
/// <param name="Operation">The operation.</param>
internal sealed record SearchMaintenanceJob(TenantId Workspace, Guid Operation) : IJobPayload<SearchMaintenanceJob>
{
    private const string OperationKey = "operation";

    public static string JobType => "ingestion.search_maintenance";

    public static SearchMaintenanceJob FromEnvelope(JobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new SearchMaintenanceJob(envelope.Workspace.GetValueOrDefault(), Guid.Parse(envelope.Routing[OperationKey]));
    }

    public static JobEnvelope Envelope(TenantId workspace, Guid operation, IdFactory ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return new JobEnvelope
        {
            JobId = ids.NewGuid().ToString("N"),
            Queue = IngestionJob.Queue,
            JobType = JobType,
            Workspace = workspace,
            FairShareKey = workspace.ToString(),
            Routing = new Dictionary<string, string> { [OperationKey] = operation.ToString("D") },
        };
    }
}

/// <summary>
/// Starts the maintenance operations (design document 03, section 13.1; FR-DS-004): each is an operation of the current
/// workspace that a client follows, and a job that its row tells what to do.
/// </summary>
internal sealed class SearchMaintenanceStarter(IngestionDbContext context, IOperationTracker operations, IJobScheduler jobs, IServiceProvider services, ISearchIndexProvider search, IDocumentLifecycle documents, IModelResolver models, IKnowledgeContext workspace, TimeProvider clock)
{
    private readonly IdFactory _ids = new(clock);

    public async Task<Result<SearchOperationAccepted>> MigrateAsync(SearchMigrationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Schema)
        {
            // A migration of the schema works on the store the hosts use: it names no other.
            return string.IsNullOrWhiteSpace(request.Target)
                ? await StartAsync(SearchOperationKinds.MigrateSchema, null, request, cancellationToken).ConfigureAwait(false)
                : new ValidationError([new("target", "A migration of the schema works on the store the hosts use; name no target with it.")], SearchMaintenanceErrorCodes.Invalid);
        }

        return SearchMaintenance.CheckTarget(services, search, request.Target) is { } refused
            ? refused
            : await StartAsync(SearchOperationKinds.Migrate, null, request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<SearchOperationAccepted>> MigrateStorageAsync(StorageMigrationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Target))
        {
            return new ValidationError([new("target", "Name the provider key of the blob store, such as s3.")], SearchMaintenanceErrorCodes.Invalid);
        }

        if (string.Equals(request.Target, services.GetRequiredService<PortSelectionOptions>().ProviderFor(PortId.BlobStore), StringComparison.Ordinal))
        {
            return Error.Conflict(SearchMaintenanceErrorCodes.StorageSameStore, $"The hosts use {request.Target} already.");
        }

        return services.GetKeyedService<IBlobStore>(request.Target) is null
            ? Error.NotFound(SearchMaintenanceErrorCodes.StorageUnknownTarget, $"No enabled plugin registers a blob store under the key {request.Target}. Enable its plugin in Prism:Rag:Plugins:Load:Enabled and configure it.")
            : await StartAsync(SearchOperationKinds.MigrateStorage, null, request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<SearchOperationAccepted>> VerifyAsync(SearchVerificationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Samples is < 0 or > SearchVerificationRequest.MaximumSamples)
        {
            return new ValidationError([new("samples", $"Between 0 and {SearchVerificationRequest.MaximumSamples} samples.")], SearchMaintenanceErrorCodes.Invalid);
        }

        return SearchMaintenance.CheckTarget(services, search, request.Target) is { } refused
            ? refused
            : await StartAsync(SearchOperationKinds.Verify, null, request, cancellationToken).ConfigureAwait(false);
    }

    public Task<Result<SearchOperationAccepted>> RebuildAsync(SearchRebuildRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return StartAsync(SearchOperationKinds.Rebuild, null, request, cancellationToken);
    }

    public async Task<Result<SearchOperationAccepted>> ReembedAsync(DatasetId dataset, ReembedRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = await SearchMaintenance.EmbeddingModelAsync(models, request.Model, cancellationToken).ConfigureAwait(false);
        if (model.IsFailure)
        {
            return model.Error;
        }

        if ((await documents.ReadableDatasetsAsync([dataset], cancellationToken).ConfigureAwait(false)).Count == 0)
        {
            return Error.NotFound(KnowledgeErrors.DatasetNotFound, "There is no such dataset in this workspace.");
        }

        // A re-embedding that has not finished is carried on with its model, and refused with another.
        if (await context.Set<SearchOperation>().FirstOrDefaultAsync(row => row.DatasetId == dataset && row.FinishedAt == null, cancellationToken).ConfigureAwait(false) is { } pending)
        {
            var asked = JsonSerializer.Deserialize<ReembedRequest>(pending.Request, JsonSerializerOptions.Web)!;
            if (asked.Model != model.Value.Model)
            {
                return Error.Conflict(SearchMaintenanceErrorCodes.Reembedding, $"The dataset is being embedded again with {asked.Model}; ask for that model to carry it on.");
            }

            // One that is running is the answer; one that failed is carried on as an operation of its own, and keeps its failure.
            if (pending.FailedAt is null)
            {
                return new SearchOperationAccepted(pending.Id);
            }

            pending.FinishedAt = clock.GetUtcNow();
            return await StartAsync(SearchOperationKinds.Reembed, dataset, asked, cancellationToken).ConfigureAwait(false);
        }

        if (await context.Runs.AnyAsync(run => run.DatasetId == dataset && (run.Status == IngestionRunStatus.Queued || run.Status == IngestionRunStatus.Running), cancellationToken).ConfigureAwait(false))
        {
            return Error.Conflict(SearchMaintenanceErrorCodes.Busy, "A document of the dataset is being parsed; embed it again once its run has ended.");
        }

        return await StartAsync(SearchOperationKinds.Reembed, dataset, request with { Model = model.Value.Model }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<SearchOperationAccepted>> StartAsync<TRequest>(string kind, DatasetId? dataset, TRequest request, CancellationToken cancellationToken)
    {
        var current = workspace.Current ?? throw new InvalidOperationException("A maintenance operation belongs to a workspace: start it inside a workspace scope.");
        var operation = await operations.StartAsync(kind, dataset?.ToString(), cancellationToken).ConfigureAwait(false);
        context.Set<SearchOperation>().Add(new SearchOperation
        {
            Id = operation,
            TenantId = current,
            Kind = kind,
            DatasetId = dataset,
            Request = JsonSerializer.Serialize(request, JsonSerializerOptions.Web),
            CreatedAt = clock.GetUtcNow(),
        });
        jobs.Schedule(context, SearchMaintenanceJob.Envelope(current, operation, _ids));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new SearchOperationAccepted(operation);
    }
}

/// <summary>Runs a maintenance operation, and records its result or its failure on the operation.</summary>
internal sealed class SearchMaintenanceJobHandler(IngestionDbContext context, SearchMaintenance maintenance, IOperationTracker operations, TimeProvider clock) : IJobHandler<SearchMaintenanceJob>
{
    public async Task<JobOutcome> HandleAsync(SearchMaintenanceJob payload, JobContext jobContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var row = await context.Set<SearchOperation>().FirstOrDefaultAsync(operation => operation.Id == payload.Operation, cancellationToken).ConfigureAwait(false);
        if (row is null || row.FinishedAt is not null || row.FailedAt is not null)
        {
            return JobOutcome.Completed;
        }

        object result;
        try
        {
            result = row.Kind switch
            {
                SearchOperationKinds.Migrate => await maintenance.MigrateAsync(Read<SearchMigrationRequest>(row), row.Id, cancellationToken).ConfigureAwait(false),
                SearchOperationKinds.MigrateSchema => await maintenance.MigrateSchemaAsync(row.Id, cancellationToken).ConfigureAwait(false),
                SearchOperationKinds.Verify => await maintenance.VerifyAsync(Read<SearchVerificationRequest>(row), row.Id, cancellationToken).ConfigureAwait(false),
                SearchOperationKinds.Rebuild => await maintenance.RebuildAsync(Read<SearchRebuildRequest>(row), row.Id, cancellationToken).ConfigureAwait(false),
                SearchOperationKinds.MigrateStorage => await maintenance.MigrateStorageAsync(Read<StorageMigrationRequest>(row), row.Id, cancellationToken).ConfigureAwait(false),
                SearchOperationKinds.Reembed => await maintenance.ReembedAsync(row.DatasetId.GetValueOrDefault(), Read<ReembedRequest>(row), row.Id, cancellationToken).ConfigureAwait(false),
                _ => throw new PermanentPortException($"The maintenance operation {row.Kind} is not known."),
            };
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested && (jobContext.IsLastAttempt || failure is not (OperationCanceledException or TransientPortException)))
        {
            // A failure that would fail again ends the operation, where a passing one is tried again by the queue, until its
            // last attempt: nothing works on the operation after that, so it must not stay running (D-R1-95). A re-embedding
            // keeps its row, so that it can be carried on.
            await operations.FailAsync(row.Id, Error.Unprocessable("search.maintenance_failed", failure.Message), cancellationToken).ConfigureAwait(false);
            if (row.Kind == SearchOperationKinds.Reembed)
            {
                row.FailedAt = clock.GetUtcNow();
            }
            else
            {
                row.FinishedAt = clock.GetUtcNow();
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            return JobOutcome.Fail(failure.Message);
        }

        row.FinishedAt = clock.GetUtcNow();
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await operations.CompleteAsync(row.Id, JsonSerializer.Serialize(result, result.GetType(), JsonSerializerOptions.Web), cancellationToken).ConfigureAwait(false);
        return JobOutcome.Completed;
    }

    private static T Read<T>(SearchOperation row) => JsonSerializer.Deserialize<T>(row.Request, JsonSerializerOptions.Web)
        ?? throw new PermanentPortException($"The request of the operation {row.Id} cannot be read.");
}

/// <summary>
/// The maintenance of the search store (design document 03, section 13.1; FR-DS-004, FR-EXT-008): a migration copies every
/// dataset's records into another store, resumable dataset by dataset; a verification compares the two stores' counts and
/// samples; a rebuild runs every document's pipeline again as an index rebuild, which reads the stage results and the
/// embedding cache; and a re-embedding builds a generation of each document with another model and switches them all, with
/// the dataset's model, at once.
/// </summary>
internal sealed class SearchMaintenance(
    IngestionDbContext context,
    IServiceProvider services,
    ISearchIndexProvider search,
    IDatasetCatalog catalog,
    IDocumentLifecycle documents,
    IIngestionService ingestion,
    IModelResolver models,
    IBlobStore blobs,
    ChunkEmbedder embedder,
    GenerationSwitcher switcher,
    IndexingOptions options,
    IOperationTracker operations,
    SystemScope system,
    TimeProvider clock)
{
    /// <summary>How many records a migration reads and writes at a time.</summary>
    public const int CopyBatch = 500;

    /// <summary>How far from one the cosine of a sample's vector and its copy's may be.</summary>
    public const double VectorTolerance = 1e-4;

    /// <summary>
    /// Copies every blob of the store the hosts use, or of one workspace, into the target store, each verified by its hash;
    /// a run started again skips what the target holds already.
    /// </summary>
    public async Task<StorageMigrationResult> MigrateStorageAsync(StorageMigrationRequest request, Guid operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var target = services.GetKeyedService<IBlobStore>(request.Target)
            ?? throw new PermanentPortException($"No enabled plugin registers a blob store under the key {request.Target}.");
        var source = services.GetRequiredService<PortSelectionOptions>().ProviderFor(PortId.BlobStore) ?? string.Empty;
        IReadOnlyList<BlobPrefix> prefixes = request.TenantId is { } only ? [BlobPrefix.ForWorkspace(only)] : BlobPrefix.Roots;
        var copied = await BlobMigrator.CopyAsync(
            blobs,
            target,
            prefixes,
            (progress, token) => operations.ReportAsync(operation, 0, $"{progress.Copied} blobs copied ({progress.Bytes} bytes), {progress.Skipped} held already.", token),
            cancellationToken).ConfigureAwait(false);
        return new StorageMigrationResult(source, request.Target, copied.Copied, copied.Skipped, copied.Bytes);
    }

    /// <summary>The refusal of a target that is not another enabled store, or null for one that is.</summary>
    public static Error? CheckTarget(IServiceProvider services, ISearchIndexProvider search, string? target)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(search);
        if (string.IsNullOrWhiteSpace(target))
        {
            return new ValidationError([new("target", "Name the provider key of the store, such as qdrant.")], SearchMaintenanceErrorCodes.Invalid);
        }

        if (string.Equals(target, search.Key, StringComparison.Ordinal))
        {
            return Error.Conflict(SearchMaintenanceErrorCodes.SameStore, $"The hosts use {target} already.");
        }

        return services.GetKeyedService<ISearchIndexProvider>(target) is null
            ? Error.NotFound(SearchMaintenanceErrorCodes.UnknownTarget, $"No enabled plugin registers a search store under the key {target}. Enable its plugin in Prism:Rag:Plugins:Load:Enabled and configure it.")
            : null;
    }

    /// <summary>A model as a dataset names it, with the width of its vectors; refused when it is not an embedding model.</summary>
    public static async Task<Result<(string Model, int Dimensions)>> EmbeddingModelAsync(IModelResolver models, string? named, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(models);
        if (named is not { } reference || !ModelTarget.IsValid(reference))
        {
            return new ValidationError([new("model", "Write the model as a target: route:<name>, default:embedding, connection/model or model@instance@provider.")], ModelErrorCodes.TargetInvalid);
        }

        try
        {
            var facts = await models.DescribeAsync(reference, ModelKind.Embedding, cancellationToken).ConfigureAwait(false);
            if (!facts.Descriptor.Capabilities.HasFlag(ModelCapabilities.Embedding) || facts.Dimensions is not > 0)
            {
                return Error.Unprocessable(ModelErrorCodes.CapabilityMissing, $"{reference} is not an embedding model that says the width of its vectors.");
            }

            return (reference, facts.Dimensions.Value);
        }
        catch (ModelUnavailableException failure)
        {
            return failure.Error;
        }
    }

    /// <summary>
    /// Brings every collection of the store the hosts use to the schema of this build (C7.2): see <see cref="SearchSchemaMigrator"/>.
    /// The chunk collections of the widths of every dataset are the ones migrated by a store that cannot list its collections.
    /// </summary>
    public async Task<SearchSchemaMigrationResult> MigrateSchemaAsync(Guid operation, CancellationToken cancellationToken)
    {
        var widths = (await AllDatasetsAsync(cancellationToken).ConfigureAwait(false)).Select(dataset => dataset.EmbeddingDimensions).Distinct().ToList();
        var migrator = new SearchSchemaMigrator(search, new SearchMigrationCursors(context, clock), clock, (message, token) => operations.ReportAsync(operation, 0, message, token));
        return await migrator.MigrateAsync(widths, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Copies the records of every dataset not copied yet, with their vectors, into the target; a dataset at a time.</summary>
    public async Task<SearchMigrationResult> MigrateAsync(SearchMigrationRequest request, Guid operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = request.Target ?? string.Empty;
        var target = Target(key);
        var datasets = await AllDatasetsAsync(cancellationToken).ConfigureAwait(false);
        var cursor = await context.Set<SearchMigration>().FirstOrDefaultAsync(migration => migration.Target == key, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (cursor is null)
        {
            cursor = new SearchMigration { Target = key, StartedAt = now, UpdatedAt = now };
            context.Set<SearchMigration>().Add(cursor);
        }
        else if (cursor.FinishedAt is not null)
        {
            // A migration that finished is done again from the start: records may have changed since.
            cursor.Completed = [];
            cursor.FinishedAt = null;
            cursor.StartedAt = now;
            cursor.UpdatedAt = now;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var dimensions in datasets.Select(dataset => dataset.EmbeddingDimensions).Distinct())
        {
            await target.EnsureCollectionAsync(ChunkCollection.Spec(dimensions), cancellationToken).ConfigureAwait(false);
        }

        var resumed = datasets.Count(dataset => cursor.Completed.Contains(dataset.Id.Value));
        var copied = 0;
        long records = 0;
        foreach (var dataset in datasets.Where(dataset => !cursor.Completed.Contains(dataset.Id.Value)))
        {
            var collection = CollectionName.Chunks(dataset.EmbeddingDimensions);
            if (await ExistsAsync(search, collection, cancellationToken).ConfigureAwait(false))
            {
                var batch = new List<IndexRecord>(CopyBatch);
                var scan = new ScanRequest(new IndexScope(dataset.Workspace, dataset.Id)) { Fields = FieldSelection.All, IncludeUnavailable = true, BatchSize = CopyBatch };
                await foreach (var record in search.GetIndex(collection).ScanAsync(scan, cancellationToken).ConfigureAwait(false))
                {
                    batch.Add(record);
                    if (batch.Count == CopyBatch)
                    {
                        await target.GetIndex(collection).UpsertAsync(batch, cancellationToken).ConfigureAwait(false);
                        records += batch.Count;
                        batch.Clear();
                    }
                }

                await target.GetIndex(collection).UpsertAsync(batch, cancellationToken).ConfigureAwait(false);
                records += batch.Count;
            }

            cursor.Completed = [.. cursor.Completed, dataset.Id.Value];
            cursor.UpdatedAt = clock.GetUtcNow();
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            copied++;
            await operations.ReportAsync(operation, Percent(resumed + copied, datasets.Count), $"Copied {resumed + copied} of {datasets.Count} datasets.", cancellationToken).ConfigureAwait(false);
        }

        cursor.FinishedAt = clock.GetUtcNow();
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new SearchMigrationResult(search.Key, key, copied, records, resumed);
    }

    /// <summary>Compares each dataset's count of records in the two stores, and reads samples of it back from the other store.</summary>
    public async Task<SearchVerificationResult> VerifyAsync(SearchVerificationRequest request, Guid operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var target = Target(request.Target);
        var datasets = await AllDatasetsAsync(cancellationToken).ConfigureAwait(false);
        var verified = new List<DatasetVerification>();
        foreach (var dataset in datasets)
        {
            var collection = CollectionName.Chunks(dataset.EmbeddingDimensions);
            var scope = new IndexScope(dataset.Workspace, dataset.Id);
            verified.Add(await CompareAsync(search, target, collection, scope, request.Samples, cancellationToken).ConfigureAwait(false));
            await operations.ReportAsync(operation, Percent(verified.Count, datasets.Count), $"Compared {verified.Count} of {datasets.Count} datasets.", cancellationToken).ConfigureAwait(false);
        }

        return new SearchVerificationResult(search.Key, request.Target, verified.All(dataset => dataset.Matches), verified);
    }

    /// <summary>
    /// Starts an index rebuild of each document of the datasets that has an active generation: its pipeline runs again
    /// from the stage results it stored, with the vectors the embedding cache keeps, and its manual changes applied again.
    /// First it removes the records no run would replace and search must not show (<see cref="RemoveStaleAsync"/>).
    /// </summary>
    public async Task<SearchRebuildResult> RebuildAsync(SearchRebuildRequest request, Guid operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var named = request.DatasetIds?.ToHashSet();
        var datasets = (await AllDatasetsAsync(cancellationToken).ConfigureAwait(false)).Where(dataset => named is null || named.Count == 0 || named.Contains(dataset.Id)).ToList();
        var (rebuilt, started, busy, removed) = (0, 0, 0, 0);
        foreach (var dataset in datasets)
        {
            using (WorkspaceScope.Begin(dataset.Workspace))
            {
                var reembedding = await context.Set<SearchOperation>().AnyAsync(row => row.DatasetId == dataset.Id && row.FinishedAt == null, cancellationToken).ConfigureAwait(false);
                removed += await RemoveStaleAsync(dataset, reembedding, cancellationToken).ConfigureAwait(false);
                var indexed = await documents.IndexedAsync(dataset.Id, cancellationToken).ConfigureAwait(false);
                var ids = indexed.Select(document => document.Id).ToList();
                var running = await RunningAsync(ids, cancellationToken).ConfigureAwait(false);
                var free = reembedding ? [] : ids.Except(running).ToList();
                busy += ids.Count - free.Count;
                foreach (var batch in free.Chunk(IngestionDocumentsRequest.MaximumDocuments))
                {
                    var result = await ingestion.StartAsync(dataset.Id, new IngestionDocumentsRequest(batch), IngestionTriggers.Rebuild, cancellationToken).ConfigureAwait(false);
                    if (result.IsFailure)
                    {
                        // A run started meanwhile: the batch is left out, as a busy document is.
                        busy += batch.Length;
                        continue;
                    }

                    started += batch.Length;
                }
            }

            rebuilt++;
            await operations.ReportAsync(operation, Percent(rebuilt, datasets.Count), $"Started the rebuild of {rebuilt} of {datasets.Count} datasets.", cancellationToken).ConfigureAwait(false);
        }

        return new SearchRebuildResult(rebuilt, started, busy, removed);
    }

    /// <summary>
    /// Removes the records of a dataset that search must not show and that no run will replace: every record of a document
    /// that no longer exists, and, of a document without a run that has not ended, the records of each generation other
    /// than its active one. A delete that matched nothing left them behind: the Qdrant store before WP-9.9 matched no
    /// document id written as the platform writes it, so neither a document's removal nor a generation's retirement or
    /// abandonment removed a record (D-R1-06). While the dataset is being embedded again no generation is touched, as a
    /// re-embedding builds generations without a run. Answers how many documents had records removed.
    /// </summary>
    private async Task<int> RemoveStaleAsync(SearchableDataset dataset, bool reembedding, CancellationToken cancellationToken)
    {
        var collection = CollectionName.Chunks(dataset.EmbeddingDimensions);
        if (!await ExistsAsync(search, collection, cancellationToken).ConfigureAwait(false))
        {
            return 0;
        }

        var index = search.GetIndex(collection);
        var scope = new IndexScope(dataset.Workspace, dataset.Id);
        var generations = new Dictionary<DocumentId, HashSet<int>>();
        await foreach (var record in index.ScanAsync(new ScanRequest(scope) { Fields = FieldSelection.Only(IndexFields.Kind), IncludeUnavailable = true, BatchSize = CopyBatch }, cancellationToken).ConfigureAwait(false))
        {
            if (record.Document is { } document)
            {
                if (!generations.TryGetValue(document, out var seen))
                {
                    generations[document] = seen = [];
                }

                seen.Add(record.Generation);
            }
        }

        var removed = 0;
        foreach (var batch in generations.Keys.Chunk(IngestionDocumentsRequest.MaximumDocuments))
        {
            var active = (await documents.FindAsync(dataset.Id, batch, cancellationToken).ConfigureAwait(false)).ToDictionary(document => document.Id, document => document.ActiveGeneration);
            var gone = batch.Where(document => !active.ContainsKey(document)).ToList();
            if (gone.Count > 0)
            {
                // A document id is never used again, so the records of one that is not there are never wanted.
                await index.DeleteAsync(scope, Filter.In(IndexFields.DocumentId, [.. gone.Select(document => (FilterValue)document.ToString())]), cancellationToken).ConfigureAwait(false);
                removed += gone.Count;
            }

            List<DocumentId> mixed = reembedding ? [] : [.. active.Where(item => generations[item.Key].Any(generation => generation != item.Value)).Select(item => item.Key)];
            if (mixed.Count == 0)
            {
                continue;
            }

            // A run started after this read waits the guard delay after beginning its generation before it writes a record.
            foreach (var document in mixed.Except(await RunningAsync(mixed, cancellationToken).ConfigureAwait(false)))
            {
                await index.DeleteAsync(
                    scope,
                    Filter.And(Filter.Eq(IndexFields.DocumentId, document.ToString()), Filter.Not(Filter.Eq(IndexFields.Generation, active[document]))),
                    cancellationToken).ConfigureAwait(false);
                removed++;
            }
        }

        return removed;
    }

    // The documents among those given with a run that has not ended.
    private async Task<List<DocumentId>> RunningAsync(List<DocumentId> ids, CancellationToken cancellationToken) =>
        await context.Runs.Where(run => ids.Contains(run.DocumentId) && (run.Status == IngestionRunStatus.Queued || run.Status == IngestionRunStatus.Running))
            .Select(run => run.DocumentId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Embeds every document of a dataset of the current workspace again with another model (FR-DS-004), from the chunks of
    /// its active generation with their manual changes, while search reads the old vectors; then the dataset's model
    /// switches in one transaction, and the old records go. A model of another width writes the collection of that width,
    /// so each document keeps its generation and only its vectors move, and the switch is the dataset's alone. A model of
    /// the same width writes a generation of each document beside the active one, and the switch makes every new generation
    /// active with the model. A failure before the switch changes nothing search sees, and asking again carries the work on.
    /// </summary>
    public async Task<ReembedResult> ReembedAsync(DatasetId dataset, ReembedRequest request, Guid operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = await EmbeddingModelAsync(models, request.Model, cancellationToken).ConfigureAwait(false);
        if (model.IsFailure)
        {
            throw new PermanentPortException(model.Error.Message);
        }

        var (name, dimensions) = model.Value;
        var planned = new List<(IndexedDocument Document, DocumentIndexContext Context, DocumentIndexContext Old, int Generation)>();
        foreach (var document in await documents.IndexedAsync(dataset, cancellationToken).ConfigureAwait(false))
        {
            if (await documents.IndexContextAsync(document.Id, cancellationToken).ConfigureAwait(false) is not { } old
                || await documents.FindAsync(document.Id, cancellationToken).ConfigureAwait(false) is not { } found)
            {
                continue;
            }

            // In the collection of another width the active generation is free; in the same one, the generation after it is
            // built, the same each time the work is carried on, so that a second attempt replaces the first.
            var generation = old.EmbeddingDimensions == dimensions ? document.ActiveGeneration + 1 : document.ActiveGeneration;
            if (generation != document.ActiveGeneration)
            {
                await documents.BeginGenerationAsync(document.Id, generation, EffectiveConfiguration.Of(found).ConfigHash, cancellationToken).ConfigureAwait(false);
            }

            planned.Add((document, old with { EmbeddingModel = name, EmbeddingDimensions = dimensions }, old, generation));
        }

        // A document building a generation beside its active one is in the transition set before a record of it is written.
        if (planned.Any(item => item.Generation != item.Document.ActiveGeneration))
        {
            await switcher.GuardAsync(cancellationToken).ConfigureAwait(false);
        }

        var stages = new StageResultStore(blobs);
        var switches = new List<GenerationSwitch>();
        var embedded = 0;
        foreach (var (document, target, _, generation) in planned)
        {
            List<PrismRag.Abstractions.Documents.Chunk> chunks;
            try
            {
                chunks = ChunkStage.ReadChunks(await stages.ReadAsync(BlobKey.Parse(document.StageResults[^1]), null, cancellationToken).ConfigureAwait(false)).ToList();
            }
            catch (StageResultException failure)
            {
                // Without its chunks a document cannot be embedded again; the dataset keeps its model, and asking again carries on.
                throw new PermanentPortException($"The chunks of the document {document.Id} cannot be read, so the dataset keeps its model: {failure.Message}", failure);
            }

            chunks = ChunkOverrideApplier.Apply(chunks, await documents.OverridesAsync(document.Id, cancellationToken).ConfigureAwait(false));
            var index = await switcher.IndexAsync(target, cancellationToken).ConfigureAwait(false);
            var session = await embedder.BeginAsync(target, target.Indexer, options.EmbeddingBatchSize, cancellationToken).ConfigureAwait(false);
            foreach (var batch in chunks.Chunk(options.UpsertBatchSize))
            {
                var vectors = await session.EmbedAsync(batch, cancellationToken).ConfigureAwait(false);
                var now = clock.GetUtcNow();
                await index.UpsertAsync([.. batch.Select((chunk, position) => IndexRecordMapper.Map(chunk, vectors.Vectors[position], target, generation, now))], cancellationToken).ConfigureAwait(false);
            }

            if (generation != document.ActiveGeneration)
            {
                var rows = IndexRecordMapper.Rows(chunks);
                if (rows.Count > 0)
                {
                    await documents.WriteRowsAsync(document.Id, generation, rows, cancellationToken).ConfigureAwait(false);
                }

                switches.Add(new GenerationSwitch(document.Id, generation, document.Stats with { Chunks = chunks.Count, Tokens = chunks.Sum(chunk => (long)chunk.TokenCount) }, document.StageResults));
            }

            embedded++;
            await operations.ReportAsync(operation, Math.Min(95, Percent(embedded, planned.Count)), $"Embedded {embedded} of {planned.Count} documents again.", cancellationToken).ConfigureAwait(false);
        }

        if (!await documents.SwitchEmbeddingModelAsync(dataset, name, dimensions, switches, cancellationToken).ConfigureAwait(false))
        {
            throw new PermanentPortException("The dataset, or a document or generation of it, is gone: the dataset keeps its model.");
        }

        // Search reads the new vectors now; the old records go once every cached transition set and dataset has seen the switch.
        await switcher.GuardAsync(cancellationToken).ConfigureAwait(false);
        foreach (var (document, _, old, generation) in planned)
        {
            if (generation != document.ActiveGeneration)
            {
                await documents.SettleOverridesAsync(document.Id, generation, keep: true, cancellationToken).ConfigureAwait(false);
            }

            if (await ExistsAsync(search, CollectionName.Chunks(old.EmbeddingDimensions), cancellationToken).ConfigureAwait(false))
            {
                var stale = Filter.Eq(IndexFields.DocumentId, document.Id.ToString());
                await search.GetIndex(CollectionName.Chunks(old.EmbeddingDimensions)).DeleteAsync(
                    new IndexScope(old.Workspace, old.Dataset),
                    generation == document.ActiveGeneration ? stale : Filter.And(stale, Filter.Not(Filter.Eq(IndexFields.Generation, generation))),
                    cancellationToken).ConfigureAwait(false);
            }
        }

        if (switches.Count > 0)
        {
            await switcher.GuardAsync(cancellationToken).ConfigureAwait(false);
            foreach (var change in switches)
            {
                foreach (var released in await documents.CompleteGenerationAsync(change.Document, cancellationToken).ConfigureAwait(false))
                {
                    if (BlobKey.TryParse(released, out var key))
                    {
                        await blobs.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }

        return new ReembedResult(name, dimensions, embedded);
    }

    /// <summary>
    /// How one dataset compares in two stores: its count of records in each, and samples of it read back from the other by
    /// their ids. A verification asks it of every dataset, and a migration of the schema is checked by it (C7.2).
    /// </summary>
    internal static async Task<DatasetVerification> CompareAsync(ISearchIndexProvider source, ISearchIndexProvider target, CollectionName collection, IndexScope scope, int samples, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(scope);
        var sourceExists = await ExistsAsync(source, collection, cancellationToken).ConfigureAwait(false);
        var targetExists = await ExistsAsync(target, collection, cancellationToken).ConfigureAwait(false);
        var sourceCount = sourceExists ? await CountAsync(source.GetIndex(collection), scope, cancellationToken).ConfigureAwait(false) : 0;
        var targetCount = targetExists ? await CountAsync(target.GetIndex(collection), scope, cancellationToken).ConfigureAwait(false) : 0;
        var (sampled, mismatches) = sourceExists && targetExists
            ? await SampleAsync(source.GetIndex(collection), target.GetIndex(collection), scope, samples, cancellationToken).ConfigureAwait(false)
            : (0, 0);
        return new DatasetVerification(scope.Datasets[0], scope.Workspace, sourceCount, targetCount, sampled, mismatches);
    }

    private static int Percent(int done, int total) => total == 0 ? 100 : (int)(done * 100L / total);

    private static async Task<bool> ExistsAsync(ISearchIndexProvider store, CollectionName collection, CancellationToken cancellationToken)
    {
        try
        {
            await store.GetStatsAsync(collection, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (PermanentPortException)
        {
            return false;
        }
    }

    private static async Task<long> CountAsync(ISearchIndex index, IndexScope scope, CancellationToken cancellationToken)
    {
        long count = 0;
        await foreach (var _ in index.ScanAsync(new ScanRequest(scope) { Fields = FieldSelection.Only(IndexFields.Kind), IncludeUnavailable = true, BatchSize = CopyBatch }, cancellationToken).ConfigureAwait(false))
        {
            count++;
        }

        return count;
    }

    // Each sample is read back from the target by its id: it must be there with the same text, generation and direction of
    // vector (a store of cosine distance keeps a vector at unit length). Comparing records rather than rankings keeps two
    // approximate indexes from disagreeing about near ties, and searching is the retrieval module's alone.
    private static async Task<(int Samples, int Mismatches)> SampleAsync(ISearchIndex source, ISearchIndex target, IndexScope scope, int count, CancellationToken cancellationToken)
    {
        var (samples, mismatches) = (0, 0);
        await foreach (var record in source.ScanAsync(new ScanRequest(scope) { Fields = FieldSelection.All, IncludeUnavailable = true, Limit = count }, cancellationToken).ConfigureAwait(false))
        {
            var copy = await target.GetAsync(scope, record.Id, FieldSelection.All, cancellationToken).ConfigureAwait(false);
            samples++;
            if (copy is null
                || copy.Generation != record.Generation
                || !Equals(copy.Fields.GetValueOrDefault(IndexFields.Text), record.Fields.GetValueOrDefault(IndexFields.Text))
                || !SameDirection(copy.Vector.Span, record.Vector.Span))
            {
                mismatches++;
            }
        }

        return (samples, mismatches);
    }

    internal static bool SameDirection(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        if (left.IsEmpty)
        {
            return true;
        }

        double dot = 0, leftLength = 0, rightLength = 0;
        for (var index = 0; index < left.Length; index++)
        {
            dot += left[index] * right[index];
            leftLength += left[index] * left[index];
            rightLength += right[index] * right[index];
        }

        return leftLength == 0 || rightLength == 0 ? leftLength == rightLength : dot / Math.Sqrt(leftLength * rightLength) > 1 - VectorTolerance;
    }

    // The store a migration or verification names, which the starter checked.
    private ISearchIndexProvider Target(string key) =>
        CheckTarget(services, search, key) is { } refused
            ? throw new PermanentPortException(refused.Message)
            : services.GetRequiredKeyedService<ISearchIndexProvider>(key);

    private async Task<IReadOnlyList<SearchableDataset>> AllDatasetsAsync(CancellationToken cancellationToken)
    {
        using (system.Begin("search maintenance reads every dataset"))
        {
            return await catalog.AllAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
