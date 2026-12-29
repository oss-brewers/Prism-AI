using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Functions;
using PrismRag.Abstractions.Security;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Compilation;
using PrismRag.SharedKernel;

namespace PrismRag.Plugins.Functions;

/// <summary>What the built-in functions share: reading their input, and their schemas.</summary>
internal static class FunctionInput
{
    public static string? Text(JsonNode? input, string member) => input?[member] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public static JsonSchemaDocument Schema(string json) => JsonSchemaDocument.Parse(json);

    /// <summary>A number of the input, whatever numeric type it was made with; the fallback when it is not a number.</summary>
    public static double Number(JsonNode? node, double fallback) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number ? double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture) : fallback;

    /// <summary>An empty object: the output of a map function that removes the value.</summary>
    public static JsonObject Nothing => [];
}

/// <summary><c>dates.normalise@1</c>: a date expression as the range of days it means, with its granularity (the compilation plugin's <see cref="DateNormalizer"/>).</summary>
public sealed class DatesNormalise : IKnowledgeFunction
{
    /// <inheritdoc />
    public FunctionDescriptor Descriptor { get; } = new("dates.normalise", 1)
    {
        Summary = "Reads a date expression, such as 'March 2026' or '1 March 2026', as the days it means and their granularity.",
        InputSchema = FunctionInput.Schema("""{"type":"object","properties":{"value":{"type":"string"},"reference":{"type":"string"},"language":{"type":"string"}},"required":["value"]}"""),
        OutputSchema = FunctionInput.Schema("""{"type":"object","properties":{"value":{"type":"object","properties":{"from":{"type":"string"},"to":{"type":"string"},"granularity":{"type":"string"}},"required":["from","to","granularity"]}}}"""),
    };

    /// <inheritdoc />
    public ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken)
    {
        if (DateNormalizer.Normalise(FunctionInput.Text(input, "value")) is not { } date)
        {
            return ValueTask.FromResult<JsonNode?>(FunctionInput.Nothing);
        }

        return ValueTask.FromResult<JsonNode?>(new JsonObject
        {
            ["value"] = new JsonObject
            {
                ["from"] = date.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["to"] = date.End.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["granularity"] = System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(date.Granularity.ToString()),
            },
        });
    }
}

/// <summary>
/// <c>entities.resolve@1</c>: a name as the key of its entity (the compilation plugin's <see cref="EntityResolver"/>).
/// Until a dataset's entity records exist (C5.4) the key is the name's own normal form.
/// </summary>
public sealed class EntitiesResolve : IKnowledgeFunction
{
    /// <inheritdoc />
    public FunctionDescriptor Descriptor { get; } = new("entities.resolve", 1)
    {
        Summary = "Gives the key of the entity a name refers to: the canonical entity's key, or the name's normal form.",
        InputSchema = FunctionInput.Schema("""{"type":"object","properties":{"value":{"type":"string"},"type":{"type":"string"},"dataset":{"type":"string"}},"required":["value"]}"""),
        OutputSchema = FunctionInput.Schema("""{"type":"object","properties":{"value":{"type":"string"}},"required":["value"]}"""),
        ReadsReferenceData = true,
    };

    /// <inheritdoc />
    public ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken)
    {
        var name = FunctionInput.Text(input, "value") ?? string.Empty;
        var type = FunctionInput.Text(input, "type") ?? "entity";
        return ValueTask.FromResult<JsonNode?>(new JsonObject { ["value"] = EntityResolver.KeyOf(type, name) });
    }
}

/// <summary><c>text.normalise@1</c>: a text in its normal form (<see cref="TextNormalisation"/>, as a query is normalised).</summary>
public sealed class TextNormalise : IKnowledgeFunction
{
    /// <inheritdoc />
    public FunctionDescriptor Descriptor { get; } = new("text.normalise", 1)
    {
        Summary = "Normalises a text: Unicode compatibility form, full-width forms folded, whitespace collapsed; case kept.",
        InputSchema = FunctionInput.Schema("""{"type":"object","properties":{"text":{"type":"string"},"value":{"type":"string"}}}"""),
        OutputSchema = FunctionInput.Schema("""{"type":"object","properties":{"text":{"type":"string"},"value":{"type":"string"}}}"""),
        Cost = FunctionCost.Linear,
    };

    /// <inheritdoc />
    public ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken)
    {
        var output = new JsonObject();
        foreach (var member in new[] { "text", "value" })
        {
            if (FunctionInput.Text(input, member) is { } text)
            {
                output[member] = TextNormalisation.Normalise(text);
            }
        }

        return ValueTask.FromResult<JsonNode?>(output);
    }
}

/// <summary><c>text.split@1</c>: a text split at delimiters, in the token chunker's notation (the chunking plugin's <see cref="DelimiterSplitter"/>).</summary>
public sealed class TextSplit : IKnowledgeFunction
{
    /// <inheritdoc />
    public FunctionDescriptor Descriptor { get; } = new("text.split", 1)
    {
        Summary = "Splits a text at delimiters: single characters, or longer strings between back-quotes.",
        InputSchema = FunctionInput.Schema("""{"type":"object","properties":{"text":{"type":"string"},"delimiters":{"type":"string","minLength":1}},"required":["text","delimiters"]}"""),
        OutputSchema = FunctionInput.Schema("""{"type":"object","properties":{"parts":{"type":"array","items":{"type":"string"}}},"required":["parts"]}"""),
        Cost = FunctionCost.Linear,
    };

    /// <inheritdoc />
    public ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken)
    {
        var text = FunctionInput.Text(input, "text") ?? string.Empty;
        var parts = DelimiterSplitter.TryParse(FunctionInput.Text(input, "delimiters") ?? string.Empty, out var splitter, out _) ? splitter.Split(text) : [text];
        return ValueTask.FromResult<JsonNode?>(new JsonObject { ["parts"] = new JsonArray([.. parts.Select(part => (JsonNode?)JsonValue.Create(part))]) });
    }
}

/// <summary>
/// <c>headings.detect@1</c>: the heading level of each paragraph, 0 for body text, by the rule set that matches most of
/// them (the chunking plugin's <see cref="HeadingRuleSets"/>).
/// </summary>
public sealed class HeadingsDetect : IKnowledgeFunction
{
    /// <inheritdoc />
    public FunctionDescriptor Descriptor { get; } = new("headings.detect", 1)
    {
        Summary = "Gives the heading level of each paragraph, 0 for body text, by the built-in rule set that matches most.",
        InputSchema = FunctionInput.Schema("""{"type":"object","properties":{"paragraphs":{"type":"array","items":{"type":"string"}},"ruleSets":{"type":"array","items":{"type":"string"}}},"required":["paragraphs"]}"""),
        OutputSchema = FunctionInput.Schema("""{"type":"object","properties":{"levels":{"type":"array","items":{"type":"integer","minimum":0}},"ruleSet":{"type":"string"}},"required":["levels"]}"""),
        Cost = FunctionCost.Linear,
    };

    /// <inheritdoc />
    public ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken)
    {
        var paragraphs = input?["paragraphs"] is JsonArray list ? list.Select(item => item is JsonValue value && value.TryGetValue<string>(out var text) ? text : string.Empty).ToList() : [];
        var names = input?["ruleSets"] is JsonArray chosen ? chosen.Select(item => item?.GetValue<string>()).OfType<string>().ToList() : [.. HeadingRuleSets.BuiltIn.Keys.Order(StringComparer.Ordinal)];
        var sets = names.Where(HeadingRuleSets.BuiltIn.ContainsKey).Select(name => HeadingRuleSets.BuiltIn[name]).ToList();
        var best = sets.Select(set => (Set: set, Matches: paragraphs.Count(paragraph => set.LevelOf(paragraph) is not null)))
            .Where(entry => entry.Matches > 0).OrderByDescending(entry => entry.Matches).ThenBy(entry => entry.Set.Name, StringComparer.Ordinal).Select(entry => entry.Set).FirstOrDefault();
        var output = new JsonObject { ["levels"] = new JsonArray([.. paragraphs.Select(paragraph => (JsonNode?)JsonValue.Create(best?.LevelOf(paragraph) ?? 0))]) };
        if (best is not null)
        {
            output["ruleSet"] = best.Name;
        }

        return ValueTask.FromResult<JsonNode?>(output);
    }
}

/// <summary><c>table.infer-types@1</c>: the type of each column of rows of text (the chunking plugin's <see cref="ColumnTypeInference"/>).</summary>
public sealed class TableInferTypes : IKnowledgeFunction
{
    /// <inheritdoc />
    public FunctionDescriptor Descriptor { get; } = new("table.infer-types", 1)
    {
        Summary = "Infers the type of each column of a table: whole number, decimal number, date, boolean or text.",
        InputSchema = FunctionInput.Schema("""{"type":"object","properties":{"rows":{"type":"array","items":{"type":"array","items":{"type":["string","null"]}}}},"required":["rows"]}"""),
        OutputSchema = FunctionInput.Schema("""{"type":"object","properties":{"columns":{"type":"array","items":{"type":"object","properties":{"type":{"type":"string"}},"required":["type"]}}},"required":["columns"]}"""),
        Cost = FunctionCost.Linear,
    };

    /// <inheritdoc />
    public ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken)
    {
        var rows = input?["rows"] is JsonArray list ? list.OfType<JsonArray>().ToList() : [];
        var width = rows.Count == 0 ? 0 : rows.Max(row => row.Count);
        var columns = Enumerable.Range(0, width).Select(column => ColumnTypeInference.Infer(rows.Select(row => column < row.Count && row[column] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null)));
        return ValueTask.FromResult<JsonNode?>(new JsonObject { ["columns"] = new JsonArray([.. columns.Select(type => (JsonNode?)new JsonObject { ["type"] = type.ToString() })]) });
    }
}

/// <summary><c>cluster.threshold@1</c>: groups of vectors whose cosine similarity reaches a threshold (the compilation plugin's <see cref="ThresholdClusterer"/>).</summary>
public sealed class ClusterThreshold : IKnowledgeFunction
{
    /// <inheritdoc />
    public FunctionDescriptor Descriptor { get; } = new("cluster.threshold", 1)
    {
        Summary = "Groups vectors whose cosine similarity reaches a threshold, at most a ratio of their number in groups.",
        InputSchema = FunctionInput.Schema("""{"type":"object","properties":{"vectors":{"type":"array","items":{"type":"array","items":{"type":"number"}}},"threshold":{"type":"number","minimum":0,"maximum":1},"ratio":{"type":"number","exclusiveMinimum":0,"maximum":1}},"required":["vectors","threshold","ratio"]}"""),
        OutputSchema = FunctionInput.Schema("""{"type":"object","properties":{"groups":{"type":"array","items":{"type":"array","items":{"type":"integer","minimum":0}}}},"required":["groups"]}"""),
        Cost = FunctionCost.Heavy,
        Timeout = TimeSpan.FromSeconds(10),
    };

    /// <inheritdoc />
    public ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken)
    {
        var raw = input?["vectors"] is JsonArray list ? list.OfType<JsonArray>().Select(vector => vector.Select(value => (float)FunctionInput.Number(value, 0)).ToArray()).ToList() : [];

        // Vectors of unequal length are compared over the longest, the missing dimensions as zero.
        var width = raw.Count == 0 ? 0 : raw.Max(vector => vector.Length);
        var vectors = raw.Select(vector => vector.Length == width ? vector : [.. vector, .. new float[width - vector.Length]]).ToList();
        var threshold = FunctionInput.Number(input?["threshold"], 0.9);
        var ratio = FunctionInput.Number(input?["ratio"], 1);
        var groups = vectors.Count == 0 ? [] : new ThresholdClusterer(threshold, ratio).Cluster(vectors);
        return ValueTask.FromResult<JsonNode?>(new JsonObject { ["groups"] = new JsonArray([.. groups.Select(group => (JsonNode?)new JsonArray([.. group.Select(index => (JsonNode?)JsonValue.Create(index))]))]) });
    }
}

/// <summary>
/// <c>tags.infer@1</c>: tags for a text by the vote of its nearest tagged examples (the abstractions' <see cref="TagVote"/>).
/// It calls no model: the caller supplies the examples nearest the text, and with none it returns nothing.
/// </summary>
public sealed class TagsInfer : IKnowledgeFunction
{
    private const int MaximumTags = 10;

    /// <inheritdoc />
    public FunctionDescriptor Descriptor { get; } = new("tags.infer", 1)
    {
        Summary = "Gives tags for a text by the vote of its nearest tagged examples, each with its weight.",
        InputSchema = FunctionInput.Schema("""{"type":"object","properties":{"text":{"type":"string"},"tagSource":{"type":"string"},"examples":{"type":"array","items":{"type":"object","properties":{"text":{"type":"string"},"tags":{"type":"array","items":{"type":"string"}},"similarity":{"type":"number"}},"required":["tags","similarity"]}},"count":{"type":"integer","minimum":1,"maximum":10}},"required":["text"]}"""),
        OutputSchema = FunctionInput.Schema("""{"type":"object","properties":{"tags":{"type":"array","items":{"type":"object","properties":{"tag":{"type":"string"},"weight":{"type":"number"}},"required":["tag","weight"]}}},"required":["tags"]}"""),
        ReadsReferenceData = true,
    };

    /// <inheritdoc />
    public ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken)
    {
        var examples = input?["examples"] is JsonArray list
            ? list.OfType<JsonObject>().Select(example => new TaggedExample(
                FunctionInput.Text(example, "text") ?? string.Empty,
                example["tags"] is JsonArray tags ? [.. tags.Select(tag => tag?.GetValue<string>()).OfType<string>()] : [],
                FunctionInput.Number(example["similarity"], 0))).ToList()
            : [];
        var count = (int)FunctionInput.Number(input?["count"], MaximumTags);
        var voted = examples.Count == 0 ? [] : TagVote.Of(examples, count);
        return ValueTask.FromResult<JsonNode?>(new JsonObject { ["tags"] = new JsonArray([.. voted.Select(entry => (JsonNode?)new JsonObject { ["tag"] = entry.Key, ["weight"] = entry.Value })]) });
    }
}

/// <summary><c>json.validate@1</c>: the faults of a value against a JSON Schema (the abstractions' <see cref="JsonSchemaChecker"/>).</summary>
public sealed class JsonValidate : IKnowledgeFunction
{
    /// <inheritdoc />
    public FunctionDescriptor Descriptor { get; } = new("json.validate", 1)
    {
        Summary = "Checks a value against a JSON Schema and lists its faults, each with where it is.",
        InputSchema = FunctionInput.Schema("""{"type":"object","properties":{"value":{},"schema":{"type":"object"}},"required":["schema"]}"""),
        OutputSchema = FunctionInput.Schema("""{"type":"object","properties":{"findings":{"type":"array","items":{"type":"object","properties":{"pointer":{"type":"string"},"message":{"type":"string"}},"required":["pointer","message"]}}},"required":["findings"]}"""),
        Cost = FunctionCost.Linear,
    };

    /// <inheritdoc />
    public ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken)
    {
        var schema = JsonSerializer.SerializeToElement(input?["schema"]);
        var value = JsonSerializer.SerializeToElement(input?["value"]);
        var findings = JsonSchemaChecker.Check(schema, value).Select(fault =>
        {
            var pointer = fault.Length > 1 && fault[0] == '\'' && fault.AsSpan(1).IndexOf('\'') + 1 is > 1 and var end ? fault[1..end] : string.Empty;
            return (JsonNode?)new JsonObject { ["pointer"] = pointer, ["message"] = fault };
        });
        return ValueTask.FromResult<JsonNode?>(new JsonObject { ["findings"] = new JsonArray([.. findings]) });
    }
}

/// <summary>
/// <c>text.redact@1</c>: a text with what must not leave masked, by the deployment's redactor (<see cref="IRedactor"/>,
/// the infrastructure's pattern redaction when the host configures it; the text as it is when none is configured).
/// </summary>
public sealed class TextRedact(IServiceProvider services) : IKnowledgeFunction
{
    /// <inheritdoc />
    public FunctionDescriptor Descriptor { get; } = new("text.redact", 1)
    {
        Summary = "Masks what must not leave a text (email addresses, telephone and card numbers, IBANs, addresses), by the deployment's patterns.",
        InputSchema = FunctionInput.Schema("""{"type":"object","properties":{"text":{"type":"string"},"patterns":{"type":"array","items":{"type":"string"}}},"required":["text"]}"""),
        OutputSchema = FunctionInput.Schema("""{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}"""),
        Cost = FunctionCost.Linear,
    };

    /// <inheritdoc />
    public ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var text = FunctionInput.Text(input, "text") ?? string.Empty;
        var redactor = services.GetService<IRedactor>();
        var masked = redactor is null ? text : redactor.Redact(text, new RedactionContext(RedactionPurpose.ModelCall, context.Tenant));
        return ValueTask.FromResult<JsonNode?>(new JsonObject { ["text"] = masked });
    }
}

/// <summary><c>lookup.reference@1</c>: a column of the row of a table dataset whose column equals a value, after <c>text.normalise</c>.</summary>
public sealed class LookupReference : IKnowledgeFunction
{
    /// <inheritdoc />
    public FunctionDescriptor Descriptor { get; } = new("lookup.reference", 1)
    {
        Summary = "Looks a value up in a table dataset: the row whose column equals it gives the value of another column.",
        InputSchema = FunctionInput.Schema("""{"type":"object","properties":{"value":{"type":["string","number","boolean"]},"dataset":{"type":"string"},"column":{"type":"string"},"return":{"type":"string"}},"required":["value","dataset","column","return"]}"""),
        OutputSchema = FunctionInput.Schema("""{"type":"object","properties":{"value":{}}}"""),
        ReadsReferenceData = true,
    };

    /// <inheritdoc />
    public async ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Reference is not { } reference || input?["value"] is not JsonValue value)
        {
            return FunctionInput.Nothing;
        }

        var normal = value.TryGetValue<string>(out var text) ? JsonValue.Create(TextNormalisation.Normalise(text)) : value.DeepClone();
        var rows = await reference.LookupAsync(FunctionInput.Text(input, "dataset")!, FunctionInput.Text(input, "column")!, normal, 1, cancellationToken).ConfigureAwait(false);
        return rows.Count > 0 && rows[0][FunctionInput.Text(input, "return")!] is { } found ? new JsonObject { ["value"] = found.DeepClone() } : FunctionInput.Nothing;
    }
}

/// <summary><c>ids.hash@1</c>: a short identifier for its parts, made as a chunk's identifier is (the shared kernel's <see cref="ContentHash"/>).</summary>
public sealed class IdsHash : IKnowledgeFunction
{
    /// <inheritdoc />
    public FunctionDescriptor Descriptor { get; } = new("ids.hash", 1)
    {
        Summary = "Makes a stable 26-character identifier of its parts, as chunk identifiers are made.",
        InputSchema = FunctionInput.Schema("""{"type":"object","properties":{"parts":{"type":"array","items":{"type":"string"},"minItems":1}},"required":["parts"]}"""),
        OutputSchema = FunctionInput.Schema("""{"type":"object","properties":{"value":{"type":"string","minLength":26,"maxLength":26}},"required":["value"]}"""),
    };

    /// <inheritdoc />
    public ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken)
    {
        var parts = input?["parts"] is JsonArray list ? list.Select(part => part?.GetValue<string>() ?? string.Empty) : [];
        return ValueTask.FromResult<JsonNode?>(new JsonObject { ["value"] = ContentHash.OfString(string.Join('|', parts)).ToShortString(26) });
    }
}
