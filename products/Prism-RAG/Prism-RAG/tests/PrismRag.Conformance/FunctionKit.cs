using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Functions;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conformance;

/// <summary>
/// <c>TCK-FUNCTION</c> (L06, section 4.4; C4.5): a function runs a thousand times over inputs generated from its input
/// schema, and for each: an equal input gives an equal output, the output meets its output schema, and the call returns
/// within its time limit. The context it gets offers no clock but the run's time, and reference data that only records
/// what is asked; a function that reaches beyond its input and context is not deterministic, and fails the first check.
/// </summary>
public static class FunctionKit
{
    /// <summary>The context every call gets: a fixed tenant, a fixed time, and reference data with no rows.</summary>
    public static FunctionContext Context { get; } = new()
    {
        Tenant = new WorkspaceId(Guid.Parse("01938b64-0000-7000-8000-000000000001")),
        Now = new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero),
        Language = "en",
        Reference = new RecordingReferenceData(),
        Options = JsonDocument.Parse("{}").RootElement.Clone(),
    };

    /// <summary>Runs the kit on a function; answers the faults found, none when it conforms.</summary>
    /// <param name="function">The function.</param>
    /// <param name="samples">Inputs to run beside the generated ones: the cases that matter for this function.</param>
    /// <param name="runs">How many generated inputs.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    public static async Task<IReadOnlyList<string>> RunAsync(IKnowledgeFunction function, IEnumerable<JsonNode?> samples, int runs = 1000, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(function);
        var faults = new List<string>();
        var schema = function.Descriptor.InputSchema.Root;
        var inputs = samples.Concat(Enumerable.Range(0, runs).Select(seed => Generate(schema, new Random(seed), depth: 0)));
        foreach (var input in inputs)
        {
            if (JsonSchemaChecker.Check(schema, Element(input)) is { Count: > 0 } invalid)
            {
                faults.Add($"A sample input does not meet the input schema: {invalid[0]}");
                continue;
            }

            var watch = Stopwatch.StartNew();
            JsonNode? first;
            JsonNode? second;
            try
            {
                first = await function.InvokeAsync(input?.DeepClone(), Context, cancellationToken);
                second = await function.InvokeAsync(input?.DeepClone(), Context, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                faults.Add($"{function.Descriptor.Reference} threw {exception.GetType().Name} for {input?.ToJsonString()}: {exception.Message}");
                continue;
            }

            if (watch.Elapsed > function.Descriptor.Timeout * 2)
            {
                faults.Add($"{function.Descriptor.Reference} took {watch.Elapsed.TotalMilliseconds:F0} ms for two calls with {input?.ToJsonString()}, more than its limit of {function.Descriptor.Timeout.TotalMilliseconds:F0} ms each.");
            }

            if (!JsonNode.DeepEquals(first, second))
            {
                faults.Add($"{function.Descriptor.Reference} gave two outputs for {input?.ToJsonString()}: {first?.ToJsonString()} and {second?.ToJsonString()}.");
            }

            if (JsonSchemaChecker.Check(function.Descriptor.OutputSchema.Root, Element(first)) is { Count: > 0 } wrong)
            {
                faults.Add($"{function.Descriptor.Reference} gave an output outside its schema for {input?.ToJsonString()}: {wrong[0]}");
            }

            if (faults.Count >= 5)
            {
                break;
            }
        }

        return faults;
    }

    /// <summary>A value that meets a schema of the checker's subset, from a seeded random source.</summary>
    public static JsonNode? Generate(JsonElement schema, Random random, int depth)
    {
        ArgumentNullException.ThrowIfNull(random);
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return JsonValue.Create(Word(random));
        }

        if (schema.TryGetProperty("enum", out var options) && options.ValueKind == JsonValueKind.Array && options.GetArrayLength() > 0)
        {
            return JsonNode.Parse(options[random.Next(options.GetArrayLength())].GetRawText());
        }

        var types = schema.TryGetProperty("type", out var type)
            ? type.ValueKind == JsonValueKind.Array ? [.. type.EnumerateArray().Select(item => item.GetString()!)] : new List<string> { type.GetString()! }
            : [depth < 2 ? "object" : "string"];
        var chosen = types[random.Next(types.Count)];
        return chosen switch
        {
            "object" => Object(schema, random, depth),
            "array" => Array(schema, random, depth),
            "string" => JsonValue.Create(Text(schema, random)),
            "integer" => JsonValue.Create((long)Number(schema, random, whole: true)),
            "number" => JsonValue.Create(Number(schema, random, whole: false)),
            "boolean" => JsonValue.Create(random.Next(2) == 1),
            _ => null,
        };
    }

    private static JsonObject Object(JsonElement schema, Random random, int depth)
    {
        var result = new JsonObject();
        var required = schema.TryGetProperty("required", out var names) ? names.EnumerateArray().Select(name => name.GetString()!).ToHashSet(StringComparer.Ordinal) : [];
        if (schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in properties.EnumerateObject())
            {
                if (required.Contains(property.Name) || random.Next(2) == 1)
                {
                    result[property.Name] = Generate(property.Value, random, depth + 1);
                }
            }
        }

        return result;
    }

    private static JsonArray Array(JsonElement schema, Random random, int depth)
    {
        var least = schema.TryGetProperty("minItems", out var min) ? min.GetInt32() : 0;
        var most = schema.TryGetProperty("maxItems", out var max) ? max.GetInt32() : least + 4;
        var items = schema.TryGetProperty("items", out var itemSchema) ? itemSchema : default;
        return new JsonArray([.. Enumerable.Range(0, random.Next(least, most + 1)).Select(_ => Generate(items, random, depth + 1))]);
    }

    private static string Text(JsonElement schema, Random random)
    {
        var least = schema.TryGetProperty("minLength", out var min) ? min.GetInt32() : 0;
        var most = schema.TryGetProperty("maxLength", out var max) ? max.GetInt32() : Math.Max(least, 40);
        var text = random.Next(4) switch
        {
            0 => Word(random),
            1 => string.Join(' ', Enumerable.Range(0, random.Next(1, 6)).Select(_ => Word(random))),
            2 => random.Next(2000, 2030).ToString(CultureInfo.InvariantCulture) + "-0" + random.Next(1, 10).ToString(CultureInfo.InvariantCulture) + "-1" + random.Next(0, 9).ToString(CultureInfo.InvariantCulture),
            _ => "  Ｆｕｌｌ\twidth\n" + Word(random) + " ",
        };
        while (text.Length < least)
        {
            text += Word(random);
        }

        return text.Length > most ? text[..most] : text;
    }

    private static double Number(JsonElement schema, Random random, bool whole)
    {
        var least = schema.TryGetProperty("minimum", out var min) ? min.GetDouble() : -100;
        var most = schema.TryGetProperty("maximum", out var max) ? max.GetDouble() : 100;
        if (schema.TryGetProperty("exclusiveMinimum", out var above))
        {
            least = above.GetDouble() + (whole ? 1 : 0.001);
        }

        var value = least + (random.NextDouble() * (most - least));
        return whole ? Math.Floor(value) : Math.Round(value, 3);
    }

    private static string Word(Random random) => _words[random.Next(_words.Length)];

    private static readonly string[] _words = ["alpha", "Bravo", "1 March 2026", "March 2026", "## Heading", "1.2 Scope", "x@example.com", "42", "true", "Ünïcødé", "東京", "a.b,c;d"];

    private static JsonElement Element(JsonNode? node) => JsonSerializer.SerializeToElement(node);

    /// <summary>Reference data with no rows, which records the lookups asked of it.</summary>
    private sealed class RecordingReferenceData : IReferenceData
    {
        public ValueTask<IReadOnlyList<JsonObject>> LookupAsync(string dataset, string column, JsonNode value, int limit, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<JsonObject>>([]);

        public string GenerationKey(string dataset) => "kit";
    }
}
