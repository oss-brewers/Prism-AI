using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.Search.Qdrant;

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:search.qdrant</c> and
/// <c>Prism:Rag:Plugins:SearchIndex:Options</c>.
/// </summary>
public sealed class QdrantSearchOptions
{
    /// <summary>The address of Qdrant's gRPC port, 6334 unless it was changed.</summary>
    [Required]
    public Uri Endpoint { get; set; } = new("http://localhost:6334");

    /// <summary>The API key Qdrant asks for, if it asks for one. A secret: keep it in the secret store or the environment.</summary>
    public string? ApiKey { get; set; }

    /// <summary>The longest a call to Qdrant may take.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The languages whose stems the lexical leg keeps apart, as ISO 639 codes. A record in one of them is analysed in
    /// it; any other record is analysed without stemming. A query is analysed once in each, and matches each record in
    /// the record's own, as the PostgreSQL store does.
    /// </summary>
    [MinLength(1)]
    public IList<string> Languages { get; } = ["en", "de", "fr", "es", "it", "pt", "nl", "ja", "zh", "ko"];

    /// <summary>
    /// The HNSW links of each node of a new collection's graph over every workspace. Zero, the default, builds none:
    /// every search names its workspace, which has a graph of its own (<see cref="PayloadM"/>).
    /// </summary>
    [Range(0, 100)]
    public int HnswM { get; set; }

    /// <summary>The HNSW links of each node of the graph each workspace has in a new collection.</summary>
    [Range(1, 100)]
    public int PayloadM { get; set; } = 16;

    /// <summary>The HNSW parameter <c>ef_construct</c> of a new collection: the candidates considered while building.</summary>
    [Range(4, 1000)]
    public int HnswEfConstruct { get; set; } = 100;

    /// <summary>The candidates a dense search considers. Raised to the K asked for when that is larger.</summary>
    [Range(1, 1000)]
    public int HnswEf { get; set; } = 128;

    /// <summary>
    /// The most records a scan in a given order reads. Qdrant orders by one numeric field only, so the plugin reads
    /// the records of the scan and orders them itself: a scan of a document's chunks, not of a whole store.
    /// </summary>
    [Range(1, 10_000_000)]
    public int MaximumOrderedScan { get; set; } = 200_000;
}
