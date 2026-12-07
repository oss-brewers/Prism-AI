using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Agents.ObjectModel;
using Microsoft.Agents.ObjectModel.Yaml;
using PrismRag.AI.Canvas;

namespace PrismRag.Adapters.Declarative;

/// <summary>
/// What a conversion could not carry over: the element (a node of the canvas, or an action of the declarative workflow),
/// the construct (a node type, an action kind, a setting or an expression) and what happened to it.
/// </summary>
/// <param name="Element">The id of the node or the action.</param>
/// <param name="Construct">The construct, such as <c>agent</c>, <c>ConditionGroup</c> or <c>attachments</c>.</param>
/// <param name="Message">What was not carried over, and why.</param>
public sealed record DeclarativeIssue(string Element, string Construct, string Message);

/// <summary>A canvas made from a declarative workflow, and what the conversion left out.</summary>
/// <param name="Canvas">The canvas, or null when the document is not a declarative workflow.</param>
/// <param name="Issues">What was not carried over.</param>
public sealed record DeclarativeImport(CanvasDocument? Canvas, IReadOnlyList<DeclarativeIssue> Issues);

/// <summary>A declarative workflow made from a canvas, and what the conversion left out.</summary>
/// <param name="Yaml">The workflow, in the framework's YAML.</param>
/// <param name="Issues">What was not carried over.</param>
public sealed record DeclarativeExport(string Yaml, IReadOnlyList<DeclarativeIssue> Issues);

/// <summary>
/// Converts between an agent canvas and the framework's declarative workflow format (ADR-010, design document 04,
/// section 10), for interoperability; the canvas stays the storage format. The supported subset is a conversation that
/// runs one step after another:
/// <list type="table">
/// <listheader><term>Canvas</term><description>Declarative workflow</description></listheader>
/// <item><term>Begin, conversational, without greeting or form</term><description>the trigger <c>OnConversationStart</c></description></item>
/// <item><term>Message with a text</term><description><c>SendActivity</c></description></item>
/// <item><term>Variable assigner, each change a <c>set</c></term><description>one <c>SetVariable</c> a change</description></item>
/// <item><term>Await response with a question and no form</term><description><c>Question</c> into <c>Local.&lt;node&gt;_answer</c> as text</description></item>
/// <item><term>The end of the chain</term><description>the end of the actions (an <c>EndConversation</c> at the end is accepted)</description></item>
/// </list>
/// References map as <c>{{sys.query}}</c> ↔ <c>System.LastMessage.Text</c>, <c>{{conv.x}}</c> ↔ <c>Local.x</c> and
/// <c>{{ask.answer}}</c> ↔ the <c>Local</c> variable the question <c>ask</c> fills; in texts as <c>{…}</c>, in values as
/// <c>=…</c> expressions. Everything else — another node type or action kind, a branch, a container, a setting without a
/// counterpart, a template with filters or tags, a Power Fx expression beyond a reference — is left out and reported.
/// </summary>
public static partial class DeclarativeInterop
{
    /// <summary>The id the trigger of an exported workflow gets.</summary>
    public const string TriggerId = "prismrag_canvas";

    private const string Begin = "begin";
    private const string MessageType = "message";
    private const string AssignerType = "variable-assigner";
    private const string AwaitType = "await-response";
    private const string AnswerSuffix = "_answer";

    // ---- Export ------------------------------------------------------------------------------------------------------

    /// <summary>The declarative workflow of a canvas: the chain from Begin along the default ports, with what it left out.</summary>
    public static DeclarativeExport Export(CanvasDocument canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        var issues = new List<DeclarativeIssue>();
        var actions = new List<Dictionary<string, object?>>();
        if (canvas.Kind != CanvasKind.Agent)
        {
            issues.Add(new DeclarativeIssue(string.Empty, "pipeline", "An ingestion pipeline has no declarative counterpart; only agent canvases are exported."));
            return new DeclarativeExport(Yaml([]), issues);
        }

        var nodes = canvas.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        var begin = canvas.Nodes.FirstOrDefault(node => node.Type == Begin);
        if (begin is null)
        {
            issues.Add(new DeclarativeIssue(string.Empty, Begin, "The canvas has no Begin node, so there is no chain to export."));
            return new DeclarativeExport(Yaml([]), issues);
        }

        ExportBegin(begin, issues);
        var answers = canvas.Nodes.Where(node => node.Type == AwaitType).Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal) { begin.Id };
        var current = begin;
        while (Next(canvas, current, issues) is { } nextId)
        {
            if (!visited.Add(nextId) || !nodes.TryGetValue(nextId, out var node))
            {
                issues.Add(new DeclarativeIssue(nextId, "cycle", "The chain returns to a node it has passed; the loop is not exported."));
                break;
            }

            ExportNode(node, answers, actions, issues);
            current = node;
        }

        foreach (var left in canvas.Nodes.Where(node => !visited.Contains(node.Id)))
        {
            issues.Add(new DeclarativeIssue(left.Id, left.Type, "The node is not on the chain from Begin along the default ports, so it is not exported."));
        }

        return new DeclarativeExport(Yaml(actions), issues);
    }

    private static void ExportBegin(CanvasNode begin, List<DeclarativeIssue> issues)
    {
        var config = begin.Config;
        if (Text(config, "mode") is { } mode && mode != "conversational")
        {
            issues.Add(new DeclarativeIssue(begin.Id, "mode", $"A {mode} agent is exported as a conversation started by the user's message."));
        }

        if (Text(config, "greeting") is { Length: > 0 })
        {
            issues.Add(new DeclarativeIssue(begin.Id, "greeting", "The greeting has no counterpart in the trigger and is left out."));
        }

        if (config.ValueKind == JsonValueKind.Object && config.TryGetProperty("inputs", out var inputs) && inputs.ValueKind == JsonValueKind.Array && inputs.GetArrayLength() > 0)
        {
            issues.Add(new DeclarativeIssue(begin.Id, "inputs", "The form of a run has no counterpart and is left out."));
        }
    }

    // The node the chain goes to from a node: its one edge on the default port.
    private static string? Next(CanvasDocument canvas, CanvasNode node, List<DeclarativeIssue> issues)
    {
        var edges = canvas.Edges.Where(edge => edge.From == node.Id).ToList();
        foreach (var other in edges.Where(edge => edge.SourcePort != CanvasEdge.DefaultPort))
        {
            issues.Add(new DeclarativeIssue(node.Id, "branch", $"The edge from port '{other.SourcePort}' to '{other.To}' is a branch; only the chain along the default ports is exported."));
        }

        var onward = edges.Where(edge => edge.SourcePort == CanvasEdge.DefaultPort).ToList();
        foreach (var extra in onward.Skip(1))
        {
            issues.Add(new DeclarativeIssue(node.Id, "branch", $"The node has more than one next node; the edge to '{extra.To}' is not exported."));
        }

        return onward.FirstOrDefault()?.To;
    }

    private static void ExportNode(CanvasNode node, HashSet<string> answers, List<Dictionary<string, object?>> actions, List<DeclarativeIssue> issues)
    {
        var config = node.Config;
        switch (node.Type)
        {
            case MessageType:
                Unmapped(node, ["text"], issues);
                actions.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["kind"] = "SendActivity",
                    ["id"] = node.Id,
                    ["activity"] = ToActivityText(Text(config, "text") ?? string.Empty, node.Id, answers, issues),
                });
                break;
            case AssignerType:
                Unmapped(node, ["assignments"], issues);
                var assignments = config.ValueKind == JsonValueKind.Object && config.TryGetProperty("assignments", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().ToList() : [];
                for (var index = 0; index < assignments.Count; index++)
                {
                    if (ExportAssignment(node.Id, assignments[index], answers, issues) is { } assignment)
                    {
                        assignment["id"] = assignments.Count == 1 ? node.Id : $"{node.Id}__{index + 1}";
                        actions.Add(assignment);
                    }
                }

                break;
            case AwaitType:
                Unmapped(node, ["prompt"], issues);
                if (config.ValueKind == JsonValueKind.Object && config.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.Object)
                {
                    issues.Add(new DeclarativeIssue(node.Id, "schema", "The form of the question has no counterpart; the answer is asked for as text."));
                }

                actions.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["kind"] = "Question",
                    ["id"] = node.Id,
                    ["alwaysPrompt"] = true,
                    ["property"] = $"Local.{node.Id}{AnswerSuffix}",
                    ["prompt"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["kind"] = "Message",
                        ["text"] = new List<object?> { ToActivityText(Text(config, "prompt") ?? string.Empty, node.Id, answers, issues) },
                    },
                    ["entity"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["kind"] = "StringPrebuiltEntity" },
                });
                break;
            default:
                issues.Add(new DeclarativeIssue(node.Id, node.Type, $"The node type '{node.Type}' has no counterpart in the supported subset and is left out."));
                break;
        }
    }

    private static Dictionary<string, object?>? ExportAssignment(string nodeId, JsonElement assignment, HashSet<string> answers, List<DeclarativeIssue> issues)
    {
        var variable = Text(assignment, "variable") ?? string.Empty;
        var operation = Text(assignment, "operation") ?? "set";
        if (operation != "set" || !variable.StartsWith("conv.", StringComparison.Ordinal))
        {
            issues.Add(new DeclarativeIssue(nodeId, operation, $"The change '{operation}' of '{variable}' has no counterpart; only setting a conversation variable is exported."));
            return null;
        }

        object? value;
        if (!assignment.TryGetProperty("value", out var given) || given.ValueKind == JsonValueKind.Null)
        {
            issues.Add(new DeclarativeIssue(nodeId, "value", $"The change of '{variable}' has no value, which is not exported."));
            value = null;
        }
        else if (given.ValueKind == JsonValueKind.String)
        {
            var text = given.GetString()!;
            if (WholeReference().Match(text) is { Success: true } whole)
            {
                value = ToExpression(whole.Groups["scope"].Value, whole.Groups["name"].Value, nodeId, answers, issues) is { } expression ? "=" + expression : null;
            }
            else if (text.Contains("{{", StringComparison.Ordinal) || text.Contains("{%", StringComparison.Ordinal))
            {
                issues.Add(new DeclarativeIssue(nodeId, "template", $"The value of '{variable}' is a template; only a single reference or a literal is exported."));
                value = null;
            }
            else
            {
                // A literal that starts with '=' would be read as an expression: it is written as a Power Fx text instead.
                value = text.StartsWith('=') ? "=\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
            }
        }
        else if (given.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
        {
            value = given.ValueKind == JsonValueKind.Number ? given.GetDouble() : given.GetBoolean();
        }
        else
        {
            issues.Add(new DeclarativeIssue(nodeId, "value", $"The value of '{variable}' is an object or a list, which is not exported."));
            value = null;
        }

        return value is null ? null : new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kind"] = "SetVariable",
            ["variable"] = "Local." + variable["conv.".Length..],
            ["value"] = value,
        };
    }

    // A template as the text of an activity: its simple references as {…}; a template with more than references is left as it is and reported.
    private static string ToActivityText(string template, string nodeId, HashSet<string> answers, List<DeclarativeIssue> issues)
    {
        if (template.Contains("{%", StringComparison.Ordinal))
        {
            issues.Add(new DeclarativeIssue(nodeId, "template", "The text uses template tags, which have no counterpart; it is exported as it is."));
        }

        var text = Reference().Replace(template, match =>
        {
            if (ToExpression(match.Groups["scope"].Value, match.Groups["name"].Value, nodeId, answers, issues) is { } expression)
            {
                return "{" + expression + "}";
            }

            return match.Value;
        });
        if (Reference().Replace(text, string.Empty).Contains("{{", StringComparison.Ordinal))
        {
            issues.Add(new DeclarativeIssue(nodeId, "template", "The text holds references with filters or paths, which have no counterpart; they are exported as they are."));
        }

        return text;
    }

    private static string? ToExpression(string scope, string name, string nodeId, HashSet<string> answers, List<DeclarativeIssue> issues)
    {
        switch (scope)
        {
            case "sys" when name == "query":
                return "System.LastMessage.Text";
            case "conv":
                return "Local." + name;
            default:
                if (answers.Contains(scope) && name == "answer")
                {
                    return $"Local.{scope}{AnswerSuffix}";
                }

                issues.Add(new DeclarativeIssue(nodeId, "reference", $"The reference '{scope}.{name}' has no counterpart; it is exported as it is."));
                return null;
        }
    }

    private static void Unmapped(CanvasNode node, string[] mapped, List<DeclarativeIssue> issues)
    {
        if (node.Config.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var property in node.Config.EnumerateObject().Where(property => !mapped.Contains(property.Name) && property.Name != "schema"))
        {
            issues.Add(new DeclarativeIssue(node.Id, property.Name, $"The setting '{property.Name}' has no counterpart and is left out."));
        }
    }

    // ---- Import ------------------------------------------------------------------------------------------------------

    /// <summary>The canvas of a declarative workflow: its trigger's actions as a chain from Begin, with what it left out.</summary>
    public static DeclarativeImport Import(string yaml)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        var issues = new List<DeclarativeIssue>();
        RecordDataValue? root;
        try
        {
            root = YamlSerializer.ReadValue(yaml) as RecordDataValue;
        }
        catch (Exception exception) when (exception is YamlReaderException or InvalidOperationException or FormatException or ArgumentException)
        {
            issues.Add(new DeclarativeIssue(string.Empty, "yaml", $"The document is not YAML the framework reads: {exception.Message}"));
            return new DeclarativeImport(null, issues);
        }

        if (root is null || Str(root, "kind") != "Workflow" || Property(root, "trigger") is not RecordDataValue trigger)
        {
            issues.Add(new DeclarativeIssue(string.Empty, "kind", "The document is not a declarative workflow: it needs 'kind: Workflow' and a trigger."));
            return new DeclarativeImport(null, issues);
        }

        if (Str(trigger, "kind") is { } triggerKind && triggerKind != "OnConversationStart")
        {
            issues.Add(new DeclarativeIssue(Str(trigger, "id") ?? string.Empty, triggerKind, $"The trigger '{triggerKind}' is imported as a conversation started by the user's message."));
        }

        var actions = Property(trigger, "actions") is TableDataValue table ? table.Values.OfType<RecordDataValue>().ToList() : [];

        // The variables the questions fill, so that a reference to one becomes a reference to the question's answer.
        var answers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var question in actions.Where(action => Str(action, "kind") == "Question"))
        {
            if (Str(question, "property") is { } property && property.StartsWith("Local.", StringComparison.Ordinal) && Str(question, "id") is { } id)
            {
                answers[property["Local.".Length..]] = NodeId(id);
            }
        }

        var nodes = new List<CanvasNode> { new(Begin, Begin) { Config = Json(new JsonObject { ["mode"] = "conversational" }) } };
        var variables = new SortedSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < actions.Count; index++)
        {
            var action = actions[index];
            var kind = Str(action, "kind") ?? string.Empty;
            var actionId = Str(action, "id") ?? $"action_{index + 1}";
            if (kind == "EndConversation" && index == actions.Count - 1)
            {
                continue;
            }

            if (ImportAction(action, kind, actionId, answers, variables, issues) is { } node)
            {
                nodes.Add(node);
            }
        }

        // Ids must be unique; a repeated action id is made unique.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < nodes.Count; index++)
        {
            var id = nodes[index].Id;
            var unique = id;
            for (var suffix = 2; !seen.Add(unique); suffix++)
            {
                unique = $"{id}_{suffix}";
            }

            nodes[index] = nodes[index] with { Id = unique };
        }

        var edges = nodes.Zip(nodes.Skip(1), (from, to) => new CanvasEdge(from.Id, to.Id)).ToList();
        var canvas = new CanvasDocument
        {
            Kind = CanvasKind.Agent,
            Nodes = nodes,
            Edges = edges,
            Variables = new CanvasVariables { Conversation = [.. variables.Select(name => new CanvasVariable(name))] },
        };
        return new DeclarativeImport(canvas, issues);
    }

    private static CanvasNode? ImportAction(RecordDataValue action, string kind, string actionId, Dictionary<string, string> answers, SortedSet<string> variables, List<DeclarativeIssue> issues)
    {
        var id = NodeId(actionId);
        switch (kind)
        {
            case "SendActivity":
                if (ActivityText(Property(action, "activity")) is not { } activity)
                {
                    issues.Add(new DeclarativeIssue(actionId, kind, "The activity is not a text message; only text is imported."));
                    return null;
                }

                return new CanvasNode(id, MessageType) { Config = Json(new JsonObject { ["text"] = FromActivityText(activity, actionId, answers, variables, issues) }) };
            case "SetVariable":
                var target = Str(action, "variable") ?? string.Empty;
                if (!target.StartsWith("Local.", StringComparison.Ordinal) || target.Length == "Local.".Length || target.IndexOf('.', "Local.".Length) >= 0)
                {
                    issues.Add(new DeclarativeIssue(actionId, kind, $"The variable '{target}' is not a Local variable; only those are imported, as conversation variables."));
                    return null;
                }

                var name = target["Local.".Length..];
                if (FromValue(Property(action, "value"), actionId, answers, variables, issues) is not { } value)
                {
                    return null;
                }

                variables.Add(name);
                var assignment = new JsonObject { ["variable"] = "conv." + name, ["operation"] = "set", ["value"] = value };
                return new CanvasNode(id, AssignerType) { Config = Json(new JsonObject { ["assignments"] = new JsonArray(assignment) }) };
            case "Question":
                if (Property(action, "entity") is RecordDataValue entity && Str(entity, "kind") is { } entityKind && entityKind != "StringPrebuiltEntity")
                {
                    issues.Add(new DeclarativeIssue(actionId, entityKind, "The answer is asked for as text; the entity's checks are left out."));
                }

                var prompt = Property(action, "prompt") is { } given ? ActivityText(given) : null;
                return new CanvasNode(id, AwaitType) { Config = Json(new JsonObject { ["prompt"] = FromActivityText(prompt ?? string.Empty, actionId, answers, variables, issues) }) };
            default:
                issues.Add(new DeclarativeIssue(actionId, kind, $"The action '{kind}' has no counterpart in the supported subset and is left out."));
                return null;
        }
    }

    // The text of an activity: a string, or a message whose text is a list of lines (the first is taken).
    private static string? ActivityText(DataValue? activity) => activity switch
    {
        StringDataValue text => text.Value,
        RecordDataValue message when Property(message, "text") is TableDataValue lines => lines.Values.Select(line => Str(line, "Value")).FirstOrDefault(text => text is not null),
        RecordDataValue message => Str(message, "text"),
        _ => null,
    };

    private static string FromActivityText(string text, string actionId, Dictionary<string, string> answers, SortedSet<string> variables, List<DeclarativeIssue> issues) =>
        Interpolation().Replace(text, match =>
        {
            var expression = match.Groups["expression"].Value.Trim();
            if (FromExpression(expression, answers, variables) is { } reference)
            {
                return "{{" + reference + "}}";
            }

            issues.Add(new DeclarativeIssue(actionId, "expression", $"The expression '{expression}' has no counterpart; it is imported as text."));
            return match.Value;
        });

    private static JsonValue? FromValue(DataValue? value, string actionId, Dictionary<string, string> answers, SortedSet<string> variables, List<DeclarativeIssue> issues)
    {
        switch (value)
        {
            case StringDataValue { Value: { } text } when text.StartsWith('='):
                var expression = text[1..].Trim();
                if (FromExpression(expression, answers, variables) is { } reference)
                {
                    return JsonValue.Create("{{" + reference + "}}");
                }

                if (expression.Length >= 2 && expression[0] == '"' && expression[^1] == '"')
                {
                    return JsonValue.Create(expression[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal));
                }

                if (double.TryParse(expression, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    return JsonValue.Create(number);
                }

                if (expression is "true" or "false")
                {
                    return JsonValue.Create(expression == "true");
                }

                issues.Add(new DeclarativeIssue(actionId, "expression", $"The expression '{expression}' has no counterpart; the change is left out."));
                return null;
            case StringDataValue { Value: { } literal }:
                return JsonValue.Create(literal);
            case NumberDataValue whole:
                return JsonValue.Create((double)whole.Value);
            case FloatDataValue real:
                return JsonValue.Create(real.Value);
            case BooleanDataValue flag:
                return JsonValue.Create(flag.Value);
            case null or BlankDataValue:
                issues.Add(new DeclarativeIssue(actionId, "value", "The change has no value; it is left out."));
                return null;
            default:
                issues.Add(new DeclarativeIssue(actionId, "value", "The value is a record or a table, which the canvas's change does not take; it is left out."));
                return null;
        }
    }

    // The canvas reference of a declarative reference, or null when it is more than a reference.
    private static string? FromExpression(string expression, Dictionary<string, string> answers, SortedSet<string> variables)
    {
        if (expression == "System.LastMessage.Text")
        {
            return "sys.query";
        }

        if (LocalReference().Match(expression) is { Success: true } local)
        {
            var name = local.Groups["name"].Value;
            if (answers.TryGetValue(name, out var question))
            {
                return question + ".answer";
            }

            variables.Add(name);
            return "conv." + name;
        }

        return null;
    }

    // ---- YAML --------------------------------------------------------------------------------------------------------

    // The workflow document: a trigger with the actions. Every text is written double-quoted, as JSON strings are.
    private static string Yaml(List<Dictionary<string, object?>> actions)
    {
        var yaml = new StringBuilder();
        yaml.Append("kind: Workflow\n");
        yaml.Append("trigger:\n");
        yaml.Append("  kind: OnConversationStart\n");
        yaml.Append(CultureInfo.InvariantCulture, $"  id: {TriggerId}\n");
        if (actions.Count == 0)
        {
            yaml.Append("  actions: []\n");
            return yaml.ToString();
        }

        yaml.Append("  actions:\n");
        foreach (var action in actions)
        {
            WriteMapping(yaml, action, "      ", listItem: true);
        }

        return yaml.ToString();
    }

    private static void WriteMapping(StringBuilder yaml, IReadOnlyDictionary<string, object?> mapping, string indent, bool listItem)
    {
        var first = true;

        // The kind and the id first, as people write them.
        foreach (var (key, value) in mapping.OrderBy(entry => entry.Key switch { "kind" => 0, "id" => 1, _ => 2 }).ThenBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var prefix = listItem && first ? indent[..^2] + "- " : indent;
            first = false;
            switch (value)
            {
                case IReadOnlyDictionary<string, object?> nested:
                    yaml.Append(CultureInfo.InvariantCulture, $"{prefix}{key}:\n");
                    WriteMapping(yaml, nested, indent + "  ", listItem: false);
                    break;
                case IEnumerable<object?> items:
                    yaml.Append(CultureInfo.InvariantCulture, $"{prefix}{key}:\n");
                    foreach (var item in items)
                    {
                        yaml.Append(CultureInfo.InvariantCulture, $"{indent}  - {Scalar(item, indent + "    ")}\n");
                    }

                    break;
                default:
                    yaml.Append(CultureInfo.InvariantCulture, $"{prefix}{key}: {Scalar(value, indent + "  ")}\n");
                    break;
            }
        }
    }

    // A value as YAML: a name plain, a text single-quoted (nothing is an escape there but a doubled quote), a text of
    // several lines as a literal block indented under its key.
    private static string Scalar(object? value, string blockIndent) => value switch
    {
        null => "null",
        bool flag => flag ? "true" : "false",
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        string text when PlainScalar().IsMatch(text) && !_reserved.Contains(text) => text,
        string text when text.Contains('\n', StringComparison.Ordinal) && !text.StartsWith(' ') =>
            "|-\n" + string.Join("\n", text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(line => line.Length == 0 ? string.Empty : blockIndent + line)),
        string text => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'",
        _ => "'" + (value.ToString() ?? string.Empty).Replace("'", "''", StringComparison.Ordinal) + "'",
    };

    // The words YAML reads as something other than text when they are written plain.
    private static readonly HashSet<string> _reserved = new(StringComparer.OrdinalIgnoreCase) { "true", "false", "null", "yes", "no", "on", "off", "y", "n", "~" };

    // ---- Helpers -----------------------------------------------------------------------------------------------------

    private static DataValue? Property(RecordDataValue record, string name) => record.Properties.TryGetValue(name, out var value) ? value : null;

    private static string? Str(RecordDataValue record, string name) => Property(record, name) is StringDataValue text ? text.Value : null;

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static JsonElement Json(JsonObject node) => JsonDocument.Parse(node.ToJsonString()).RootElement.Clone();

    // A canvas node id from an action id: letters, digits, '_' and '-'.
    private static string NodeId(string actionId)
    {
        var id = new string([.. actionId.Select(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' ? character : '_')]);
        return id.Length == 0 || id == Begin ? "action_" + id : id;
    }

    [GeneratedRegex(@"\{\{\s*(?<scope>[A-Za-z_][A-Za-z0-9_-]*)\.(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\}\}")]
    private static partial Regex Reference();

    [GeneratedRegex(@"^\s*\{\{\s*(?<scope>[A-Za-z_][A-Za-z0-9_-]*)\.(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\}\}\s*$")]
    private static partial Regex WholeReference();

    [GeneratedRegex(@"(?<!\{)\{(?<expression>[^{}]+)\}(?!\})")]
    private static partial Regex Interpolation();

    [GeneratedRegex(@"^Local\.(?<name>[A-Za-z_][A-Za-z0-9_]*)$")]
    private static partial Regex LocalReference();

    // A name, an id or a dotted path, which YAML reads as the same text written plain.
    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_\-]*(\.[A-Za-z_][A-Za-z0-9_]*)*$")]
    private static partial Regex PlainScalar();
}
