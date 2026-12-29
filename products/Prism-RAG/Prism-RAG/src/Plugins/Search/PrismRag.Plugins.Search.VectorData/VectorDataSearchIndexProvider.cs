using System.Collections.Concurrent;
using System.Globalization;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using Microsoft.Extensions.VectorData;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.VectorData;

/// <summary>
/// The search store over a <c>Microsoft.Extensions.VectorData</c> connector (design document 02, section 5). A collection
/// is a connector collection of its own name after a prefix, shared by every workspace. The connector keeps each record
/// as a key, its scope, whether it is available, a JSON payload of its fields and its vector; it is asked for the records
/// of a scope and for the nearest vectors among them, which every connector can answer. The rest of a filter, ordered
/// scans, counts by value, patches and rank features are done here over what the connector returns. There is no lexical
/// leg: the abstraction has no portable full-text query, so the store declares none and the platform searches the dense
/// leg alone.
/// </summary>
internal sealed partial class VectorDataSearchIndexProvider : ISearchIndexProvider, IDisposable
{
    /// <summary>What the store can do. The lexical leg, highlighting, fusion, regular expressions and sparse vectors are left to the platform.</summary>
    public const SearchCapabilities AllCapabilities =
        SearchCapabilities.Dense | SearchCapabilities.FilterPushdown | SearchCapabilities.RankFeatures | SearchCapabilities.Facets
        | SearchCapabilities.OrderedScan | SearchCapabilities.PartialUpdate | SearchCapabilities.AddFields;

    private readonly ConcurrentDictionary<CollectionName, (int Dimensions, VectorMetric Metric)> _shapes = new();
    private readonly ConcurrentDictionary<CollectionName, VectorStoreCollection<string, BridgeRecord>> _collections = new();

    public VectorDataSearchIndexProvider(VectorDataSearchOptions options, VectorDataStore store)
        : this(options, (store ?? throw new ArgumentNullException(nameof(store))).Store, SearchCapabilities.None)
    {
    }

    /// <summary>A store that pretends not to have some capabilities, as the masked runs of the conformance kit need.</summary>
    internal VectorDataSearchIndexProvider(VectorDataSearchOptions options, VectorStore store, SearchCapabilities masked)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        Store = store ?? throw new ArgumentNullException(nameof(store));
        Capabilities = AllCapabilities & ~masked;
    }

    /// <inheritdoc />
    public string Key => SearchVectorDataPlugin.ProviderKey;

    /// <inheritdoc />
    public SearchCapabilities Capabilities { get; }

    internal VectorDataSearchOptions Options { get; }

    internal VectorStore Store { get; }

    /// <summary>The name of a collection in the connector.</summary>
    public string StorageName(CollectionName name) => Options.CollectionPrefix + name.Value;

    /// <inheritdoc />
    public async Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var vectors = spec.Fields.Where(field => field.Type == FieldType.DenseVector).ToList();
        if (vectors.Count != 1)
        {
            throw new PermanentPortException($"The collection '{spec.Name}' must have exactly one dense vector field to be kept in a vector store; it has {vectors.Count}.");
        }

        if (spec.Fields.Any(field => field.Type == FieldType.SparseVector))
        {
            throw new CapabilityNotSupportedException(Key, nameof(SearchCapabilities.Sparse));
        }

        // The fields are kept in the payload, so a field added later needs nothing of the connector.
        _shapes[spec.Name] = (vectors[0].Dimensions!.Value, vectors[0].Metric ?? VectorMetric.Cosine);
        _collections.TryRemove(spec.Name, out _);
        await CallAsync(() => Collection(spec.Name).EnsureCollectionExistsAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DropCollectionAsync(CollectionName name, CancellationToken cancellationToken)
    {
        await CallAsync(() => Store.EnsureCollectionDeletedAsync(StorageName(name), cancellationToken), cancellationToken).ConfigureAwait(false);
        _collections.TryRemove(name, out _);
    }

    /// <inheritdoc />
    public ISearchIndex GetIndex(CollectionName name) => new VectorDataSearchIndex(this, name);

    /// <inheritdoc />
    public async Task<IReadOnlyList<CollectionName>> ListCollectionsAsync(CancellationToken cancellationToken)
    {
        // The connector's collections of this store's prefix, whose rest is a name the platform gives.
        var names = new List<CollectionName>();
        await CallAsync(async () =>
        {
            await foreach (var stored in Store.ListCollectionNamesAsync(cancellationToken).ConfigureAwait(false))
            {
                if (stored.StartsWith(Options.CollectionPrefix, StringComparison.Ordinal) && CollectionName.TryCreate(stored[Options.CollectionPrefix.Length..], out var name))
                {
                    names.Add(name);
                }
            }
        }, cancellationToken).ConfigureAwait(false);
        return [.. names.OrderBy(name => name.Value, StringComparer.Ordinal)];
    }

    /// <inheritdoc />
    public async Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken cancellationToken)
    {
        var collection = await ExistingAsync(name, cancellationToken).ConfigureAwait(false);
        long count = 0;
        var skip = 0;
        while (true)
        {
            var read = 0;
            await foreach (var _ in collection.GetAsync(record => record.Workspace != string.Empty, Options.ReadBatch, Ordered(skip), cancellationToken).ConfigureAwait(false))
            {
                read++;
            }

            count += read;
            skip += read;
            if (read < Options.ReadBatch)
            {
                return new CollectionStats(count);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var collection in _collections.Values)
        {
            collection.Dispose();
        }

        _collections.Clear();
    }

    /// <summary>Refuses what the store does not declare.</summary>
    /// <exception cref="CapabilityNotSupportedException">The capability is not declared.</exception>
    internal void Require(SearchCapabilities capability)
    {
        if (!Capabilities.HasFlag(capability))
        {
            throw new CapabilityNotSupportedException(Key, capability.ToString());
        }
    }

    /// <summary>The connector's collection, and the metric of its vectors.</summary>
    /// <exception cref="CollectionNotFoundException">The collection does not exist.</exception>
    internal async Task<VectorStoreCollection<string, BridgeRecord>> ExistingAsync(CollectionName name, CancellationToken cancellationToken)
    {
        var collection = Collection(name);
        return await CallAsync(() => collection.CollectionExistsAsync(cancellationToken), cancellationToken).ConfigureAwait(false)
            ? collection
            : throw CollectionNotFoundException.For(name.ToString());
    }

    /// <summary>The width and metric of a collection's vectors: as it was ensured, or from its name (<c>chunks_d1024</c>) with cosine.</summary>
    /// <exception cref="PermanentPortException">The collection was not ensured by this process and its name does not say its width.</exception>
    internal (int Dimensions, VectorMetric Metric) Shape(CollectionName name)
    {
        if (_shapes.TryGetValue(name, out var shape))
        {
            return shape;
        }

        var match = DimensionsSuffix().Match(name.Value);
        return match.Success
            ? (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), VectorMetric.Cosine)
            : throw new PermanentPortException($"The width of the vectors of the collection '{name}' is not known. Ensure the collection before it is used.");
    }

    /// <summary>The connector's records of a scope: the workspace, one of the datasets, available unless asked otherwise, and with a vector if asked.</summary>
    internal static Expression<Func<BridgeRecord, bool>> ScopeFilter(IndexScope scope, bool includeUnavailable, bool vectorsOnly = false)
    {
        var record = Expression.Parameter(typeof(BridgeRecord), "record");
        var workspace = scope.Workspace.ToString();
        Expression body = Expression.Equal(Expression.Property(record, nameof(BridgeRecord.Workspace)), Expression.Constant(workspace));
        Expression? datasets = null;
        foreach (var dataset in scope.Datasets)
        {
            var test = Expression.Equal(Expression.Property(record, nameof(BridgeRecord.Scope)), Expression.Constant(BridgeRecord.ScopeOf(workspace, dataset.ToString())));
            datasets = datasets is null ? test : Expression.OrElse(datasets, test);
        }

        body = Expression.AndAlso(body, datasets!);
        if (!includeUnavailable)
        {
            body = Expression.AndAlso(body, Expression.Equal(Expression.Property(record, nameof(BridgeRecord.Available)), Expression.Constant(true)));
        }

        if (vectorsOnly)
        {
            body = Expression.AndAlso(body, Expression.Equal(Expression.Property(record, nameof(BridgeRecord.HasVector)), Expression.Constant(true)));
        }

        return Expression.Lambda<Func<BridgeRecord, bool>>(body, record);
    }

    /// <summary>A page of a read in the order of the keys, so that pages join up.</summary>
    internal static FilteredRecordRetrievalOptions<BridgeRecord> Ordered(int skip, bool includeVectors = false) => new()
    {
        Skip = skip,
        IncludeVectors = includeVectors,
        OrderBy = order => order.Ascending(record => record.Key),
    };

    /// <summary>Calls the connector, and says what a failure means: a connector that cannot be reached is transient, a call it cannot express permanent.</summary>
    internal static async Task<T> CallAsync<T>(Func<Task<T>> call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (VectorStoreException exception)
        {
            throw new TransientPortException($"The vector store failed: {exception.Message}", exception);
        }
        catch (NotSupportedException exception)
        {
            throw new PermanentPortException($"The vector store cannot do what was asked: {exception.Message}", exception);
        }
    }

    /// <inheritdoc cref="CallAsync{T}(Func{Task{T}}, CancellationToken)" />
    internal static Task CallAsync(Func<Task> call, CancellationToken cancellationToken) => CallAsync(async () =>
    {
        await call().ConfigureAwait(false);
        return true;
    }, cancellationToken);

    private VectorStoreCollection<string, BridgeRecord> Collection(CollectionName name) => _collections.GetOrAdd(name, key =>
    {
        var (dimensions, metric) = Shape(key);
        return Store.GetCollection<string, BridgeRecord>(StorageName(key), BridgeRecord.Definition(dimensions, metric, Options.IndexKind));
    });

    [GeneratedRegex("_d([0-9]{1,6})$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex DimensionsSuffix();
}
