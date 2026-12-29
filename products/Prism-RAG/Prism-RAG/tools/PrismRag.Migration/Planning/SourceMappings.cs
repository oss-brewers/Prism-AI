using System.Text;

namespace PrismRag.Migration.Planning;

/// <summary>
/// The value tables of MAPPING.md, section 4: languages, providers, roles and model types, from the source's names to
/// Prism-RAG's. A value missing from a table is reported as unmapped by the planner.
/// </summary>
internal static class SourceMappings
{
    /// <summary>The source's language names, to language tags.</summary>
    public static IReadOnlyDictionary<string, string> Languages { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["English"] = "en",
        ["Chinese"] = "zh",
        ["Traditional Chinese"] = "zh-Hant",
        ["Japanese"] = "ja",
        ["Korean"] = "ko",
        ["German"] = "de",
        ["French"] = "fr",
        ["Spanish"] = "es",
        ["Italian"] = "it",
        ["Portuguese"] = "pt",
        ["Portuguese BR"] = "pt-BR",
        ["Russian"] = "ru",
        ["Arabic"] = "ar",
        ["Vietnamese"] = "vi",
        ["Indonesian"] = "id",
        ["Turkish"] = "tr",
        ["Dutch"] = "nl",
        ["Polish"] = "pl",
        ["Ukrainian"] = "uk",
    };

    /// <summary>The source's provider ("factory") names, to Prism-RAG's provider ids; an operator adds to it with the import options.</summary>
    public static IReadOnlyDictionary<string, string> Providers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["OpenAI"] = "openai",
        ["Azure-OpenAI"] = "azure-openai",
        ["Anthropic"] = "anthropic",
        ["Gemini"] = "google",
        ["Google Cloud"] = "google",
        ["Bedrock"] = "bedrock",
        ["Ollama"] = "ollama",
        ["OpenAI-API-Compatible"] = "openai-compatible",
        ["VLLM"] = "openai-compatible",
        ["LocalAI"] = "openai-compatible",
        ["LM-Studio"] = "openai-compatible",
        ["Xinference"] = "openai-compatible",
        ["GPUStack"] = "openai-compatible",
        ["DeepSeek"] = "openai-compatible",
        ["Mistral"] = "openai-compatible",
        ["Groq"] = "openai-compatible",
        ["OpenRouter"] = "openai-compatible",
        ["TogetherAI"] = "openai-compatible",
    };

    /// <summary>The source's member roles, to the workspace role an invitation grants.</summary>
    public static IReadOnlyDictionary<string, string> Roles { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["owner"] = "admin",
        ["admin"] = "admin",
        ["normal"] = "editor",
        ["invite"] = "editor",
    };

    /// <summary>The source's model types, to the capabilities of a Prism-RAG model.</summary>
    public static IReadOnlyDictionary<string, string[]> ModelTypes { get; } = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["chat"] = ["chat"],
        ["embedding"] = ["embedding"],
        ["rerank"] = ["rerank"],
        ["image2text"] = ["chat", "vision"],
        ["speech2text"] = ["speech-to-text"],
        ["tts"] = ["text-to-speech"],
    };

    /// <summary>The language tag for a source language name, or null when the table has none.</summary>
    public static string? Language(string? name) => name is { Length: > 0 } && Languages.TryGetValue(name.Trim(), out var tag) ? tag : null;

    /// <summary>Splits a source model reference, <c>model@factory</c>, into its parts; the factory is null when it has none.</summary>
    public static (string Model, string? Factory) ModelReference(string reference)
    {
        var at = reference.LastIndexOf('@', StringComparison.Ordinal);
        return at > 0 && at < reference.Length - 1 ? (reference[..at], reference[(at + 1)..]) : (reference, null);
    }

    /// <summary>A name made of lower-case letters, digits and hyphens, for a provider instance.</summary>
    public static string Slug(string value)
    {
        var slug = new StringBuilder(value.Length);
        foreach (var character in value.Trim())
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                slug.Append(char.ToLowerInvariant(character));
            }
            else if (slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }
        }

        var text = slug.ToString().Trim('-');
        return text.Length > 0 ? text : "imported";
    }
}
