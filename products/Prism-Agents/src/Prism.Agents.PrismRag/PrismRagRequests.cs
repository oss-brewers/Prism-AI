using System.Globalization;
using System.Text.Json;
using Microsoft.Kiota.Abstractions.Serialization;
using PrismRag.Client.Generated.Models;

namespace Prism.Agents.PrismRag;

/// <summary>The requests of Prism-RAG's routes, built from what a definition and a model ask for (design 07, section 6.4): each option of
/// <see cref="PrismRagRetrievalOptions"/> maps to one field of the retrieval route's request, and the metadata conditions to its filter.</summary>
internal static class PrismRagRequests
{
    /// <summary>The operators of a metadata condition that Prism-RAG accepts.</summary>
    public static readonly IReadOnlyList<string> Operators = ["=", "≠", "contains", "not contains", "starts with", "ends with", "in", "not in", ">", "≥", "<", "≤", "is empty", "is not empty"];

    /// <summary>The request of the retrieval route.</summary>
    /// <param name="question">The question.</param>
    /// <param name="datasets">The datasets to search, already confined to the agent's and the tenant's.</param>
    /// <param name="options">The definition's options.</param>
    /// <param name="topN">The model's number of passages, for a tool's call; the definition's when null.</param>
    /// <param name="documents">The documents to search within; every document of the datasets when null.</param>
    /// <returns>The request.</returns>
    public static RetrievalRequest Retrieval(string question, IReadOnlyList<string> datasets, PrismRagRetrievalOptions options, int? topN = null, IReadOnlyList<string>? documents = null)
    {
        var settings = new RetrievalSettings
        {
            TopN = topN ?? options.TopN,
            SimilarityThreshold = options.SimilarityThreshold,
            KeywordWeight = options.KeywordWeight,
            RerankModel = options.RerankModel,
            CrossLanguages = options.CrossLanguages is { Count: > 0 } languages ? [.. languages] : null,
            MetadataFilter = options.MetadataCondition is { } condition ? Filter(condition) : null,
        };
        return new RetrievalRequest
        {
            Question = question,
            Datasets = new UntypedArray([.. datasets.Select(d => (UntypedNode)new UntypedString(d))]),
            Documents = documents is { Count: > 0 } ? new UntypedArray([.. documents.Select(d => (UntypedNode)new UntypedString(d))]) : null,
            Settings = settings,
        };
    }

    /// <summary>The filter of a metadata condition in Prism-RAG's form: the manual mode, its conditions and their logic.</summary>
    /// <param name="condition">An array of conditions, or an object with <c>conditions</c> and <c>logic</c>.</param>
    /// <returns>The filter.</returns>
    public static MetadataFilterSettings Filter(JsonElement condition)
    {
        var (conditions, logic) = Split(condition);
        return new MetadataFilterSettings
        {
            Mode = "manual",
            Logic = logic,
            Conditions = [.. conditions.Select(c => new MetadataCondition
            {
                Key = c.GetProperty("key").GetString(),
                Operator = c.GetProperty("operator").GetString(),
                Value = c.TryGetProperty("value", out var value) ? Node(value) : null,
            })],
        };
    }

    /// <summary>What is wrong with a metadata condition; null when it is one Prism-RAG accepts.</summary>
    /// <param name="condition">The condition.</param>
    /// <returns>The problem, or null.</returns>
    public static string? ConditionProblem(JsonElement condition)
    {
        if (condition.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object))
        {
            return "A metadata condition is an array of conditions or an object with conditions and logic.";
        }

        if (condition.ValueKind == JsonValueKind.Object && (!condition.TryGetProperty("conditions", out var inner) || inner.ValueKind != JsonValueKind.Array))
        {
            return "The object has no array 'conditions'.";
        }

        var (conditions, logic) = Split(condition);
        if (logic is not ("and" or "or"))
        {
            return $"The logic '{logic}' is neither 'and' nor 'or'.";
        }

        foreach (var c in conditions)
        {
            if (c.ValueKind != JsonValueKind.Object || !c.TryGetProperty("key", out var key) || key.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(key.GetString()))
            {
                return "A condition has no key.";
            }

            if (!c.TryGetProperty("operator", out var op) || op.ValueKind != JsonValueKind.String || !Operators.Contains(op.GetString(), StringComparer.Ordinal))
            {
                return $"The condition on '{key.GetString()}' has an operator Prism-RAG does not support; it supports {string.Join(", ", Operators)}.";
            }
        }

        return null;
    }

    /// <summary>Whether a document's metadata meets conditions, as Prism-RAG's <c>search_metadata</c> compares them: used by the REST binding,
    /// whose API has no route for it (an interim measure: STATUS.md, section 2, <c>RAG-META</c>).</summary>
    /// <param name="metadata">The document's metadata, an object; none when the document has none.</param>
    /// <param name="condition">The conditions.</param>
    /// <returns>Whether it matches.</returns>
    public static bool Matches(JsonElement? metadata, JsonElement condition)
    {
        var (conditions, logic) = Split(condition);
        var results = conditions.Select(c => One(metadata, c));
        return logic == "or" ? results.Any(r => r) : results.All(r => r);
    }

    private static bool One(JsonElement? metadata, JsonElement condition)
    {
        var key = condition.GetProperty("key").GetString()!;
        var op = condition.GetProperty("operator").GetString();
        JsonElement? field = metadata is { ValueKind: JsonValueKind.Object } m && m.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;
        var expected = condition.TryGetProperty("value", out var e) ? e : default;
        var text = field is { } f ? (f.ValueKind == JsonValueKind.String ? f.GetString() ?? string.Empty : f.GetRawText()) : null;
        var wanted = expected.ValueKind == JsonValueKind.String ? expected.GetString() ?? string.Empty : expected.ValueKind == JsonValueKind.Undefined ? string.Empty : expected.GetRawText();
        return op switch
        {
            "is empty" => string.IsNullOrEmpty(text),
            "is not empty" => !string.IsNullOrEmpty(text),
            _ when text is null => op is "≠" or "not contains" or "not in",
            "=" => string.Equals(text, wanted, StringComparison.OrdinalIgnoreCase),
            "≠" => !string.Equals(text, wanted, StringComparison.OrdinalIgnoreCase),
            "contains" => text.Contains(wanted, StringComparison.OrdinalIgnoreCase),
            "not contains" => !text.Contains(wanted, StringComparison.OrdinalIgnoreCase),
            "starts with" => text.StartsWith(wanted, StringComparison.OrdinalIgnoreCase),
            "ends with" => text.EndsWith(wanted, StringComparison.OrdinalIgnoreCase),
            "in" => List(expected).Contains(text, StringComparer.OrdinalIgnoreCase),
            "not in" => !List(expected).Contains(text, StringComparer.OrdinalIgnoreCase),
            ">" or "≥" or "<" or "≤" => Compare(text, wanted) is { } order && op switch { ">" => order > 0, "≥" => order >= 0, "<" => order < 0, _ => order <= 0 },
            _ => false,
        };
    }

    private static int? Compare(string actual, string wanted) =>
        double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out var a) && double.TryParse(wanted, NumberStyles.Float, CultureInfo.InvariantCulture, out var b)
            ? a.CompareTo(b)
            : string.Compare(actual, wanted, StringComparison.Ordinal);

    private static IEnumerable<string> List(JsonElement value) => value.ValueKind == JsonValueKind.Array
        ? value.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? string.Empty : x.GetRawText())
        : [value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.GetRawText()];

    private static (IReadOnlyList<JsonElement> Conditions, string Logic) Split(JsonElement condition) => condition.ValueKind == JsonValueKind.Array
        ? ([.. condition.EnumerateArray()], "and")
        : ([.. condition.GetProperty("conditions").EnumerateArray()],
            condition.TryGetProperty("logic", out var logic) && logic.ValueKind == JsonValueKind.String ? logic.GetString()!.ToLowerInvariant() : "and");

    /// <summary>A JSON value as the generated client's untyped node.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The node.</returns>
    public static UntypedNode Node(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => new UntypedString(value.GetString()),
        JsonValueKind.Number when value.TryGetInt64(out var whole) => new UntypedLong(whole),
        JsonValueKind.Number => new UntypedDouble(value.GetDouble()),
        JsonValueKind.True => new UntypedBoolean(true),
        JsonValueKind.False => new UntypedBoolean(false),
        JsonValueKind.Array => new UntypedArray([.. value.EnumerateArray().Select(Node)]),
        JsonValueKind.Object => new UntypedObject(value.EnumerateObject().ToDictionary(p => p.Name, p => Node(p.Value), StringComparer.Ordinal)),
        _ => new UntypedNull(),
    };

    /// <summary>The generated client's untyped node as JSON; null for none or a null.</summary>
    /// <param name="node">The node.</param>
    /// <returns>The value, or null.</returns>
    public static JsonElement? Json(UntypedNode? node)
    {
        if (node is null or UntypedNull)
        {
            return null;
        }

        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            Write(w, node);
        }

        return JsonElement.Parse(buffer.WrittenSpan);
    }

    private static void Write(Utf8JsonWriter w, UntypedNode? node)
    {
        switch (node)
        {
            case UntypedString s:
                w.WriteStringValue(s.GetValue());
                break;
            case UntypedBoolean b:
                w.WriteBooleanValue(b.GetValue());
                break;
            case UntypedLong l:
                w.WriteNumberValue(l.GetValue());
                break;
            case UntypedInteger i:
                w.WriteNumberValue(i.GetValue());
                break;
            case UntypedDouble d:
                w.WriteNumberValue(d.GetValue());
                break;
            case UntypedFloat f:
                w.WriteNumberValue(f.GetValue());
                break;
            case UntypedDecimal m:
                w.WriteNumberValue(m.GetValue());
                break;
            case UntypedArray a:
                w.WriteStartArray();
                foreach (var item in a.GetValue())
                {
                    Write(w, item);
                }

                w.WriteEndArray();
                break;
            case UntypedObject o:
                w.WriteStartObject();
                foreach (var (name, value) in o.GetValue())
                {
                    w.WritePropertyName(name);
                    Write(w, value);
                }

                w.WriteEndObject();
                break;
            default:
                w.WriteNullValue();
                break;
        }
    }
}
