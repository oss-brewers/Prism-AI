using System.Text.Json;
using PrismRag.Abstractions.Agents;

namespace PrismRag.AI.Canvas;

/// <summary>
/// The compile-time checks of the references in a canvas's configurations (design document 04, section 4; FR-AGT-003):
/// each reference is well formed and names something that exists — a system variable, a declared conversation or
/// environment variable, a loop variable or item inside its container, or an output a node type declares — that node is
/// upstream of the one that reads it, and a reference that makes up a whole value has a type the field accepts. A template
/// is checked to parse. Each finding is a checklist item with the node's id and a stable code.
/// </summary>
public static class ReferenceValidator
{
    /// <summary>The issues of a document's references.</summary>
    public static IReadOnlyList<ValidationIssue> Validate(CanvasDocument document, NodeCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(catalog);
        var tree = new Tree(document);
        var issues = new List<ValidationIssue>();
        var mode = BeginMode(document);
        foreach (var (node, graph, container) in tree.All)
        {
            if (catalog.Find(node.Type, document.Kind) is not { } factory)
            {
                continue;
            }

            var visible = tree.Visible(node.Id);
            var check = new Check(document, catalog, tree, node, container, visible, mode, issues);
            check.Walk(ErrorPolicy.WithoutPolicy(node.Config), factory.Descriptor.ConfigSchema.Root, "config");
        }

        return issues;
    }

    /// <summary>The mode of the canvas's Begin node: <c>conversational</c> unless its configuration says otherwise.</summary>
    public static string BeginMode(CanvasDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var begin = document.Nodes.FirstOrDefault(node => node.Type == PipelineNodeTypes.Begin);
        return begin is not null && begin.Config.ValueKind == JsonValueKind.Object && begin.Config.TryGetProperty("mode", out var mode) && mode.ValueKind == JsonValueKind.String
            ? mode.GetString()!
            : BeginModes.Conversational;
    }

    /// <summary>True when a value of one type may fill a field whose schema accepts the other.</summary>
    public static bool Accepts(string? fieldType, string valueType) => fieldType switch
    {
        null => true,
        _ when valueType == NodeValueTypes.Any => true,
        "string" => valueType is NodeValueTypes.String or NodeValueTypes.Number or NodeValueTypes.Boolean,
        "number" or "integer" => valueType == NodeValueTypes.Number,
        "boolean" => valueType == NodeValueTypes.Boolean,
        "object" => valueType == NodeValueTypes.Object,
        "array" => valueType == NodeValueTypes.Array,
        _ => false,
    };

    // Every node of the document, the graph it is in and the container whose body holds it.
    private sealed class Tree
    {
        private readonly Dictionary<string, (CanvasNode Node, CanvasGraph Graph, CanvasNode? Container)> _nodes = new(StringComparer.Ordinal);

        public Tree(CanvasDocument document) => Add(document.Graph, null);

        public IEnumerable<(CanvasNode Node, CanvasGraph Graph, CanvasNode? Container)> All => _nodes.Values;

        public bool Contains(string nodeId) => _nodes.ContainsKey(nodeId);

        public CanvasNode? ContainerOf(string nodeId) => _nodes.TryGetValue(nodeId, out var found) ? found.Container : null;

        // The nodes whose outputs a node can read: those upstream of it in its graph, and those upstream of each container
        // that holds it. The nodes of a body are not visible outside it.
        public HashSet<string> Visible(string nodeId)
        {
            var visible = new HashSet<string>(StringComparer.Ordinal);
            var current = nodeId;
            while (_nodes.TryGetValue(current, out var entry))
            {
                visible.UnionWith(Upstream(current, entry.Graph));
                if (entry.Container is null)
                {
                    break;
                }

                current = entry.Container.Id;
            }

            visible.Remove(nodeId);
            return visible;
        }

        private void Add(CanvasGraph graph, CanvasNode? container)
        {
            foreach (var node in graph.Nodes)
            {
                _nodes.TryAdd(node.Id, (node, graph, container));
                if (node.Body is { } body)
                {
                    Add(body, node);
                }
            }
        }

        private static HashSet<string> Upstream(string nodeId, CanvasGraph graph)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            var waiting = new Queue<string>([nodeId]);
            while (waiting.TryDequeue(out var current))
            {
                foreach (var edge in graph.Edges.Where(edge => edge.To == current && found.Add(edge.From)))
                {
                    waiting.Enqueue(edge.From);
                }
            }

            found.Remove(nodeId);
            return found;
        }
    }

    private sealed class Check(CanvasDocument document, NodeCatalog catalog, Tree tree, CanvasNode node, CanvasNode? container, HashSet<string> visible, string mode, List<ValidationIssue> issues)
    {
        public void Walk(JsonElement value, JsonElement? schema, string path)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in value.EnumerateObject())
                    {
                        Walk(property.Value, Property(schema, property.Name), $"{path}.{property.Name}");
                    }

                    break;
                case JsonValueKind.Array:
                    var index = 0;
                    foreach (var item in value.EnumerateArray())
                    {
                        Walk(item, Items(schema), $"{path}[{index++}]");
                    }

                    break;
                case JsonValueKind.String:
                    Text(value.GetString()!, schema, path);
                    break;
            }
        }

        private void Text(string text, JsonElement? schema, string path)
        {
            var parsed = ReferenceParser.Parse(text);
            if (!parsed.IsTemplate)
            {
                return;
            }

            foreach (var error in parsed.Errors)
            {
                Add(CanvasIssueCodes.ReferenceMalformed, $"{path}: the reference at position {error.Position} is malformed: {error.Message}");
            }

            if (parsed.Errors.Count == 0 && parsed.Whole is null && TemplateRenderer.Check(text) is [var fault, ..])
            {
                Add(CanvasIssueCodes.TemplateInvalid, $"{path}: {fault}");
            }

            foreach (var reference in parsed.References)
            {
                var type = TypeOf(reference, path);
                if (type is not null && ReferenceEquals(reference, parsed.Whole) && !Accepts(FieldType(schema), type))
                {
                    Add(CanvasIssueCodes.ReferenceTypeMismatch, $"{path}: {reference} is of the type {type}, which the field, of the type {FieldType(schema)}, does not accept.");
                }
            }
        }

        // The type of what a reference names, or null when it names nothing (an issue is then added).
        private string? TypeOf(VariableReference reference, string path)
        {
            var deep = reference.Path.Count > 1;
            switch (reference.Root)
            {
                case VariableScopes.System:
                    if (reference.Name is not { } system || !VariableScopes.SystemVariables.TryGetValue(system, out var systemType))
                    {
                        return Unknown(reference, path, "is not a system variable");
                    }

                    if (mode != BeginModes.Conversational && system is "history" or "conversation_turns")
                    {
                        Add(CanvasIssueCodes.BeginMode, $"{path}: {reference} has no value when Begin's mode is '{mode}', which has no conversation.");
                    }

                    return deep ? NodeValueTypes.Any : systemType;
                case VariableScopes.Conversation:
                    var declared = document.Variables.Conversation.FirstOrDefault(variable => variable.Key == reference.Name);
                    return declared is null ? Unknown(reference, path, "is not a declared conversation variable") : deep ? NodeValueTypes.Any : declared.Type;
                case VariableScopes.Environment:
                    return document.Variables.Environment.Any(variable => variable.Key == reference.Name) && !deep
                        ? NodeValueTypes.String
                        : Unknown(reference, path, "is not a declared environment variable");
                case VariableScopes.Loop or VariableScopes.Item:
                    return Body(reference, path);
                default:
                    return Output(reference, path);
            }
        }

        private string? Body(VariableReference reference, string path)
        {
            var scope = reference.Root;
            var holder = container;
            while (holder is not null && catalog.Find(holder.Type, document.Kind)?.Descriptor.BodyScope != scope)
            {
                holder = tree.ContainerOf(holder.Id);
            }

            if (holder is null)
            {
                Add(CanvasIssueCodes.ReferenceScope, $"{path}: {reference} can be used only inside the body of {(scope == VariableScopes.Loop ? "a loop" : "an iteration")}.");
                return null;
            }

            var descriptor = catalog.Find(holder.Type, document.Kind)!.Descriptor;
            if (scope == VariableScopes.Item)
            {
                var item = descriptor.BodyValues.FirstOrDefault(value => value.Name == VariableScopes.ItemKey);
                return reference.Path.Count == 0 && item is not null ? item.Type : NodeValueTypes.Any;
            }

            var declared = descriptor.BodyValues.FirstOrDefault(value => value.Name == reference.Name)?.Type ?? ConfiguredLoopVariable(holder, reference.Name);
            return declared is null
                ? Unknown(reference, path, $"is not a variable of the loop '{holder.Id}'")
                : reference.Path.Count > 1 ? NodeValueTypes.Any : declared;
        }

        private string? Output(VariableReference reference, string path)
        {
            if (!tree.Contains(reference.Root))
            {
                return Unknown(reference, path, $"names no node: there is no node '{reference.Root}'");
            }

            if (!visible.Contains(reference.Root))
            {
                Add(CanvasIssueCodes.ReferenceNotUpstream, $"{path}: {reference} reads the node '{reference.Root}', which does not run before '{node.Id}'; a node reads only the outputs of nodes upstream of it.");
                return null;
            }

            var source = tree.All.First(entry => entry.Node.Id == reference.Root).Node;
            if (catalog.Find(source.Type, document.Kind) is not { } factory)
            {
                return null;
            }

            // Begin writes the values of its form as outputs of their fields' names, besides those its type declares.
            var output = factory.Descriptor.OutputValues.FirstOrDefault(value => value.Name == reference.Name)
                ?? (source.Type == PipelineNodeTypes.Begin && BeginInputForm.Fields(document).FirstOrDefault(field => field.Name == reference.Name) is { } field ? new NodeValue(field.Name, BeginInputForm.ValueTypeOf(field.Type)) : null);
            if (output is null)
            {
                Add(CanvasIssueCodes.ReferenceOutputMissing, $"{path}: {reference} names an output the node '{source.Id}' ({source.Type}) does not have; it has {Outputs(factory.Descriptor)}.");
                return null;
            }

            return reference.Path.Count > 1 ? NodeValueTypes.Any : output.Type;
        }

        private string? Unknown(VariableReference reference, string path, string why)
        {
            Add(CanvasIssueCodes.ReferenceUnknown, $"{path}: {reference} {why}.");
            return null;
        }

        private void Add(string code, string message) => issues.Add(new ValidationIssue(node.Id, IssueSeverity.Error, code, message));

        private static string Outputs(NodeDescriptor descriptor) =>
            descriptor.OutputValues.Count == 0 ? "none" : string.Join(", ", descriptor.OutputValues.Select(value => $"'{value.Name}'"));

        // A loop variable the loop's own configuration declares: "variables": [{ "name": …, "type": … }].
        private static string? ConfiguredLoopVariable(CanvasNode loop, string? name)
        {
            if (name is null || loop.Config.ValueKind != JsonValueKind.Object || !loop.Config.TryGetProperty("variables", out var variables) || variables.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var variable in variables.EnumerateArray())
            {
                if (variable.ValueKind == JsonValueKind.Object && variable.TryGetProperty("name", out var key) && key.ValueKind == JsonValueKind.String && key.GetString() == name)
                {
                    return variable.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String ? type.GetString() : NodeValueTypes.Any;
                }
            }

            return null;
        }

        private static JsonElement? Property(JsonElement? schema, string name) =>
            schema is { ValueKind: JsonValueKind.Object } found && found.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(name, out var property)
                ? property
                : null;

        private static JsonElement? Items(JsonElement? schema) =>
            schema is { ValueKind: JsonValueKind.Object } found && found.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object ? items : null;

        // The one type a field's schema names, or null when it names none or several.
        private static string? FieldType(JsonElement? schema) =>
            schema is { ValueKind: JsonValueKind.Object } found && found.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String ? type.GetString() : null;
    }
}

/// <summary>The modes of an agent canvas's Begin node (FR-AGT-010).</summary>
public static class BeginModes
{
    /// <summary>A conversation: each run is a turn, with history and conversation variables.</summary>
    public const string Conversational = "conversational";

    /// <summary>A task: one run from a filled-in form, with no conversation.</summary>
    public const string Task = "task";

    /// <summary>A webhook call: one run from an HTTP request, with no conversation.</summary>
    public const string Webhook = "webhook";

    /// <summary>The modes there are.</summary>
    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal) { Conversational, Task, Webhook };
}
