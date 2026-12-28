using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.Engines;

/// <summary>
/// The search store on Elasticsearch or OpenSearch (design document 02, section 5; the shared source of both plugins). A
/// collection is an index of its own name after a prefix, shared by every workspace, whose documents are routed by
/// workspace, so that one workspace's records lie in one shard. Its fields are kept in the mapping's <c>_meta</c> and read
/// again after a minute, so that a field another host added is seen soon after. Text is analysed by the engine, in the
/// record's language, and ranked by the engine (BM25); the two legs of a hybrid search are fetched in one round trip and
/// fused here by the platform's definition, as are the rank features.
/// </summary>
internal abstract class EngineSearchIndexProvider : ISearchIndexProvider
{
    /// <summary>Everything the store can do. Regular expressions are left to the platform, which matches them over an ordered scan.</summary>
    public const SearchCapabilities AllCapabilities =
        SearchCapabilities.Lexical | SearchCapabilities.Dense | SearchCapabilities.ServerSideFusion | SearchCapabilities.RankFeatures
        | SearchCapabilities.FilterPushdown | SearchCapabilities.Highlight | SearchCapabilities.Facets | SearchCapabilities.OrderedScan
        | SearchCapabilities.PartialUpdate | SearchCapabilities.ServerSideAnalysis | SearchCapabilities.AddFields;

    private static readonly TimeSpan _layoutLifetime = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<CollectionName, (EngineLayout Layout, DateTimeOffset ReadAt)> _layouts = new();
    private readonly TimeProvider _timeProvider;

    protected EngineSearchIndexProvider(ISearchEngineOptions options, EngineDialect dialect, IHttpClientFactory clients, string clientName, TimeProvider timeProvider, SearchCapabilities masked)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clients);
        Options = options;
        Dialect = dialect ?? throw new ArgumentNullException(nameof(dialect));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        Languages = new EngineLanguages(options.Languages);
        Transport = new EngineTransport(clients, clientName, options, dialect.Name);
        Capabilities = AllCapabilities & ~masked;
    }

    /// <inheritdoc />
    public abstract string Key { get; }

    /// <inheritdoc />
    public SearchCapabilities Capabilities { get; }

    internal ISearchEngineOptions Options { get; }

    internal EngineDialect Dialect { get; }

    internal EngineLanguages Languages { get; }

    internal EngineTransport Transport { get; }

    /// <summary>The name of a collection's index.</summary>
    public string IndexName(CollectionName name) => Options.IndexPrefix + name.Value;

    /// <inheritdoc />
    public async Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var index = Uri.EscapeDataString(IndexName(spec.Name));
        var existing = await ReadLayoutAsync(spec.Name, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            var layout = new EngineLayout(spec.Name, spec.Fields);
            try
            {
                await Transport.SendAsync(
                    HttpMethod.Put,
                    index,
                    new JsonObject { ["settings"] = Dialect.IndexSettings(), ["mappings"] = layout.Mapping(Dialect, Languages) },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (PermanentPortException)
            {
                // Another host created it first; its fields are extended like any existing index's.
                if (await ReadLayoutAsync(spec.Name, cancellationToken).ConfigureAwait(false) is null)
                {
                    throw;
                }

                await EnsureCollectionAsync(spec, cancellationToken).ConfigureAwait(false);
                return;
            }
        }
        else
        {
            // The whole mapping is put again: what is there is left as it is, a field or a language copy it lacks is added.
            var extended = existing.Extend(spec);
            var mapping = extended.Mapping(Dialect, Languages);
            mapping.Remove("dynamic");
            mapping.Remove("_routing");
            await Transport.SendAsync(HttpMethod.Put, $"{index}/_mapping", mapping, cancellationToken).ConfigureAwait(false);
        }

        _layouts.TryRemove(spec.Name, out _);
    }

    /// <inheritdoc />
    public async Task DropCollectionAsync(CollectionName name, CancellationToken cancellationToken)
    {
        await Transport.SendAsync(HttpMethod.Delete, Uri.EscapeDataString(IndexName(name)), null, cancellationToken, missingIsNull: true).ConfigureAwait(false);
        _layouts.TryRemove(name, out _);
    }

    /// <inheritdoc />
    public ISearchIndex GetIndex(CollectionName name) => new EngineSearchIndex(this, name);

    /// <inheritdoc />
    public async Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken cancellationToken)
    {
        await LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var answer = await Transport.SendAsync(HttpMethod.Get, $"{Uri.EscapeDataString(IndexName(name))}/_count", null, cancellationToken).ConfigureAwait(false);
        return new CollectionStats(answer?["count"]?.GetValue<long>() ?? 0);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CollectionName>> ListCollectionsAsync(CancellationToken cancellationToken)
    {
        // The mappings of the indexes of this store's prefix: those this plugin made carry their fields in their meta.
        var answer = await Transport.SendAsync(HttpMethod.Get, $"{Uri.EscapeDataString(Options.IndexPrefix)}*/_mapping", null, cancellationToken, missingIsNull: true).ConfigureAwait(false);
        var names = new List<CollectionName>();
        foreach (var (index, mapping) in answer as JsonObject ?? new JsonObject())
        {
            if (index.StartsWith(Options.IndexPrefix, StringComparison.Ordinal)
                && mapping?["mappings"]?["_meta"]?[EngineLayout.MetaKey] is JsonValue
                && CollectionName.TryCreate(index[Options.IndexPrefix.Length..], out var name))
            {
                names.Add(name);
            }
        }

        return [.. names.OrderBy(name => name.Value, StringComparer.Ordinal)];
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

    /// <summary>The fields of a collection, from its mapping.</summary>
    /// <exception cref="CollectionNotFoundException">The collection does not exist.</exception>
    internal async Task<EngineLayout> LayoutAsync(CollectionName name, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        if (_layouts.TryGetValue(name, out var cached) && now - cached.ReadAt < _layoutLifetime)
        {
            return cached.Layout;
        }

        var layout = await ReadLayoutAsync(name, cancellationToken).ConfigureAwait(false)
            ?? throw CollectionNotFoundException.For(name.ToString());
        _layouts[name] = (layout, now);
        return layout;
    }

    private async Task<EngineLayout?> ReadLayoutAsync(CollectionName name, CancellationToken cancellationToken)
    {
        var index = IndexName(name);
        var answer = await Transport.SendAsync(HttpMethod.Get, $"{Uri.EscapeDataString(index)}/_mapping", null, cancellationToken, missingIsNull: true).ConfigureAwait(false);
        if (answer is null)
        {
            return null;
        }

        var meta = answer[index]?["mappings"]?["_meta"]?[EngineLayout.MetaKey];
        return meta is JsonValue fields
            ? EngineLayout.Read(name, fields.GetValue<string>())
            : throw new PermanentPortException($"The index '{index}' was not made by this plugin: its mapping has no '{EngineLayout.MetaKey}'.");
    }
}
