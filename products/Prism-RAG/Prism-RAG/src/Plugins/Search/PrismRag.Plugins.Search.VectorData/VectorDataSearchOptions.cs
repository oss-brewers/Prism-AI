using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.Search.VectorData;

/// <summary>The connectors the bridge can use.</summary>
public enum VectorDataConnector
{
    /// <summary>The in-memory store of the process: for development and tests; nothing survives a restart.</summary>
    InMemory = 0,

    /// <summary>PostgreSQL with pgvector, at <see cref="VectorDataSearchOptions.ConnectionString"/>.</summary>
    Postgres = 1,

    /// <summary>A <c>VectorStore</c> the deployment registers itself, keyed by <see cref="VectorDataSearchOptions.ServiceKey"/> or not.</summary>
    Service = 2,
}

/// <summary>How a connector finds the nearest vectors of a collection.</summary>
public enum VectorDataIndexKind
{
    /// <summary>An exact search over the records of the scope; the default, because every search names its workspace.</summary>
    Flat = 0,

    /// <summary>An HNSW graph over the whole collection, where the connector supports one. It is searched before the scope is applied, so a small workspace in a large collection may be found short.</summary>
    Hnsw = 1,
}

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:search.vectordata</c> and
/// <c>Prism:Rag:Plugins:SearchIndex:Options</c>.
/// </summary>
public sealed class VectorDataSearchOptions : IValidatableObject
{
    /// <summary>The connector the records are kept in.</summary>
    public VectorDataConnector Connector { get; set; } = VectorDataConnector.InMemory;

    /// <summary>The PostgreSQL connection string of the pgvector connector. A secret: keep it in the secret store or the environment.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>The key of the <c>VectorStore</c> service the deployment registered, or null for the one registered without a key.</summary>
    public string? ServiceKey { get; set; }

    /// <summary>What every collection's name starts with in the connector, before the platform's name.</summary>
    [Required]
    [RegularExpression("^[a-z][a-z0-9_]*$")]
    public string CollectionPrefix { get; set; } = "prismrag_";

    /// <summary>How the connector finds the nearest vectors.</summary>
    public VectorDataIndexKind IndexKind { get; set; } = VectorDataIndexKind.Flat;

    /// <summary>How many records the plugin reads from the connector at a time while it scans a scope.</summary>
    [Range(1, 10_000)]
    public int ReadBatch { get; set; } = 1_000;

    /// <summary>
    /// The most candidates a dense search asks the connector for. A search whose filter the plugin applies itself asks for
    /// more neighbours, four times as many each round, until enough pass or this many were read.
    /// </summary>
    [Range(1, 100_000)]
    public int MaximumCandidates { get; set; } = 10_000;

    /// <summary>
    /// The most records an ordered scan, a count by value or a patch reads. The connector cannot order by a field of the
    /// platform's, so the plugin reads the records of the scope and orders them itself: a document's chunks, not a whole store.
    /// </summary>
    [Range(1, 10_000_000)]
    public int MaximumScopeRead { get; set; } = 200_000;

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Connector == VectorDataConnector.Postgres && string.IsNullOrWhiteSpace(ConnectionString))
        {
            yield return new ValidationResult("The pgvector connector needs a connection string.", [nameof(ConnectionString)]);
        }
    }
}
