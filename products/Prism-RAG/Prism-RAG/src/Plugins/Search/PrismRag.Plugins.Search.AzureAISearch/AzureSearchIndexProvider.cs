using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Azure.Core;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.AzureAISearch;

/// <summary>
/// The search store on Azure AI Search (design document 02, section 5). A collection is an index of its own name after a
/// prefix, shared by every workspace, whose scope fields are filterable; every call names its workspace and datasets in
/// its filter. Its fields are read from the index's definition and again after a minute, so that a field another host
/// added is seen soon after. Text is analysed by the service and ranked by it (BM25); the two legs of a hybrid search are
/// fetched side by side and fused here by the platform's definition, as are the rank features, because the service's own
/// fusion is reciprocal rank with constants of its own.
/// </summary>
internal sealed class AzureSearchIndexProvider : ISearchIndexProvider
{
    /// <summary>Everything the store can do. Regular expressions over whole texts are left to the platform, which matches them over an ordered scan.</summary>
    public const SearchCapabilities AllCapabilities =
        SearchCapabilities.Lexical | SearchCapabilities.Dense | SearchCapabilities.ServerSideFusion | SearchCapabilities.RankFeatures
        | SearchCapabilities.FilterPushdown | SearchCapabilities.Highlight | SearchCapabilities.Facets | SearchCapabilities.OrderedScan
        | SearchCapabilities.PartialUpdate | SearchCapabilities.ServerSideAnalysis | SearchCapabilities.AddFields;

    private static readonly TimeSpan _layoutLifetime = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<CollectionName, (AzureSearchLayout Layout, DateTimeOffset ReadAt)> _layouts = new();

    public AzureSearchIndexProvider(AzureAISearchOptions options, IHttpClientFactory clients, TimeProvider timeProvider, AzureSearchCredential credential)
        : this(options, clients, timeProvider, (credential ?? throw new ArgumentNullException(nameof(credential))).Credential, SearchCapabilities.None)
    {
    }

    /// <summary>A store with a credential of the caller's, and that pretends not to have some capabilities if asked.</summary>
    internal AzureSearchIndexProvider(AzureAISearchOptions options, IHttpClientFactory clients, TimeProvider timeProvider, TokenCredential? credential, SearchCapabilities masked)
    {
        ArgumentNullException.ThrowIfNull(clients);
        Options = options ?? throw new ArgumentNullException(nameof(options));
        TimeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        Transport = new AzureSearchTransport(clients, SearchAzureAISearchPlugin.ClientName, options, credential);
        Capabilities = AllCapabilities & ~masked;
    }

    /// <inheritdoc />
    public string Key => SearchAzureAISearchPlugin.ProviderKey;

    /// <inheritdoc />
    public SearchCapabilities Capabilities { get; }

    internal AzureAISearchOptions Options { get; }

    internal AzureSearchTransport Transport { get; }

    internal TimeProvider TimeProvider { get; }

    /// <summary>The name of a collection's index: the prefix and the name, with hyphens for underscores, as index names allow.</summary>
    public string IndexName(CollectionName name) => Options.IndexPrefix + name.Value.Replace('_', '-');

    /// <summary>The path of a collection's index.</summary>
    public string IndexPath(CollectionName name) => $"indexes/{Uri.EscapeDataString(IndexName(name))}";

    /// <inheritdoc />
    public async Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var path = IndexPath(spec.Name);
        var existing = await Transport.SendAsync(HttpMethod.Get, path, null, cancellationToken, missingIsNull: true).ConfigureAwait(false);
        if (existing is not JsonObject definition)
        {
            var layout = new AzureSearchLayout(spec.Name, spec.Fields);
            await Transport.SendAsync(HttpMethod.Put, path, layout.Definition(IndexName(spec.Name), Options), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // The definition is put back with the fields it lacks added: the service adds fields to an index and changes none.
            var layout = AzureSearchLayout.Read(spec.Name, definition);
            var added = spec.Fields.Where(field => layout.Find(field.Name) is null).ToList();
            layout.Extend(spec);
            if (added.Count > 0)
            {
                var fields = definition["fields"]!.AsArray();
                foreach (var definitionOfField in added.SelectMany(field => AzureSearchLayout.FieldDefinitions(field, Options)))
                {
                    fields.Add(definitionOfField);
                }

                definition.Remove("@odata.context");
                await Transport.SendAsync(HttpMethod.Put, path, definition, cancellationToken).ConfigureAwait(false);
            }
        }

        _layouts.TryRemove(spec.Name, out _);
    }

    /// <inheritdoc />
    public async Task DropCollectionAsync(CollectionName name, CancellationToken cancellationToken)
    {
        await Transport.SendAsync(HttpMethod.Delete, IndexPath(name), null, cancellationToken, missingIsNull: true).ConfigureAwait(false);
        _layouts.TryRemove(name, out _);
    }

    /// <inheritdoc />
    public ISearchIndex GetIndex(CollectionName name) => new AzureSearchIndex(this, name);

    /// <inheritdoc />
    public async Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken cancellationToken)
    {
        await LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var count = await Transport.SendAsync(HttpMethod.Get, $"{IndexPath(name)}/docs/$count", null, cancellationToken).ConfigureAwait(false);
        return new CollectionStats(count is JsonValue value ? value.GetValue<long>() : 0);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CollectionName>> ListCollectionsAsync(CancellationToken cancellationToken)
    {
        // The indexes of this store's prefix, their names turned back: an index name has hyphens where the collection has underscores.
        var answer = await Transport.SendAsync(HttpMethod.Get, "indexes?$select=name", null, cancellationToken).ConfigureAwait(false);
        var names = new List<CollectionName>();
        foreach (var index in answer?["value"]?.AsArray().OfType<JsonObject>() ?? [])
        {
            var stored = index["name"]?.GetValue<string>() ?? string.Empty;
            if (stored.StartsWith(Options.IndexPrefix, StringComparison.Ordinal) && CollectionName.TryCreate(stored[Options.IndexPrefix.Length..].Replace('-', '_'), out var name))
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

    /// <summary>The fields of a collection, from its index's definition.</summary>
    /// <exception cref="CollectionNotFoundException">The collection does not exist.</exception>
    internal async Task<AzureSearchLayout> LayoutAsync(CollectionName name, CancellationToken cancellationToken)
    {
        var now = TimeProvider.GetUtcNow();
        if (_layouts.TryGetValue(name, out var cached) && now - cached.ReadAt < _layoutLifetime)
        {
            return cached.Layout;
        }

        var definition = await Transport.SendAsync(HttpMethod.Get, IndexPath(name), null, cancellationToken, missingIsNull: true).ConfigureAwait(false) as JsonObject
            ?? throw CollectionNotFoundException.For(name.ToString());
        var layout = AzureSearchLayout.Read(name, definition);
        _layouts[name] = (layout, now);
        return layout;
    }

    /// <summary>Waits for what was written to become searchable, as long as the options say.</summary>
    internal Task VisibleAsync(CancellationToken cancellationToken) =>
        Options.VisibilityDelay > TimeSpan.Zero ? Task.Delay(Options.VisibilityDelay, TimeProvider, cancellationToken) : Task.CompletedTask;
}
