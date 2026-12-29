using System.Collections.Concurrent;
using Grpc.Core;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using Qdrant.Client;
using Qdrant.Client.Grpc;
using FieldType = PrismRag.Abstractions.Search.FieldType;

namespace PrismRag.Plugins.Search.Qdrant;

/// <summary>
/// The search store on Qdrant (design document 02, section 5). A collection is a Qdrant collection of its own name,
/// shared by every workspace, whose fields are kept in its metadata and read again after a minute, so that a field
/// another host added is seen soon after. The workspace is the tenant key of the payload, with a graph of its own.
/// </summary>
internal sealed class QdrantSearchIndexProvider : ISearchIndexProvider, IDisposable
{
    /// <summary>
    /// Everything the store can do. Fusion and rank features are computed by the plugin over both legs fetched in one
    /// round trip; Qdrant has no regular expressions and no highlighting, which the platform does itself.
    /// </summary>
    public const SearchCapabilities AllCapabilities =
        SearchCapabilities.Lexical | SearchCapabilities.Dense | SearchCapabilities.ServerSideFusion | SearchCapabilities.RankFeatures
        | SearchCapabilities.FilterPushdown | SearchCapabilities.Facets | SearchCapabilities.OrderedScan | SearchCapabilities.PartialUpdate
        | SearchCapabilities.AddFields;

    private static readonly TimeSpan _schemaLifetime = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<CollectionName, (CollectionLayout Layout, DateTimeOffset ReadAt)> _layouts = new();
    private readonly TimeProvider _timeProvider;

    public QdrantSearchIndexProvider(QdrantSearchOptions options, IEnumerable<ITextAnalyzer> analyzers, TimeProvider timeProvider)
        : this(options, analyzers, timeProvider, SearchCapabilities.None)
    {
    }

    /// <summary>A store that pretends not to have some capabilities, as the masked runs of the conformance kit need.</summary>
    internal QdrantSearchIndexProvider(QdrantSearchOptions options, IEnumerable<ITextAnalyzer> analyzers, TimeProvider timeProvider, SearchCapabilities masked)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        Lexical = new LexicalEncoder(analyzers, options.Languages);
        Client = new QdrantClient(options.Endpoint, options.ApiKey, options.Timeout);
        Capabilities = AllCapabilities & ~masked;
    }

    /// <inheritdoc />
    public string Key => SearchQdrantPlugin.ProviderKey;

    /// <inheritdoc />
    public SearchCapabilities Capabilities { get; }

    internal QdrantSearchOptions Options { get; }

    internal QdrantClient Client { get; }

    internal LexicalEncoder Lexical { get; }

    /// <inheritdoc />
    public async Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var name = spec.Name.Value;
        var existing = await ReadLayoutAsync(spec.Name, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            var layout = new CollectionLayout(spec.Name, spec.Fields);
            var vectors = new VectorParamsMap();
            foreach (var vector in layout.Vectors)
            {
                vectors.Map[vector.Name] = new VectorParams
                {
                    Size = (ulong)vector.Dimensions!.Value,
                    Distance = vector.Metric switch
                    {
                        VectorMetric.DotProduct => Distance.Dot,
                        VectorMetric.Euclidean => Distance.Euclid,
                        _ => Distance.Cosine,
                    },
                };
            }

            try
            {
                await CallAsync(() => Client.CreateCollectionAsync(new CreateCollection
                {
                    CollectionName = name,
                    VectorsConfig = new VectorsConfig { ParamsMap = vectors },
                    SparseVectorsConfig = new SparseVectorConfig { Map = { [CollectionLayout.LexicalVector] = new SparseVectorParams() } },
                    HnswConfig = new HnswConfigDiff { M = (ulong)Options.HnswM, PayloadM = (ulong)Options.PayloadM, EfConstruct = (ulong)Options.HnswEfConstruct },
                    Metadata = { [CollectionLayout.MetadataKey] = layout.Serialise() },
                }, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
            catch (PermanentPortException)
            {
                // Another host created it first; its fields are extended like any existing collection's.
                if (await ReadLayoutAsync(spec.Name, cancellationToken).ConfigureAwait(false) is null)
                {
                    throw;
                }

                await EnsureCollectionAsync(spec, cancellationToken).ConfigureAwait(false);
                return;
            }

            await IndexAsync(name, [.. ScopeIndexes(), .. layout.Fields.Select(Index).OfType<(string, PayloadSchemaType, PayloadIndexParams?)>()], cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var extended = existing.Extend(spec);
            if (!ReferenceEquals(extended, existing))
            {
                if (extended.Vectors.Count != existing.Vectors.Count)
                {
                    throw new PermanentPortException($"A vector field cannot be added to the existing collection '{name}'. Create a collection of another name and migrate.");
                }

                await CallAsync(() => Client.UpdateCollectionAsync(name, metadata: new Dictionary<string, Value> { [CollectionLayout.MetadataKey] = extended.Serialise() }, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            // Indexes that are there already are left as they are.
            await IndexAsync(name, [.. ScopeIndexes(), .. extended.Fields.Select(Index).OfType<(string, PayloadSchemaType, PayloadIndexParams?)>()], cancellationToken).ConfigureAwait(false);
        }

        _layouts.TryRemove(spec.Name, out _);
    }

    /// <inheritdoc />
    public async Task DropCollectionAsync(CollectionName name, CancellationToken cancellationToken)
    {
        if (await CallAsync(() => Client.CollectionExistsAsync(name.Value, cancellationToken), cancellationToken).ConfigureAwait(false))
        {
            await CallAsync(() => Client.DeleteCollectionAsync(name.Value, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        _layouts.TryRemove(name, out _);
    }

    /// <inheritdoc />
    public ISearchIndex GetIndex(CollectionName name) => new QdrantSearchIndex(this, name);

    /// <inheritdoc />
    public async Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken cancellationToken)
    {
        await LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var count = await CallAsync(() => Client.CountAsync(name.Value, exact: true, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false);
        return new CollectionStats((long)count);
    }

    /// <inheritdoc />
    public void Dispose() => Client.Dispose();

    /// <summary>Refuses what the store does not declare.</summary>
    /// <exception cref="CapabilityNotSupportedException">The capability is not declared.</exception>
    internal void Require(SearchCapabilities capability)
    {
        if (!Capabilities.HasFlag(capability))
        {
            throw new CapabilityNotSupportedException(Key, capability.ToString());
        }
    }

    /// <summary>The fields of a collection, from its metadata.</summary>
    /// <exception cref="CollectionNotFoundException">The collection does not exist.</exception>
    internal async Task<CollectionLayout> LayoutAsync(CollectionName name, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        if (_layouts.TryGetValue(name, out var cached) && now - cached.ReadAt < _schemaLifetime)
        {
            return cached.Layout;
        }

        var layout = await ReadLayoutAsync(name, cancellationToken).ConfigureAwait(false)
            ?? throw CollectionNotFoundException.For(name.ToString());
        _layouts[name] = (layout, now);
        return layout;
    }

    /// <summary>
    /// Runs a call to Qdrant, and says what its failure means: an unreachable or overloaded store is transient, a refused
    /// key is an authentication failure, and anything else the store refused is permanent. An answer larger than the
    /// client takes in one message is permanent too: the same call would meet the same limit again.
    /// </summary>
    internal static async Task<T> CallAsync<T>(Func<Task<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (RpcException failure) when (failure.StatusCode == StatusCode.Cancelled && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("The call to Qdrant was cancelled.", failure, cancellationToken);
        }
        catch (RpcException failure) when (failure.StatusCode == StatusCode.ResourceExhausted && failure.Status.Detail.Contains("exceeds the maximum configured message size", StringComparison.Ordinal))
        {
            throw new PermanentPortException($"Qdrant's answer was larger than the client takes in one message: {failure.Status.Detail}", failure);
        }
        catch (RpcException failure)
        {
            var message = $"Qdrant refused the call: {failure.Status.Detail}";
            throw failure.StatusCode switch
            {
                StatusCode.Unavailable or StatusCode.ResourceExhausted or StatusCode.Aborted or StatusCode.Internal or StatusCode.Unknown or StatusCode.Cancelled =>
                    new TransientPortException(message, failure),
                StatusCode.DeadlineExceeded => new TimeoutPortException(message, failure),
                StatusCode.Unauthenticated or StatusCode.PermissionDenied => new AuthenticationPortException(message, failure),
                _ => new PermanentPortException(message, failure),
            };
        }
    }

    /// <inheritdoc cref="CallAsync{T}(Func{Task{T}}, CancellationToken)"/>
    internal static Task CallAsync(Func<Task> call, CancellationToken cancellationToken) =>
        CallAsync(async () =>
        {
            await call().ConfigureAwait(false);
            return true;
        }, cancellationToken);

    private static IEnumerable<(string Key, PayloadSchemaType Type, PayloadIndexParams? Parameters)> ScopeIndexes() =>
    [
        (IndexFields.TenantId, PayloadSchemaType.Keyword, new PayloadIndexParams { KeywordIndexParams = new KeywordIndexParams { IsTenant = true } }),
        (IndexFields.DatasetId, PayloadSchemaType.Keyword, null),
        (IndexFields.DocumentId, PayloadSchemaType.Keyword, null),
        (PayloadCodec.IdKey, PayloadSchemaType.Keyword, null),
        (IndexFields.Generation, PayloadSchemaType.Integer, null),
        (PayloadCodec.TermsKey, PayloadSchemaType.Integer, new PayloadIndexParams { IntegerIndexParams = new IntegerIndexParams { Lookup = true, Range = false } }),
    ];

    // The payload index of a field: keywords and booleans for matches and facets, numbers and instants for ranges and
    // order. Text is searched through the lexical vector, and JSON by its paths without an index.
    private static (string Key, PayloadSchemaType Type, PayloadIndexParams? Parameters)? Index(FieldSpec field) => field.Type switch
    {
        FieldType.Keyword => (field.Name, PayloadSchemaType.Keyword, null),
        FieldType.Integer => (field.Name, PayloadSchemaType.Integer, null),
        FieldType.Float => (field.Name, PayloadSchemaType.Float, null),
        FieldType.Boolean => (field.Name, PayloadSchemaType.Bool, null),
        FieldType.DateTime => (field.Name, PayloadSchemaType.Datetime, null),
        _ => null,
    };

    private async Task IndexAsync(string collection, IReadOnlyList<(string Key, PayloadSchemaType Type, PayloadIndexParams? Parameters)> indexes, CancellationToken cancellationToken)
    {
        var info = await CallAsync(() => Client.GetCollectionInfoAsync(collection, cancellationToken), cancellationToken).ConfigureAwait(false);
        foreach (var (key, type, parameters) in indexes.Where(index => !info.PayloadSchema.ContainsKey(index.Key)))
        {
            await CallAsync(() => Client.CreatePayloadIndexAsync(collection, key, type, parameters, wait: true, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CollectionName>> ListCollectionsAsync(CancellationToken cancellationToken)
    {
        // Only the collections this plugin made: those whose metadata holds their fields.
        var names = new List<CollectionName>();
        foreach (var stored in await CallAsync(() => Client.ListCollectionsAsync(cancellationToken), cancellationToken).ConfigureAwait(false))
        {
            if (!CollectionName.TryCreate(stored, out var name))
            {
                continue;
            }

            var info = await CallAsync(() => Client.GetCollectionInfoAsync(stored, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (info.Config.Metadata.ContainsKey(CollectionLayout.MetadataKey))
            {
                names.Add(name);
            }
        }

        return [.. names.OrderBy(name => name.Value, StringComparer.Ordinal)];
    }

    private async Task<CollectionLayout?> ReadLayoutAsync(CollectionName name, CancellationToken cancellationToken)
    {
        if (!await CallAsync(() => Client.CollectionExistsAsync(name.Value, cancellationToken), cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var info = await CallAsync(() => Client.GetCollectionInfoAsync(name.Value, cancellationToken), cancellationToken).ConfigureAwait(false);
        return info.Config.Metadata.TryGetValue(CollectionLayout.MetadataKey, out var fields) && fields.KindCase == Value.KindOneofCase.StringValue
            ? CollectionLayout.Read(name, fields.StringValue)
            : throw new PermanentPortException($"The Qdrant collection '{name}' was not made by this plugin: its metadata has no '{CollectionLayout.MetadataKey}'.");
    }
}
