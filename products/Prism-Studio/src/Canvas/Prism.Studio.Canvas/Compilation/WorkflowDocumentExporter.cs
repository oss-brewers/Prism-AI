using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Prism.Studio.Canvas.References;

namespace Prism.Studio.Canvas.Compilation;

/// <summary>Why a flow, or one of its nodes, cannot be written as a Prism AI Workflow document.</summary>
/// <param name="Node">The node's id; null when the reason is the flow's as a whole.</param>
/// <param name="Reason">What the document's format lacks, in words for the builder.</param>
public sealed record WorkflowExportBlocker(string? Node, string Reason);

/// <summary>A flow's export as a Prism AI Workflow document: the document when the flow uses only what that format expresses, and otherwise every
/// node that prevents it, with the reason.</summary>
/// <param name="Document">The document (<c>prism.workflow/1.0</c>); null when the flow cannot be exported.</param>
/// <param name="Blockers">What prevents the export; empty when it succeeds.</param>
public sealed record WorkflowExport(JsonObject? Document, IReadOnlyList<WorkflowExportBlocker> Blockers)
{
    /// <summary>True when the flow was written as a document.</summary>
    public bool IsExportable => Document is not null;

    /// <summary>The document as text, indented, with a final new line; null when the flow cannot be exported.</summary>
    public string? Text => Document is null ? null : Document.ToJsonString(WorkflowDocumentExporter.Indented).ReplaceLineEndings("\n") + "\n";
}

/// <summary>Writes a flow as a Prism AI Workflow document (T12.1; design 04, section 10; STU-FLW-9), where the flow uses only what that format
/// expresses. Studio publishes a flow as a compiled definition (design 05, section 3; ADR-S04); this export is for a team that wants to run a simple
/// flow on Prism AI Workflow alone. The format composes the host's own node kinds and passes one value from a node to the next, so the export takes:
/// <list type="bullet">
/// <item><c>begin</c> in the mode <c>task</c> or <c>webhook</c>, whose form becomes the document's <c>context</c> schema;</item>
/// <item><c>model</c> as <c>llm</c>, <c>http-request</c> as <c>http</c>, <c>delay</c>, <c>approval</c> (a gated node) and <c>wait-event</c>;</item>
/// <item><c>switch</c> as conditions on the edges from the node before it, the first case that holds winning as in Studio.</item>
/// </list>
/// A reference reads the start's values as <c>$ctx</c>, a plain environment value as a literal, and only the previous node's output as <c>$</c>;
/// a delay, an approval and a switch pass that value on, as they do in the document. Everything else is named with its reason: an agent or a team
/// (STU-DEP-10), a subflow or an iteration (STU-DEP-4), a conversation, a context layer, a memory, a tool, code, variables, a secret, an error path.
/// The flow's limits are Studio's runtime's and are not carried. The result is checked by Prism AI Workflow's own validator in the tests.</summary>
public static partial class WorkflowDocumentExporter
{
    /// <summary>The media identifier of the documents written.</summary>
    public const string Format = "prism.workflow/1.0";

    /// <summary>The suffix of a document's file name, as Prism AI Workflow reads a directory of them.</summary>
    public const string FileSuffix = ".workflow.json";

    internal static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The version a document of a draft is given: the first 16 characters of the draft's hash as a pre-release of 0.0.0.</summary>
    public static string DraftVersion(string documentHash)
    {
        ArgumentException.ThrowIfNullOrEmpty(documentHash);
        return $"0.0.0-draft.{documentHash[..Math.Min(16, documentHash.Length)]}";
    }

    /// <summary>Exports a flow.</summary>
    /// <param name="document">The flow's document.</param>
    /// <param name="name">The document's name: the design's slug.</param>
    /// <param name="version">The document's version: <c>&lt;number&gt;.0.0</c> for a version, <see cref="DraftVersion"/> for a draft.</param>
    /// <param name="description">What the flow is for, when it says.</param>
    public static WorkflowExport Export(CanvasDocument document, string name, string version, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(version);
        return new Exporter(document).Run(name, version, description);
    }

    [GeneratedRegex("^[a-z][a-z0-9-]{0,63}$")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$")]
    private static partial Regex SemanticVersion();

    [GeneratedRegex("^(user|group|role):[A-Za-z0-9._@-]+$")]
    private static partial Regex PrincipalPattern();

    [GeneratedRegex("^[A-Za-z0-9_.*#-]+$")]
    private static partial Regex TopicPattern();

    [GeneratedRegex(@"^https?://(?<host>[A-Za-z0-9.-]+)(?=[:/?#]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex LiteralHost();

    /// <summary>Why a node type has no counterpart in the format, by type.</summary>
    private static readonly Dictionary<string, string> Unsupported = new(StringComparer.Ordinal)
    {
        ["agent"] = "An agent is not a node of a Prism AI Workflow document (STU-DEP-10): Studio runs it on Prism-Agents through a compiled definition.",
        ["team"] = "A team of agents is not a node of a Prism AI Workflow document (STU-DEP-10).",
        ["subflow"] = "A document has no workflow as a step (STU-DEP-4).",
        ["iteration"] = "A document has no iteration over a list (STU-DEP-4).",
        ["loop"] = "A document has no loop: its graph does not run a body again until a condition holds.",
        ["parallel"] = "A parallel block is not exported: a document fans out by its edges, and has no block that holds branches.",
        ["message"] = "A document has no conversation to write a message to.",
        ["await-response"] = "A document has no conversation to wait for an answer in.",
        ["categorize"] = "Choosing a category with a model is not a node kind of a document.",
        ["retrieval"] = "A context layer cannot be reached from a document.",
        ["answer"] = "A context layer cannot be reached from a document.",
        ["memory-read"] = "A memory cannot be reached from a document.",
        ["memory-write"] = "A memory cannot be reached from a document.",
        ["tool"] = "A catalogue tool is not a node kind of a document; only a custom node registered with the host could stand for it.",
        ["code"] = "A document carries no code: it composes the host's nodes and never computes.",
        ["variable-assigner"] = "A document has no variables: the value a node passes to the next is its only record.",
        ["variable-aggregator"] = "A document has no variables: the value a node passes to the next is its only record.",
        ["text"] = "Text operations are not a node kind of a document.",
        ["data-operations"] = "Data operations are not a node kind of a document.",
        ["list-operations"] = "List operations are not a node kind of a document.",
        ["document-generator"] = "Generating a file is not a node kind of a document.",
    };

    /// <summary>What a node's output values are called in a document's data, by node type and output.</summary>
    private static readonly Dictionary<(string Type, string Output), string> OutputPaths = new()
    {
        [("model", "text")] = "text",
        [("model", "structured")] = "value",
        [("http-request", "status")] = "status",
        [("http-request", "body")] = "body",
        [("wait-event", "event")] = string.Empty,
    };

    private sealed class Exporter(CanvasDocument document)
    {
        private readonly List<WorkflowExportBlocker> _blockers = [];
        private readonly Dictionary<string, CanvasNode> _nodes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<CanvasEdge>> _out = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<CanvasEdge>> _in = new(StringComparer.Ordinal);
        private CanvasNode? _begin;

        public WorkflowExport Run(string name, string version, string? description)
        {
            if (document.Kind != CanvasKind.Flow)
            {
                return new WorkflowExport(null, [new(null, "Only a flow can be written as a Prism AI Workflow document.")]);
            }

            if (!Identifier().IsMatch(name))
            {
                Block(null, $"'{name}' is not a document's name: lower-case letters, digits and hyphens, starting with a letter, at most 64.");
            }

            if (!SemanticVersion().IsMatch(version))
            {
                Block(null, $"'{version}' is not a semantic version.");
            }

            foreach (var node in document.Nodes)
            {
                _nodes[node.Id] = node;
            }

            foreach (var edge in document.Edges)
            {
                Add(_out, edge.From, edge);
                Add(_in, edge.To, edge);
            }

            var begins = document.Nodes.Where(n => n.Type == "begin").ToList();
            if (begins.Count != 1)
            {
                Block(null, "A flow has one begin node, where the document starts.");
                return Done(null);
            }

            _begin = begins[0];
            var context = Begin(_begin);
            var start = Start(_begin);
            var nodes = new JsonArray();
            foreach (var node in document.Nodes.Where(n => n.Type is not ("begin" or "switch")))
            {
                if (Node(node) is { } written)
                {
                    nodes.Add(written);
                }
            }

            foreach (var node in document.Nodes.Where(n => n.Type == "switch"))
            {
                Joins(node);
                Ports(node, [.. Cases(node).Select(c => c.Name), "else"], "Its port '{0}' leads nowhere a document can follow.");
            }

            var edges = Edges();
            var result = new JsonObject { ["dsl"] = Format, ["name"] = name, ["version"] = version };
            if (description is { Length: > 0 })
            {
                result["description"] = description.Length > 1024 ? description[..1024] : description;
            }

            if (context is not null)
            {
                result["context"] = context;
            }

            result["start"] = start;
            result["nodes"] = nodes;
            if (edges.Count > 0)
            {
                result["edges"] = edges;
            }

            return Done(result);
        }

        private WorkflowExport Done(JsonObject? written) =>
            _blockers.Count == 0 && written is not null ? new WorkflowExport(written, []) : new WorkflowExport(null, [.. _blockers.Distinct()]);

        private void Block(string? node, string reason) => _blockers.Add(new WorkflowExportBlocker(node, reason));

        private static void Add(Dictionary<string, List<CanvasEdge>> map, string key, CanvasEdge edge)
        {
            if (!map.TryGetValue(key, out var list))
            {
                map[key] = list = [];
            }

            list.Add(edge);
        }

        private List<CanvasEdge> Out(string id) => _out.GetValueOrDefault(id) ?? [];

        // The nodes with an edge to a node: two cases of one switch that lead to the same step are one source, whose conditions join with "or".
        private List<string> Sources(string id) => [.. (_in.GetValueOrDefault(id) ?? []).Select(e => e.From).Distinct()];

        // ---- begin -----------------------------------------------------------------------------------------------------------------------

        private JsonObject? Begin(CanvasNode begin)
        {
            var mode = Text(begin.Config, "mode") ?? "conversational";
            if (mode == "conversational")
            {
                Block(begin.Id, "A conversational flow answers in a conversation, which a document does not have: give the begin node the mode task or webhook.");
            }

            if (!begin.Config.TryGetProperty("inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Array || inputs.GetArrayLength() == 0)
            {
                return null;
            }

            var properties = new JsonObject();
            var required = new JsonArray();
            foreach (var input in inputs.EnumerateArray())
            {
                var field = Text(input, "name") ?? string.Empty;
                var schema = Text(input, "type") switch
                {
                    "text" or "paragraph" => new JsonObject { ["type"] = "string" },
                    "dropdown" => Dropdown(input),
                    "number" => new JsonObject { ["type"] = "number" },
                    "boolean" => new JsonObject { ["type"] = "boolean" },
                    "json" => [],
                    _ => null,
                };
                if (schema is null)
                {
                    Block(begin.Id, $"The form's field '{field}' is a file, which a document's context, being JSON, cannot carry.");
                    continue;
                }

                if (Text(input, "label") is { Length: > 0 } label)
                {
                    schema["title"] = label;
                }

                properties[field] = schema;
                if (input.TryGetProperty("required", out var needed) && needed.ValueKind == JsonValueKind.True)
                {
                    required.Add(field);
                }
            }

            var context = new JsonObject { ["type"] = "object", ["properties"] = properties };
            if (required.Count > 0)
            {
                context["required"] = required;
            }

            return context;
        }

        private static JsonObject Dropdown(JsonElement input)
        {
            var schema = new JsonObject { ["type"] = "string" };
            if (input.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array && options.GetArrayLength() > 0)
            {
                schema["enum"] = new JsonArray([.. options.EnumerateArray().Select(o => (JsonNode?)JsonValue.Create(o.GetString()))]);
            }

            return schema;
        }

        private string Start(CanvasNode begin)
        {
            var next = Out(begin.Id);
            if (next.Count != 1 || next[0].SourcePort != CanvasEdge.DefaultPort)
            {
                Block(begin.Id, next.Count == 0 ? "Nothing follows the start." : "A document starts at one node; this start leads to several.");
                return begin.Id;
            }

            if (_nodes.TryGetValue(next[0].To, out var first) && first.Type == "switch")
            {
                Block(first.Id, "A document starts at a node, and a switch is not one: put a step before it.");
            }

            return next[0].To;
        }

        // ---- nodes -----------------------------------------------------------------------------------------------------------------------

        private JsonObject? Node(CanvasNode node)
        {
            if (Unsupported.TryGetValue(node.Type, out var reason))
            {
                Block(node.Id, reason);
                return null;
            }

            if (node.Type is not ("model" or "http-request" or "delay" or "approval" or "wait-event"))
            {
                Block(node.Id, $"'{node.Type}' is not one of the node kinds a document has.");
                return null;
            }

            if (!Identifier().IsMatch(node.Id))
            {
                Block(node.Id, $"The id '{node.Id}' is not a document's node id: lower-case letters, digits and hyphens, starting with a letter.");
            }

            OnError(node);
            Joins(node);
            return node.Type switch
            {
                "model" => Model(node),
                "http-request" => Http(node),
                "delay" => Delay(node),
                "approval" => Approval(node),
                _ => WaitEvent(node),
            };
        }

        private void OnError(CanvasNode node)
        {
            if (!node.Config.TryGetProperty("onError", out var onError) || onError.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            var retries = onError.TryGetProperty("retries", out var r) && r.TryGetInt32(out var count) ? count : 0;
            var action = Text(onError, "action") ?? "fail";
            if (retries > 0 || action != "fail")
            {
                Block(node.Id, "Its handling of a failure (retries, a default value or an error path) has no counterpart in a document, where a failure ends the run.");
            }
        }

        private void Joins(CanvasNode node)
        {
            if (Sources(node.Id).Count > 1)
            {
                Block(node.Id, "Several paths join here: a document would run the node once for each path that reaches it.");
            }
        }

        private void Ports(CanvasNode node, IReadOnlyCollection<string> allowed, string message)
        {
            foreach (var port in Out(node.Id).Select(e => e.SourcePort).Distinct().Where(p => !allowed.Contains(p)))
            {
                Block(node.Id, port == CanvasEdge.ErrorPort
                    ? "Its error path has no counterpart in a document, where a failure ends the run."
                    : string.Format(CultureInfo.InvariantCulture, message, port));
            }
        }

        private JsonObject Model(CanvasNode node)
        {
            Ports(node, [CanvasEdge.DefaultPort], "Its port '{0}' has no counterpart in a document.");
            var written = new JsonObject { ["id"] = node.Id, ["kind"] = "llm" };
            node.Config.TryGetProperty("model", out var model);
            if (model.ValueKind == JsonValueKind.String && model.GetString() is { Length: > 0 } target && target != "default")
            {
                written["model"] = target;
            }
            else if (model.ValueKind == JsonValueKind.Object)
            {
                Block(node.Id, "Its model is chosen with settings; a document names its model by the model's identifier alone.");
            }
            else
            {
                Block(node.Id, "It uses the workspace's default model, which a document cannot look up: name the model.");
            }

            if (Text(node.Config, "instructions") is { Length: > 0 } instructions && Template(node, instructions, "instructions") is { } system)
            {
                written["system"] = system;
            }

            written["prompt"] = Template(node, Text(node.Config, "prompt") ?? "{{sys.query}}", "prompt") ?? string.Empty;
            if (node.Config.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Object && output.EnumerateObject().Any())
            {
                Block(node.Id, "Its structured output fields are not carried into the document.");
            }

            return written;
        }

        private JsonObject Http(CanvasNode node)
        {
            Ports(node, [CanvasEdge.DefaultPort], "Its port '{0}' has no counterpart in a document.");
            var written = new JsonObject { ["id"] = node.Id, ["kind"] = "http" };
            var method = Text(node.Config, "method") ?? "GET";
            if (method != "GET")
            {
                written["method"] = method;
            }

            var url = Text(node.Config, "url") ?? string.Empty;
            written["url"] = Template(node, url, "address") ?? string.Empty;
            if (node.Config.TryGetProperty("headers", out var headers) && headers.ValueKind == JsonValueKind.Object && headers.EnumerateObject().Any())
            {
                var map = new JsonObject();
                foreach (var header in headers.EnumerateObject())
                {
                    map[header.Name] = Template(node, header.Value.GetString() ?? string.Empty, $"header {header.Name}") ?? string.Empty;
                }

                written["headers"] = map;
            }

            if (Text(node.Config, "body") is { Length: > 0 } body)
            {
                written["body"] = Template(node, body, "body") ?? string.Empty;
            }

            if (node.Config.TryGetProperty("timeoutMs", out var timeout) && timeout.TryGetInt32(out var milliseconds) && milliseconds != 30000)
            {
                written["timeoutSeconds"] = Math.Clamp((milliseconds + 999) / 1000, 1, 600);
            }

            if (Text(node.Config, "credential") is { Length: > 0 })
            {
                Block(node.Id, "It sends a credential, and a document carries no credential or secret.");
            }

            if (Text(node.Config, "responseType") == "text")
            {
                Block(node.Id, "It reads the response as text, and a document reads a JSON response as JSON.");
            }

            if (LiteralHost().Match(url) is { Success: true } match)
            {
                written["allowedHosts"] = new JsonArray(match.Groups["host"].Value.ToLowerInvariant());
            }
            else
            {
                Block(node.Id, "Its address does not name its host plainly, and a document's request lists the hosts it may reach.");
            }

            return written;
        }

        private JsonObject Delay(CanvasNode node)
        {
            Ports(node, [CanvasEdge.DefaultPort], "Its port '{0}' has no counterpart in a document.");
            var written = new JsonObject { ["id"] = node.Id, ["kind"] = "delay" };
            if (Text(node.Config, "until") is { Length: > 0 })
            {
                Block(node.Id, "It waits until a time read from the run, and a document's delay is a fixed duration.");
            }
            else if (Duration(Text(node.Config, "duration")) is { } duration)
            {
                written["for"] = duration;
            }
            else
            {
                Block(node.Id, "It names no duration.");
            }

            return written;
        }

        private JsonObject Approval(CanvasNode node)
        {
            Ports(node, ["approved"], "Its port '{0}' has no counterpart in a document: a rejection or an expiry there ends the run, or the node runs again.");
            var gate = new JsonObject { ["mode"] = "requireApproval" };
            var written = new JsonObject { ["id"] = node.Id, ["kind"] = "approval" };
            if (Text(node.Config, "title") is { Length: > 0 } title)
            {
                if (ReferenceParser.Parse(title).IsTemplate)
                {
                    Block(node.Id, "What it asks is a template, and a document's approval gives a fixed reason.");
                }
                else if (title.Length > 256)
                {
                    Block(node.Id, "What it asks is longer than the 256 characters of a document's reason.");
                }
                else
                {
                    gate["reason"] = title;
                }
            }

            if (Text(node.Config, "details") is { Length: > 0 } details)
            {
                if (ReferenceParser.Parse(details).IsTemplate || details.Length > 512)
                {
                    Block(node.Id, "Its details for the approvers are a template or longer than 512 characters, which a document's description cannot hold.");
                }
                else
                {
                    written["description"] = details;
                }
            }

            var assignees = new JsonArray();
            if (node.Config.TryGetProperty("assignees", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var assignee in list.EnumerateArray().Select(a => a.GetString() ?? string.Empty))
                {
                    if (PrincipalPattern().IsMatch(assignee))
                    {
                        assignees.Add(assignee);
                    }
                    else
                    {
                        Block(node.Id, $"The approver '{assignee}' is not a document's principal: user:, group: or role: and a name.");
                    }
                }
            }

            gate["assignTo"] = assignees;
            if (node.Config.TryGetProperty("required", out var required) && required.TryGetInt32(out var count) && count > 1)
            {
                gate["requireApprovers"] = count;
            }

            if (Text(node.Config, "expiresAfter") is { } expires)
            {
                if (Duration(expires) is { } duration)
                {
                    gate["expiresAfter"] = duration;
                }
                else
                {
                    Block(node.Id, $"Its expiry '{expires}' is not a duration.");
                }
            }

            gate["onExpiry"] = new JsonObject
            {
                ["action"] = (Text(node.Config, "onExpiry") ?? "reject") switch { "approve" => "autoApprove", "fail" => "deadStop", _ => "reject" },
            };
            gate["onRejection"] = "deadStop";
            if (node.Config.TryGetProperty("allowModification", out var modify) && modify.ValueKind == JsonValueKind.True)
            {
                gate["allowModification"] = true;
            }

            written["gate"] = gate;
            return written;
        }

        private JsonObject WaitEvent(CanvasNode node)
        {
            Ports(node, [CanvasEdge.DefaultPort], "Its port '{0}' has no counterpart in a document: when the wait gives up, the run ends.");
            var written = new JsonObject { ["id"] = node.Id, ["kind"] = "wait-event" };
            var topic = Text(node.Config, "topic") ?? string.Empty;
            if (TopicPattern().IsMatch(topic))
            {
                written["topic"] = topic;
            }
            else
            {
                Block(node.Id, $"The topic '{topic}' is not a document's topic: letters, digits, '_', '.', '-', '*' and '#'.");
            }

            if (node.Config.TryGetProperty("match", out var match) && match.ValueKind == JsonValueKind.Object && match.EnumerateObject().Any())
            {
                Block(node.Id, "It picks its event by a rule, and a document picks one by a correlation key alone.");
            }

            if (Text(node.Config, "timeout") is { } timeout)
            {
                if (Duration(timeout) is { } duration)
                {
                    written["timeout"] = duration;
                }
                else
                {
                    Block(node.Id, $"Its timeout '{timeout}' is not a duration.");
                }
            }

            return written;
        }

        // ---- edges -----------------------------------------------------------------------------------------------------------------------

        private JsonArray Edges()
        {
            var conditions = new Dictionary<(string From, string To), List<string?>>();
            var order = new List<(string From, string To)>();
            foreach (var node in document.Nodes.Where(n => n.Type is "model" or "http-request" or "delay" or "approval" or "wait-event"))
            {
                foreach (var edge in Out(node.Id).Where(e => e.SourcePort is CanvasEdge.DefaultPort or "approved"))
                {
                    Follow(node.Id, edge.To, null, conditions, order, []);
                }
            }

            var edges = new JsonArray();
            foreach (var key in order)
            {
                var edge = new JsonObject { ["from"] = key.From, ["to"] = key.To };
                var whens = conditions[key];
                if (!whens.Contains(null))
                {
                    edge["when"] = whens.Count == 1 ? whens[0] : string.Join(" || ", whens.Select(w => $"({w})"));
                }

                edges.Add(edge);
            }

            return edges;
        }

        // An edge to a switch becomes an edge to each of its targets, under the case's condition and the edge's own.
        private void Follow(string from, string to, string? when, Dictionary<(string, string), List<string?>> conditions, List<(string, string)> order, HashSet<string> seen)
        {
            if (!_nodes.TryGetValue(to, out var target))
            {
                return;
            }

            if (target.Type != "switch")
            {
                if (!conditions.TryGetValue((from, to), out var list))
                {
                    conditions[(from, to)] = list = [];
                    order.Add((from, to));
                }

                list.Add(when);
                return;
            }

            if (!seen.Add(to))
            {
                Block(to, "Switches here lead back to each other, which a document cannot follow.");
                return;
            }

            var cases = Cases(target);
            var tests = cases.Select(c => Rule(target, c.Rule, c.Name)).ToList();
            foreach (var edge in Out(to))
            {
                var index = cases.FindIndex(c => c.Name == edge.SourcePort);
                string? condition;
                if (index >= 0)
                {
                    condition = And([tests[index], .. tests.Take(index).Select(Not)]);
                }
                else if (edge.SourcePort == "else")
                {
                    condition = And([.. tests.Select(Not)]);
                }
                else
                {
                    continue;
                }

                Follow(from, edge.To, when is null ? condition : And([when, condition]), conditions, order, [.. seen]);
            }
        }

        private static List<(string Name, JsonElement Rule)> Cases(CanvasNode node) =>
            node.Config.TryGetProperty("cases", out var cases) && cases.ValueKind == JsonValueKind.Array
                ? [.. cases.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object).Select(c => (Text(c, "name") ?? string.Empty, c.TryGetProperty("rule", out var r) ? r : default))]
                : [];

        private static string? Not(string? test) => test is null ? null : $"!({test})";

        private static string? And(IReadOnlyList<string?> parts)
        {
            var present = parts.Where(p => p is not null).ToList();
            return present.Count switch
            {
                0 => null,
                1 => present[0],
                _ => string.Join(" && ", present.Select(p => $"({p})")),
            };
        }

        // ---- rules -----------------------------------------------------------------------------------------------------------------------

        private string Rule(CanvasNode node, JsonElement json, string name)
        {
            if (json.ValueKind != JsonValueKind.Object || RuleChecker.Read(json) is not { } rule)
            {
                Block(node.Id, $"The case '{name}' has no rule a document can read.");
                return "false";
            }

            return Expression(node, rule) ?? "false";
        }

        private string? Expression(CanvasNode node, Rule rule)
        {
            if (rule is RuleGroup group)
            {
                var parts = group.Rules.Select(r => Expression(node, r)).ToList();
                return parts.Any(p => p is null) ? null
                    : parts.Count == 1 ? parts[0]
                    : string.Join(group.All ? " && " : " || ", parts.Select(p => $"({p})"));
            }

            var leaf = (RuleLeaf)rule;
            var left = Operand(node, leaf.Left);
            var right = leaf.Right is { } r ? Operand(node, r) : null;
            if (left is null || (leaf.Right is not null && right is null))
            {
                return null;
            }

            if (leaf.IgnoreCase)
            {
                left = $"lower({left})";
                right = right is null ? null : $"lower({right})";
            }

            var written = leaf.Operator switch
            {
                "equals" => $"{left} == {right}",
                "not_equals" => $"{left} != {right}",
                "gt" => $"{left} > {right}",
                "gte" => $"{left} >= {right}",
                "lt" => $"{left} < {right}",
                "lte" => $"{left} <= {right}",
                "contains" => $"contains({left}, {right})",
                "not_contains" => $"!contains({left}, {right})",
                "starts_with" => $"startsWith({left}, {right})",
                "ends_with" => $"endsWith({left}, {right})",
                "matches" when leaf.Right is { ValueKind: JsonValueKind.String } pattern && !ReferenceParser.Parse(pattern.GetString()!).IsTemplate => $"matches({left}, {right})",
                _ => null,
            };
            if (written is null)
            {
                Block(node.Id, leaf.Operator == "matches"
                    ? "A rule matches a pattern read from the run, and a document's pattern is a literal."
                    : $"The rule's operator '{leaf.Operator}' has no counterpart in a document's expressions.");
            }

            return written;
        }

        private string? Operand(CanvasNode node, JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.String:
                    var text = value.GetString()!;
                    var parsed = ReferenceParser.Parse(text);
                    if (!parsed.IsTemplate)
                    {
                        return Literal(text);
                    }

                    if (parsed.Whole is { } whole && parsed.Filters.Count == 0)
                    {
                        return Reference(node, whole, inTemplate: false);
                    }

                    Block(node.Id, $"The rule's value '{text}' mixes text and references, or uses filters, which a document's expressions cannot.");
                    return null;
                case JsonValueKind.Number when value.TryGetDecimal(out var number):
                    // A document's number is digits with a point; a negative one is written with the unary minus.
                    return (number < 0 ? "-" : string.Empty) + Math.Abs(number).ToString(CultureInfo.InvariantCulture);
                case JsonValueKind.True:
                    return "true";
                case JsonValueKind.False:
                    return "false";
                case JsonValueKind.Number:
                    Block(node.Id, $"The rule's number {value.GetRawText()} is beyond what a document's expressions can write.");
                    return null;
                default:
                    Block(node.Id, "A rule compares with a list or an object, which a document's expressions cannot write.");
                    return null;
            }
        }

        private static string Literal(string text)
        {
            var written = new StringBuilder("\"");
            foreach (var c in text)
            {
                written.Append(c switch
                {
                    '"' => "\\\"",
                    '\\' => "\\\\",
                    '\n' => "\\n",
                    '\r' => "\\r",
                    '\t' => "\\t",
                    _ => c.ToString(),
                });
            }

            return written.Append('"').ToString();
        }

        // ---- references and templates ----------------------------------------------------------------------------------------------------

        // A configuration's template, with each output written as a document's placeholder; null, with the reason, where it cannot be.
        private string? Template(CanvasNode node, string text, string what)
        {
            var parsed = ReferenceParser.Parse(text);
            if (!parsed.IsTemplate)
            {
                return text;
            }

            if (parsed.Errors.Count > 0 || parsed.Filters.Count > 0 || text.Contains("{%", StringComparison.Ordinal))
            {
                Block(node.Id, $"Its {what} uses template tags or filters, which a document's templates do not have.");
                return null;
            }

            var written = new StringBuilder();
            var position = 0;
            var failed = false;
            while (position < text.Length)
            {
                var open = text.IndexOf("{{", position, StringComparison.Ordinal);
                if (open < 0)
                {
                    break;
                }

                var close = text.IndexOf("}}", open + 2, StringComparison.Ordinal);
                written.Append(text, position, open - position);
                var body = text[(open + 2)..close].Trim('-').Trim();
                var reference = ReferenceParser.Parse("{{" + body + "}}").Whole;
                var placeholder = reference is null ? null : Reference(node, reference, inTemplate: true);
                if (reference is null)
                {
                    Block(node.Id, $"Its {what} writes '{{{{{body}}}}}', which is not a single reference.");
                }

                failed |= placeholder is null;
                written.Append(placeholder);
                position = close + 2;
            }

            written.Append(text, position, text.Length - position);
            return failed ? null : written.ToString();
        }

        // A reference as a document's expression (a placeholder in a template, where a plain value is inlined as text); null, with the reason,
        // where the document cannot read it.
        private string? Reference(CanvasNode node, VariableReference reference, bool inTemplate)
        {
            string? Done(string? expression) => expression is null ? null : inTemplate ? $"{{{{ {expression} }}}}" : expression;

            if (reference.Root == "env")
            {
                var variable = document.Variables.Environment.FirstOrDefault(v => v.Key == reference.Name);
                if (variable is { Secret: false, Value: { } value } && reference.Path.Count == 1)
                {
                    return inTemplate ? value : Literal(value);
                }

                Block(node.Id, variable?.Secret == true
                    ? $"{reference} reads a secret, and a document carries no secret."
                    : $"{reference} reads no plain value of the flow's environment.");
                return null;
            }

            if (reference.Root is "conv" or "loop" or "item")
            {
                Block(node.Id, $"{reference} reads a variable, and a document has none: only the start's values and the previous node's output.");
                return null;
            }

            var begin = _begin!.Id;
            if ((reference.Root == "sys" && reference.Name == "query") || reference.Root == begin)
            {
                if (reference.Root == begin && reference.Name is "files" or "mode" or "greeting")
                {
                    Block(node.Id, $"{reference} has no counterpart in a document's start context.");
                    return null;
                }

                return Done(Path(node, reference, "$ctx", reference.Path));
            }

            if (reference.Root == "sys")
            {
                Block(node.Id, $"{reference} has no counterpart in a document.");
                return null;
            }

            var feed = Feed(node);
            if (feed is null || feed.Id != reference.Root)
            {
                Block(node.Id, $"{reference} reads the node '{reference.Root}', whose output a document does not carry this far: each node receives the previous node's output alone.");
                return null;
            }

            if (reference.Name is not { } output || !OutputPaths.TryGetValue((feed.Type, output), out var field))
            {
                Block(node.Id, $"{reference} reads an output of '{feed.Id}' that a document's '{feed.Type}' node does not give.");
                return null;
            }

            var root = field.Length == 0 ? "$" : $"$.{field}";
            return Done(Path(node, reference, root, reference.Path.Skip(1)));
        }

        private string? Path(CanvasNode node, VariableReference reference, string root, IEnumerable<PathSegment> segments)
        {
            var written = new StringBuilder(root);
            foreach (var segment in segments)
            {
                switch (segment)
                {
                    case PropertySegment { Dotted: true } property:
                        written.Append('.').Append(property.Name);
                        break;
                    case IndexSegment index:
                        written.Append('[').Append(index.Index.ToString(CultureInfo.InvariantCulture)).Append(']');
                        break;
                    default:
                        Block(node.Id, $"{reference} has a quoted name in its path, which a document's expressions cannot write.");
                        return null;
                }
            }

            return written.ToString();
        }

        // The node whose output arrives at a node as its data: the one before it, through the nodes that pass their input on.
        private CanvasNode? Feed(CanvasNode node)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var current = node;
            while (seen.Add(current.Id))
            {
                var before = Sources(current.Id);
                if (before.Count != 1 || !_nodes.TryGetValue(before[0], out var previous) || previous.Type == "begin")
                {
                    return null;
                }

                if (previous.Type is not ("delay" or "approval" or "switch"))
                {
                    return previous;
                }

                current = previous;
            }

            return null;
        }
    }

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>A duration of Studio's form, <c>[d.]hh:mm:ss</c>, as ISO 8601; null when it is not one.</summary>
    internal static string? Duration(string? text)
    {
        if (text is null || !TimeSpan.TryParseExact(text, ["hh\\:mm\\:ss", "d\\.hh\\:mm\\:ss"], CultureInfo.InvariantCulture, out var span) || span < TimeSpan.Zero)
        {
            return null;
        }

        var written = new StringBuilder("P");
        if (span.Days > 0)
        {
            written.Append(span.Days.ToString(CultureInfo.InvariantCulture)).Append('D');
        }

        if (span.Hours + span.Minutes + span.Seconds > 0 || span.Days == 0)
        {
            written.Append('T');
            if (span.Hours > 0)
            {
                written.Append(span.Hours.ToString(CultureInfo.InvariantCulture)).Append('H');
            }

            if (span.Minutes > 0)
            {
                written.Append(span.Minutes.ToString(CultureInfo.InvariantCulture)).Append('M');
            }

            if (span.Seconds > 0 || (span.Hours == 0 && span.Minutes == 0))
            {
                written.Append(span.Seconds.ToString(CultureInfo.InvariantCulture)).Append('S');
            }
        }

        return written.ToString();
    }
}
