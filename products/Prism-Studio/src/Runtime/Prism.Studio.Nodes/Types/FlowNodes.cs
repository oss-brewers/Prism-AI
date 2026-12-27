using System.Collections.Frozen;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;
using Prism.Studio.Nodes.Execution;

namespace Prism.Studio.Nodes.Types;

/// <summary>A node type of the pack: its type id, and its executor made from the node and the wiring's services. Its descriptor is the built-in one
/// (L01, section 3), which the canvas library holds.</summary>
/// <param name="typeId">The node type.</param>
public abstract class FlowNodeFactory(string typeId) : IWorkflowNodeFactory
{
    /// <inheritdoc />
    public string TypeId { get; } = typeId ?? throw new ArgumentNullException(nameof(typeId));

    /// <inheritdoc />
    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Create(context.ExecutorId, node, context.Services);
    }

    /// <summary>The executor of one node.</summary>
    protected abstract NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services);

    /// <summary>The text of a property of a JSON object, or null.</summary>
    protected internal static string? Text(JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() : null;
}

/// <summary>
/// Begin (FR-AGT-010): the start of an agent canvas. Its mode is conversational, task or webhook; its form takes text,
/// paragraphs, a choice, numbers, booleans, files and JSON. It checks and coerces the run's input against the form,
/// seeds <c>sys</c> and <c>conv</c>, and writes the form's values, the query, the files, the mode and the greeting.
/// </summary>
public sealed class BeginNodeFactory() : FlowNodeFactory("begin")
{
    /// <summary>The code of a run whose input does not fit the form.</summary>
    public const string InputsInvalidCode = "begin.inputs_invalid";


    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var input = AgentRunInput.From(await execution.Context.ReadStateAsync<JsonElement>(RunInputExecutor.StateKey, RunInputExecutor.StateScope, cancellationToken).ConfigureAwait(false));
            var (values, failures) = BeginInputForm.Coerce(BeginInputForm.FieldsOf(execution.Inputs), input.Inputs);
            if (failures.Count > 0)
            {
                throw new NodeFailedException(InputsInvalidCode, $"The run's input does not fit the form: {string.Join(" ", failures.Select(failure => failure.Value))}");
            }

            var files = JsonSerializer.SerializeToElement(input.Files.Select(file => new { id = file.Id, name = file.Name, mediaType = file.MediaType, sizeBytes = file.SizeBytes }));
            var system = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["query"] = JsonSerializer.SerializeToElement(input.Query ?? string.Empty),
                ["user_id"] = JsonSerializer.SerializeToElement(input.UserId ?? string.Empty),
                ["session_id"] = JsonSerializer.SerializeToElement(input.Session?.ToString() ?? string.Empty),
                ["conversation_turns"] = JsonSerializer.SerializeToElement(input.ConversationTurns),
                ["files"] = files,
                ["history"] = JsonSerializer.SerializeToElement(input.History.Select(message => new { role = message.Role, content = message.Content })),
            };
            foreach (var (key, value) in system)
            {
                await execution.Variables.SetAsync(VariableScopes.System, key, value, cancellationToken).ConfigureAwait(false);
            }

            if (input.Variables.ValueKind == JsonValueKind.Object)
            {
                foreach (var variable in input.Variables.EnumerateObject())
                {
                    await execution.Variables.SetAsync(VariableScopes.Conversation, variable.Name, variable.Value, cancellationToken).ConfigureAwait(false);
                }
            }

            var outputs = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var value in values.EnumerateObject())
            {
                outputs[value.Name] = value.Value;
            }

            outputs["query"] = system["query"];
            outputs["files"] = files;
            outputs["mode"] = JsonSerializer.SerializeToElement(Text(execution.Inputs, "mode") ?? "conversational");
            outputs["greeting"] = JsonSerializer.SerializeToElement(Text(execution.Inputs, "greeting") ?? string.Empty);
            return NodeResult.WithOutputs(outputs);
        }
    }
}

/// <summary>
/// Message (FR-AGT-013): renders its text and streams it as the answer's content, in pieces; hands the run's caller the
/// files it names; writes the text as <c>text</c>. With <c>saveToMemory</c> it writes the exchange (the run's query and the
/// text) to the memories it names, tagged with the run's end user, agent and session (FR-MEM-006).
/// </summary>
public sealed class MessageNodeFactory() : FlowNodeFactory("message")
{
    /// <summary>The longest piece of text one content event carries.</summary>
    public const int PieceLength = 64;


    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    /// <summary>A text cut into pieces of at most <see cref="PieceLength"/> characters, at a space where one is near.</summary>
    public static IReadOnlyList<string> Pieces(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var pieces = new List<string>();
        var start = 0;
        while (start < text.Length)
        {
            var length = Math.Min(PieceLength, text.Length - start);
            if (start + length < text.Length && text.LastIndexOf(' ', start + length - 1, length, StringComparison.Ordinal) is var space && space > start)
            {
                length = space - start + 1;
            }

            pieces.Add(text.Substring(start, length));
            start += length;
        }

        return pieces;
    }

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly IServiceProvider _services = services;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var text = execution.Inputs.TryGetProperty("text", out var value) ? value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText() : string.Empty;
            foreach (var piece in Pieces(text))
            {
                await execution.Context.AddEventAsync(new AgentResponseUpdateEvent(Id, new AgentResponseUpdate(ChatRole.Assistant, piece)), cancellationToken).ConfigureAwait(false);
            }

            if (execution.Inputs.TryGetProperty("attachments", out var attachments) && attachments.ValueKind == JsonValueKind.Array)
            {
                foreach (var file in attachments.EnumerateArray().Where(file => Text(file, "name") is not null && Text(file, "blobKey") is not null))
                {
                    var size = file.TryGetProperty("sizeBytes", out var bytes) && bytes.ValueKind == JsonValueKind.Number ? bytes.GetInt64() : 0;
                    await execution.Context.AddEventAsync(new NodeAttachmentEvent(NodeId, Text(file, "name")!, Text(file, "mediaType") ?? "application/octet-stream", Text(file, "blobKey")!, size), cancellationToken).ConfigureAwait(false);
                }
            }

            return NodeResult.WithOutputs(new { text });
        }
    }
}

/// <summary>
/// Switch (FR-AGT-015): its cases in order, each a condition or a group of them; the run goes on by the port of the first
/// that holds, named after the case, or by <c>default</c>.
/// </summary>
public sealed class SwitchNodeFactory() : FlowNodeFactory("switch")
{
    /// <summary>The port when no case holds.</summary>
    public const string ElsePort = "else";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);


    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private static IEnumerable<JsonElement> Cases(JsonElement config) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty("cases", out var cases) && cases.ValueKind == JsonValueKind.Array
            ? cases.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object)
            : [];

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly JsonElement _config = node.Config;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            // Each case's rule as written: its operands are resolved here, against the run's variables. The first that holds is the port.
            foreach (var item in Cases(_config))
            {
                if (item.TryGetProperty("rule", out var rule) && await FlowRules.HoldsAsync(rule, execution.References, cancellationToken).ConfigureAwait(false))
                {
                    var name = Text(item, "name")!;
                    return new NodeResult(name) { Outputs = JsonSerializer.SerializeToElement(new { @case = name }) };
                }
            }

            return new NodeResult(ElsePort) { Outputs = JsonSerializer.SerializeToElement(new { @case = ElsePort }) };
        }
    }
}

/// <summary>
/// Text (FR-AGT-023): splits a text by one or more delimiters into <c>items</c>, or merges values into one text by a
/// template, which is the <c>text</c> as it renders.
/// </summary>
public sealed class TextNodeFactory() : FlowNodeFactory("text")
{
    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    /// <summary>A text split by the delimiters given (a new line when none), empty parts left out when asked.</summary>
    public static IReadOnlyList<string> Split(string text, IReadOnlyList<string> delimiters, bool removeEmpty)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(delimiters);
        if (text.Length == 0)
        {
            return [];
        }

        string[] separators = delimiters.Count == 0 ? ["\n"] : [.. delimiters.Where(delimiter => delimiter.Length > 0)];
        return text.Split(separators, removeEmpty ? StringSplitOptions.RemoveEmptyEntries : StringSplitOptions.None);
    }

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var text = execution.Inputs.TryGetProperty("text", out var value) ? value.ValueKind == JsonValueKind.String ? value.GetString()! : value.ValueKind == JsonValueKind.Null ? string.Empty : value.GetRawText() : string.Empty;
            if (Text(execution.Inputs, "operation") == "merge")
            {
                return new(NodeResult.WithOutputs(new { text }));
            }

            var delimiters = execution.Inputs.TryGetProperty("delimiters", out var given) && given.ValueKind == JsonValueKind.Array
                ? [.. given.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)]
                : new List<string>();
            var removeEmpty = execution.Inputs.TryGetProperty("removeEmpty", out var flag) && flag.ValueKind == JsonValueKind.True;
            return new(NodeResult.WithOutputs(new { items = Split(text, delimiters, removeEmpty) }));
        }
    }
}

/// <summary>
/// Variable assigner (FR-AGT-026): sets, appends to, adds to, subtracts from or clears conversation variables, and the
/// variables of the loop it is in, each change checked against the variable's type.
/// </summary>
public sealed class VariableAssignerNodeFactory() : FlowNodeFactory("variable-assigner")
{
    /// <summary>The code of a change the variable's type refuses, or of a loop variable outside a loop.</summary>
    public const string AssignmentInvalidCode = "variable.assignment_invalid";


    /// <summary>The scope and name of a variable written as <c>conv.&lt;name&gt;</c> or <c>loop.&lt;name&gt;</c>, or null.</summary>
    public static (string Scope, string Name)? Target(string variable)
    {
        ArgumentNullException.ThrowIfNull(variable);
        var dot = variable.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == variable.Length - 1)
        {
            return null;
        }

        var scope = variable[..dot];
        return scope is VariableScopes.Conversation or VariableScopes.Loop ? (scope, variable[(dot + 1)..]) : null;
    }

    /// <summary>
    /// A variable's value after an operation, or why the operation does not apply to it: add and subtract take numbers,
    /// append an array (or text, to which text is appended), set a value of the variable's type, and clear gives the
    /// type's empty value.
    /// </summary>
    public static (JsonElement? Value, string? Problem) Apply(string operation, JsonElement current, JsonElement? value, string? type)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var kind = type ?? KindOf(current);
        switch (operation)
        {
            case "set":
                return value is { } set && Fits(set, kind) ? (set, null) : (null, $"The value is not of the variable's type, {kind}.");
            case "clear":
                return (VariableStore.DefaultOf(kind), null);
            case "add" or "subtract":
                if (value is not { ValueKind: JsonValueKind.Number } amount || (current.ValueKind != JsonValueKind.Number && !IsMissing(current)) || kind is not (NodeValueTypes.Number or NodeValueTypes.Any))
                {
                    return (null, $"{operation} takes a number variable and a number.");
                }

                var start = current.ValueKind == JsonValueKind.Number ? current.GetDecimal() : 0m;
                return (JsonSerializer.SerializeToElement(operation == "add" ? start + amount.GetDecimal() : start - amount.GetDecimal()), null);
            case "append":
                if (value is not { } item)
                {
                    return (null, "append takes a value.");
                }

                if (current.ValueKind == JsonValueKind.String && kind == NodeValueTypes.String && item.ValueKind == JsonValueKind.String)
                {
                    return (JsonSerializer.SerializeToElement(current.GetString() + item.GetString()), null);
                }

                if ((current.ValueKind == JsonValueKind.Array || IsMissing(current)) && kind is NodeValueTypes.Array or NodeValueTypes.Any)
                {
                    var items = current.ValueKind == JsonValueKind.Array ? current.EnumerateArray().ToList() : [];
                    items.Add(item);
                    return (JsonSerializer.SerializeToElement(items), null);
                }

                return (null, $"append takes an array variable, or a text one and text.");
            default:
                return (null, $"'{operation}' is not an operation.");
        }
    }

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private static IEnumerable<JsonElement> Assignments(JsonElement config) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty("assignments", out var items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object)
            : [];

    private static bool IsMissing(JsonElement value) => value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null;

    private static string KindOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => NodeValueTypes.String,
        JsonValueKind.Number => NodeValueTypes.Number,
        JsonValueKind.True or JsonValueKind.False => NodeValueTypes.Boolean,
        JsonValueKind.Object => NodeValueTypes.Object,
        JsonValueKind.Array => NodeValueTypes.Array,
        _ => NodeValueTypes.Any,
    };

    private static bool Fits(JsonElement value, string type) => type == NodeValueTypes.Any || value.ValueKind == JsonValueKind.Null || KindOf(value) == type;

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly CanvasNodePlacement? _placement = services.GetService(typeof(CanvasNodePlacement)) as CanvasNodePlacement;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            foreach (var item in Assignments(execution.Inputs))
            {
                var variable = Text(item, "variable") ?? string.Empty;
                if (Target(variable) is not { } target)
                {
                    throw new NodeFailedException(AssignmentInvalidCode, $"'{variable}' is not a variable this node changes.");
                }

                string scope;
                string? type;
                if (target.Scope == VariableScopes.Loop)
                {
                    if (_placement?.LoopNodeId is not { } loop)
                    {
                        throw new NodeFailedException(AssignmentInvalidCode, $"'{variable}' is a loop variable, and the node is not in a loop.");
                    }

                    scope = VariableScopes.LoopOf(loop);
                    type = LoopVariableType(loop, target.Name);
                }
                else
                {
                    scope = VariableScopes.Conversation;
                    type = _placement?.Document.Variables.Conversation.FirstOrDefault(declared => declared.Key == target.Name)?.Type;
                }

                var current = await execution.Variables.GetAsync(scope, target.Name, cancellationToken).ConfigureAwait(false) ?? default;
                JsonElement? value = item.TryGetProperty("value", out var given) ? given : null;
                var (changed, problem) = Apply(Text(item, "operation") ?? string.Empty, current, value, type);
                if (problem is not null)
                {
                    throw new NodeFailedException(AssignmentInvalidCode, $"'{variable}': {problem}");
                }

                await execution.Variables.SetAsync(scope, target.Name, changed!.Value, cancellationToken).ConfigureAwait(false);
            }

            return NodeResult.Default;
        }

        // The type the loop declares for a variable in its configuration's variables, or null.
        private string? LoopVariableType(string loop, string name)
        {
            var holder = _placement?.Document.Nodes.Concat(_placement.Document.Nodes.SelectMany(Descendants)).FirstOrDefault(found => found.Id == loop);
            if (holder?.Config is not { ValueKind: JsonValueKind.Object } config || !config.TryGetProperty("variables", out var variables) || variables.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            return variables.EnumerateArray().Where(declared => Text(declared, "name") == name).Select(declared => Text(declared, "type")).FirstOrDefault();
        }

        private static IEnumerable<CanvasNode> Descendants(CanvasNode node) =>
            node.Body is { } body ? body.Nodes.Concat(body.Nodes.SelectMany(Descendants)) : [];
    }
}

/// <summary>
/// Variable aggregator (FR-AGT-027): the first of its sources that has a value, so that branches that end alike give one
/// output whichever of them ran; null when none has.
/// </summary>
public sealed class VariableAggregatorNodeFactory() : FlowNodeFactory("variable-aggregator")
{
    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    /// <summary>The first value that is not empty, or JSON null.</summary>
    public static JsonElement First(JsonElement sources) =>
        sources.ValueKind == JsonValueKind.Array && sources.EnumerateArray().FirstOrDefault(value => !RuleEvaluator.Compare(value, "is_empty", default)) is { ValueKind: not JsonValueKind.Undefined } found
            ? found
            : JsonSerializer.SerializeToElement<object?>(null);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken) =>
            new(NodeResult.WithOutputs(new { value = First(execution.Inputs.TryGetProperty("sources", out var sources) ? sources : default) }));
    }
}
