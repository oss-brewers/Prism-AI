using PrismRag.Abstractions.Models;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Infrastructure;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Indexing;

/// <summary>The settings of the Indexer stage (design document 05, section 11).</summary>
internal sealed record IndexingOptions
{
    public const string Section = "Prism:Rag:Ingestion:Indexing";

    /// <summary>How long a document stays in the transition set before its first record is written and after its last old one is removed: longer than the transition set is cached.</summary>
    public TimeSpan GuardDelay { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>The records upserted at a time.</summary>
    public int UpsertBatchSize { get; init; } = 500;

    /// <summary>The texts sent to the embedding model in one request.</summary>
    public int EmbeddingBatchSize { get; init; } = 64;
}

/// <summary>The settings of the embedding cache.</summary>
internal sealed record EmbeddingCacheOptions
{
    public const string Section = "Prism:Rag:Ingestion:EmbeddingCache";

    /// <summary>How long a cached vector is kept after it was made.</summary>
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromDays(90);

    /// <summary>How often the old vectors are removed.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromHours(6);
}

/// <summary>A vector the embedding model made for a text (table <c>embedding_cache</c>), keyed by the model and the text's hash.</summary>
internal sealed class EmbeddingCacheEntry : IWorkspaceOwned
{
    public WorkspaceId WorkspaceId { get; set; }

    /// <summary>The model and the width of its vectors.</summary>
    public string ModelKey { get; set; } = string.Empty;

    /// <summary>The SHA-256 of the text, in lower-case hexadecimal.</summary>
    public string TextHash { get; set; } = string.Empty;

    /// <summary>The vector, as little-endian 32-bit floats.</summary>
    public byte[] Vector { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>The dataset whose text first made the vector: its deletion takes the vector (NFR-PRIV-003).</summary>
    public Guid? DatasetId { get; set; }

    /// <summary>The document whose text first made the vector: its deletion takes the vector (NFR-PRIV-003).</summary>
    public Guid? DocumentId { get; set; }
}

/// <summary>The dataset and document whose text a cached vector or answer was made from, which take it with them when deleted.</summary>
/// <param name="Dataset">The dataset.</param>
/// <param name="Document">The document, when the text was a document's.</param>
internal readonly record struct CacheOwner(DatasetId Dataset, DocumentId? Document);

[EntityConfigurationFor(typeof(IngestionDbContext))]
internal sealed class EmbeddingCacheEntryConfiguration : IEntityTypeConfiguration<EmbeddingCacheEntry>
{
    public void Configure(EntityTypeBuilder<EmbeddingCacheEntry> builder)
    {
        builder.ToTable("embedding_cache");
        builder.HasKey(entry => new { entry.WorkspaceId, entry.ModelKey, entry.TextHash });
        builder.Property(entry => entry.ModelKey).HasMaxLength(520);
        builder.Property(entry => entry.TextHash).HasMaxLength(64);
        builder.HasIndex(entry => entry.CreatedAt);
        builder.HasIndex(entry => new { entry.WorkspaceId, entry.DocumentId });
        builder.HasIndex(entry => new { entry.WorkspaceId, entry.DatasetId });
    }
}

/// <summary>
/// The vectors made before (FR-ING-012): the same text embedded by the same model is never asked of the model twice in a
/// workspace, so re-ingesting unchanged content makes no embedding calls.
/// </summary>
internal interface IEmbeddingCache
{
    /// <summary>The cached vectors among the hashes, by hash.</summary>
    Task<Dictionary<string, float[]>> GetAsync(string modelKey, IReadOnlyCollection<string> hashes, CancellationToken cancellationToken);

    /// <summary>Stores vectors, made from the text of the owner given; one already stored, by this caller or another, is kept as it is.</summary>
    Task PutAsync(string modelKey, IReadOnlyDictionary<string, float[]> vectors, CacheOwner? owner, CancellationToken cancellationToken);
}

/// <summary>The embedding cache in the table <c>embedding_cache</c> of the current workspace.</summary>
internal sealed class EmbeddingCache(IngestionDbContext context, TimeProvider clock) : IEmbeddingCache
{
    /// <summary>The key of a model's vectors: the model and their width.</summary>
    public static string ModelKey(string model, int dimensions) => string.Create(CultureInfo.InvariantCulture, $"{model}#{dimensions}");

    /// <summary>The hash a text is cached under.</summary>
    public static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The cached vectors among the hashes, by hash.</summary>
    public async Task<Dictionary<string, float[]>> GetAsync(string modelKey, IReadOnlyCollection<string> hashes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hashes);
        var wanted = hashes.Distinct(StringComparer.Ordinal).ToList();
        var found = await context.Set<EmbeddingCacheEntry>().AsNoTracking()
            .Where(entry => entry.ModelKey == modelKey && wanted.Contains(entry.TextHash))
            .Select(entry => new { entry.TextHash, entry.Vector })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return found.ToDictionary(entry => entry.TextHash, entry => MemoryMarshal.Cast<byte, float>(entry.Vector).ToArray(), StringComparer.Ordinal);
    }

    /// <summary>Stores vectors, with the dataset and document they were made for; one already stored, by this caller or another at the same time, is kept as it is.</summary>
    public async Task PutAsync(string modelKey, IReadOnlyDictionary<string, float[]> vectors, CacheOwner? owner, CancellationToken cancellationToken)
    {
        var dataset = owner?.Dataset.Value;
        var document = owner?.Document?.Value;
        ArgumentNullException.ThrowIfNull(vectors);
        var workspace = (WorkspaceScope.CurrentWorkspace ?? throw new InvalidOperationException("The embedding cache is a workspace's.")).Value;
        var now = clock.GetUtcNow();
        foreach (var (hash, vector) in vectors)
        {
            var bytes = MemoryMarshal.AsBytes(vector.AsSpan()).ToArray();
            await context.Database.ExecuteSqlAsync(
                $"INSERT INTO embedding_cache (workspace_id, model_key, text_hash, vector, created_at, dataset_id, document_id) VALUES ({workspace}, {modelKey}, {hash}, {bytes}, {now}, {dataset}, {document}) ON CONFLICT DO NOTHING",
                cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Removes the vectors of the embedding cache, and the answers of the enrichment cache, older than the cache's age, across workspaces, on hosts with the <c>scheduler</c> role.</summary>
internal sealed partial class EmbeddingCacheEvictionJob(IServiceScopeFactory scopes, SystemScope system, EmbeddingCacheOptions options, TimeProvider clock, ILogger<EmbeddingCacheEvictionJob> logger, PrismRag.Infrastructure.Hosting.RoleGate? gate = null) : BackgroundService
{
    /// <summary>Removes the old vectors and answers, and says how many.</summary>
    public async Task<int> EvictAsync(CancellationToken cancellationToken)
    {
        var before = clock.GetUtcNow() - options.MaxAge;
        using (system.Begin("embedding cache eviction: vectors older than the cache keeps them"))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<IngestionDbContext>();
            var vectors = await context.Set<EmbeddingCacheEntry>().AcrossWorkspaces().Where(entry => entry.CreatedAt < before).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

            // What the enrichers answered ages out the same way (FR-ENR-006).
            var answers = await context.Set<Pipeline.EnrichmentCacheEntry>().AcrossWorkspaces().Where(entry => entry.CreatedAt < before).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            return vectors + answers;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (gate?.IsEnabled(PrismRag.Infrastructure.Hosting.HostRoles.Scheduler) != true)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(options.Interval, clock, stoppingToken).ConfigureAwait(false);
            try
            {
                var evicted = await EvictAsync(stoppingToken).ConfigureAwait(false);
                LogEvicted(logger, evicted);
            }
            catch (Exception exception) when (exception is DbUpdateException or InvalidOperationException or Npgsql.NpgsqlException)
            {
                LogFailed(logger, exception);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "The embedding cache evicted {Count} vectors")]
    private static partial void LogEvicted(ILogger logger, int count);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The embedding cache eviction failed; it tries again at the next pass")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

/// <summary>Vectors of a batch of chunks, with what the embedder warned of.</summary>
/// <param name="Vectors">One unit vector per chunk, in the chunks' order.</param>
/// <param name="Truncated">The chunks whose text was cut to the model's limit.</param>
/// <param name="ModelCalls">The requests made to the model.</param>
/// <param name="FellBack">The chunks that had none of the embedded fields, and were embedded by their text.</param>
internal sealed record EmbeddedBatch(IReadOnlyList<float[]> Vectors, int Truncated, int ModelCalls, int FellBack = 0);

/// <summary>
/// Embeds chunks (design document 05, section 10): the text each chunk is embedded by, chosen by the indexer settings; the
/// cache first, the model for the misses in batches and in order; the document's title vector blended in with the
/// file-name weight; and text longer than the model reads cut with a warning.
/// </summary>
internal sealed class ChunkEmbedder(IModelResolver models, IEmbeddingCache cache, ITokenCounterProvider? counters = null)
{
    /// <summary>The feature the gateway meters ingestion's embeddings under.</summary>
    public const string Feature = ModelFeatures.IngestionEmbed;

    /// <summary>The code of the warning for text cut to the model's limit.</summary>
    public const string TruncatedWarning = "embed.truncated";

    /// <summary>The code of the warning for chunks embedded by their text, as they had none of the fields the settings name.</summary>
    public const string FieldMissingWarning = "embed.field-missing";

    /// <summary>Prepares the embedding of a document's chunks: the model, its limit and the title vector.</summary>
    /// <exception cref="PermanentPortException">The dataset's model cannot be used.</exception>
    public async Task<EmbeddingSession> BeginAsync(DocumentIndexContext document, IndexerSettings settings, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(settings);
        if (document.EmbeddingModel is not { } model || !ModelTarget.IsValid(model))
        {
            throw new PermanentPortException($"The dataset's embedding model '{document.EmbeddingModel}' is not a model reference.");
        }

        try
        {
            // The cache is keyed by the model as resolved, so that a route that changes its model never serves the old model's vectors.
            var facts = await models.DescribeAsync(model, ModelKind.Embedding, cancellationToken).ConfigureAwait(false);
            var descriptor = facts.Descriptor;
            var generator = await models.EmbeddingAsync(new ModelUse(Feature, document.Dataset.ToString()) { Lane = ModelLane.Background }, model, cancellationToken).ConfigureAwait(false);
            var counter = counters?.For(descriptor);
            var session = new EmbeddingSession(generator, cache, EmbeddingCache.ModelKey(facts.Reference, document.EmbeddingDimensions), document.EmbeddingDimensions, settings, Math.Max(1, batchSize), counter, descriptor.ContextWindow, new CacheOwner(document.Dataset, document.Document));
            await session.EmbedTitleAsync(TitleOf(document.Name), cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch (ModelUnavailableException exception)
        {
            throw new PermanentPortException($"The dataset's embedding model cannot be used: {exception.Message}", exception);
        }
    }

    /// <summary>The title a document's name gives: its file name without the extension.</summary>
    public static string TitleOf(string name)
    {
        var title = Path.GetFileNameWithoutExtension(name);
        return string.IsNullOrWhiteSpace(title) ? name : title;
    }

    /// <summary>The text a chunk is embedded by: its fields named by the settings, joined by new lines, or its text when they are empty.</summary>
    public static string TextOf(Chunk chunk, IReadOnlyList<string> embeddedFields)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        ArgumentNullException.ThrowIfNull(embeddedFields);
        var text = chunk.IndexText ?? chunk.Text;
        var parts = new List<string>();
        foreach (var field in embeddedFields.Count == 0 ? ["text"] : embeddedFields)
        {
            switch (field)
            {
                case "text":
                    parts.Add(text);
                    break;
                case "questions":
                    parts.AddRange(Texts(chunk.Fields.GetValueOrDefault("questions")));
                    break;
                case "summary":
                    parts.AddRange(Texts(chunk.Fields.GetValueOrDefault("summary")));
                    break;
            }
        }

        var joined = string.Join('\n', parts.Where(part => !string.IsNullOrWhiteSpace(part)));
        return joined.Length == 0 ? text : joined;
    }

    /// <summary>True when the settings name fields other than the text and the chunk has none of them, so that it is embedded by its text instead.</summary>
    public static bool LacksFields(Chunk chunk, IReadOnlyList<string> embeddedFields)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        ArgumentNullException.ThrowIfNull(embeddedFields);
        return embeddedFields.Count > 0
            && !embeddedFields.Contains("text", StringComparer.Ordinal)
            && embeddedFields.All(field => Texts(chunk.Fields.GetValueOrDefault(field)).All(string.IsNullOrWhiteSpace));
    }

    /// <summary>The blend of design document 05, section 10: <c>normalize((1 − w) · text + w · title)</c>.</summary>
    public static float[] Blend(ReadOnlySpan<float> text, ReadOnlySpan<float> title, double weight)
    {
        var blended = new float[text.Length];
        var w = (float)Math.Clamp(weight, 0, 1);
        for (var i = 0; i < blended.Length; i++)
        {
            blended[i] = ((1 - w) * text[i]) + (i < title.Length ? w * title[i] : 0);
        }

        return Normalize(blended);
    }

    /// <summary>The vector scaled to unit length; a zero vector stays as it is.</summary>
    public static float[] Normalize(float[] vector)
    {
        ArgumentNullException.ThrowIfNull(vector);
        var length = Math.Sqrt(vector.Sum(value => (double)value * value));
        if (length > 0)
        {
            for (var i = 0; i < vector.Length; i++)
            {
                vector[i] = (float)(vector[i] / length);
            }
        }

        return vector;
    }

    private static IEnumerable<string> Texts(object? value) => value switch
    {
        null => [],
        string text => [text],
        System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.String } element => [element.GetString()!],
        System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.Array } element => element.EnumerateArray().Where(item => item.ValueKind == System.Text.Json.JsonValueKind.String).Select(item => item.GetString()!),
        IEnumerable<string> texts => texts,
        _ => [],
    };
}

/// <summary>The embedding of one document's chunks with one model.</summary>
internal sealed class EmbeddingSession(IEmbeddingGenerator<string, Embedding<float>> generator, IEmbeddingCache cache, string modelKey, int dimensions, IndexerSettings settings, int batchSize, ITokenCounter? counter, int? contextWindow, CacheOwner? owner = null)
{
    private float[] _title = [];

    /// <summary>The requests made to the model so far.</summary>
    public int ModelCalls { get; private set; }

    /// <summary>The unit vectors of the chunks, in their order.</summary>
    public async Task<EmbeddedBatch> EmbedAsync(IReadOnlyList<Chunk> chunks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        var calls = ModelCalls;
        var truncated = 0;
        var fellBack = 0;
        var texts = new List<string>(chunks.Count);
        foreach (var chunk in chunks)
        {
            fellBack += ChunkEmbedder.LacksFields(chunk, settings.EmbeddedFields) ? 1 : 0;
            var text = ChunkEmbedder.TextOf(chunk, settings.EmbeddedFields);
            if (counter is not null && contextWindow is > 0 and var window && counter.Count(text) > window)
            {
                text = counter.Truncate(text, window);
                truncated++;
            }

            texts.Add(text);
        }

        var vectors = await VectorsAsync(texts, cancellationToken).ConfigureAwait(false);
        return new EmbeddedBatch([.. vectors.Select(vector => ChunkEmbedder.Blend(vector, _title, settings.FilenameWeight))], truncated, ModelCalls - calls, fellBack);
    }

    internal async Task EmbedTitleAsync(string title, CancellationToken cancellationToken) =>
        _title = ChunkEmbedder.Normalize([.. (await VectorsAsync([title], cancellationToken).ConfigureAwait(false))[0]]);

    // The vectors of the texts, from the cache where it has them and from the model, in batches and in order, for the rest.
    private async Task<IReadOnlyList<float[]>> VectorsAsync(List<string> texts, CancellationToken cancellationToken)
    {
        var hashes = texts.Select(EmbeddingCache.HashOf).ToList();
        var found = await cache.GetAsync(modelKey, hashes, cancellationToken).ConfigureAwait(false);
        var missing = hashes.Select((hash, index) => (hash, index)).Where(item => !found.ContainsKey(item.hash)).DistinctBy(item => item.hash).ToList();
        foreach (var batch in missing.Chunk(batchSize))
        {
            var made = await generator.GenerateAsync([.. batch.Select(item => texts[item.index])], cancellationToken: cancellationToken).ConfigureAwait(false);
            ModelCalls++;
            if (made.Count != batch.Length)
            {
                throw new PermanentPortException($"The embedding model answered {made.Count} vectors for {batch.Length} texts.");
            }

            var stored = new Dictionary<string, float[]>(StringComparer.Ordinal);
            for (var i = 0; i < batch.Length; i++)
            {
                var vector = made[i].Vector.ToArray();
                if (vector.Length != dimensions)
                {
                    throw new PermanentPortException($"The embedding model answered a vector of {vector.Length} dimensions where the dataset's has {dimensions}.");
                }

                stored[batch[i].hash] = vector;
                found[batch[i].hash] = vector;
            }

            await cache.PutAsync(modelKey, stored, owner, cancellationToken).ConfigureAwait(false);
        }

        return [.. hashes.Select(hash => found[hash])];
    }
}

/// <summary>Maps a chunk with its vector to the index record of a document's generation (the fields of design document 02, section 5.2).</summary>
internal static class IndexRecordMapper
{
    /// <summary>
    /// The id of a chunk's record in a generation: the chunk's id and the generation, hashed, so that a generation being
    /// built never replaces a record of the one search reads (design document 02, section 5.2).
    /// </summary>
    public static string RecordId(string chunkId, int generation) =>
        ContentHash.OfString(string.Create(CultureInfo.InvariantCulture, $"{chunkId}|{generation}")).ToShortString();

    public static IndexRecord Map(Chunk chunk, float[] vector, DocumentIndexContext document, int generation, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        ArgumentNullException.ThrowIfNull(vector);
        ArgumentNullException.ThrowIfNull(document);
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [IndexFields.Kind] = KindName(chunk.Kind),
            [IndexFields.Ordinal] = chunk.Ordinal,
            [IndexFields.Text] = chunk.Text,
            [IndexFields.Title] = ChunkEmbedder.TitleOf(document.Name),
            [IndexFields.Priority] = (double)document.Priority,
            // A parent of child chunks is kept for display and not searched (design document 05, section 8.1, step 7).
            // The field arrives as a JSON value when the chunk was read back from the chunker's stage result.
            [IndexFields.Available] = document.Enabled && chunk.Fields.GetValueOrDefault("searchable") is not (false or System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.False }),
            [IndexFields.Pages] = chunk.Pages.ToArray(),
            [IndexFields.HeadingPath] = chunk.HeadingPath.ToArray(),
            [IndexFields.TokenCount] = chunk.TokenCount,
            [IndexFields.Language] = document.Language,
            [IndexFields.IsManual] = chunk.Fields.GetValueOrDefault(IndexFields.IsManual) is true or System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.True },
            [IndexFields.ChunkId] = chunk.Id,
            [IndexFields.UpdatedAt] = now,
        };
        if (chunk.ParentId is { } parent)
        {
            fields[IndexFields.ParentId] = RecordId(parent, generation);
        }

        // A document a connector brought in links back to its source (FR-CON-009).
        if (document.SourceUrl is { } source)
        {
            fields[IndexFields.SourceUrl] = source.AbsoluteUri;
        }

        // A document whose source restricts who may read it carries its principals; an open one carries none (FR-CON-011).
        if (document.AclPrincipals is { } principals)
        {
            fields[IndexFields.AclPrincipals] = principals.ToArray();
        }

        if (chunk.Positions.Count > 0)
        {
            fields[IndexFields.Positions] = System.Text.Json.JsonSerializer.SerializeToElement(chunk.Positions);
        }

        if (chunk.ImageId is { } image)
        {
            fields[IndexFields.ImageRef] = image;
        }

        // A chunk may lower its own rank, as the references of a paper do (design document 05, section 8.3); ranking
        // multiplies its dataset's priority, as it is then, by the share.
        if (Weight(chunk.Fields.GetValueOrDefault(IndexFields.Priority)) is var share && share < 1)
        {
            fields[IndexFields.Share] = share;
        }

        foreach (var name in new[] { IndexFields.Keywords, IndexFields.Questions, IndexFields.Summary, IndexFields.Tags, IndexFields.TagFeatures, IndexFields.Metadata })
        {
            if (chunk.Fields.TryGetValue(name, out var value) && value is not null)
            {
                fields[name] = value;
            }
        }

        // The document's metadata, which a chunk's own values of a field override (design document 02, section 5.2).
        if (document.Metadata.Count > 0)
        {
            var metadata = new Dictionary<string, System.Text.Json.JsonElement>(document.Metadata, StringComparer.Ordinal);
            foreach (var (key, value) in MetadataOf(chunk))
            {
                metadata[key] = value;
            }

            fields[IndexFields.Metadata] = System.Text.Json.JsonSerializer.SerializeToElement(metadata);
        }

        return new IndexRecord
        {
            Id = RecordId(chunk.Id, generation),
            Workspace = document.Workspace,
            Dataset = document.Dataset,
            Document = document.Document,
            Generation = generation,
            Fields = fields,
            Vector = vector,
        };
    }

    /// <summary>
    /// The metadata a document's parse generated: the values of the fields that every searched chunk carries with the
    /// same value, as the metadata enrichment gives each chunk the document's (design document 05, section 9).
    /// </summary>
    public static IReadOnlyDictionary<string, System.Text.Json.JsonElement> CommonMetadata(IReadOnlyList<Chunk> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        Dictionary<string, System.Text.Json.JsonElement>? common = null;
        foreach (var chunk in chunks.Where(chunk => chunk.Fields.GetValueOrDefault("searchable") is not (false or System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.False })))
        {
            var metadata = MetadataOf(chunk);
            if (common is null)
            {
                common = new Dictionary<string, System.Text.Json.JsonElement>(metadata, StringComparer.Ordinal);
                continue;
            }

            foreach (var key in common.Keys.ToList())
            {
                if (!metadata.TryGetValue(key, out var value) || value.GetRawText() != common[key].GetRawText())
                {
                    common.Remove(key);
                }
            }
        }

        return common ?? [];
    }

    // A chunk's metadata, by field, as JSON values.
    private static Dictionary<string, System.Text.Json.JsonElement> MetadataOf(Chunk chunk)
    {
        var found = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal);
        var value = chunk.Fields.GetValueOrDefault(IndexFields.Metadata) switch
        {
            null => (System.Text.Json.JsonElement?)null,
            System.Text.Json.JsonElement element => element,
            var other => System.Text.Json.JsonSerializer.SerializeToElement(other),
        };
        if (value is { ValueKind: System.Text.Json.JsonValueKind.Object } metadata)
        {
            foreach (var property in metadata.EnumerateObject())
            {
                found[property.Name] = property.Value.Clone();
            }
        }

        return found;
    }

    // A chunk's share of its dataset's priority: 1 unless it gives a number between 0 and 1.
    private static double Weight(object? value) => value switch
    {
        double number when number is >= 0 and <= 1 => number,
        System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.Number } element when element.GetDouble() is >= 0 and <= 1 => element.GetDouble(),
        _ => 1.0,
    };

    /// <summary>The rows of a Table-template document: the <c>record</c> field of each record chunk, by its row index.</summary>
    public static IReadOnlyList<Knowledge.Contracts.DatasetRow> Rows(IEnumerable<Chunk> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        var rows = new List<Knowledge.Contracts.DatasetRow>();
        foreach (var chunk in chunks.Where(chunk => chunk.Kind == ChunkKind.Record))
        {
            var record = chunk.Fields.GetValueOrDefault("record") switch
            {
                System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.Object } element => element,
                null => (System.Text.Json.JsonElement?)null,
                var value => System.Text.Json.JsonSerializer.SerializeToElement(value),
            };
            if (record is not { ValueKind: System.Text.Json.JsonValueKind.Object } fields)
            {
                continue;
            }

            var index = chunk.Fields.GetValueOrDefault("rowIndex") switch
            {
                int number => number,
                System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.Number } element => element.GetInt32(),
                _ => chunk.Ordinal,
            };
            rows.Add(new Knowledge.Contracts.DatasetRow(index, fields.EnumerateObject().ToDictionary(field => field.Name, field => field.Value.Clone(), StringComparer.Ordinal)));
        }

        return rows;
    }

    // The names the index keeps a chunk's kind by, which never change.
    private static string KindName(ChunkKind kind) => kind switch
    {
        ChunkKind.Table => "table",
        ChunkKind.Figure => "figure",
        ChunkKind.Child => "child",
        ChunkKind.QuestionAnswer => "qa",
        ChunkKind.Record => "record",
        ChunkKind.Slide => "slide",
        ChunkKind.Whole => "whole",
        ChunkKind.Summary => "summary",
        ChunkKind.TreeNode => "tree_node",
        ChunkKind.Claim => "claim",
        _ => "text",
    };
}

/// <summary>
/// The generation protocol of design document 02, section 5.3, around the upsert the Indexer makes: the guard delay
/// before the first record and after the last old one is removed, the activation in one transaction, the removal of the
/// old generation's records and stage results, and, on a failure or a cancel before the activation, the removal of the
/// partial generation, which leaves the active one as it was.
/// </summary>
internal sealed class GenerationSwitcher(IDocumentLifecycle documents, ISearchIndexProvider search, IBlobStore blobs, TimeProvider clock, IndexingOptions options)
{
    /// <summary>Waits the guard delay, so that every query that can see two generations knows which one is active.</summary>
    public Task GuardAsync(CancellationToken cancellationToken) =>
        options.GuardDelay > TimeSpan.Zero ? Task.Delay(options.GuardDelay, clock, cancellationToken) : Task.CompletedTask;

    /// <summary>The index of the document's dataset, with its collection made if it is not there yet.</summary>
    public async Task<ISearchIndex> IndexAsync(DocumentIndexContext document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        await search.EnsureCollectionAsync(ChunkCollection.Spec(document.EmbeddingDimensions), cancellationToken).ConfigureAwait(false);
        return search.GetIndex(CollectionName.Chunks(document.EmbeddingDimensions));
    }

    /// <summary>Makes the generation the one search reads; false when the document is gone.</summary>
    public Task<bool> ActivateAsync(DocumentIndexContext document, int generation, DocumentStats stats, IReadOnlyList<string> stageResults, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        return documents.ActivateGenerationAsync(document.Document, generation, stats, stageResults, cancellationToken);
    }

    /// <summary>
    /// Waits the guard delay, removes the records of every other generation, waits the guard delay again, completes the
    /// switch and removes the stage results no generation uses. The first wait lets every cached transition set learn of
    /// the activation before the records it still shows are removed; without it a query could see no record at all.
    /// </summary>
    public async Task RetireAsync(ISearchIndex index, DocumentIndexContext document, int generation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(document);
        await GuardAsync(cancellationToken).ConfigureAwait(false);
        await index.DeleteAsync(Scope(document), Filter.And(Of(document), Filter.Not(Filter.Eq(IndexFields.Generation, generation))), cancellationToken).ConfigureAwait(false);
        await GuardAsync(cancellationToken).ConfigureAwait(false);
        foreach (var released in await documents.CompleteGenerationAsync(document.Document, cancellationToken).ConfigureAwait(false))
        {
            if (BlobKey.TryParse(released, out var key))
            {
                await blobs.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Removes the records of a generation that was never activated, and gives it up.</summary>
    public async Task AbandonAsync(ISearchIndex index, DocumentIndexContext document, int generation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(document);
        await index.DeleteAsync(Scope(document), Filter.And(Of(document), Filter.Eq(IndexFields.Generation, generation)), cancellationToken).ConfigureAwait(false);
        await documents.AbandonGenerationAsync(document.Document, generation, cancellationToken).ConfigureAwait(false);
    }

    private static IndexScope Scope(DocumentIndexContext document) => new(document.Workspace, document.Dataset);

    private static Filter Of(DocumentIndexContext document) => Filter.Eq(IndexFields.DocumentId, document.Document.ToString());
}
