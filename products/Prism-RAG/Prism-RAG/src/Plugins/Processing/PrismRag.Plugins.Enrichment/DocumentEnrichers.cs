using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.SharedKernel;

namespace PrismRag.Plugins.Enrichment;

/// <summary>
/// The contextual summary of each chunk (FR-ENR-004; design document 05, section 9): the document's summary made once, from
/// its outline and its opening chunks, then one call per chunk with that summary as the shared context, up to
/// <c>concurrency</c> at a time, the result in the field <c>summary</c>. Empty chunks are passed over; both kinds of call are
/// cached by what they are sent.
/// </summary>
public sealed class SummaryEnricher : IChunkEnricher
{
    /// <summary>The most characters of the document's opening its summary is made from.</summary>
    public const int OpeningCharacters = 6000;

    /// <summary>The code of the warning for a document the model gave no summary of.</summary>
    public const string NoSummaryWarning = "enrich.no-document-summary";

    /// <inheritdoc />
    public EnricherDescriptor Descriptor { get; } = new()
    {
        Id = "summary",
        Skills = new Dictionary<string, string>(StringComparer.Ordinal) { ["prompt"] = "builtin/summary", ["documentPrompt"] = "builtin/document-summary" },
        DisplayName = "Contextual summary",
        ProducesFields = ["summary"],
        RequiredCapabilities = Abstractions.Models.ModelCapabilities.Chat,
        WholeDocument = true,
        OptionsSchema = JsonSchemaDocument.Parse(string.Create(CultureInfo.InvariantCulture, $$$"""
            {"type":"object","properties":{
              "prompt":{"type":"string","maxLength":{{{EnrichmentPrompts.MaximumLength}}},"description":"The prompt of each chunk, with {{ summary }} and {{ chunk }}"},
              "documentPrompt":{"type":"string","maxLength":{{{EnrichmentPrompts.MaximumLength}}},"description":"The prompt of the document's summary, with {{ outline }} and {{ text }}"},
              "concurrency":{"type":"integer","minimum":1,"maximum":8,"default":4}
            }}
            """)),
    };

    /// <inheritdoc />
    public async Task EnrichAsync(EnrichmentContext context, IReadOnlyList<Chunk> batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(batch);
        var chunks = batch.Where(chunk => EnrichmentPrompts.TextOf(chunk).Length > 0).ToList();
        if (chunks.Count == 0)
        {
            return;
        }

        var chat = context.ChatModel ?? throw new InvalidOperationException("The summary enricher was given no chat model.");
        var summary = await DocumentSummaryAsync(context, chat, chunks, cancellationToken).ConfigureAwait(false);
        if (summary.Length == 0)
        {
            context.Warn(new StageWarning(NoSummaryWarning, "The model gave no summary of the document, so its chunks have none."));
            return;
        }

        var template = EnrichmentPrompts.Of(context, "prompt", EnrichmentPrompts.ChunkSummary);
        var concurrency = EnrichmentPrompts.Number(context.Settings, "concurrency", 4, 1, 8);
        await Parallel.ForEachAsync(chunks, new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = cancellationToken }, async (chunk, token) =>
        {
            var text = EnrichmentPrompts.TextOf(chunk);
            var key = ContentHash.OfString($"summary|{template}|{summary}|{text}");
            var value = await context.GetCachedAsync(key, token).ConfigureAwait(false);
            if (value is null)
            {
                value = await StructuredCall.AskTextAsync(chat, EnrichmentPrompts.Render(template, new Dictionary<string, string>(StringComparer.Ordinal) { ["summary"] = summary, ["chunk"] = text }), token).ConfigureAwait(false);
                await context.SetCachedAsync(key, value, token).ConfigureAwait(false);
            }

            if (value.Length > 0)
            {
                chunk.Fields["summary"] = value;
            }
        }).ConfigureAwait(false);
    }

    /// <summary>The document's outline: the distinct heading paths of its chunks, one a line.</summary>
    public static string Outline(IReadOnlyList<Chunk> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        return string.Join('\n', chunks.Where(chunk => chunk.HeadingPath.Count > 0).Select(chunk => string.Join(" > ", chunk.HeadingPath)).Distinct(StringComparer.Ordinal).Take(100));
    }

    /// <summary>The opening of the document: the text of its first chunks, up to <see cref="OpeningCharacters"/>.</summary>
    public static string Opening(IReadOnlyList<Chunk> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        var parts = new List<string>();
        var length = 0;
        foreach (var text in chunks.Where(chunk => chunk.Kind != ChunkKind.Child).Select(EnrichmentPrompts.TextOf))
        {
            if (length > 0 && length + text.Length > OpeningCharacters)
            {
                break;
            }

            parts.Add(text.Length > OpeningCharacters ? text[..OpeningCharacters] : text);
            length += text.Length;
        }

        return string.Join("\n\n", parts);
    }

    private static async Task<string> DocumentSummaryAsync(EnrichmentContext context, Microsoft.Extensions.AI.IChatClient chat, IReadOnlyList<Chunk> chunks, CancellationToken cancellationToken)
    {
        var template = EnrichmentPrompts.Of(context, "documentPrompt", EnrichmentPrompts.DocumentSummary);
        var prompt = EnrichmentPrompts.Render(template, new Dictionary<string, string>(StringComparer.Ordinal) { ["outline"] = Outline(chunks), ["text"] = Opening(chunks) });
        var key = ContentHash.OfString($"summary-document|{prompt}");
        if (await context.GetCachedAsync(key, cancellationToken).ConfigureAwait(false) is { } cached)
        {
            return cached;
        }

        var summary = await StructuredCall.AskTextAsync(chat, prompt, cancellationToken).ConfigureAwait(false);
        if (summary.Length > 0)
        {
            await context.SetCachedAsync(key, summary, cancellationToken).ConfigureAwait(false);
        }

        return summary;
    }
}

/// <summary>A generated metadata field of a dataset (FR-DS-012): its name, what it means, its type and the values it may take.</summary>
/// <param name="Name">The field's name, as filters use it.</param>
/// <param name="Description">What it means, for the model.</param>
/// <param name="Type"><c>text</c>, <c>number</c>, <c>date</c>, <c>boolean</c> or <c>list</c>.</param>
/// <param name="Values">The values it may take; any when none.</param>
public sealed record MetadataField(string Name, string Description, string Type, IReadOnlyList<string> Values);

/// <summary>
/// The document's metadata (FR-ENR-005, FR-DS-012; design document 05, section 9): one structured-output call per document
/// over up to <c>samples</c> chunks spread through it, with a JSON Schema built from the dataset's fields, each value read
/// as its field's type and kept only when it is one of the field's values; the built-in fields <c>file_name</c> and
/// <c>update_time</c> are filled without a model. The values go to every chunk's <c>metadata</c>, beside any it has.
/// </summary>
public sealed class MetadataEnricher : IChunkEnricher
{
    /// <summary>The types a field may have.</summary>
    public static IReadOnlyList<string> Types { get; } = ["text", "number", "date", "boolean", "list"];

    /// <summary>The built-in fields, which need no model.</summary>
    public static IReadOnlyList<string> BuiltIn { get; } = ["file_name", "update_time"];

    /// <summary>The code of the warning for a value the field does not allow, which is left out.</summary>
    public const string RejectedWarning = "enrich.metadata-value-rejected";

    /// <inheritdoc />
    public EnricherDescriptor Descriptor { get; } = new()
    {
        Id = "metadata",
        Skills = new Dictionary<string, string>(StringComparer.Ordinal) { ["prompt"] = "builtin/metadata-fields" },
        DisplayName = "Metadata",
        ProducesFields = ["metadata"],
        RequiredCapabilities = Abstractions.Models.ModelCapabilities.Chat,
        WholeDocument = true,
        OptionsSchema = JsonSchemaDocument.Parse(string.Create(CultureInfo.InvariantCulture, $$$"""
            {"type":"object","properties":{
              "fields":{"type":"array","items":{"type":"object","properties":{
                "name":{"type":"string"},"description":{"type":"string"},"type":{"type":"string","enum":["text","number","date","boolean","list"]},
                "values":{"type":"array","items":{"type":"string"}}
              },"required":["name","type"]}},
              "builtIn":{"type":"array","items":{"type":"string","enum":["file_name","update_time"]}},
              "samples":{"type":"integer","minimum":1,"maximum":32,"default":8},
              "prompt":{"type":"string","maxLength":{{{EnrichmentPrompts.MaximumLength}}},"description":"The prompt, with {{ schema }} and {{ chunks }}"}
            }}
            """)),
    };

    /// <inheritdoc />
    public async Task EnrichAsync(EnrichmentContext context, IReadOnlyList<Chunk> batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(batch);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var name in Strings(context.Settings, "builtIn").Where(BuiltIn.Contains))
        {
            values[name] = name == "file_name" ? context.DocumentName : context.DocumentUpdatedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        }

        var fields = Fields(context.Settings);
        var chunks = batch.Where(chunk => chunk.Kind != ChunkKind.Child && EnrichmentPrompts.TextOf(chunk).Length > 0).ToList();
        if (fields.Count > 0 && chunks.Count > 0)
        {
            var chat = context.ChatModel ?? throw new InvalidOperationException("The metadata enricher was given no chat model.");
            var samples = Sample(chunks, EnrichmentPrompts.Number(context.Settings, "samples", 8, 1, 32));
            var prompt = EnrichmentPrompts.Render(EnrichmentPrompts.Of(context, "prompt", EnrichmentPrompts.Metadata), new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["schema"] = Schema(fields).ToJsonString(),
                ["chunks"] = EnrichmentPrompts.Passages([.. samples.Select(EnrichmentPrompts.TextOf)]),
            });
            var key = ContentHash.OfString($"metadata|{prompt}");
            var answer = await context.GetCachedAsync(key, cancellationToken).ConfigureAwait(false) is { } cached ? StructuredCall.Parse(cached) : null;
            if (answer is null)
            {
                answer = await StructuredCall.AskAsync(chat, prompt, cancellationToken).ConfigureAwait(false);
                if (answer is { } given)
                {
                    await context.SetCachedAsync(key, given.GetRawText(), cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    context.Warn(new StageWarning(StructuredCall.MalformedWarning, "The document's metadata was left out: the model did not answer with JSON."));
                }
            }

            if (answer is { } found)
            {
                foreach (var field in fields)
                {
                    if (!found.TryGetProperty(field.Name, out var value) || value.ValueKind == JsonValueKind.Null)
                    {
                        continue;
                    }

                    if (Coerce(value, field) is { } coerced)
                    {
                        values[field.Name] = coerced;
                    }
                    else
                    {
                        context.Warn(new StageWarning(RejectedWarning, $"The model's value of {field.Name} is not a {field.Type}{(field.Values.Count > 0 ? " of the values it allows" : string.Empty)}, so the field was left out."));
                    }
                }
            }
        }

        if (values.Count == 0)
        {
            return;
        }

        foreach (var chunk in batch)
        {
            var merged = Existing(chunk.Fields.GetValueOrDefault("metadata"));
            foreach (var (name, value) in values)
            {
                merged[name] = value;
            }

            chunk.Fields["metadata"] = merged;
        }
    }

    /// <summary>The fields of the settings.</summary>
    public static IReadOnlyList<MetadataField> Fields(JsonElement? settings)
    {
        var fields = new List<MetadataField>();
        if (settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty("fields", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object))
            {
                var name = Text(item, "name");
                var type = Text(item, "type") ?? "text";
                if (name is { Length: > 0 } && Types.Contains(type))
                {
                    fields.Add(new MetadataField(name, Text(item, "description") ?? string.Empty, type, Strings(item, "values")));
                }
            }
        }

        return fields;
    }

    /// <summary>The JSON Schema of the fields: each with its type, its description and, when it has them, its values.</summary>
    public static JsonObject Schema(IReadOnlyList<MetadataField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var properties = new JsonObject();
        foreach (var field in fields)
        {
            JsonArray? values = field.Values.Count > 0 ? new JsonArray([.. field.Values.Select(value => (JsonNode?)JsonValue.Create(value))]) : null;
            JsonObject property = field.Type switch
            {
                "number" => new JsonObject { ["type"] = "number" },
                "date" => new JsonObject { ["type"] = "string", ["format"] = "date" },
                "boolean" => new JsonObject { ["type"] = "boolean" },
                "list" => new JsonObject { ["type"] = "array", ["items"] = values is null ? new JsonObject { ["type"] = "string" } : new JsonObject { ["type"] = "string", ["enum"] = values } },
                _ => values is null ? new JsonObject { ["type"] = "string" } : new JsonObject { ["type"] = "string", ["enum"] = values },
            };
            if (field.Description.Length > 0)
            {
                property["description"] = field.Description;
            }

            properties[field.Name] = property;
        }

        return new JsonObject { ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false };
    }

    /// <summary>
    /// The value as its field's type: a <see cref="double"/>, a date as <c>yyyy-MM-dd</c>, a <see cref="bool"/>, a list of
    /// texts, or a text; null when it is not one, or not one of the field's values. A list keeps those of its items that are.
    /// </summary>
    public static object? Coerce(JsonElement value, MetadataField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        switch (field.Type)
        {
            case "number":
                return value.ValueKind == JsonValueKind.Number ? value.GetDouble()
                    : value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;
            case "date":
                return value.ValueKind == JsonValueKind.String && DateTime.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date)
                    ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : null;
            case "boolean":
                return value.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.String => value.GetString()?.Trim().ToUpperInvariant() switch { "TRUE" or "YES" => true, "FALSE" or "NO" => false, _ => null },
                    _ => null,
                };
            case "list":
                IEnumerable<string> items = value.ValueKind switch
                {
                    JsonValueKind.Array => value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!),
                    JsonValueKind.String => [value.GetString()!],
                    _ => [],
                };
                List<string> kept = [.. items.Select(item => Allowed(item, field)).OfType<string>().Distinct(StringComparer.Ordinal)];
                return kept.Count > 0 ? kept : null;
            default:
                return value.ValueKind switch
                {
                    JsonValueKind.String => Allowed(value.GetString()!, field),
                    JsonValueKind.Number => Allowed(value.GetRawText(), field),
                    _ => null,
                };
        }
    }

    /// <summary>Up to <paramref name="count"/> chunks spread evenly through the document, its first and last among them.</summary>
    public static IReadOnlyList<Chunk> Sample(IReadOnlyList<Chunk> chunks, int count)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        if (chunks.Count <= count)
        {
            return chunks;
        }

        return [.. Enumerable.Range(0, count).Select(index => chunks[count == 1 ? 0 : (int)Math.Round(index * (chunks.Count - 1) / (double)(count - 1), MidpointRounding.AwayFromZero)]).Distinct()];
    }

    // A text the field allows, in the field's own spelling; any text when it lists no values.
    private static string? Allowed(string value, MetadataField field)
    {
        var text = value.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        return field.Values.Count == 0 ? text : field.Values.FirstOrDefault(allowed => string.Equals(allowed, text, StringComparison.OrdinalIgnoreCase));
    }

    private static Dictionary<string, object?> Existing(object? value) => value switch
    {
        IReadOnlyDictionary<string, object?> map => new Dictionary<string, object?>(map, StringComparer.Ordinal),
        JsonElement { ValueKind: JsonValueKind.Object } element => element.EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value.Clone(), StringComparer.Ordinal),
        _ => new Dictionary<string, object?>(StringComparer.Ordinal),
    };

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static List<string> Strings(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)]
            : [];
}
