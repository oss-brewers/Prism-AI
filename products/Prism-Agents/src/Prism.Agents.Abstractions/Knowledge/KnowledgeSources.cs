using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Knowledge;

/// <summary>How a context provider hands the sources of what it supplies to the journal (design 07, sections 4 and 6.6; CTX-7, SEC-3): it
/// attaches them to the message it supplies, and the runtime records them with the context item, beside the content and its hash. The form the
/// journal keeps them in is a JSON array of <see cref="SourceReference"/>.</summary>
public static class KnowledgeSources
{
    /// <summary>The key of a message's additional properties under which its sources travel.</summary>
    public const string PropertyKey = "prism.sources";

    /// <summary>Attaches sources to a message a provider supplies.</summary>
    /// <param name="message">The message.</param>
    /// <param name="sources">The sources of the passages it holds, with their numbers.</param>
    /// <returns>The message.</returns>
    public static ChatMessage Attach(ChatMessage message, IReadOnlyList<SourceReference> sources)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(sources);
        (message.AdditionalProperties ??= [])[PropertyKey] = sources.ToArray();
        return message;
    }

    /// <summary>The sources attached to a message; none when it carries none.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The sources.</returns>
    public static IReadOnlyList<SourceReference> Of(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return message.AdditionalProperties?.TryGetValue(PropertyKey, out var value) == true && value is IEnumerable<SourceReference> sources ? [.. sources] : [];
    }

    /// <summary>Sources in the form the journal keeps them.</summary>
    /// <param name="sources">The sources.</param>
    /// <returns>A JSON array.</returns>
    public static JsonElement ToJson(IEnumerable<SourceReference> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            foreach (var s in sources)
            {
                w.WriteStartObject();
                w.WriteNumber("number", s.Number);
                w.WriteString("dataset", s.Dataset);
                w.WriteString("document", s.Document);
                if (s.DocumentName is not null)
                {
                    w.WriteString("document_name", s.DocumentName);
                }

                w.WriteString("chunk", s.Chunk);
                w.WriteStartArray("pages");
                foreach (var page in s.Pages)
                {
                    w.WriteNumberValue(page);
                }

                w.WriteEndArray();
                if (s.Positions is { } positions)
                {
                    w.WritePropertyName("positions");
                    positions.WriteTo(w);
                }

                w.WriteNumber("score", s.Score);
                if (s.Url is not null)
                {
                    w.WriteString("url", s.Url.ToString());
                }

                w.WriteNumber("step", s.Step);
                if (s.Origin is not null)
                {
                    w.WriteString("origin", s.Origin);
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
        }

        return JsonElement.Parse(buffer.WrittenSpan);
    }

    /// <summary>Sources as the journal kept them; an entry that is not a source is skipped.</summary>
    /// <param name="json">A JSON array, as <see cref="ToJson"/> writes it.</param>
    /// <returns>The sources.</returns>
    public static IReadOnlyList<SourceReference> FromJson(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var sources = new List<SourceReference>();
        foreach (var e in json.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("number", out var number) || number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out var n)
                || Text(e, "dataset") is not { } dataset || Text(e, "document") is not { } document || Text(e, "chunk") is not { } chunk)
            {
                continue;
            }

            var pages = e.TryGetProperty("pages", out var p) && p.ValueKind == JsonValueKind.Array
                ? p.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).ToList()
                : [];
            sources.Add(new SourceReference(n, dataset, document, Text(e, "document_name"), chunk, pages,
                e.TryGetProperty("positions", out var positions) && positions.ValueKind != JsonValueKind.Null ? positions.Clone() : null,
                e.TryGetProperty("score", out var score) && score.ValueKind == JsonValueKind.Number ? score.GetDouble() : 0,
                Text(e, "url") is { } url && Uri.TryCreate(url, UriKind.Absolute, out var address) ? address : null)
            {
                Step = e.TryGetProperty("step", out var step) && step.ValueKind == JsonValueKind.Number ? step.GetInt32() : 0,
                Origin = Text(e, "origin"),
            });
        }

        return sources;
    }

    /// <summary>The marker the model writes to cite a passage: <c>[n]</c>.</summary>
    /// <param name="number">The passage's number.</param>
    /// <returns>The marker.</returns>
    public static string Marker(int number) => string.Create(CultureInfo.InvariantCulture, $"[{number}]");

    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
