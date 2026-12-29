using System.Collections.Frozen;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.AI.Canvas;
using PrismRag.Memory.Contracts;
using ValidationIssue = PrismRag.Abstractions.Common.ValidationIssue;

namespace PrismRag.Plugins.Nodes;

/// <summary>A node type of this plugin: its descriptor, and its executor made from the node and the compiler's services.</summary>
/// <param name="descriptor">What the type is.</param>
public abstract class FlowNodeFactory(NodeDescriptor descriptor) : IWorkflowNodeFactory
{
    /// <inheritdoc />
    public NodeDescriptor Descriptor { get; } = descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    /// <inheritdoc />
    public virtual ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => ValidationOutcome.Valid;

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
public sealed class BeginNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = PipelineNodeTypes.Begin,
    DisplayName = "Begin",
    Category = NodeCategory.Agent,
    Description = "Starts the agent: its mode, its greeting and the form a run is started with.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "mode":{"type":"string","enum":["conversational","task","webhook"],"title":"Mode"},
          "greeting":{"type":"string","title":"Greeting"},
          "inputs":{"type":"array","title":"Form","items":{"type":"object","properties":{
            "name":{"type":"string"},"label":{"type":"string"},
            "type":{"type":"string","enum":["text","paragraph","dropdown","number","boolean","file","json"]},
            "required":{"type":"boolean"},"options":{"type":"array","items":{"type":"string"}}},
            "required":["name","type"]}}
        },"additionalProperties":false}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    OutputValues =
    [
        new NodeValue("query", NodeValueTypes.String, "The user's message."),
        new NodeValue("files", NodeValueTypes.Array, "The files of the run."),
        new NodeValue("mode", NodeValueTypes.String, "conversational, task or webhook."),
        new NodeValue("greeting", NodeValueTypes.String, "The greeting."),
    ],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["modes"] = string.Join(",", BeginModes.All.Order(StringComparer.Ordinal)), ["icon"] = "play" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <summary>The code of a run whose input does not fit the form.</summary>
    public const string InputsInvalidCode = "begin.inputs_invalid";

    /// <inheritdoc />
    public override ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph)
    {
        ArgumentNullException.ThrowIfNull(node);
        var fields = BeginInputForm.FieldsOf(node.Config);
        var issues = fields.GroupBy(field => field.Name, StringComparer.Ordinal).Where(group => group.Count() > 1)
            .Select(group => new ValidationIssue("inputs", $"Two fields of the form are called '{group.Key}'."))
            .Concat(fields.Where(field => field.Type == "dropdown" && field.Options.Count == 0).Select(field => new ValidationIssue("inputs", $"The choice '{field.Name}' has no options.")))
            .Concat(fields.Where(field => Descriptor.OutputValues.Any(value => value.Name == field.Name)).Select(field => new ValidationIssue("inputs", $"A field cannot be called '{field.Name}', which Begin writes itself.")))
            .ToArray();
        return issues.Length == 0 ? ValidationOutcome.Valid : ValidationOutcome.Invalid(issues);
    }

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
            outputs["mode"] = JsonSerializer.SerializeToElement(Text(execution.Inputs, "mode") ?? BeginModes.Conversational);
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
public sealed class MessageNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = "message",
    DisplayName = "Message",
    Category = NodeCategory.Agent,
    Description = "Answers with a text, which may hold references, and files.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "text":{"type":"string","title":"Text"},
          "attachments":{"type":"array","title":"Files","items":{"type":"object","properties":{
            "name":{"type":"string"},"mediaType":{"type":"string"},"blobKey":{"type":"string"},"sizeBytes":{"type":"integer"}},
            "required":["name","blobKey"]}},
          "saveToMemory":{"type":"boolean","title":"Save to memory"},
          "memories":{"type":"array","title":"Memories","items":{"type":"string"},"x-prismrag-resource":"memory"}
        },"required":["text"]}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    OutputValues = [new NodeValue("text", NodeValueTypes.String, "The text sent.")],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "message" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <summary>The longest piece of text one content event carries.</summary>
    public const int PieceLength = 64;

    /// <inheritdoc />
    public override ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (MemoryCalls.MemoriesProblem(node.Config, "memories") is { } problem)
        {
            return ValidationOutcome.Invalid([new ValidationIssue("memories", problem)]);
        }

        return node.Config.ValueKind == JsonValueKind.Object && node.Config.TryGetProperty("saveToMemory", out var save) && save.ValueKind == JsonValueKind.True && ModelCalls.Texts(node.Config, "memories").Count == 0
            ? ValidationOutcome.Invalid([new ValidationIssue("memories", "Choose the memories to save the message to.")])
            : ValidationOutcome.Valid;
    }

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

            if (ModelCalls.Flag(execution.Inputs, "saveToMemory", false) && MemoryCalls.Memories(execution.Inputs, "memories") is { Count: > 0 } memories && !string.IsNullOrWhiteSpace(text))
            {
                var (endUser, agent, session) = await MemoryCalls.IdentityAsync(execution, cancellationToken).ConfigureAwait(false);
                var query = await execution.Variables.GetAsync(VariableScopes.System, "query", cancellationToken).ConfigureAwait(false) is { ValueKind: JsonValueKind.String } asked ? asked.GetString() : null;
                var exchange = new List<MemoryMessageInput>();
                if (!string.IsNullOrWhiteSpace(query))
                {
                    exchange.Add(new MemoryMessageInput(MemoryRoles.User, query) { EndUser = endUser, AgentId = agent, SessionId = session });
                }

                exchange.Add(new MemoryMessageInput(MemoryRoles.Assistant, text) { EndUser = endUser, AgentId = agent, SessionId = session });
                await using var scope = ModelCalls.Scope(_services);
                await MemoryCalls.WriteAsync(MemoryCalls.Service(scope.ServiceProvider), memories, exchange, cancellationToken).ConfigureAwait(false);
            }

            return NodeResult.WithOutputs(new { text });
        }
    }
}

/// <summary>
/// Await response (FR-AGT-014): suspends the run with a question, free text or a form (a JSON Schema), and writes the
/// reply as <c>answer</c>; a reply that does not meet the form is refused before the run moves.
/// </summary>
public sealed class AwaitResponseNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = "await-response",
    DisplayName = "Await response",
    Category = NodeCategory.Agent,
    Description = "Asks the user, and waits for the answer.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "prompt":{"type":"string","title":"Question"},
          "schema":{"type":"object","title":"Form"}
        },"required":["prompt"]}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    OutputValues = [new NodeValue("answer", NodeValueTypes.Any, "The reply: text, or the form's values.")],
    RequestPorts = [NodeRequestKinds.Input],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "pause" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <summary>The code of a reply that does not meet the form.</summary>
    public const string ReplyInvalidCode = "await.reply_invalid";

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var question = execution.Inputs.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.Object
                ? JsonSerializer.SerializeToElement(new { prompt = Text(execution.Inputs, "prompt"), schema })
                : JsonSerializer.SerializeToElement(new { prompt = Text(execution.Inputs, "prompt") });
            return execution.AskAsync(NodeRequestKinds.Input, question, cancellationToken);
        }

        protected override ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken)
        {
            if (execution.Inputs.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.Object && JsonSchemaChecker.Check(schema, reply) is [_, ..] faults)
            {
                throw new NodeFailedException(ReplyInvalidCode, $"The reply does not meet the form: {string.Join(" ", faults)}");
            }

            return new(NodeResult.WithOutputs(new { answer = reply }));
        }
    }
}

/// <summary>
/// Switch (FR-AGT-015): its cases in order, each a condition or a group of them; the run goes on by the port of the first
/// that holds, named after the case, or by <c>default</c>.
/// </summary>
public sealed class SwitchNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = "switch",
    DisplayName = "Switch",
    Category = NodeCategory.Agent,
    Description = "Goes on by the first case whose condition holds, or by default.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "cases":{"type":"array","title":"Cases","items":{"type":"object","properties":{
            "name":{"type":"string"},"condition":{"type":"object"}},"required":["name","condition"]}}
        },"required":["cases"]}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    ConfiguredOutputs = "cases",
    OutputValues = [new NodeValue("case", NodeValueTypes.String, "The case that held, or default.")],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "branch" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public override ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph)
    {
        ArgumentNullException.ThrowIfNull(node);
        var issues = new List<ValidationIssue>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in Cases(node.Config))
        {
            var name = Text(item, "name") ?? string.Empty;
            if (name.Length == 0)
            {
                issues.Add(new ValidationIssue("cases", "A case has no name, which its port takes."));
            }
            else if (name is CanvasEdge.DefaultPort or "error" || !names.Add(name))
            {
                issues.Add(new ValidationIssue("cases", $"The case '{name}' is a name taken by another case or by a port of every node."));
            }

            if (Condition(item) is null)
            {
                issues.Add(new ValidationIssue("cases", $"The case '{name}' has no condition the Switch reads."));
            }
        }

        return issues.Count == 0 ? ValidationOutcome.Valid : ValidationOutcome.Invalid([.. issues]);
    }

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private static IEnumerable<JsonElement> Cases(JsonElement config) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty("cases", out var cases) && cases.ValueKind == JsonValueKind.Array
            ? cases.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object)
            : [];

    private static ConditionNode? Condition(JsonElement item) =>
        item.TryGetProperty("condition", out var condition) ? ConditionOf(condition) : null;

    /// <summary>A condition or group of conditions as written in a configuration, or null when it is not one; the Loop's <c>until</c> is read the same way.</summary>
    public static ConditionNode? ConditionOf(JsonElement condition)
    {
        if (condition.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        try
        {
            return condition.Deserialize<ConditionNode>(_json);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            // The configuration's references are resolved already, so a condition's values are what they compare.
            foreach (var item in Cases(execution.Inputs))
            {
                if (Condition(item) is { } condition && await ConditionEvaluator.EvaluateAsync(condition, (value, _) => new(value), cancellationToken).ConfigureAwait(false))
                {
                    var name = Text(item, "name")!;
                    return new NodeResult(name) { Outputs = JsonSerializer.SerializeToElement(new { @case = name }) };
                }
            }

            return NodeResult.WithOutputs(new { @case = CanvasEdge.DefaultPort });
        }
    }
}

/// <summary>
/// Text (FR-AGT-023): splits a text by one or more delimiters into <c>items</c>, or merges values into one text by a
/// template, which is the <c>text</c> as it renders.
/// </summary>
public sealed class TextNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = "text",
    DisplayName = "Text",
    Category = NodeCategory.Agent,
    Description = "Splits a text by delimiters, or merges values into a text by a template.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "operation":{"type":"string","enum":["split","merge"],"title":"Operation"},
          "text":{"type":"string","title":"Text"},
          "delimiters":{"type":"array","items":{"type":"string"},"title":"Delimiters"},
          "removeEmpty":{"type":"boolean","title":"Leave out empty parts"}
        },"required":["operation","text"]}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    OutputValues = [new NodeValue("items", NodeValueTypes.Array, "The parts of a split."), new NodeValue("text", NodeValueTypes.String, "The merged text.")],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "text" }.ToFrozenDictionary(StringComparer.Ordinal),
})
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
public sealed class VariableAssignerNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = "variable-assigner",
    DisplayName = "Variable assigner",
    Category = NodeCategory.Agent,
    Description = "Changes conversation and loop variables.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "assignments":{"type":"array","title":"Changes","items":{"type":"object","properties":{
            "variable":{"type":"string"},
            "operation":{"type":"string","enum":["set","append","add","subtract","clear"]},
            "value":{}},"required":["variable","operation"]}}
        },"required":["assignments"]}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "variable" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <summary>The code of a change the variable's type refuses, or of a loop variable outside a loop.</summary>
    public const string AssignmentInvalidCode = "variable.assignment_invalid";

    /// <inheritdoc />
    public override ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph)
    {
        ArgumentNullException.ThrowIfNull(node);
        var issues = Assignments(node.Config)
            .Where(item => Text(item, "variable") is not { } variable || Target(variable) is null)
            .Select(item => new ValidationIssue("assignments", $"'{Text(item, "variable")}' is not a variable this node changes; write conv.<name> or loop.<name>."))
            .ToArray();
        return issues.Length == 0 ? ValidationOutcome.Valid : ValidationOutcome.Invalid(issues);
    }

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
public sealed class VariableAggregatorNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = "variable-aggregator",
    DisplayName = "Variable aggregator",
    Category = NodeCategory.Agent,
    Description = "Takes the first value that the branch which ran gave.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "sources":{"type":"array","title":"Sources","items":{}}
        },"required":["sources"]}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    OutputValues = [new NodeValue("value", NodeValueTypes.Any, "The first value given.")],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "merge" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    /// <summary>The first value that is not empty, or JSON null.</summary>
    public static JsonElement First(JsonElement sources) =>
        sources.ValueKind == JsonValueKind.Array && sources.EnumerateArray().FirstOrDefault(value => !ConditionEvaluator.IsEmpty(value)) is { ValueKind: not JsonValueKind.Undefined } found
            ? found
            : JsonSerializer.SerializeToElement<object?>(null);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken) =>
            new(NodeResult.WithOutputs(new { value = First(execution.Inputs.TryGetProperty("sources", out var sources) ? sources : default) }));
    }
}
