using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Agents.AI.Workflows;

using Prism.Studio.Canvas;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;

namespace Prism.Studio.Nodes.Execution;

/// <summary>
/// The input of an agent run (design document 04, section 6.1), which the Agents module writes and Begin reads to seed the
/// <c>sys</c> and <c>conv</c> scopes: the message or task, the values of Begin's form, the files, the session's recent
/// history and its conversation variables, and who asked.
/// </summary>
public sealed record AgentRunInput
{
    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web);

    /// <summary>The user's message, for a conversational agent; null for a task or a webhook.</summary>
    public string? Query { get; init; }

    /// <summary>The values of Begin's form, by field name.</summary>
    public JsonElement Inputs { get; init; } = Prism.Studio.Plans.PlanJson.EmptyObject;

    /// <summary>The files of the run (<c>sys.files</c>).</summary>
    public IReadOnlyList<AgentRunFile> Files { get; init; } = [];

    /// <summary>The session's earlier messages within the history budget, oldest first (<c>sys.history</c>).</summary>
    public IReadOnlyList<HistoryMessage> History { get; init; } = [];

    /// <summary>The number of the session's turns before this one (<c>sys.conversation_turns</c>).</summary>
    public int ConversationTurns { get; init; }

    /// <summary>The session's conversation variables as the last run left them (<c>conv</c>).</summary>
    public JsonElement Variables { get; init; } = Prism.Studio.Plans.PlanJson.EmptyObject;

    /// <summary>Who started the run (<c>sys.user_id</c>).</summary>
    public string? UserId { get; init; }

    /// <summary>The session the run belongs to.</summary>
    public Guid? Session { get; init; }

    /// <summary>For a node run alone: the values its references read, <c>{ nodes, sys, conv }</c>, which <c>debug.seed</c> writes.</summary>
    public JsonElement? Debug { get; init; }

    /// <summary>How deep the run is among child runs: 0 for a run started on its own, its parent's and one for a subflow's (T7.3).</summary>
    public int Depth { get; init; }

    /// <summary>The flow run that started this one as a subflow, and the node; null for a run started on its own.</summary>
    public FlowParent? Parent { get; init; }

    /// <summary>The input as the JSON the run is started with.</summary>
    public JsonElement ToJson() => JsonSerializer.SerializeToElement(this, _options);

    /// <summary>Reads the input of a run; an empty input when the JSON is not one.</summary>
    public static AgentRunInput From(JsonElement json) =>
        json.ValueKind == JsonValueKind.Object ? json.Deserialize<AgentRunInput>(_options) ?? new AgentRunInput() : new AgentRunInput();
}

/// <summary>The run, workflow instance and node that started a flow as a subflow (T7.3): the runtime wakes the node when the child ends.</summary>
/// <param name="Run">The parent's run.</param>
/// <param name="Instance">The parent's workflow instance.</param>
/// <param name="Node">The subflow node.</param>
public sealed record FlowParent(string Run, string Instance, string Node);

/// <summary>A file of an agent run.</summary>
/// <param name="Id">The attachment's id.</param>
/// <param name="Name">Its name.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="SizeBytes">Its length.</param>
public sealed record AgentRunFile(string Id, string Name, string MediaType, long SizeBytes);

/// <summary>
/// The form of Begin (design document 04, section 5.3): <c>inputs</c> in Begin's configuration, an array of
/// <c>{ name, type, required, options }</c> with the types text, paragraph, dropdown, number, boolean, file and json.
/// A run's input values are checked against it before the run starts, and by Begin when it runs.
/// </summary>
public static class BeginInputForm
{
    /// <summary>The field types.</summary>
    public static IReadOnlySet<string> Types { get; } = new HashSet<string>(StringComparer.Ordinal) { "text", "paragraph", "dropdown", "number", "boolean", "file", "json" };

    /// <summary>The fields of a document's Begin, in order; none when it has no Begin or no form.</summary>
    public static IReadOnlyList<BeginInputField> Fields(CanvasDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Nodes.FirstOrDefault(node => node.Type == "begin") is { } begin ? FieldsOf(begin.Config) : [];
    }

    /// <summary>The fields of a Begin's configuration, in order; none when it has no form.</summary>
    public static IReadOnlyList<BeginInputField> FieldsOf(JsonElement config)
    {
        if (config.ValueKind != JsonValueKind.Object || !config.TryGetProperty("inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return [.. inputs.EnumerateArray()
            .Where(field => field.ValueKind == JsonValueKind.Object && field.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
            .Select(field => new BeginInputField(
                field.GetProperty("name").GetString()!,
                field.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String ? type.GetString()! : "text",
                field.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.True,
                field.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array
                    ? [.. options.EnumerateArray().Where(option => option.ValueKind == JsonValueKind.String).Select(option => option.GetString()!)]
                    : []))];
    }

    /// <summary>What is wrong with the values, as (<c>inputs.&lt;name&gt;</c>, message) pairs; none when they fit the form.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Check(IReadOnlyList<BeginInputField> fields, JsonElement values) => Coerce(fields, values).Failures;

    /// <summary>
    /// The values as the form's types: a number or a boolean may come as text, and text as a number or a boolean; with
    /// what is wrong, as (<c>inputs.&lt;name&gt;</c>, message) pairs. A field without a value is left out.
    /// </summary>
    public static (JsonElement Values, IReadOnlyList<KeyValuePair<string, string>> Failures) Coerce(IReadOnlyList<BeginInputField> fields, JsonElement values)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var coerced = new System.Text.Json.Nodes.JsonObject();
        if (values.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null))
        {
            return (JsonSerializer.SerializeToElement(coerced), [new("inputs", "The inputs are an object of the form's fields.")]);
        }

        var failures = new List<KeyValuePair<string, string>>();
        var given = values.ValueKind == JsonValueKind.Object ? values.EnumerateObject().ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal) : [];
        foreach (var unknown in given.Keys.Where(name => fields.All(field => field.Name != name)))
        {
            failures.Add(new($"inputs.{unknown}", $"The form has no field '{unknown}'."));
        }

        foreach (var field in fields)
        {
            if (!given.TryGetValue(field.Name, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                if (field.Required)
                {
                    failures.Add(new($"inputs.{field.Name}", $"'{field.Name}' is required."));
                }

                continue;
            }

            if (As(field, value) is { } converted)
            {
                coerced[field.Name] = System.Text.Json.Nodes.JsonNode.Parse(converted.GetRawText());
            }
            else
            {
                failures.Add(new($"inputs.{field.Name}", Expected(field)));
            }
        }

        return (JsonSerializer.SerializeToElement(coerced), failures);
    }

    /// <summary>The type a field's value has as a variable (<see cref="NodeValueTypes"/>).</summary>
    public static string ValueTypeOf(string fieldType) => fieldType switch
    {
        "number" => NodeValueTypes.Number,
        "boolean" => NodeValueTypes.Boolean,
        "json" => NodeValueTypes.Any,
        _ => NodeValueTypes.String,
    };

    // The value as the field's type, or null when it cannot be one.
    private static JsonElement? As(BeginInputField field, JsonElement value) => field.Type switch
    {
        "text" or "paragraph" => value.ValueKind switch
        {
            JsonValueKind.String => value,
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => JsonSerializer.SerializeToElement(value.GetRawText()),
            _ => null,
        },
        "file" => value.ValueKind == JsonValueKind.String ? value : null,
        "number" => value.ValueKind switch
        {
            JsonValueKind.Number => value,
            JsonValueKind.String when decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => JsonSerializer.SerializeToElement(number),
            _ => null,
        },
        "boolean" => value.ValueKind switch
        {
            JsonValueKind.True or JsonValueKind.False => value,
            JsonValueKind.String when bool.TryParse(value.GetString(), out var flag) => JsonSerializer.SerializeToElement(flag),
            _ => null,
        },
        "dropdown" => value.ValueKind == JsonValueKind.String && field.Options.Contains(value.GetString()!, StringComparer.Ordinal) ? value : null,
        _ => value,
    };

    private static string Expected(BeginInputField field) => field.Type switch
    {
        "number" => $"'{field.Name}' is a number.",
        "boolean" => $"'{field.Name}' is true or false.",
        "dropdown" => string.Create(CultureInfo.InvariantCulture, $"'{field.Name}' is one of {string.Join(", ", field.Options)}."),
        _ => $"'{field.Name}' is text.",
    };
}

/// <summary>A field of Begin's form.</summary>
/// <param name="Name">Its name, the key of its value in <c>inputs</c>.</param>
/// <param name="Type">One of <see cref="BeginInputForm.Types"/>.</param>
/// <param name="Required">Whether a run needs a value for it.</param>
/// <param name="Options">The choices of a dropdown.</param>
public sealed record BeginInputField(string Name, string Type, bool Required, IReadOnlyList<string> Options);

/// <summary>
/// A conversation variable was set (<c>conv</c>): written to the run's events, never shown as a public event, so that
/// the session the run belongs to keeps the variables for its next run.
/// </summary>
/// <param name="Key">The variable.</param>
/// <param name="Value">Its new value.</param>
public sealed class ConversationVariableSetEvent(string Key, JsonElement Value) : WorkflowEvent(Key)
{
    /// <summary>The variable.</summary>
    public string Key { get; } = Key;

    /// <summary>Its new value.</summary>
    [JsonInclude]
    public JsonElement Value { get; } = Value;
}

/// <summary>A message of the conversation a run continues, as <c>sys.history</c> holds it.</summary>
/// <param name="Role"><c>user</c> or <c>assistant</c>.</param>
/// <param name="Content">Its text.</param>
public sealed record HistoryMessage(string Role, string Content);

