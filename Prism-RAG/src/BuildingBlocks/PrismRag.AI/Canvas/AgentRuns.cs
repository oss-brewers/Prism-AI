using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Agents.AI.Workflows;
using PrismRag.AI.Conversations;

namespace PrismRag.AI.Canvas;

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
    public JsonElement Inputs { get; init; } = CanvasJson.EmptyObject;

    /// <summary>The files of the run (<c>sys.files</c>).</summary>
    public IReadOnlyList<AgentRunFile> Files { get; init; } = [];

    /// <summary>The session's earlier messages within the history budget, oldest first (<c>sys.history</c>).</summary>
    public IReadOnlyList<HistoryMessage> History { get; init; } = [];

    /// <summary>The number of the session's turns before this one (<c>sys.conversation_turns</c>).</summary>
    public int ConversationTurns { get; init; }

    /// <summary>The session's conversation variables as the last run left them (<c>conv</c>).</summary>
    public JsonElement Variables { get; init; } = CanvasJson.EmptyObject;

    /// <summary>Who started the run (<c>sys.user_id</c>).</summary>
    public string? UserId { get; init; }

    /// <summary>The session the run belongs to.</summary>
    public Guid? Session { get; init; }

    /// <summary>For a node run alone: the values its references read, <c>{ nodes, sys, conv }</c>, which <c>debug.seed</c> writes.</summary>
    public JsonElement? Debug { get; init; }

    /// <summary>The input as the JSON the run is started with.</summary>
    public JsonElement ToJson() => JsonSerializer.SerializeToElement(this, _options);

    /// <summary>Reads the input of a run; an empty input when the JSON is not one.</summary>
    public static AgentRunInput From(JsonElement json) =>
        json.ValueKind == JsonValueKind.Object ? json.Deserialize<AgentRunInput>(_options) ?? new AgentRunInput() : new AgentRunInput();
}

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
        var begin = document.Nodes.FirstOrDefault(node => node.Type == PipelineNodeTypes.Begin);
        if (begin is null || begin.Config.ValueKind != JsonValueKind.Object || !begin.Config.TryGetProperty("inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Array)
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
    public static IReadOnlyList<KeyValuePair<string, string>> Check(IReadOnlyList<BeginInputField> fields, JsonElement values)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var failures = new List<KeyValuePair<string, string>>();
        var given = values.ValueKind == JsonValueKind.Object ? values.EnumerateObject().ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal) : [];
        if (values.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null))
        {
            return [new("inputs", "The inputs are an object of the form's fields.")];
        }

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

            if (Problem(field, value) is { } problem)
            {
                failures.Add(new($"inputs.{field.Name}", problem));
            }
        }

        return failures;
    }

    private static string? Problem(BeginInputField field, JsonElement value) => field.Type switch
    {
        "text" or "paragraph" or "file" => value.ValueKind == JsonValueKind.String ? null : $"'{field.Name}' is text.",
        "number" => value.ValueKind == JsonValueKind.Number ? null : $"'{field.Name}' is a number.",
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : $"'{field.Name}' is true or false.",
        "dropdown" => value.ValueKind == JsonValueKind.String && field.Options.Contains(value.GetString()!, StringComparer.Ordinal)
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"'{field.Name}' is one of {string.Join(", ", field.Options)}."),
        _ => null,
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
