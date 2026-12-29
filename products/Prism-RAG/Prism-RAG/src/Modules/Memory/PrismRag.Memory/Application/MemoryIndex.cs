using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Search;
using PrismRag.Memory.Contracts;
using PrismRag.Memory.Domain;
using PrismRag.SharedKernel.Ids;
using MemoryAggregate = PrismRag.Memory.Domain.Memory;

namespace PrismRag.Memory.Application;

/// <summary>The settings of the Memory module (section <c>Prism:Rag:Memory</c>).</summary>
internal sealed class MemoryOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Memory";

    /// <summary>The largest size limit a memory may have (FR-MEM-004): 5 MiB unless the operator raises it.</summary>
    public long MaximumSizeLimitBytes { get; set; } = MemoryAggregate.DefaultSizeLimitBytes;

    /// <summary>How many messages one extraction reads at most.</summary>
    public int ExtractionBatch { get; set; } = 40;

    /// <summary>How similar to an item already kept an extracted one must be to count as the same, from 0 to 1.</summary>
    public double DuplicateSimilarity { get; set; } = 0.9;

    /// <summary>What is wrong with the settings; null when nothing is.</summary>
    public string? Problem() =>
        MaximumSizeLimitBytes < MemoryAggregate.MinimumSizeLimitBytes ? $"{Section}:MaximumSizeLimitBytes is at least {MemoryAggregate.MinimumSizeLimitBytes}."
        : ExtractionBatch is < 1 or > 500 ? $"{Section}:ExtractionBatch is from 1 to 500."
        : DuplicateSimilarity is < 0 or > 1 ? $"{Section}:DuplicateSimilarity is from 0 to 1."
        : null;
}

/// <summary>
/// The records of memories in the search index (design document 06, section 17): each raw message and each item, in the
/// collection <c>memory_d{n}</c> of its memory's dimensions, in the scope of its memory, whose id stands as the dataset.
/// A forgotten item stays, marked so and unavailable, which keeps it out of every search.
/// </summary>
internal sealed class MemoryIndex(ISearchIndexProvider search, IModelResolver models)
{
    /// <summary>The feature the embedding of memory records is counted against.</summary>
    public const string Feature = ModelFeatures.MemoryEmbed;

    public static IndexScope Scope(MemoryAggregate memory) => new(memory.TenantId, [new DatasetId(memory.Id)]);

    public ISearchIndex Of(MemoryAggregate memory) => search.GetIndex(CollectionName.Memory(memory.EmbeddingDimensions));

    public SearchCapabilities Capabilities => search.Capabilities;

    public Task EnsureAsync(MemoryAggregate memory, CancellationToken cancellationToken) =>
        search.EnsureCollectionAsync(MemoryCollection.Spec(memory.EmbeddingDimensions), cancellationToken);

    /// <summary>The vectors of texts with the memory's embedding model.</summary>
    public async Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(MemoryAggregate memory, IReadOnlyList<string> texts, ModelLane lane, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(texts);
        if (texts.Count == 0)
        {
            return [];
        }

        var generator = await models.EmbeddingAsync(new ModelUse(Feature, memory.Id.ToString()) { Lane = lane }, memory.EmbeddingModel, cancellationToken).ConfigureAwait(false);
        var embeddings = await generator.GenerateAsync(texts, cancellationToken: cancellationToken).ConfigureAwait(false);
        return [.. embeddings.Select(embedding => embedding.Vector)];
    }

    public static IndexRecord Record(MemoryAggregate memory, MemoryMessage message, ReadOnlyMemory<float> vector, DateTimeOffset now) =>
        Record(memory, message.Id, MemoryTypes.Raw, message.Content, message.EndUser, message.AgentId, message.SessionId, message.At, null, null, false, vector, now);

    public static IndexRecord Record(MemoryAggregate memory, MemoryItem item, ReadOnlyMemory<float> vector, DateTimeOffset now) =>
        Record(memory, item.Id, item.Type, item.Content, item.EndUser, item.AgentId, item.SessionId, item.At, item.ValidFrom, item.ValidTo, item.ForgottenAt is not null, vector, now);

    /// <summary>Marks a record forgotten or recalled again.</summary>
    public Task<long> ForgetAsync(MemoryAggregate memory, Guid record, bool forgotten, CancellationToken cancellationToken) =>
        Of(memory).PatchAsync(Scope(memory), Filter.Eq(IndexFields.Id, record.ToString()),
            new RecordPatch(new Dictionary<string, object?>(StringComparer.Ordinal) { [IndexFields.Forgotten] = forgotten, [IndexFields.Available] = !forgotten }), cancellationToken);

    /// <summary>Removes records.</summary>
    public async Task RemoveAsync(MemoryAggregate memory, IReadOnlyCollection<Guid> records, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(records);
        foreach (var batch in records.Chunk(500))
        {
            await Of(memory).DeleteAsync(Scope(memory), Filter.In(IndexFields.Id, [.. batch.Select(id => (FilterValue)id.ToString())]), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Removes every record of a memory, and answers how many went; a collection never written has none.</summary>
    public async Task<long> RemoveAllAsync(MemoryAggregate memory, CancellationToken cancellationToken)
    {
        if (!await ExistsAsync(memory, cancellationToken).ConfigureAwait(false))
        {
            return 0;
        }

        return await Of(memory).DeleteAsync(Scope(memory), Filter.Eq(IndexFields.DatasetId, memory.Id.ToString()), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>How many records of a memory the index holds; a collection never written holds none.</summary>
    public async Task<long> CountAsync(MemoryAggregate memory, CancellationToken cancellationToken)
    {
        if (!await ExistsAsync(memory, cancellationToken).ConfigureAwait(false))
        {
            return 0;
        }

        long count = 0;
        await foreach (var _ in Of(memory).ScanAsync(new ScanRequest(Scope(memory)) { IncludeUnavailable = true }, cancellationToken).ConfigureAwait(false))
        {
            count++;
        }

        return count;
    }

    private async Task<bool> ExistsAsync(MemoryAggregate memory, CancellationToken cancellationToken)
    {
        try
        {
            await search.GetStatsAsync(CollectionName.Memory(memory.EmbeddingDimensions), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Abstractions.Errors.PermanentPortException)
        {
            return false;
        }
    }

    private static IndexRecord Record(MemoryAggregate memory, Guid id, string type, string content, string? endUser, string? agent, string? session, DateTimeOffset at, DateTimeOffset? validFrom, DateTimeOffset? validTo, bool forgotten, ReadOnlyMemory<float> vector, DateTimeOffset now)
    {
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [IndexFields.Kind] = type,
            [IndexFields.Text] = content,
            [IndexFields.At] = at,
            [IndexFields.Forgotten] = forgotten,
            [IndexFields.Available] = !forgotten,
            [IndexFields.UpdatedAt] = now,
        };
        Add(fields, IndexFields.EndUser, endUser);
        Add(fields, IndexFields.AgentId, agent);
        Add(fields, IndexFields.SessionId, session);
        if (validFrom is { } from)
        {
            fields[IndexFields.ValidFrom] = from;
        }

        if (validTo is { } to)
        {
            fields[IndexFields.ValidTo] = to;
        }

        return new IndexRecord { Id = id.ToString(), Workspace = memory.TenantId, Dataset = new DatasetId(memory.Id), Fields = fields, Vector = vector };
    }

    private static void Add(Dictionary<string, object?> fields, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            fields[name] = value;
        }
    }
}

/// <summary>
/// The index records of an erased tenant's memories, removed by their scope when the tenant's erasure runs (L09, section
/// 9; C6.5). The erasure runs in the tenant's scope, so the memories read are that tenant's; their rows go later. Then the
/// records of memories no row names any more, in every memory collection, as the store counts them (C7.2).
/// </summary>
internal sealed class MemoryIndexEraser(Infrastructure.MemoryDbContext context, MemoryIndex index, ISearchIndexProvider search) : PrismRag.Abstractions.Operations.ITenantDataEraser
{
    public string Name => "memory.index";

    public string Module => "memory";

    public PrismRag.Abstractions.Operations.TenantDataStore Store => PrismRag.Abstractions.Operations.TenantDataStore.Index;

    public async Task<long> EraseAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var memories = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(context.Memories.Where(memory => memory.TenantId == tenant), cancellationToken).ConfigureAwait(false);
        long removed = 0;
        foreach (var memory in memories)
        {
            removed += await index.RemoveAllAsync(memory, cancellationToken).ConfigureAwait(false);
        }

        return removed + (await PrismRag.Infrastructure.Tenancy.TenantSearchRecords.EraseAsync(search, PrismRag.Infrastructure.Tenancy.TenantSearchRecords.Memory, tenant, cancellationToken).ConfigureAwait(false) ?? 0);
    }
}
