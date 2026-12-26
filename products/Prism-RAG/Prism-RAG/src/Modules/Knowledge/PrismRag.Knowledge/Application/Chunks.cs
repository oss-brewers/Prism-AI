using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>The settings of the transition set (design document 02, section 5.3).</summary>
internal sealed class TransitionSetOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Knowledge:TransitionSet";

    /// <summary>How long a transition set is kept before it is read again; the indexer's guard delay is longer.</summary>
    public TimeSpan CacheLifetime { get; set; } = TimeSpan.FromSeconds(2);
}

/// <summary>
/// The transition set of datasets (design document 02, section 5.3): the documents whose <c>indexing_generation</c> is set,
/// with their active generation, read through the partial index of the documents table and kept for a short while per
/// workspace and set of datasets.
/// </summary>
internal sealed class TransitionSetProvider(IServiceScopeFactory scopes, TimeProvider clock, Microsoft.Extensions.Options.IOptions<TransitionSetOptions> options) : ITransitionSetProvider
{
    private readonly ConcurrentDictionary<string, (DateTimeOffset Until, TransitionSet Set)> _cache = new(StringComparer.Ordinal);

    public async Task<TransitionSet> GetAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(datasets);
        var ids = datasets.Distinct().OrderBy(id => id.ToString(), StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
        {
            return TransitionSet.Empty;
        }

        var key = $"{WorkspaceScope.CurrentWorkspace}|{string.Join(',', ids)}";
        var now = clock.GetUtcNow();
        if (_cache.TryGetValue(key, out var cached) && cached.Until > now)
        {
            return cached.Set;
        }

        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        var rows = await context.Documents.AsNoTracking()
            .Where(document => ids.Contains(document.DatasetId) && document.IndexingGeneration != null)
            .Select(document => new { document.Id, document.ActiveGeneration })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var set = new TransitionSet(rows.ToDictionary(row => row.Id, row => row.ActiveGeneration));
        _cache[key] = (now + options.Value.CacheLifetime, set);
        foreach (var stale in _cache.Where(entry => entry.Value.Until <= now).Select(entry => entry.Key).ToList())
        {
            _cache.TryRemove(stale, out _);
        }

        return set;
    }
}

/// <summary>The chunks of documents' active generations, read from the search index (WP-3.12).</summary>
internal sealed class ChunkStore(KnowledgeDbContext context, ISearchIndexProvider searchIndex) : IChunkStore
{
    public async Task<IReadOnlyList<ChunkView>?> ListAsync(DatasetId dataset, DocumentId document, string? search, bool? available, int offset, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var found = await FindAsync(dataset, document, cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            return null;
        }

        if (found.Value.Generation == 0)
        {
            return [];
        }

        var searching = !string.IsNullOrWhiteSpace(search);
        var request = new ScanRequest(found.Value.Scope)
        {
            Filter = available is { } wanted ? Filter.And(Of(document, found.Value.Generation), Filter.Eq(IndexFields.Available, wanted)) : Of(document, found.Value.Generation),
            OrderBy = [new SortField(IndexFields.Ordinal)],
            IncludeUnavailable = true,
            Limit = searching ? null : offset + limit,
        };
        var chunks = new List<ChunkView>();
        try
        {
            var index = 0;
            await foreach (var record in searchIndex.GetIndex(found.Value.Collection).ScanAsync(request, cancellationToken).ConfigureAwait(false))
            {
                var chunk = View(record);
                if (searching && !chunk.Text.Contains(search!.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (index++ >= offset)
                {
                    chunks.Add(chunk);
                }

                if (chunks.Count == limit)
                {
                    break;
                }
            }
        }
        catch (PermanentPortException)
        {
            // No collection of the dataset's width: nothing was indexed in it yet.
            return [];
        }

        return chunks;
    }

    public async Task<ChunkView?> GetAsync(DatasetId dataset, DocumentId document, string chunkId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chunkId);
        var found = await FindAsync(dataset, document, cancellationToken).ConfigureAwait(false);
        if (found is not { Generation: > 0 } known)
        {
            return null;
        }

        try
        {
            var record = await searchIndex.GetIndex(known.Collection).GetAsync(known.Scope, chunkId, FieldSelection.Default, cancellationToken).ConfigureAwait(false);
            return record is not null && record.Document == document && record.Generation == known.Generation ? View(record) : null;
        }
        catch (PermanentPortException)
        {
            return null;
        }
    }

    /// <summary>The filter of a document's records of a generation.</summary>
    public static Filter Of(DocumentId document, int generation) =>
        Filter.And(Filter.Eq(IndexFields.DocumentId, document.ToString()), Filter.Eq(IndexFields.Generation, generation));

    /// <summary>The document's scope, collection and active generation (zero before the first), or null when the dataset has no such document.</summary>
    public async Task<(IndexScope Scope, CollectionName Collection, int Generation)?> FindAsync(DatasetId datasetId, DocumentId document, CancellationToken cancellationToken)
    {
        var found = await (from candidate in context.Documents.AsNoTracking().Where(row => row.Id == document && row.DatasetId == datasetId)
                           join dataset in context.Datasets.Live() on candidate.DatasetId equals dataset.Id
                           select new { candidate.WorkspaceId, candidate.DatasetId, candidate.ActiveGeneration, dataset.EmbeddingDimensions })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return found is null
            ? null
            : (new IndexScope(found.WorkspaceId, found.DatasetId), CollectionName.Chunks(found.EmbeddingDimensions), found.ActiveGeneration);
    }

    /// <summary>A record as a chunk of the API.</summary>
    public static ChunkView View(IndexRecord record) => new(
        record.Id,
        (int)IndexValues.Number(record.Fields.GetValueOrDefault(IndexFields.Ordinal)),
        IndexValues.Text(record.Fields.GetValueOrDefault(IndexFields.Kind)) ?? "text",
        IndexValues.Text(record.Fields.GetValueOrDefault(IndexFields.Text)) ?? string.Empty,
        (int)IndexValues.Number(record.Fields.GetValueOrDefault(IndexFields.TokenCount)),
        [.. IndexValues.List(record.Fields.GetValueOrDefault(IndexFields.Pages)).Select(page => (int)IndexValues.Number(page))],
        [.. IndexValues.Texts(record.Fields.GetValueOrDefault(IndexFields.HeadingPath))],
        IndexValues.Flag(record.Fields.GetValueOrDefault(IndexFields.Available)) != false,
        IndexValues.Text(record.Fields.GetValueOrDefault(IndexFields.ImageRef)) is { Length: > 0 } image ? image : null,
        [.. IndexValues.Texts(record.Fields.GetValueOrDefault(IndexFields.Keywords))],
        [.. IndexValues.Texts(record.Fields.GetValueOrDefault(IndexFields.Questions))],
        [.. IndexValues.Texts(record.Fields.GetValueOrDefault(IndexFields.Tags))],
        IndexValues.Flag(record.Fields.GetValueOrDefault(IndexFields.IsManual)) == true,
        IndexValues.Positions(record.Fields.GetValueOrDefault(IndexFields.Positions)));
}

/// <summary>Reads the values of an index record's fields, which a store gives back as CLR values or as JSON.</summary>
internal static class IndexValues
{
    public static string? Text(object? value) => value switch
    {
        null => null,
        string text => text,
        JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
        JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
        JsonElement element => element.GetRawText(),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    public static double Number(object? value) => value switch
    {
        JsonElement { ValueKind: JsonValueKind.Number } element => element.GetDouble(),
        JsonElement { ValueKind: JsonValueKind.String } element when double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
        IConvertible convertible and not string => convertible.ToDouble(CultureInfo.InvariantCulture),
        string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => 0,
    };

    public static IEnumerable<object?> List(object? value) => value switch
    {
        JsonElement { ValueKind: JsonValueKind.Array } element => element.EnumerateArray().Select(item => (object?)item),
        string => [],
        IEnumerable items => items.Cast<object?>(),
        _ => [],
    };

    /// <summary>The texts of a list field, or of a single text.</summary>
    public static IEnumerable<string> Texts(object? value) => value switch
    {
        string text => [text],
        JsonElement { ValueKind: JsonValueKind.String } element => [element.GetString()!],
        _ => List(value).Select(Text).OfType<string>(),
    };

    /// <summary>
    /// The positions of a record, as the indexer keeps them: each a page index and a box of left, top, right and bottom,
    /// whatever the case of their names; none when the record has none.
    /// </summary>
    public static IReadOnlyList<ChunkPosition>? Positions(object? value)
    {
        var json = value switch
        {
            null => (JsonElement?)null,
            JsonElement element => element,
            var other => JsonSerializer.SerializeToElement(other),
        };
        if (json is not { ValueKind: JsonValueKind.Array } list)
        {
            return null;
        }

        static JsonElement? Property(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object ? element.EnumerateObject().Where(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)).Select(property => (JsonElement?)property.Value).FirstOrDefault() : null;

        var positions = new List<ChunkPosition>();
        foreach (var item in list.EnumerateArray())
        {
            if (Property(item, "pageIndex") is { ValueKind: JsonValueKind.Number } page && Property(item, "box") is { ValueKind: JsonValueKind.Object } box)
            {
                double Side(string name) => Property(box, name) is { ValueKind: JsonValueKind.Number } side ? side.GetDouble() : 0;
                positions.Add(new ChunkPosition(page.GetInt32(), [Side("left"), Side("top"), Side("right"), Side("bottom")]));
            }
        }

        return positions.Count > 0 ? positions : null;
    }

    /// <summary>A Boolean field, or null when the record has none.</summary>
    public static bool? Flag(object? value) => value switch
    {
        bool flag => flag,
        JsonElement { ValueKind: JsonValueKind.True } => true,
        JsonElement { ValueKind: JsonValueKind.False } => false,
        _ => null,
    };
}
