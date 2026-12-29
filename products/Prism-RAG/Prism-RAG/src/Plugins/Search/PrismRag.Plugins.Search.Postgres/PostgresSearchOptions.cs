using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:search.postgres</c> and
/// <c>Prism:Rag:Plugins:SearchIndex:Options</c>.
/// </summary>
public sealed class PostgresSearchOptions
{
    /// <summary>The role every connection takes unless the setting <see cref="ApplicationRole"/> says otherwise.</summary>
    public const string DefaultApplicationRole = "prism_rag_app";

    /// <summary>
    /// The database: the platform's own, whose migrator installed the plugin's functions. The login needs only to
    /// read and write rows, as the application role can.
    /// </summary>
    [Required]
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>
    /// The role each transaction takes, which owns no collection and so cannot get past their row-level security.
    /// Empty to stay the login's own role, for a login that is the application role.
    /// </summary>
    public string ApplicationRole { get; set; } = DefaultApplicationRole;

    /// <summary>The number of hash partitions of a new collection. Existing collections keep theirs.</summary>
    [Range(1, 256)]
    public int Partitions { get; set; } = 8;

    /// <summary>The HNSW parameter <c>m</c> of a new collection: the links of each node.</summary>
    [Range(2, 100)]
    public int HnswM { get; set; } = 16;

    /// <summary>The HNSW parameter <c>ef_construction</c> of a new collection: the candidates considered while building.</summary>
    [Range(4, 1000)]
    public int HnswEfConstruction { get; set; } = 64;

    /// <summary>The HNSW parameter <c>ef_search</c>: the candidates a dense search considers. Raised to the K asked for when that is larger.</summary>
    [Range(1, 1000)]
    public int HnswEfSearch { get; set; } = 100;

    /// <summary>The longest a statement may run before the database stops it.</summary>
    public TimeSpan StatementTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
