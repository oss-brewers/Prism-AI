using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Search;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Search.Elasticsearch;
using PrismRag.Plugins.Search.Engines;

[assembly: PrismRagPlugin(typeof(SearchElasticsearchPlugin))]

namespace PrismRag.Plugins.Search.Elasticsearch;

/// <summary>The search store on Elasticsearch, under the provider key <c>elasticsearch</c>.</summary>
public sealed class SearchElasticsearchPlugin() : PrismRagPluginBase(PluginId, "Elasticsearch search index", PortId.SearchIndex)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "search.elasticsearch";

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:SearchIndex:Provider</c>.</summary>
    public const string ProviderKey = "elasticsearch";

    /// <summary>The name of the plugin's HTTP client.</summary>
    internal const string ClientName = "PrismRag.Search.Elasticsearch";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(ElasticsearchSearchOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);

        // The plugin keeps its own time limit: the hosts' standard retries would cut a long bulk write or deletion short.
        builder.Services.AddHttpClient(ClientName, client => client.Timeout = System.Threading.Timeout.InfiniteTimeSpan).RemoveAllResilienceHandlers();
        builder
            .AddSearchIndexProvider<ElasticsearchSearchIndexProvider>(ProviderKey)
            .AddHealthCheck<ElasticsearchHealthCheck>(ElasticsearchHealthCheck.Name);
    }
}

/// <summary>The store on Elasticsearch: the shared engine store with Elasticsearch's dense vectors.</summary>
internal sealed class ElasticsearchSearchIndexProvider : EngineSearchIndexProvider
{
    public ElasticsearchSearchIndexProvider(ElasticsearchSearchOptions options, IHttpClientFactory clients, TimeProvider timeProvider)
        : this(options, clients, timeProvider, SearchCapabilities.None)
    {
    }

    /// <summary>A store that pretends not to have some capabilities, as the masked runs of the conformance kit need.</summary>
    internal ElasticsearchSearchIndexProvider(ElasticsearchSearchOptions options, IHttpClientFactory clients, TimeProvider timeProvider, SearchCapabilities masked)
        : base(options, new ElasticsearchDialect(options), clients, SearchElasticsearchPlugin.ClientName, timeProvider, masked)
    {
    }

    /// <inheritdoc />
    public override string Key => SearchElasticsearchPlugin.ProviderKey;
}

/// <summary>
/// Elasticsearch's vectors: a <c>dense_vector</c> field with an HNSW graph of full-precision vectors (not the quantised
/// graph Elasticsearch chooses for wide vectors by default, whose scores are approximate), the top-level <c>knn</c>
/// search with the scope as its filter, and the score Elasticsearch gives a neighbour turned back into the similarity.
/// </summary>
internal sealed class ElasticsearchDialect(ISearchEngineOptions options) : EngineDialect(options)
{
    /// <inheritdoc />
    public override string Name => "Elasticsearch";

    /// <inheritdoc />
    public override JsonObject IndexSettings() => new()
    {
        ["number_of_shards"] = Options.Shards,
        ["number_of_replicas"] = Options.Replicas,

        // Elasticsearch 9 leaves vectors out of a document's source unless told otherwise; a migration reads them back.
        ["mapping.exclude_source_vectors"] = false,
    };

    /// <inheritdoc />
    public override JsonObject VectorMapping(FieldSpec field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return new JsonObject
        {
            ["type"] = "dense_vector",
            ["dims"] = field.Dimensions,
            ["index"] = true,
            ["similarity"] = field.Metric switch
            {
                VectorMetric.DotProduct => "max_inner_product",
                VectorMetric.Euclidean => "l2_norm",
                _ => "cosine",
            },
            ["index_options"] = new JsonObject { ["type"] = "hnsw", ["m"] = Options.HnswM, ["ef_construction"] = Options.HnswEfConstruction },
        };
    }

    /// <inheritdoc />
    public override void AddNearestNeighbours(JsonObject body, string field, ReadOnlyMemory<float> vector, int k, JsonNode filter)
    {
        ArgumentNullException.ThrowIfNull(body);
        body["knn"] = new JsonObject
        {
            ["field"] = field,
            ["query_vector"] = VectorArray(vector),
            ["k"] = k,
            ["num_candidates"] = Math.Min(10_000, Math.Max(k, Options.NumCandidates)),
            ["filter"] = filter,
        };
    }

    /// <inheritdoc />
    public override double Similarity(double score, VectorMetric metric) => metric switch
    {
        // cosine: (1 + cos) / 2; max_inner_product: dot + 1, or 1 / (1 - dot) below zero; l2_norm: 1 / (1 + d²).
        VectorMetric.DotProduct => score >= 1 ? score - 1 : 1 - (1 / score),
        VectorMetric.Euclidean => -Math.Sqrt(Math.Max(0, (1 / score) - 1)),
        _ => (2 * score) - 1,
    };
}

/// <summary>Healthy while the cluster answers and is not red.</summary>
internal sealed class ElasticsearchHealthCheck(ElasticsearchSearchOptions options, IHttpClientFactory clients) : IHealthCheck
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "search.elasticsearch";

    private readonly EngineTransport _transport = new(clients, SearchElasticsearchPlugin.ClientName, options, "Elasticsearch");

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var health = await _transport.SendAsync(HttpMethod.Get, "_cluster/health", null, cancellationToken).ConfigureAwait(false);
            var status = health?["status"]?.GetValue<string>();
            return status == "red"
                ? new HealthCheckResult(context?.Registration?.FailureStatus ?? HealthStatus.Unhealthy, "The Elasticsearch cluster is red.")
                : HealthCheckResult.Healthy($"The Elasticsearch cluster is {status}.");
        }
        catch (PortException exception)
        {
            return new HealthCheckResult(context?.Registration?.FailureStatus ?? HealthStatus.Unhealthy, "Elasticsearch cannot be reached.", exception);
        }
    }
}
