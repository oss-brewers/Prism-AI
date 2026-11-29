using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Plugins.Chunking;

/// <summary>
/// The settings of the token chunker (FR-CHUNK-001 to 004): the target size of a chunk in tokens, the share of it that
/// repeats the end of the chunk before, the delimiters text is split at, and the tokens of text around a table or a
/// figure that are added to what is searched for it.
/// </summary>
/// <param name="ChunkSize">The target size of a chunk in tokens, from 64 to 8,192.</param>
/// <param name="OverlapPercent">The share of the target size that starts a chunk with the end of the one before, from 0 to 50.</param>
/// <param name="Delimiters">The delimiters, in order, written as <see cref="DelimiterSplitter.Parse"/> reads them.</param>
/// <param name="TableContextWindow">The tokens of text before and after a table added to what is searched for it, from 0 to 2,048.</param>
/// <param name="ImageContextWindow">The tokens of text before and after a figure added to what is searched for it, from 0 to 2,048.</param>
public sealed record TokenChunkerOptions(int ChunkSize, int OverlapPercent, string Delimiters, int TableContextWindow, int ImageContextWindow)
{
    /// <summary>The smallest target size.</summary>
    public const int MinimumChunkSize = 64;

    /// <summary>The largest target size.</summary>
    public const int MaximumChunkSize = 8_192;

    /// <summary>The largest overlap, in per cent.</summary>
    public const int MaximumOverlapPercent = 50;

    /// <summary>The largest context window.</summary>
    public const int MaximumContextWindow = 2_048;

    /// <summary>
    /// The delimiters when none are set: a line break and the punctuation that ends a sentence in Latin and CJK
    /// scripts. A full stop is not among them, as it also stands in numbers and abbreviations; a dataset can add it.
    /// </summary>
    public const string DefaultDelimiters = "\n!?;。！？；";

    /// <summary>The options when nothing is set.</summary>
    public static TokenChunkerOptions Default { get; } = new(512, 0, DefaultDelimiters, 0, 0);

    /// <summary>The schema of the settings.</summary>
    public static JsonSchemaDocument Schema { get; } = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "chunkSize":{"type":"integer","minimum":64,"maximum":8192,"default":512},
          "overlapPercent":{"type":"integer","minimum":0,"maximum":50,"default":0},
          "delimiters":{"type":"string","default":"\n!?;。！？；","description":"Single characters, or a longer string between back-quotes such as `##`"},
          "tableContextWindow":{"type":"integer","minimum":0,"maximum":2048,"default":0},
          "imageContextWindow":{"type":"integer","minimum":0,"maximum":2048,"default":0},
          "childDelimiters":{"type":"string","description":"Splits each chunk into child chunks for search, the chunk itself shown"}
        },"additionalProperties":false}
        """);

    /// <summary>The tokens of the end of a chunk that start the next one, at most.</summary>
    public int OverlapTokens => ChunkSize * OverlapPercent / 100;

    /// <summary>What is wrong with the options, or nothing.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (ChunkSize is < MinimumChunkSize or > MaximumChunkSize)
        {
            errors.Add($"The chunk size is {ChunkSize}; it must be from {MinimumChunkSize} to {MaximumChunkSize} tokens.");
        }

        if (OverlapPercent is < 0 or > MaximumOverlapPercent)
        {
            errors.Add($"The overlap is {OverlapPercent} %; it must be from 0 to {MaximumOverlapPercent} %.");
        }

        foreach (var (name, window) in new[] { ("table", TableContextWindow), ("image", ImageContextWindow) })
        {
            if (window is < 0 or > MaximumContextWindow)
            {
                errors.Add($"The {name} context window is {window}; it must be from 0 to {MaximumContextWindow} tokens.");
            }
        }

        if (!DelimiterSplitter.TryParse(Delimiters, out _, out var error))
        {
            errors.Add(error);
        }

        return errors;
    }

    /// <summary>Reads the settings and checks them.</summary>
    /// <exception cref="PermanentPortException">A setting has the wrong type or is out of its range.</exception>
    public static TokenChunkerOptions From(JsonElement? settings)
    {
        if (settings is not { ValueKind: JsonValueKind.Object } given)
        {
            return Default;
        }

        var options = new TokenChunkerOptions(
            Integer(given, "chunkSize", Default.ChunkSize),
            Integer(given, "overlapPercent", Default.OverlapPercent),
            given.TryGetProperty("delimiters", out var delimiters) ? delimiters.ValueKind == JsonValueKind.String ? delimiters.GetString()! : throw Wrong("delimiters", "a string") : Default.Delimiters,
            Integer(given, "tableContextWindow", Default.TableContextWindow),
            Integer(given, "imageContextWindow", Default.ImageContextWindow));
        var errors = options.Validate();
        return errors.Count == 0 ? options : throw new PermanentPortException("The chunking settings are not valid: " + string.Join(" ", errors));
    }

    private static int Integer(JsonElement settings, string name, int fallback) =>
        !settings.TryGetProperty(name, out var value) ? fallback
        : value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number
        : throw Wrong(name, "a whole number");

    private static PermanentPortException Wrong(string name, string kind) => new($"The chunking setting '{name}' must be {kind}.");
}
