using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrismRag.Migration.Planning;

/// <summary>
/// What an operator adds to an import (MAPPING.md, section 8): provider ids for source providers the mapping does not
/// know, or to map differently; and API keys for the provider instances, which the export never holds. The keys are read
/// at run time only: they go to the deployment's secret store with the instance and are written nowhere else.
/// </summary>
internal sealed class ImportOptions
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>A source provider's name, to the Prism-RAG provider id to use for it.</summary>
    [JsonPropertyName("providers")]
    public Dictionary<string, string> Providers { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A source provider's name, to the API key every instance made for it gets.</summary>
    [JsonPropertyName("credentials")]
    public Dictionary<string, string> Credentials { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The Prism-RAG provider id for a source provider: the operator's, else the mapping's; null when neither has one.</summary>
    public string? ProviderFor(string factory) =>
        Providers.TryGetValue(factory, out var chosen) && chosen.Length > 0 ? chosen
        : SourceMappings.Providers.TryGetValue(factory, out var mapped) ? mapped
        : null;

    /// <summary>The API key for a source provider's instances, or null.</summary>
    public string? CredentialFor(string factory) => Credentials.TryGetValue(factory, out var key) && key.Length > 0 ? key : null;

    /// <summary>Reads the options from their file.</summary>
    /// <param name="path">The file, JSON with comments allowed.</param>
    /// <returns>The options.</returns>
    public static ImportOptions Read(string path)
    {
        var read = JsonSerializer.Deserialize<ImportOptions>(File.ReadAllText(path), _json) ?? new ImportOptions();
        return new ImportOptions
        {
            Providers = new Dictionary<string, string>(read.Providers, StringComparer.OrdinalIgnoreCase),
            Credentials = new Dictionary<string, string>(read.Credentials, StringComparer.OrdinalIgnoreCase),
        };
    }
}
