using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Knowledge.Contracts;

namespace PrismRag.Ingestion.Domain;

/// <summary>What a document sets for itself over its dataset's parsing settings; null where it sets nothing.</summary>
/// <param name="Template">The chunking template.</param>
/// <param name="Parser">The parser settings.</param>
/// <param name="Chunker">The chunker settings.</param>
/// <param name="Indexer">The indexer settings.</param>
internal sealed record DocumentOverrides(string? Template = null, ParserSettings? Parser = null, ChunkerSettings? Chunker = null, IndexerSettings? Indexer = null)
{
    public static DocumentOverrides None { get; } = new();
}

/// <summary>
/// The configuration a document is ingested with (design document 05, section 2.3): its dataset's parsing mode, with what
/// the document sets for itself taking precedence, and a hash of it that is the same however the settings are ordered and
/// changes with any value, by which the result of a stage is found again (FR-ING-012).
/// </summary>
internal sealed record EffectiveConfiguration(ParsingMode Mode)
{
    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web);

    /// <summary>The hash: SHA-256 of the canonical JSON of the mode, in lower-case hexadecimal.</summary>
    /// <summary>The extraction templates the document's ingestion template names, pinned (C4.7).</summary>
    public IReadOnlyList<string> Extractions { get; init; } = [];

    /// <summary>
    /// The hash of the configuration: of the mode, as it always was, and of the extractions when there are any, so that a
    /// configuration without them keeps its hash.
    /// </summary>
    public string ConfigHash => Extractions.Count == 0 ? Hash(Mode) : HashJson(WithExtractions(Mode, Extractions));

    /// <summary>The configuration a document ingests with.</summary>
    public static EffectiveConfiguration Of(IngestibleDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return From(document.ParsingMode) with { Extractions = document.Extractions };
    }

    private static JsonNode WithExtractions(ParsingMode mode, IReadOnlyList<string> extractions)
    {
        var node = JsonSerializer.SerializeToNode(mode, _options)!;
        node["extract"] = new JsonArray([.. extractions.Select(reference => (JsonNode?)JsonValue.Create(reference))]);
        return node;
    }

    /// <summary>The dataset's mode with the document's overrides applied.</summary>
    public static EffectiveConfiguration From(ParsingMode dataset, DocumentOverrides? document = null)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        var overrides = document ?? DocumentOverrides.None;
        return new EffectiveConfiguration(dataset with
        {
            Template = overrides.Template ?? dataset.Template,
            Parser = overrides.Parser ?? dataset.Parser,
            Chunker = overrides.Chunker ?? dataset.Chunker,
            Indexer = overrides.Indexer ?? dataset.Indexer,
        });
    }

    /// <summary>The hash of a mode.</summary>
    public static string Hash(ParsingMode mode)
    {
        ArgumentNullException.ThrowIfNull(mode);
        return HashJson(JsonSerializer.SerializeToNode(mode, _options));
    }

    /// <summary>The hash of a JSON value, the same whatever the order of its properties.</summary>
    public static string HashJson(JsonNode? node) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(node))));

    private static string Canonical(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject value => "{" + string.Join(",", value.OrderBy(property => property.Key, StringComparer.Ordinal).Select(property => JsonSerializer.Serialize(property.Key) + ":" + Canonical(property.Value))) + "}",
        JsonArray value => "[" + string.Join(",", value.Select(Canonical)) + "]",
        _ => node.ToJsonString(),
    };
}
