using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Pipeline;

/// <summary>What an enricher answered for some content (table <c>enrichment_cache</c>), keyed by the enricher, the model and the enricher's key.</summary>
internal sealed class EnrichmentCacheEntry : IWorkspaceOwned
{
    public WorkspaceId WorkspaceId { get; set; }

    /// <summary>The SHA-256 of the enricher, the model and the enricher's own key, in lower-case hexadecimal.</summary>
    public string Key { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The dataset whose content first had the answer made: its deletion takes the answer (NFR-PRIV-003).</summary>
    public Guid? DatasetId { get; set; }

    /// <summary>The document whose content first had the answer made: its deletion takes the answer (NFR-PRIV-003).</summary>
    public Guid? DocumentId { get; set; }
}

[EntityConfigurationFor(typeof(Infrastructure.IngestionDbContext))]
internal sealed class EnrichmentCacheEntryConfiguration : IEntityTypeConfiguration<EnrichmentCacheEntry>
{
    public void Configure(EntityTypeBuilder<EnrichmentCacheEntry> builder)
    {
        builder.ToTable("enrichment_cache");
        builder.HasKey(entry => new { entry.WorkspaceId, entry.Key });
        builder.Property(entry => entry.Key).HasMaxLength(64);
        builder.HasIndex(entry => entry.CreatedAt);
        builder.HasIndex(entry => new { entry.WorkspaceId, entry.DocumentId });
        builder.HasIndex(entry => new { entry.WorkspaceId, entry.DatasetId });
    }
}

/// <summary>
/// What enrichers answered before (FR-ENR-006): the same content, sent by the same enricher to the same model with the
/// same prompt, is never sent again in a workspace, so re-running unchanged chunks makes no model calls.
/// </summary>
internal interface IEnrichmentCache
{
    /// <summary>The value cached under the key, or null.</summary>
    Task<string?> GetAsync(string key, CancellationToken cancellationToken);

    /// <summary>Caches a value, made from the content of the owner given; one already cached, by this caller or another, is kept as it is.</summary>
    Task PutAsync(string key, string value, Indexing.CacheOwner? owner, CancellationToken cancellationToken);
}

/// <summary>The enrichment cache in the table <c>enrichment_cache</c> of the current workspace.</summary>
internal sealed class EnrichmentCache(Infrastructure.IngestionDbContext context, TimeProvider clock) : IEnrichmentCache
{
    /// <summary>The key of an entry: the enricher, the model, and the enricher's own key.</summary>
    public static string KeyOf(string enricher, string model, ContentHash key) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"{enricher}|{model}|{key.ToHex()}")));

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken) =>
        await context.Set<EnrichmentCacheEntry>().AsNoTracking().Where(entry => entry.Key == key).Select(entry => entry.Value).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public async Task PutAsync(string key, string value, Indexing.CacheOwner? owner, CancellationToken cancellationToken)
    {
        var workspace = (WorkspaceScope.CurrentWorkspace ?? throw new InvalidOperationException("The enrichment cache is a workspace's.")).Value;
        var now = clock.GetUtcNow();
        var dataset = owner?.Dataset.Value;
        var document = owner?.Document?.Value;
        await context.Database.ExecuteSqlAsync(
            $"INSERT INTO enrichment_cache (workspace_id, key, value, created_at, dataset_id, document_id) VALUES ({workspace}, {key}, {value}, {now}, {dataset}, {document}) ON CONFLICT DO NOTHING",
            cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// The enrichment context of one enricher on one document (design document 05, section 9): its settings, the chat model
/// resolved for it under its own feature (so that its cost is metered to the document), the enrichment cache keyed by the
/// enricher and the model, and the warnings it gives, which the transformer stage hands on. The cache is shared by the
/// batches that run at once, so it is used one call at a time.
/// </summary>
internal sealed class IngestionEnrichmentContext(
    WorkspaceId workspace,
    DatasetId dataset,
    DocumentId document,
    string documentName,
    DateTimeOffset documentUpdatedAt,
    string enricher,
    string model,
    JsonElement? settings,
    IChatClient? chat,
    IEnrichmentCache cache) : EnrichmentContext, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public void Dispose() => _gate.Dispose();

    public ConcurrentQueue<StageWarning> Warnings { get; } = new();

    public override WorkspaceId Workspace => workspace;

    public override DatasetId Dataset => dataset;

    public override DocumentId Document => document;

    public override string DocumentName => documentName;

    public override DateTimeOffset DocumentUpdatedAt => documentUpdatedAt;

    public override JsonElement? Settings => settings;

    public override IChatClient? ChatModel => chat;

    public override IProgress<StageProgress> Progress { get; } = new Progress<StageProgress>();

    public override void Warn(StageWarning warning) => Warnings.Enqueue(warning);

    public override async ValueTask<string?> GetCachedAsync(ContentHash key, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await cache.GetAsync(EnrichmentCache.KeyOf(enricher, model, key), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public override async ValueTask SetCachedAsync(ContentHash key, string value, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await cache.PutAsync(EnrichmentCache.KeyOf(enricher, model, key), value, new Indexing.CacheOwner(dataset, document), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>
/// The transformer node (design document 05, section 9; FR-ENR-006, FR-ENR-007): applies the enrichers its settings enable to
/// the chunks that are searched, in batches of <c>batchSize</c> chunks (or fewer, to stay within <c>batchCharacters</c>),
/// <c>concurrency</c> batches at a time, an enricher of the whole document given every chunk at once; then rewrites the chunk
/// file. An enricher that fails leaves the chunks without its field and warns, unless <c>required</c>, which fails the run.
/// With no enricher enabled, it passes the chunks on as they are.
/// </summary>
internal sealed class TransformerNodeFactory() : PipelineNodeFactory(PipelineNodeTypes.Transformer, "Transformer", NodeCategory.Ingestion, Schema)
{
    /// <summary>The enrichers the settings may enable, in the order they run.</summary>
    public static IReadOnlyList<string> Enrichers { get; } = ["keywords", "questions", "tags", "summary", "metadata"];

    /// <summary>The prefix of the features the gateway meters enrichment under, one per enricher.</summary>
    public const string FeaturePrefix = "ingestion.enrichment.";

    /// <summary>The code of the warning for an enricher that failed.</summary>
    public const string FailedWarning = "enrich.failed";

    /// <summary>The file name of the enriched chunks' stage result.</summary>
    public const string ResultName = "chunks.jsonl";

    /// <summary>The schema of the node's settings.</summary>
    public static JsonSchemaDocument Schema { get; } = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "model":{"type":"string","title":"Chat model","description":"model@instance@provider; the workspace's default chat model when not set"},
          "required":{"type":"boolean","default":false,"title":"Fail the run when an enrichment fails"},
          "batchSize":{"type":"integer","minimum":1,"maximum":64,"default":16},
          "batchCharacters":{"type":"integer","minimum":1000,"maximum":200000,"default":24000},
          "concurrency":{"type":"integer","minimum":1,"maximum":8,"default":4},
          "keywords":{"type":"object","properties":{"count":{"type":"integer","minimum":0,"maximum":30},"prompt":{"type":"string"}},"additionalProperties":false},
          "questions":{"type":"object","properties":{"count":{"type":"integer","minimum":0,"maximum":10},"prompt":{"type":"string"}},"additionalProperties":false},
          "tags":{"type":"object","required":["tagSet"],"properties":{"tagSet":{"type":"string"},"count":{"type":"integer","minimum":1,"maximum":10},"prompt":{"type":"string"}},"additionalProperties":false},
          "summary":{"type":"object","properties":{"prompt":{"type":"string"},"documentPrompt":{"type":"string"},"concurrency":{"type":"integer","minimum":1,"maximum":8}},"additionalProperties":false},
          "metadata":{"type":"object","properties":{"fields":{"type":"array"},"builtIn":{"type":"array","items":{"type":"string"}},"samples":{"type":"integer","minimum":1,"maximum":32},"prompt":{"type":"string"}},"additionalProperties":false}
        },"additionalProperties":false}
        """);

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public override ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(context);
        return new TransformerExecutor(context.ExecutorId, node, context.Services);
    }

    /// <summary>The enrichers a node's settings enable, each with its own settings.</summary>
    public static IReadOnlyList<(string Id, JsonElement Settings)> Enabled(JsonElement config) =>
        config.ValueKind != JsonValueKind.Object
            ? []
            : [.. Enrichers.Where(id => config.TryGetProperty(id, out var settings) && settings.ValueKind == JsonValueKind.Object).Select(id => (id, config.GetProperty(id).Clone()))];

    /// <summary>The chunks enriched: those searched, with text; a parent of child chunks is shown, not searched, and is passed over.</summary>
    public static bool IsEnriched(Chunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return (chunk.IndexText ?? chunk.Text).Trim().Length > 0
            && chunk.Fields.GetValueOrDefault("searchable") is not (false or JsonElement { ValueKind: JsonValueKind.False });
    }

    /// <summary>The batches of the chunks: up to <paramref name="size"/> each, and no more characters than <paramref name="characters"/> unless one chunk alone is.</summary>
    public static IReadOnlyList<IReadOnlyList<Chunk>> Batches(IReadOnlyList<Chunk> chunks, int size, int characters)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        var batches = new List<IReadOnlyList<Chunk>>();
        var current = new List<Chunk>();
        var length = 0;
        foreach (var chunk in chunks)
        {
            var text = (chunk.IndexText ?? chunk.Text).Length;
            if (current.Count > 0 && (current.Count == size || length + text > characters))
            {
                batches.Add(current);
                current = [];
                length = 0;
            }

            current.Add(chunk);
            length += text;
        }

        if (current.Count > 0)
        {
            batches.Add(current);
        }

        return batches;
    }

    private static int Number(JsonElement config, string name, int fallback, int minimum, int maximum) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? Math.Clamp(number, minimum, maximum)
            : fallback;

    private sealed class TransformerExecutor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node.Id, timeProvider: services.GetService<TimeProvider>(), steps: services.GetService<RunStepCounter>())
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var context = execution.Context;
            var handoff = await StageHandoff.ReadAsync(context, cancellationToken).ConfigureAwait(false);
            if (handoff.Chunks is null)
            {
                throw new PermanentPortException("The transformer comes after a chunker, which left no chunks.");
            }

            var enabled = Enabled(node.Config);
            if (enabled.Count == 0)
            {
                await handoff.WriteAsync(context, cancellationToken).ConfigureAwait(false);
                return NodeResult.Default;
            }

            var workspace = WorkspaceScope.CurrentWorkspace ?? throw new InvalidOperationException("A pipeline runs in a workspace scope.");
            var blobs = services.GetRequiredService<IBlobStore>();
            var store = new StageResultStore(blobs);
            var key = StageResultStore.Key(handoff.ChunksHash ?? string.Empty, "transformer", typeof(TransformerNodeFactory).Assembly.GetName().Version?.ToString(), node.Config.GetRawText());
            var location = StageResultStore.Location(workspace, handoff.Document, "enrich", key, ResultName);
            var warnings = new List<StageWarning>();
            string hash;
            if (await store.ExistsAsync(location, cancellationToken).ConfigureAwait(false))
            {
                hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(await store.ReadAsync(location, null, cancellationToken).ConfigureAwait(false)));
            }
            else
            {
                var chunks = ChunkerNodeFactory.ReadChunks(await store.ReadAsync(BlobKey.Parse(handoff.Chunks), handoff.ChunksHash, cancellationToken).ConfigureAwait(false)).ToList();
                await EnrichAsync(handoff, chunks, enabled, warnings, cancellationToken).ConfigureAwait(false);
                using var lines = new MemoryStream();
                foreach (var chunk in chunks)
                {
                    await JsonSerializer.SerializeAsync(lines, chunk, _json, cancellationToken).ConfigureAwait(false);
                    lines.WriteByte((byte)'\n');
                }

                hash = await store.WriteAsync(location, lines.ToArray(), cancellationToken).ConfigureAwait(false);
            }

            await (handoff with
            {
                Unenriched = handoff.Unenriched ?? handoff.Chunks,
                Chunks = location.ToString(),
                ChunksHash = hash,
                Warnings = [.. handoff.Warnings, .. warnings],
            }).WriteAsync(context, cancellationToken).ConfigureAwait(false);
            return NodeResult.Default;
        }

        private async Task EnrichAsync(StageHandoff handoff, List<Chunk> chunks, IReadOnlyList<(string Id, JsonElement Settings)> enabled, List<StageWarning> warnings, CancellationToken cancellationToken)
        {
            await using var scope = services.CreateAsyncScope();
            var provider = scope.ServiceProvider;
            var workspace = WorkspaceScope.CurrentWorkspace!.Value;
            // A test run's sample belongs to no dataset (FR-ING-031).
            var dataset = handoff.Test
                ? default
                : (await provider.GetRequiredService<Knowledge.Contracts.IDocumentLifecycle>().IndexContextAsync(handoff.Document, cancellationToken).ConfigureAwait(false)
                    ?? throw new PermanentPortException($"The document {handoff.Document} does not exist any more.")).Dataset;
            var models = provider.GetRequiredService<IModelResolver>();
            var cache = provider.GetRequiredService<IEnrichmentCache>();
            var enrichers = provider.GetServices<IChunkEnricher>().ToList();
            var required = node.Config.TryGetProperty("required", out var flag) && flag.ValueKind == JsonValueKind.True;
            var modelText = node.Config.TryGetProperty("model", out var modelValue) && modelValue.ValueKind == JsonValueKind.String ? modelValue.GetString() : null;
            ModelRef? model = modelText is { Length: > 0 } && ModelRef.TryParse(modelText, out var parsed) ? parsed : null;
            var targets = chunks.Where(IsEnriched).ToList();
            var batchSize = Number(node.Config, "batchSize", 16, 1, 64);
            var characters = Number(node.Config, "batchCharacters", 24_000, 1000, 200_000);
            var concurrency = Number(node.Config, "concurrency", 4, 1, 8);
            foreach (var (id, settings) in enabled)
            {
                var enricher = enrichers.FirstOrDefault(candidate => candidate.Descriptor.Id == id);
                try
                {
                    if (enricher is null)
                    {
                        throw new InvalidOperationException($"No enricher '{id}' is registered; the plugin enrichment.builtin is not enabled.");
                    }

                    // An enricher that needs no model, such as the built-in metadata alone, runs without one; one that needs it fails for want of it.
                    IChatClient? chat = null;
                    try
                    {
                        chat = await models.GetChatClientAsync(model, new ModelUse(FeaturePrefix + id, handoff.Document.ToString()) { Lane = ModelLane.Background }, cancellationToken).ConfigureAwait(false);
                    }
                    catch (ModelResolutionException)
                    {
                    }

                    using var enrichment = new IngestionEnrichmentContext(workspace, dataset, handoff.Document, handoff.FileName, handoff.StartedAt ?? DateTimeOffset.UnixEpoch, id, model?.ToString() ?? "default", settings, chat, cache);
                    if (enricher.Descriptor.WholeDocument)
                    {
                        await enricher.EnrichAsync(enrichment, targets, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await Parallel.ForEachAsync(Batches(targets, batchSize, characters), new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = cancellationToken }, async (batch, token) =>
                            await enricher.EnrichAsync(enrichment, batch, token).ConfigureAwait(false)).ConfigureAwait(false);
                    }

                    warnings.AddRange(enrichment.Warnings);
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    var name = enricher?.Descriptor.DisplayName ?? id;
                    if (required)
                    {
                        throw new PermanentPortException($"The {name} enrichment failed, and the dataset requires it: {exception.Message}", exception);
                    }

                    warnings.Add(new StageWarning(FailedWarning, $"The {name} enrichment failed, so the chunks are indexed without it: {exception.Message}"));
                }
            }
        }
    }
}
