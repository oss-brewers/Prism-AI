using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.AI.Canvas;

namespace PrismRag.Plugins.Nodes;

/// <summary>
/// A condition on a value or one of its fields, as the data and list nodes test them: a field (none for the value
/// itself), an operator and the value compared with. Numbers compare as numbers, everything else as text without regard
/// to case.
/// </summary>
public static class DataConditions
{
    /// <summary>The operators.</summary>
    public static IReadOnlyList<string> Operators { get; } = ["=", "≠", "contains", "not contains", "starts with", "ends with", ">", "≥", "<", "≤", "in", "not in", "is empty", "is not empty"];

    /// <summary>The JSON Schema of a list of conditions.</summary>
    public const string Schema = """{"type":"array","title":"Conditions","items":{"type":"object","properties":{"key":{"type":"string"},"operator":{"type":"string","enum":["=","≠","contains","not contains","starts with","ends with",">","≥","<","≤","in","not in","is empty","is not empty"]},"value":{}},"required":["operator"]}}""";

    /// <summary>Whether an item meets the conditions given, all of them (<c>and</c>) or any (<c>or</c>); with none, it does.</summary>
    public static bool Matches(JsonElement item, JsonElement conditions, string? logic)
    {
        if (conditions.ValueKind != JsonValueKind.Array || conditions.GetArrayLength() == 0)
        {
            return true;
        }

        var results = conditions.EnumerateArray().Select(condition => Matches(item, condition));
        return string.Equals(logic, "or", StringComparison.OrdinalIgnoreCase) ? results.Any(result => result) : results.All(result => result);
    }

    /// <summary>Whether an item meets one condition.</summary>
    public static bool Matches(JsonElement item, JsonElement condition)
    {
        var key = condition.ValueKind == JsonValueKind.Object && condition.TryGetProperty("key", out var given) && given.ValueKind == JsonValueKind.String && given.GetString() is { Length: > 0 } name ? name : null;
        var op = condition.ValueKind == JsonValueKind.Object && condition.TryGetProperty("operator", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString()! : "=";
        var expected = condition.ValueKind == JsonValueKind.Object && condition.TryGetProperty("value", out var v) ? v : default;
        var actual = key is null ? item : Field(item, key);
        return op switch
        {
            "is empty" => IsEmpty(actual),
            "is not empty" => !IsEmpty(actual),
            "=" => Compare(actual, expected) == 0,
            "≠" => Compare(actual, expected) != 0,
            ">" => Compare(actual, expected) > 0,
            "≥" => Compare(actual, expected) >= 0,
            "<" => Compare(actual, expected) < 0,
            "≤" => Compare(actual, expected) <= 0,
            "contains" => Contains(actual, expected),
            "not contains" => !Contains(actual, expected),
            "starts with" => TextOf(actual).StartsWith(TextOf(expected), StringComparison.OrdinalIgnoreCase),
            "ends with" => TextOf(actual).EndsWith(TextOf(expected), StringComparison.OrdinalIgnoreCase),
            "in" => expected.ValueKind == JsonValueKind.Array && expected.EnumerateArray().Any(candidate => Compare(actual, candidate) == 0),
            "not in" => expected.ValueKind != JsonValueKind.Array || !expected.EnumerateArray().Any(candidate => Compare(actual, candidate) == 0),
            _ => false,
        };
    }

    /// <summary>A field of an object by a dotted path; undefined when it is not there.</summary>
    public static JsonElement Field(JsonElement item, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var current = item;
        foreach (var part in path.Split('.'))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out current))
            {
                return default;
            }
        }

        return current;
    }

    /// <summary>The order of two values: as numbers when both are, as text otherwise, without regard to case.</summary>
    public static int Compare(JsonElement left, JsonElement right)
    {
        if (left.ValueKind == JsonValueKind.Number && TryNumber(right, out var other) && left.TryGetDouble(out var number))
        {
            return number.CompareTo(other);
        }

        if (right.ValueKind == JsonValueKind.Number && TryNumber(left, out var leftNumber) && right.TryGetDouble(out var rightNumber))
        {
            return leftNumber.CompareTo(rightNumber);
        }

        return string.Compare(TextOf(left), TextOf(right), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A value as text: a string as it is, null and undefined as nothing, anything else as its JSON.</summary>
    public static string TextOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Undefined or JsonValueKind.Null => string.Empty,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => value.GetRawText(),
    };

    private static bool TryNumber(JsonElement value, out double number)
    {
        if (value.ValueKind == JsonValueKind.Number)
        {
            return value.TryGetDouble(out number);
        }

        return double.TryParse(TextOf(value), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }

    private static bool IsEmpty(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => true,
        JsonValueKind.String => string.IsNullOrWhiteSpace(value.GetString()),
        JsonValueKind.Array => value.GetArrayLength() == 0,
        JsonValueKind.Object => !value.EnumerateObject().Any(),
        _ => false,
    };

    private static bool Contains(JsonElement actual, JsonElement expected) =>
        actual.ValueKind == JsonValueKind.Array
            ? actual.EnumerateArray().Any(item => Compare(item, expected) == 0)
            : TextOf(actual).Contains(TextOf(expected), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Data operations (FR-AGT-024): on an object, or on each object of an array, keeps only some keys (<c>select</c>),
/// removes some (<c>remove</c>), renames them (<c>rename</c>), or sets values (<c>append</c>); <c>filter</c> keeps the
/// objects that meet conditions. The <c>result</c> has the shape of the input.
/// </summary>
public sealed class DataOperationsNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = TypeIdValue,
    DisplayName = "Data operations",
    Category = NodeCategory.Agent,
    Description = "Selects, removes, renames or sets the keys of objects, or keeps those that meet conditions.",
    ConfigSchema = JsonSchemaDocument.Parse($$"""
        {"type":"object","properties":{
          "operation":{"type":"string","enum":["select","remove","rename","append","filter"],"title":"Operation"},
          "input":{"title":"Object or array of objects"},
          "keys":{"type":"array","items":{"type":"string"},"title":"Keys"},
          "mapping":{"type":"object","additionalProperties":{"type":"string"},"title":"New names, by key"},
          "values":{"type":"object","title":"Values to set"},
          "conditions":{{DataConditions.Schema}},
          "logic":{"type":"string","enum":["and","or"],"title":"How the conditions combine"}
        },"required":["operation","input"]}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    OutputValues = [new NodeValue("result", NodeValueTypes.Object, "The object or array after the operation.")],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "data" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <summary>The node's type.</summary>
    public const string TypeIdValue = "data-operations";

    /// <summary>The input after an operation.</summary>
    public static JsonElement Apply(string operation, JsonElement input, JsonElement settings)
    {
        if (input.ValueKind == JsonValueKind.Array)
        {
            var items = input.EnumerateArray();
            if (operation == "filter")
            {
                return JsonSerializer.SerializeToElement(items.Where(item => DataConditions.Matches(item, Setting(settings, "conditions"), Text(settings, "logic"))).ToList());
            }

            return JsonSerializer.SerializeToElement(items.Select(item => ApplyOne(operation, item, settings)).ToList());
        }

        if (operation == "filter")
        {
            return DataConditions.Matches(input, Setting(settings, "conditions"), Text(settings, "logic")) ? input : JsonSerializer.SerializeToElement<object?>(null);
        }

        return ApplyOne(operation, input, settings);
    }

    private static JsonElement ApplyOne(string operation, JsonElement item, JsonElement settings)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return item;
        }

        var keys = Setting(settings, "keys") is { ValueKind: JsonValueKind.Array } list
            ? list.EnumerateArray().Where(key => key.ValueKind == JsonValueKind.String).Select(key => key.GetString()!).ToHashSet(StringComparer.Ordinal)
            : [];
        var result = new JsonObject();
        switch (operation)
        {
            case "select":
                foreach (var property in item.EnumerateObject().Where(property => keys.Contains(property.Name)))
                {
                    result[property.Name] = JsonNode.Parse(property.Value.GetRawText());
                }

                break;
            case "remove":
                foreach (var property in item.EnumerateObject().Where(property => !keys.Contains(property.Name)))
                {
                    result[property.Name] = JsonNode.Parse(property.Value.GetRawText());
                }

                break;
            case "rename":
                var mapping = Setting(settings, "mapping");
                foreach (var property in item.EnumerateObject())
                {
                    var name = mapping.ValueKind == JsonValueKind.Object && mapping.TryGetProperty(property.Name, out var renamed) && renamed.ValueKind == JsonValueKind.String && renamed.GetString() is { Length: > 0 } to ? to : property.Name;
                    result[name] = JsonNode.Parse(property.Value.GetRawText());
                }

                break;
            case "append":
                foreach (var property in item.EnumerateObject())
                {
                    result[property.Name] = JsonNode.Parse(property.Value.GetRawText());
                }

                if (Setting(settings, "values") is { ValueKind: JsonValueKind.Object } values)
                {
                    foreach (var property in values.EnumerateObject())
                    {
                        result[property.Name] = JsonNode.Parse(property.Value.GetRawText());
                    }
                }

                break;
            default:
                return item;
        }

        return JsonSerializer.SerializeToElement(result);
    }

    private static JsonElement Setting(JsonElement settings, string name) =>
        settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty(name, out var value) ? value : default;

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var input = execution.Inputs.TryGetProperty("input", out var given) ? given : default;
            return new(NodeResult.WithOutputs(new { result = Apply(Text(execution.Inputs, "operation") ?? "select", input, execution.Inputs) }));
        }
    }
}

/// <summary>
/// List operations (FR-AGT-025): on a list, keeps the items that meet conditions (<c>filter</c>), sorts them by a field
/// or by value (<c>sort</c>), takes the first or last N (<c>take</c>), or keeps each item, or each value of a field, once
/// (<c>deduplicate</c>). It gives the <c>items</c>, their <c>count</c>, and the <c>first</c> and <c>last</c>.
/// </summary>
public sealed class ListOperationsNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = TypeIdValue,
    DisplayName = "List operations",
    Category = NodeCategory.Agent,
    Description = "Filters, sorts, takes the first or last items of, or deduplicates a list.",
    ConfigSchema = JsonSchemaDocument.Parse($$"""
        {"type":"object","properties":{
          "operation":{"type":"string","enum":["filter","sort","take","deduplicate"],"title":"Operation"},
          "items":{"title":"List"},
          "conditions":{{DataConditions.Schema}},
          "logic":{"type":"string","enum":["and","or"],"title":"How the conditions combine"},
          "key":{"type":"string","title":"Field to sort or deduplicate by"},
          "order":{"type":"string","enum":["ascending","descending"],"title":"Order"},
          "count":{"type":"integer","minimum":0,"title":"How many to take"},
          "from":{"type":"string","enum":["first","last"],"title":"Take from"}
        },"required":["operation","items"]}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    OutputValues =
    [
        new NodeValue("items", NodeValueTypes.Array, "The list after the operation."),
        new NodeValue("count", NodeValueTypes.Number, "How many items it has."),
        new NodeValue("first", NodeValueTypes.Object, "Its first item."),
        new NodeValue("last", NodeValueTypes.Object, "Its last item."),
    ],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "list" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <summary>The node's type.</summary>
    public const string TypeIdValue = "list-operations";

    /// <summary>The list after an operation; a value that is not a list is a list of it alone, and nothing an empty list.</summary>
    public static IReadOnlyList<JsonElement> Apply(string operation, JsonElement items, JsonElement settings)
    {
        var list = items.ValueKind switch
        {
            JsonValueKind.Array => items.EnumerateArray().ToList(),
            JsonValueKind.Undefined or JsonValueKind.Null => [],
            _ => [items],
        };
        var key = Text(settings, "key") is { Length: > 0 } field ? field : null;
        JsonElement Of(JsonElement item) => key is null ? item : DataConditions.Field(item, key);
        switch (operation)
        {
            case "filter":
                var conditions = settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("conditions", out var given) ? given : default;
                return [.. list.Where(item => DataConditions.Matches(item, conditions, Text(settings, "logic")))];
            case "sort":
                var comparer = Comparer<JsonElement>.Create((left, right) => DataConditions.Compare(Of(left), Of(right)));
                var sorted = list.Order(comparer);
                return [.. Text(settings, "order") == "descending" ? sorted.Reverse() : sorted];
            case "take":
                var count = settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("count", out var n) && n.TryGetInt32(out var number) ? Math.Max(0, number) : list.Count;
                return [.. Text(settings, "from") == "last" ? list.TakeLast(count) : list.Take(count)];
            case "deduplicate":
                var seen = new HashSet<string>(StringComparer.Ordinal);
                return [.. list.Where(item => seen.Add(Of(item).GetRawTextOrEmpty()))];
            default:
                return list;
        }
    }

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var items = Apply(Text(execution.Inputs, "operation") ?? "filter", execution.Inputs.TryGetProperty("items", out var given) ? given : default, execution.Inputs);
            return new(NodeResult.WithOutputs(new { items, count = items.Count, first = items.Count > 0 ? items[0] : (JsonElement?)null, last = items.Count > 0 ? items[^1] : (JsonElement?)null }));
        }
    }
}

/// <summary>A JSON value's text for comparing items, nothing for undefined.</summary>
internal static class JsonElementText
{
    public static string GetRawTextOrEmpty(this JsonElement value) => value.ValueKind == JsonValueKind.Undefined ? string.Empty : value.GetRawText();
}
