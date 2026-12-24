using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Chunking;

/// <summary>What the template chunkers share: settings merged over a template's own, and chunks numbered again in one sequence.</summary>
public static class TemplateSettings
{
    /// <summary>
    /// The settings with the template's values for those they leave out: what a dataset or a pipeline sets always wins.
    /// </summary>
    public static JsonElement Merge(JsonElement? given, IReadOnlyDictionary<string, object?> defaults)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (name, value) in defaults)
        {
            values[name] = JsonSerializer.SerializeToElement(value);
        }

        if (given is { ValueKind: JsonValueKind.Object } settings)
        {
            foreach (var property in settings.EnumerateObject())
            {
                values[property.Name] = property.Value.Clone();
            }
        }

        return JsonSerializer.SerializeToElement(values);
    }

    /// <summary>The settings with the given values in place of theirs.</summary>
    public static JsonElement Override(JsonElement? given, IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var merged = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (given is { ValueKind: JsonValueKind.Object } settings)
        {
            foreach (var property in settings.EnumerateObject())
            {
                merged[property.Name] = property.Value.Clone();
            }
        }

        foreach (var (name, value) in values)
        {
            merged[name] = JsonSerializer.SerializeToElement(value);
        }

        return JsonSerializer.SerializeToElement(merged);
    }

    /// <summary>A string setting, or the fallback when it is not set.</summary>
    public static string? Text(JsonElement? settings, string name, string? fallback = null) =>
        settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : fallback;
}

/// <summary>
/// Chunks made in parts, each part numbered from zero, given one sequence of ordinals and their ids again; a child keeps
/// its parent, under the parent's new id.
/// </summary>
/// <param name="document">The document the chunks are of.</param>
public sealed class ChunkSequence(DocumentId document)
{
    private readonly Dictionary<string, string> _ids = new(StringComparer.Ordinal);
    private readonly List<Chunk> _chunks = [];

    /// <summary>The chunks so far, in order.</summary>
    public IReadOnlyList<Chunk> Chunks => _chunks;

    /// <summary>The ordinal of the next chunk.</summary>
    public int Next => _chunks.Count;

    /// <summary>Adds a chunk with the next ordinal; with a heading prefix, the headings put before its own.</summary>
    public Chunk Add(Chunk chunk, IReadOnlyList<string>? headingPrefix = null)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        var ordinal = _chunks.Count;
        var id = Chunk.ComputeId(document, chunk.Kind, ordinal, chunk.Text);
        var parent = chunk.ParentId is { } given && _ids.TryGetValue(given, out var mapped) ? mapped : chunk.ParentId;
        _ids[chunk.Id] = id;
        var added = chunk with
        {
            Id = id,
            Ordinal = ordinal,
            ParentId = parent,
            HeadingPath = headingPrefix is { Count: > 0 } prefix ? [.. prefix, .. chunk.HeadingPath] : chunk.HeadingPath,
            Fields = new Dictionary<string, object?>(chunk.Fields, StringComparer.Ordinal),
        };
        _chunks.Add(added);
        return added;
    }
}
