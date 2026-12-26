using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Search;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Search.Engines;
using PrismRag.Plugins.Search.OpenSearch;

[assembly: PrismRagPlugin(typeof(SearchOpenSearchPlugin))]

namespace PrismRag.Plugins.Search.OpenSearch;

/// <summary>The search store on OpenSearch, under the provider key <c>opensearch</c>.</summary>
public sealed class SearchOpenSearchPlugin() : PrismRagPluginBase(PluginId, "OpenSearch search index", PortId.SearchIndex)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "search.opensearch";

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:SearchIndex:Provider</c>.</summary>
    public const string ProviderKey = "opensearch";

    /// <summary>The name of the plugin's HTTP client.</summary>
    internal const string ClientName = "PrismRag.Search.OpenSearch";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(OpenSearchSearchOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);

        // The plugin keeps its own time limit: the hosts' standard retries would cut a long bulk write or deletion short.
        builder.Services.AddHttpClient(ClientName, client => client.Timeout = System.Threading.Timeout.InfiniteTimeSpan).RemoveAllResilienceHandlers();
        builder
            .AddSearchIndexProvider<OpenSearchSearchIndexProvider>(ProviderKey)
            .AddHealthCheck<OpenSearchHealthCheck>(OpenSearchHealthCheck.Name);
    }
}

/// <summary>The store on OpenSearch: the shared engine store with OpenSearch's dense vectors.</summary>
internal sealed class OpenSearchSearchIndexProvider : EngineSearchIndexProvider
{
    public OpenSearchSearchIndexProvider(OpenSearchSearchOptions options, IHttpClientFactory clients, TimeProvider timeProvider)
        : this(options, clients, timeProvider, SearchCapabilities.None)
    {
    }

    /// <summary>A store that pretends not to have some capabilities, as the masked runs of the conformance kit need.</summary>
    internal OpenSearchSearchIndexProvider(OpenSearchSearchOptions options, IHttpClientFactory clients, TimeProvider timeProvider, SearchCapabilities masked)
        : base(options, new OpenSearchDialect(options), clients, SearchOpenSearchPlugin.ClientName, timeProvider, masked)
    {
    }

    /// <inheritdoc />
    public override string Key => SearchOpenSearchPlugin.ProviderKey;
}

/// <summary>
/// OpenSearch's vectors: a <c>knn_vector</c> field with an HNSW graph on the Lucene engine, which filters while it walks
/// the graph, the <c>knn</c> query with the scope as its filter, and the score OpenSearch gives a neighbour turned back
/// into the similarity.
/// </summary>
internal sealed class OpenSearchDialect(ISearchEngineOptions options) : EngineDialect(options)
{
    /// <inheritdoc />
    public override string Name => "OpenSearch";

    /// <inheritdoc />
    public override JsonObject IndexSettings() => new()
    {
        ["number_of_shards"] = Options.Shards,
        ["number_of_replicas"] = Options.Replicas,
        ["knn"] = true,

        // OpenSearch 3 derives vectors for a document's source from the vector index by default, and a hit read that way
        // has lost its routing: a deletion or a change by query then finds the record and cannot reach it.
        ["knn.derived_source.enabled"] = false,
    };

    /// <inheritdoc />
    public override JsonObject VectorMapping(FieldSpec field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return new JsonObject
        {
            ["type"] = "knn_vector",
            ["dimension"] = field.Dimensions,
            ["method"] = new JsonObject
            {
                ["name"] = "hnsw",
                ["engine"] = "lucene",
                ["space_type"] = field.Metric switch
                {
                    VectorMetric.DotProduct => "innerproduct",
                    VectorMetric.Euclidean => "l2",
                    _ => "cosinesimil",
                },
                ["parameters"] = new JsonObject { ["m"] = Options.HnswM, ["ef_construction"] = Options.HnswEfConstruction },
            },
        };
    }

    /// <inheritdoc />
    public override void AddNearestNeighbours(JsonObject body, string field, ReadOnlyMemory<float> vector, int k, JsonNode filter)
    {
        ArgumentNullException.ThrowIfNull(body);

        // The Lucene engine walks the graph for as many candidates as k: more than the neighbours kept, for a better recall.
        body["query"] = new JsonObject
        {
            ["knn"] = new JsonObject
            {
                [field] = new JsonObject
                {
                    ["vector"] = VectorArray(vector),
                    ["k"] = Math.Min(10_000, Math.Max(k, Options.NumCandidates)),
                    ["filter"] = filter,
                },
            },
        };
    }

    /// <inheritdoc />
    public override double Similarity(double score, VectorMetric metric) => metric switch
    {
        // cosinesimil: (1 + cos) / 2; innerproduct: dot + 1, or 1 / (1 - dot) below zero; l2: 1 / (1 + d²).
        VectorMetric.DotProduct => score >= 1 ? score - 1 : 1 - (1 / score),
        VectorMetric.Euclidean => -Math.Sqrt(Math.Max(0, (1 / score) - 1)),
        _ => (2 * score) - 1,
    };
}

/// <summary>Healthy while the cluster answers and is not red.</summary>
internal sealed class OpenSearchHealthCheck(OpenSearchSearchOptions options, IHttpClientFactory clients) : IHealthCheck
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "search.opensearch";

    private readonly EngineTransport _transport = new(clients, SearchOpenSearchPlugin.ClientName, options, "OpenSearch");

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var health = await _transport.SendAsync(HttpMethod.Get, "_cluster/health", null, cancellationToken).ConfigureAwait(false);
            var status = health?["status"]?.GetValue<string>();
            return status == "red"
                ? new HealthCheckResult(context?.Registration?.FailureStatus ?? HealthStatus.Unhealthy, "The OpenSearch cluster is red.")
                : HealthCheckResult.Healthy($"The OpenSearch cluster is {status}.");
        }
        catch (PortException exception)
        {
            return new HealthCheckResult(context?.Registration?.FailureStatus ?? HealthStatus.Unhealthy, "OpenSearch cannot be reached.", exception);
        }
    }
}
