using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.Search.AzureAISearch;

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:search.azure-ai-search</c> and
/// <c>Prism:Rag:Plugins:SearchIndex:Options</c>.
/// </summary>
public sealed class AzureAISearchOptions : IValidatableObject
{
    /// <summary>The address of the search service, such as <c>https://my-service.search.windows.net</c>.</summary>
    [Required]
    public Uri? Endpoint { get; set; }

    /// <summary>
    /// An admin API key of the service. A secret: keep it in the secret store or the environment, or use
    /// <see cref="ApiKeyFile"/>. Without a key, the plugin signs in with the host's Azure identity.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>A file that holds the API key, such as a mounted secret.</summary>
    public string? ApiKeyFile { get; set; }

    /// <summary>The client id of a user-assigned managed identity to sign in with, when there is no API key.</summary>
    public string? ManagedIdentityClientId { get; set; }

    /// <summary>The scope of the token the host's Azure identity asks for, which a sovereign cloud changes.</summary>
    [Required]
    public string TokenScope { get; set; } = "https://search.azure.com/.default";

    /// <summary>The version of the service's REST interface. The plugin uses what every stable version since 2024-07-01 serves.</summary>
    [Required]
    [RegularExpression("^[0-9]{4}-[0-9]{2}-[0-9]{2}(-preview)?$")]
    public string ApiVersion { get; set; } = "2025-09-01";

    /// <summary>The longest a call may take.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>What every index name starts with, before the collection's name with its underscores as hyphens.</summary>
    [Required]
    [RegularExpression("^[a-z0-9][a-z0-9-]*$")]
    public string IndexPrefix { get; set; } = "prismrag-";

    /// <summary>The analyser of text fields that name no language of their own: one of the service's, such as <c>standard.lucene</c> or <c>en.microsoft</c>.</summary>
    [Required]
    public string Analyzer { get; set; } = "standard.lucene";

    /// <summary>The HNSW links of each node of a new index's vector graph.</summary>
    [Range(4, 10)]
    public int HnswM { get; set; } = 4;

    /// <summary>The candidates considered while the vector graph is built.</summary>
    [Range(100, 1000)]
    public int HnswEfConstruction { get; set; } = 400;

    /// <summary>The candidates the graph considers for a search.</summary>
    [Range(100, 1000)]
    public int HnswEfSearch { get; set; } = 500;

    /// <summary>Whether a dense search compares every vector of the filter's records instead of walking the graph: exact, and slower on a large index.</summary>
    public bool Exhaustive { get; set; }

    /// <summary>How many records one indexing request writes; the service takes at most 1,000.</summary>
    [Range(1, 1000)]
    public int WriteBatch { get; set; } = 500;

    /// <summary>
    /// How long a write waits before it returns. The service makes what it indexed searchable within about a second; a
    /// deployment that reads its writes at once, such as the conformance kit, sets a delay.
    /// </summary>
    public TimeSpan VisibilityDelay { get; set; } = TimeSpan.Zero;

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Endpoint is { IsAbsoluteUri: false })
        {
            yield return new ValidationResult("The endpoint must be an absolute address.", [nameof(Endpoint)]);
        }

        if (!string.IsNullOrEmpty(ApiKey) && !string.IsNullOrEmpty(ApiKeyFile))
        {
            yield return new ValidationResult("Give the API key or the file that holds it, not both.", [nameof(ApiKey), nameof(ApiKeyFile)]);
        }

        if (VisibilityDelay < TimeSpan.Zero || VisibilityDelay > TimeSpan.FromMinutes(1))
        {
            yield return new ValidationResult("The visibility delay must be between zero and one minute.", [nameof(VisibilityDelay)]);
        }
    }
}
