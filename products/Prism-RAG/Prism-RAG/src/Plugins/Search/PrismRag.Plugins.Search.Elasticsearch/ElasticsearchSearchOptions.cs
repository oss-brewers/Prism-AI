using System.ComponentModel.DataAnnotations;
using PrismRag.Plugins.Search.Engines;

namespace PrismRag.Plugins.Search.Elasticsearch;

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:search.elasticsearch</c> and
/// <c>Prism:Rag:Plugins:SearchIndex:Options</c>.
/// </summary>
public sealed class ElasticsearchSearchOptions : ISearchEngineOptions, IValidatableObject
{
    /// <summary>The address of Elasticsearch's REST interface, port 9200 unless it was changed.</summary>
    [Required]
    public Uri Endpoint { get; set; } = new("http://localhost:9200");

    /// <summary>The user of basic authentication, if the cluster asks for one.</summary>
    public string? Username { get; set; }

    /// <summary>The password of basic authentication. <see cref="PasswordFile"/> is preferred, so that it is not in the environment.</summary>
    public string? Password { get; set; }

    /// <summary>A file that holds the password, such as a mounted secret.</summary>
    public string? PasswordFile { get; set; }

    /// <summary>The longest a call may take; a bulk write or a deletion by filter of many records takes longest.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>What every index name starts with, before the collection's name, so that one cluster can serve several deployments.</summary>
    [Required]
    [RegularExpression("^[a-z0-9][a-z0-9_-]*$")]
    public string IndexPrefix { get; set; } = "prismrag_";

    /// <summary>The primary shards of a new index. A workspace's records lie in one of them, chosen by its id.</summary>
    [Range(1, 1024)]
    public int Shards { get; set; } = 1;

    /// <summary>The replicas of each shard of a new index.</summary>
    [Range(0, 16)]
    public int Replicas { get; set; } = 1;

    /// <summary>
    /// The languages whose text is analysed apart, as ISO 639 codes, each with Elasticsearch's built-in analyser for it
    /// (Chinese, Japanese and Korean with the CJK analyser). A record in one of them is analysed in it; any other record by
    /// the standard analyser. A query is analysed in each, and matches each record in the record's own.
    /// </summary>
    [MinLength(1)]
    public IList<string> Languages { get; } = ["en", "de", "fr", "es", "it", "pt", "nl", "ja", "zh", "ko"];

    /// <summary>The candidates the vector index considers on each shard, at least the neighbours a search asks for.</summary>
    [Range(1, 10_000)]
    public int NumCandidates { get; set; } = 200;

    /// <summary>The HNSW links of each node of a new index's vector graph.</summary>
    [Range(2, 512)]
    public int HnswM { get; set; } = 16;

    /// <summary>The candidates considered while the vector graph is built.</summary>
    [Range(2, 3200)]
    public int HnswEfConstruction { get; set; } = 100;

    /// <summary>Whether a write waits until what it wrote can be searched. On by default: the platform reads its writes.</summary>
    public bool RefreshOnWrite { get; set; } = true;

    /// <summary>How many records one bulk request writes.</summary>
    [Range(1, 10_000)]
    public int WriteBatch { get; set; } = 500;

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Languages.FirstOrDefault(language => !EngineLanguages.IsSupported(language)) is { } unknown)
        {
            yield return new ValidationResult($"Elasticsearch has no built-in analyser for the language '{unknown}'.", [nameof(Languages)]);
        }
    }
}
