using System.Collections.Frozen;

namespace PrismRag.Abstractions.Models;

/// <summary>What a model, or a provider, can do.</summary>
[Flags]
public enum ModelCapabilities
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>Chat completion.</summary>
    Chat = 1 << 0,

    /// <summary>The answer can be streamed.</summary>
    Streaming = 1 << 1,

    /// <summary>The model can call tools.</summary>
    Tools = 1 << 2,

    /// <summary>The model can be held to a JSON schema.</summary>
    StructuredOutput = 1 << 3,

    /// <summary>The model accepts images.</summary>
    Vision = 1 << 4,

    /// <summary>The model reasons before it answers, and reports that separately.</summary>
    Reasoning = 1 << 5,

    /// <summary>Text embedding.</summary>
    Embedding = 1 << 6,

    /// <summary>Reranking of documents against a query.</summary>
    Rerank = 1 << 7,

    /// <summary>Speech to text.</summary>
    SpeechToText = 1 << 8,

    /// <summary>Text to speech.</summary>
    TextToSpeech = 1 << 9,

    /// <summary>Recognition of text in page images and documents.</summary>
    DocumentOcr = 1 << 10,
}

/// <summary>Reads and writes <see cref="ModelCapabilities"/> as the names used in configuration and in the API.</summary>
public static class ModelCapabilitiesExtensions
{
    private static readonly (ModelCapabilities Flag, string Name)[] _names =
    [
        (ModelCapabilities.Chat, "chat"),
        (ModelCapabilities.Streaming, "streaming"),
        (ModelCapabilities.Tools, "tools"),
        (ModelCapabilities.StructuredOutput, "structured-output"),
        (ModelCapabilities.Vision, "vision"),
        (ModelCapabilities.Reasoning, "reasoning"),
        (ModelCapabilities.Embedding, "embedding"),
        (ModelCapabilities.Rerank, "rerank"),
        (ModelCapabilities.SpeechToText, "speech-to-text"),
        (ModelCapabilities.TextToSpeech, "text-to-speech"),
        (ModelCapabilities.DocumentOcr, "document-ocr"),
    ];

    private static readonly FrozenDictionary<string, ModelCapabilities> _byName =
        _names.ToFrozenDictionary(entry => Normalise(entry.Name), entry => entry.Flag, StringComparer.Ordinal);

    private static readonly char[] _separators = [',', '|', ';', ' '];

    /// <summary>True when every one of the required capabilities is present.</summary>
    public static bool Supports(this ModelCapabilities capabilities, ModelCapabilities required) => (capabilities & required) == required;

    /// <summary>The names of the capabilities that are set, in a fixed order, for example <c>chat</c> and <c>structured-output</c>.</summary>
    public static IReadOnlyList<string> ToNames(this ModelCapabilities capabilities) =>
        [.. _names.Where(entry => capabilities.HasFlag(entry.Flag)).Select(entry => entry.Name)];

    /// <summary>
    /// Reads capabilities from names separated by commas, bars, semicolons or spaces. Case, hyphens and
    /// underscores are ignored, so <c>structured-output</c>, <c>StructuredOutput</c> and
    /// <c>structured_output</c> are the same. An empty text, or <c>none</c>, is no capability.
    /// </summary>
    public static bool TryParse(string? text, out ModelCapabilities capabilities)
    {
        capabilities = ModelCapabilities.None;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        foreach (var name in text.Split(_separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var normalised = Normalise(name);
            if (normalised == "none")
            {
                continue;
            }

            if (!_byName.TryGetValue(normalised, out var flag))
            {
                capabilities = ModelCapabilities.None;
                return false;
            }

            capabilities |= flag;
        }

        return true;
    }

    /// <summary>Reads capabilities from names, and fails when one is not known.</summary>
    /// <exception cref="FormatException">A name is not a capability.</exception>
    public static ModelCapabilities Parse(string? text) =>
        TryParse(text, out var capabilities)
            ? capabilities
            : throw new FormatException($"'{text}' holds a name that is not a model capability. The capabilities are: {string.Join(", ", _names.Select(entry => entry.Name))}.");

    private static string Normalise(string name) =>
        name.Replace("-", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal).ToUpperInvariant() switch
        {
            "NONE" => "none",
            var upper => upper,
        };
}
