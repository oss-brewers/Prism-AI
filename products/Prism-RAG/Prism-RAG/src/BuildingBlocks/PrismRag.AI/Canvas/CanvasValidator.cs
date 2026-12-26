using PrismRag.Abstractions.Common;
using System.Text.Json;
using PrismRag.Abstractions.Agents;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Canvas;

/// <summary>How much an issue matters: an error keeps the canvas from compiling.</summary>
public enum IssueSeverity
{
    /// <summary>The canvas cannot run.</summary>
    Error = 0,

    /// <summary>The canvas runs, but probably not as meant.</summary>
    Warning = 1,
}

/// <summary>One finding of the validator, as the editor lists it.</summary>
/// <param name="NodeId">The node it is about, or null for the canvas as a whole.</param>
/// <param name="Severity">How much it matters.</param>
/// <param name="Code">A stable code, such as <c>canvas.begin_missing</c>.</param>
/// <param name="Message">What is wrong, for a person.</param>
public sealed record ValidationIssue(string? NodeId, IssueSeverity Severity, string Code, string Message);

/// <summary>The stable codes of the validator's issues.</summary>
public static class CanvasIssueCodes
{
    /// <summary>The canvas has no Begin node.</summary>
    public const string BeginMissing = "canvas.begin_missing";

    /// <summary>The canvas has more than one Begin node.</summary>
    public const string BeginMultiple = "canvas.begin_multiple";

    /// <summary>A Begin node is inside a container's body.</summary>
    public const string BeginInBody = "canvas.begin_in_body";

    /// <summary>Begin's mode is unknown, or the canvas uses what its mode does not have.</summary>
    public const string BeginMode = "canvas.begin_mode";

    /// <summary>Two nodes share an id, anywhere in the document.</summary>
    public const string NodeIdDuplicate = "canvas.node_id_duplicate";

    /// <summary>A node's id is the name of a reference scope, which a reference could not tell apart from it.</summary>
    public const string NodeIdReserved = "canvas.node_id_reserved";

    /// <summary>A node's type is not in the catalogue.</summary>
    public const string NodeTypeUnknown = "canvas.node_type_unknown";

    /// <summary>A node's type belongs to the other kind of canvas.</summary>
    public const string NodeKindMismatch = "canvas.node_kind_mismatch";

    /// <summary>A node cannot be reached from Begin, or from its body's entry.</summary>
    public const string NodeUnreachable = "canvas.node_unreachable";

    /// <summary>A node's factory found a fault.</summary>
    public const string NodeInvalid = "canvas.node_invalid";

    /// <summary>A node's configuration does not meet its schema.</summary>
    public const string ConfigInvalid = "canvas.config_invalid";

    /// <summary>A node's error policy is malformed.</summary>
    public const string ErrorPolicyInvalid = "canvas.error_policy_invalid";

    /// <summary>A node branches on error but nothing leaves its error port.</summary>
    public const string ErrorPortUnconnected = "canvas.error_port_unconnected";

    /// <summary>An edge joins a node that does not exist.</summary>
    public const string EdgeNodeMissing = "canvas.edge_node_missing";

    /// <summary>An edge leaves from a port its node does not have.</summary>
    public const string EdgePortUnknown = "canvas.edge_port_unknown";

    /// <summary>The graph has a cycle outside a Loop body.</summary>
    public const string Cycle = "canvas.cycle";

    /// <summary>A container node's type has no compiler, or a node has a body its type does not take.</summary>
    public const string ContainerUnsupported = "canvas.container_unsupported";

    /// <summary>A container node has no body.</summary>
    public const string ContainerBodyMissing = "canvas.container_body_missing";

    /// <summary>A container's body does not have exactly one entry node.</summary>
    public const string ContainerEntry = "canvas.container_entry";

    /// <summary>Two variables of one kind share a key, or a variable's type or default is wrong.</summary>
    public const string VariableInvalid = "canvas.variable_invalid";

    /// <summary>A reference is malformed.</summary>
    public const string ReferenceMalformed = "canvas.reference_malformed";

    /// <summary>A reference names a node, variable or scope that does not exist.</summary>
    public const string ReferenceUnknown = "canvas.reference_unknown";

    /// <summary>A reference reads a node that does not run before the node that reads it.</summary>
    public const string ReferenceNotUpstream = "canvas.reference_not_upstream";

    /// <summary>A reference names an output its node's type does not declare.</summary>
    public const string ReferenceOutputMissing = "canvas.reference_output_missing";

    /// <summary>A reference's type is one the field does not accept.</summary>
    public const string ReferenceTypeMismatch = "canvas.reference_type_mismatch";

    /// <summary>A loop or item reference is used outside the body of its container.</summary>
    public const string ReferenceScope = "canvas.reference_scope";

    /// <summary>A template does not parse, or uses a tag that is not allowed.</summary>
    public const string TemplateInvalid = "canvas.template_invalid";

    /// <summary>A model a node names does not exist or is not enabled.</summary>
    public const string ModelMissing = "canvas.model_missing";

    /// <summary>A dataset a node names does not exist or cannot be read.</summary>
    public const string DatasetMissing = "canvas.dataset_missing";

    /// <summary>A tool a node names is not in the catalogue.</summary>
    public const string ToolMissing = "canvas.tool_missing";

    /// <summary>A skill space a node names is not in the workspace (FR-TOOL-030).</summary>
    public const string SkillSpaceMissing = "canvas.skill_space_missing";

    /// <summary>A node or a tool runs code, and no code sandbox is configured (FR-TOOL-022).</summary>
    public const string SandboxMissing = "canvas.sandbox_missing";

    /// <summary>A credential an environment variable or a tool names does not exist.</summary>
    public const string CredentialMissing = "canvas.credential_missing";

    /// <summary>A pipeline has too many or too few nodes of a role.</summary>
    public const string PipelineCardinality = "canvas.pipeline_cardinality";

    /// <summary>A pipeline's nodes are in the wrong order.</summary>
    public const string PipelineOrder = "canvas.pipeline_order";
}

/// <summary>
/// Checks that the models, datasets, tools and credentials a canvas names exist and can be used in a workspace (design
/// document 04, section 4). The Agents module implements it; the validator asks it when a draft is validated or
/// published, not when a run compiles its canvas.
/// </summary>
public interface ICanvasResourceChecker
{
    /// <summary>The issues of the resources a canvas names, with the codes of <see cref="CanvasIssueCodes"/>.</summary>
    ValueTask<IReadOnlyList<ValidationIssue>> CheckAsync(CanvasDocument document, WorkspaceId workspace, CancellationToken cancellationToken);
}

/// <summary>
/// The checklist of design document 04, section 4: exactly one Begin, at the top; every node id unique in the document
/// and not the name of a reference scope; every node of a known type the canvas's kind may use; every edge between nodes
/// that exist, from a port the source has (<c>error</c> when its policy branches); every node reachable from Begin or from
/// its body's entry; each configuration meeting its node type's schema, its error policy well formed, and the factory's
/// own checks; no cycle outside a Loop body; each container with a compiler and a body of
/// exactly one entry; the variables declared well; for an agent, the references resolvable, upstream and of fitting types
/// (<see cref="ReferenceValidator"/>); for an agent, Begin's mode consistent with what the canvas uses; and for a pipeline
/// the cardinality and order of FR-ING-020. <see cref="ValidateAsync"/> adds the resource checks.
/// </summary>
/// <param name="catalog">The node types there are.</param>
public sealed class CanvasValidator(NodeCatalog catalog)
{
    private static readonly HashSet<string> _variableTypes = [NodeValueTypes.String, NodeValueTypes.Number, NodeValueTypes.Boolean, NodeValueTypes.Object, NodeValueTypes.Array];

    /// <summary>The issues of a document; none when it may be compiled.</summary>
    public IReadOnlyList<ValidationIssue> Validate(CanvasDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var issues = new List<ValidationIssue>();
        CheckIds(document.Graph, new HashSet<string>(StringComparer.Ordinal), issues);
        CheckGraph(document, document.Graph, issues, isBody: false);

        var begins = document.Nodes.Where(node => node.Type == PipelineNodeTypes.Begin).ToList();
        if (begins.Count == 0)
        {
            issues.Add(Error(null, CanvasIssueCodes.BeginMissing, "The canvas has no Begin node; every canvas starts at exactly one."));
        }
        else if (begins.Count > 1)
        {
            issues.AddRange(begins.Skip(1).Select(node => Error(node.Id, CanvasIssueCodes.BeginMultiple, "The canvas has more than one Begin node; it starts at exactly one.")));
        }
        else
        {
            var reached = Reachable(begins[0].Id, document.Edges);
            issues.AddRange(document.Nodes.Where(node => !reached.Contains(node.Id))
                .Select(node => Error(node.Id, CanvasIssueCodes.NodeUnreachable, $"The node '{node.Id}' cannot be reached from Begin.")));
        }

        if (Cycle(document.Nodes, document.Edges) is { } cycle)
        {
            issues.Add(Error(cycle[0], CanvasIssueCodes.Cycle, $"The nodes {string.Join(" → ", cycle)} form a cycle; a cycle is allowed only inside a Loop body."));
        }

        if (document.Kind == CanvasKind.Pipeline)
        {
            CheckPipeline(document, issues);
        }
        else
        {
            CheckAgent(document, issues);
        }

        CheckVariables(document, issues);
        if (document.Kind == CanvasKind.Agent)
        {
            // A pipeline's configurations are the stages' own settings, whose prompts have placeholders of their own.
            issues.AddRange(ReferenceValidator.Validate(document, catalog));
        }
        return issues;
    }

    /// <summary>The issues of a document, with those of the resources it names, as a draft is checked before it is saved or published.</summary>
    public async ValueTask<IReadOnlyList<ValidationIssue>> ValidateAsync(CanvasDocument document, WorkspaceId workspace, ICanvasResourceChecker? resources, CancellationToken cancellationToken)
    {
        var issues = new List<ValidationIssue>(Validate(document));
        if (resources is not null)
        {
            issues.AddRange(await resources.CheckAsync(document, workspace, cancellationToken).ConfigureAwait(false));
        }

        return issues;
    }

    /// <summary>The entry nodes of a graph: those no edge of the graph enters.</summary>
    public static IReadOnlyList<string> Entries(CanvasGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return [.. graph.Nodes.Where(node => graph.Edges.All(edge => edge.To != node.Id)).Select(node => node.Id)];
    }

    private static ValidationIssue Error(string? nodeId, string code, string message) => new(nodeId, IssueSeverity.Error, code, message);

    // A whole reference, which takes its value's type; a template is text and is checked as text.
    private static bool IsResolvedAtRunTime(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && ReferenceParser.Parse(value.GetString()!).Whole is not null;

    private static ValidationIssue Warning(string? nodeId, string code, string message) => new(nodeId, IssueSeverity.Warning, code, message);

    // Node ids are unique in the whole document, since every node's executor and outputs are keyed by its id.
    private static void CheckIds(CanvasGraph graph, HashSet<string> seen, List<ValidationIssue> issues)
    {
        foreach (var node in graph.Nodes)
        {
            if (!seen.Add(node.Id))
            {
                issues.Add(Error(node.Id, CanvasIssueCodes.NodeIdDuplicate, $"Two nodes have the id '{node.Id}'."));
            }

            if (VariableScopes.Roots.Contains(node.Id) || node.Id == VariableScopes.Nodes)
            {
                issues.Add(Error(node.Id, CanvasIssueCodes.NodeIdReserved, $"A node cannot have the id '{node.Id}', which names a scope of references."));
            }

            if (node.Body is { } body)
            {
                CheckIds(body, seen, issues);
            }
        }
    }

    private void CheckGraph(CanvasDocument document, CanvasGraph graph, List<ValidationIssue> issues, bool isBody)
    {
        var context = new GraphValidationContext(
            document.Kind == CanvasKind.Pipeline ? NodeCategory.Ingestion : NodeCategory.Agent,
            [.. graph.Nodes.DistinctBy(node => node.Id, StringComparer.Ordinal).Select(Definition)],
            [.. graph.Edges.Select(edge => new GraphEdge(edge.From, edge.SourcePort, edge.To, "in"))]);

        foreach (var node in graph.Nodes)
        {
            if (isBody && node.Type == PipelineNodeTypes.Begin)
            {
                issues.Add(Error(node.Id, CanvasIssueCodes.BeginInBody, "Begin starts the canvas; it cannot be inside a container's body."));
            }

            if ((catalog.Find(node.Type, document.Kind) ?? catalog.Find(node.Type)) is not { } factory)
            {
                issues.Add(Error(node.Id, CanvasIssueCodes.NodeTypeUnknown, $"The node type '{node.Type}' is not in the catalogue; enable the plugin that provides it."));
                continue;
            }

            if (!NodeCatalog.Allows(document.Kind, factory.Descriptor.Category))
            {
                issues.Add(Error(node.Id, CanvasIssueCodes.NodeKindMismatch, $"A node of the type '{node.Type}' cannot be used in a canvas of the kind {document.Kind}."));
            }

            // A value that is a reference or a template is resolved when the node runs: its type is the reference
            // validator's to check, not the schema's.
            var config = ErrorPolicy.WithoutPolicy(node.Config);
            issues.AddRange(JsonSchemaChecker.Check(factory.Descriptor.ConfigSchema.Root, config, document.Kind == CanvasKind.Agent ? IsResolvedAtRunTime : null)
                .Select(fault => Error(node.Id, CanvasIssueCodes.ConfigInvalid, fault)));
            CheckPolicy(node, graph, issues);

            var outcome = factory.Validate(Definition(node), context);
            issues.AddRange(outcome.Issues.Select(issue => Error(node.Id, CanvasIssueCodes.NodeInvalid, string.IsNullOrEmpty(issue.Field) ? issue.Message : $"{issue.Field}: {issue.Message}")));

            CheckContainer(document, node, issues);
        }

        foreach (var edge in graph.Edges)
        {
            var source = graph.Nodes.FirstOrDefault(node => node.Id == edge.From);
            if (source is null || graph.Nodes.All(node => node.Id != edge.To))
            {
                issues.Add(Error(source?.Id, CanvasIssueCodes.EdgeNodeMissing, $"The edge from '{edge.From}' to '{edge.To}' joins a node that does not exist{(isBody ? " in its body" : string.Empty)}."));
                continue;
            }

            if (catalog.Find(source.Type, document.Kind) is { } factory && edge.Port is { } port && port != CanvasEdge.DefaultPort && !OutputPorts(factory.Descriptor, source.Config).Contains(port))
            {
                if (port != ErrorPolicy.ErrorPort)
                {
                    issues.Add(Error(source.Id, CanvasIssueCodes.EdgePortUnknown, $"The node '{source.Id}' has no output port '{port}'."));
                }
                else if (Policy(source)?.Action != ErrorAction.Branch)
                {
                    issues.Add(Error(source.Id, CanvasIssueCodes.EdgePortUnknown, $"An edge leaves the error port of '{source.Id}', whose error policy does not branch; set its action to 'branch'."));
                }
            }
        }
    }

    /// <summary>The output ports of a node: those its type declares, and those its configuration names when its type says where.</summary>
    public static IReadOnlySet<string> OutputPorts(NodeDescriptor descriptor, JsonElement config)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var ports = descriptor.Outputs.Select(output => output.Name).ToHashSet(StringComparer.Ordinal);
        if (descriptor.ConfiguredOutputs is { } property && config.ValueKind == JsonValueKind.Object && config.TryGetProperty(property, out var items) && items.ValueKind == JsonValueKind.Array)
        {
            ports.UnionWith(items.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                .Select(item => item.GetProperty("name").GetString()!));
        }

        return ports;
    }

    private static void CheckPolicy(CanvasNode node, CanvasGraph graph, List<ValidationIssue> issues)
    {
        if (node.Config.ValueKind != JsonValueKind.Object || !node.Config.TryGetProperty(ErrorPolicy.ConfigProperty, out var policy) || policy.ValueKind == JsonValueKind.Null)
        {
            return;
        }

        var faults = ErrorPolicy.Check(policy);
        issues.AddRange(faults.Select(fault => Error(node.Id, CanvasIssueCodes.ErrorPolicyInvalid, fault)));
        if (faults.Count == 0 && ErrorPolicy.FromConfig(node.Config).Action == ErrorAction.Branch && graph.Edges.All(edge => edge.From != node.Id || edge.SourcePort != ErrorPolicy.ErrorPort))
        {
            issues.Add(Warning(node.Id, CanvasIssueCodes.ErrorPortUnconnected, $"The node '{node.Id}' branches on error, but no edge leaves its error port, so a failure ends that path of the run."));
        }
    }

    private void CheckContainer(CanvasDocument document, CanvasNode node, List<ValidationIssue> issues)
    {
        var compiler = catalog.FindContainer(node.Type);
        if (node.Body is not { } body)
        {
            if (compiler is not null)
            {
                issues.Add(Error(node.Id, CanvasIssueCodes.ContainerBodyMissing, $"The node '{node.Id}' is a container and needs a body of nodes."));
            }

            return;
        }

        if (compiler is null)
        {
            issues.Add(Error(node.Id, CanvasIssueCodes.ContainerUnsupported, $"The node '{node.Id}' has a body, but nodes of the type '{node.Type}' hold none."));
            return;
        }

        var entries = Entries(body);
        if (compiler.HasBranches && entries.Count > 0)
        {
            var reachedByAny = entries.SelectMany(entry => Reachable(entry, body.Edges)).ToHashSet(StringComparer.Ordinal);
            issues.AddRange(body.Nodes.Where(inner => !reachedByAny.Contains(inner.Id))
                .Select(inner => Error(inner.Id, CanvasIssueCodes.NodeUnreachable, $"The node '{inner.Id}' cannot be reached from a branch of the body of '{node.Id}'.")));
        }
        else if (entries.Count != 1)
        {
            issues.Add(Error(node.Id, CanvasIssueCodes.ContainerEntry, entries.Count == 0
                ? $"The body of '{node.Id}' has no entry: one of its nodes must have no edge entering it."
                : $"The body of '{node.Id}' has {entries.Count} entries ({string.Join(", ", entries)}); it must have exactly one."));
        }
        else
        {
            var reached = Reachable(entries[0], body.Edges);
            issues.AddRange(body.Nodes.Where(inner => !reached.Contains(inner.Id))
                .Select(inner => Error(inner.Id, CanvasIssueCodes.NodeUnreachable, $"The node '{inner.Id}' cannot be reached from the entry of the body of '{node.Id}'.")));
        }

        if (catalog.Find(node.Type, document.Kind)?.Descriptor.BodyScope != VariableScopes.Loop && Cycle(body.Nodes, body.Edges) is { } cycle)
        {
            issues.Add(Error(cycle[0], CanvasIssueCodes.Cycle, $"The nodes {string.Join(" → ", cycle)} form a cycle in the body of '{node.Id}'; a cycle is allowed only inside a Loop body."));
        }

        CheckGraph(document, body, issues, isBody: true);
    }

    private static void CheckAgent(CanvasDocument document, List<ValidationIssue> issues)
    {
        var begin = document.Nodes.FirstOrDefault(node => node.Type == PipelineNodeTypes.Begin);
        if (begin is null)
        {
            return;
        }

        var mode = ReferenceValidator.BeginMode(document);
        if (!BeginModes.All.Contains(mode))
        {
            issues.Add(Error(begin.Id, CanvasIssueCodes.BeginMode, $"Begin's mode '{mode}' is not one of {string.Join(", ", BeginModes.All.Order(StringComparer.Ordinal))}."));
        }
        else if (mode != BeginModes.Conversational && document.Variables.Conversation.Count > 0)
        {
            issues.Add(Warning(begin.Id, CanvasIssueCodes.BeginMode, $"Begin's mode is '{mode}', which has no conversation: the conversation variables keep their values for one run only."));
        }
    }

    private static void CheckVariables(CanvasDocument document, List<ValidationIssue> issues)
    {
        foreach (var key in document.Variables.Conversation.GroupBy(variable => variable.Key, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key))
        {
            issues.Add(Error(null, CanvasIssueCodes.VariableInvalid, $"Two conversation variables have the key '{key}'."));
        }

        foreach (var key in document.Variables.Environment.GroupBy(variable => variable.Key, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key))
        {
            issues.Add(Error(null, CanvasIssueCodes.VariableInvalid, $"Two environment variables have the key '{key}'."));
        }

        foreach (var variable in document.Variables.Conversation)
        {
            if (!_variableTypes.Contains(variable.Type))
            {
                issues.Add(Error(null, CanvasIssueCodes.VariableInvalid, $"The conversation variable '{variable.Key}' has the type '{variable.Type}'; a variable is a string, number, boolean, object or array."));
            }
            else if (variable.Default is { } value && value.ValueKind != JsonValueKind.Null && !ReferenceValidator.Accepts(variable.Type, KindOf(value)))
            {
                issues.Add(Error(null, CanvasIssueCodes.VariableInvalid, $"The default of the conversation variable '{variable.Key}' is not a {variable.Type}."));
            }
        }
    }

    private static string KindOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => NodeValueTypes.String,
        JsonValueKind.Number => NodeValueTypes.Number,
        JsonValueKind.True or JsonValueKind.False => NodeValueTypes.Boolean,
        JsonValueKind.Object => NodeValueTypes.Object,
        JsonValueKind.Array => NodeValueTypes.Array,
        _ => NodeValueTypes.Any,
    };

    private static void CheckPipeline(CanvasDocument document, List<ValidationIssue> issues)
    {
        void Count(Func<string, bool> matches, int minimum, int maximum, string what)
        {
            var found = document.Nodes.Count(node => matches(node.Type));
            if (found < minimum || found > maximum)
            {
                var expected = minimum == maximum ? $"exactly {minimum}" : $"at most {maximum}";
                issues.Add(Error(null, CanvasIssueCodes.PipelineCardinality, $"A pipeline has {expected} {what}; this one has {found}."));
            }
        }

        Count(type => type == PipelineNodeTypes.Parser, 1, 1, "Parser");
        Count(PipelineNodeTypes.Chunkers.Contains, 1, 1, "chunker");
        Count(type => type == PipelineNodeTypes.Indexer, 1, 1, "Indexer");
        Count(type => type == PipelineNodeTypes.Transformer, 0, 1, "Transformer");
        Count(type => type == PipelineNodeTypes.Compiler, 0, 1, "Compiler");

        var parser = document.Nodes.FirstOrDefault(node => node.Type == PipelineNodeTypes.Parser);
        var fromParser = parser is null ? [] : Reachable(parser.Id, document.Edges);
        foreach (var chunker in document.Nodes.Where(node => PipelineNodeTypes.Chunkers.Contains(node.Type)))
        {
            if (parser is not null && !fromParser.Contains(chunker.Id))
            {
                issues.Add(Error(chunker.Id, CanvasIssueCodes.PipelineOrder, "The chunker must come after the Parser."));
            }
        }

        var chunkers = document.Nodes.Where(node => PipelineNodeTypes.Chunkers.Contains(node.Type)).Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var edge in document.Edges.Where(edge => chunkers.Contains(edge.From) && chunkers.Contains(edge.To)))
        {
            issues.Add(Error(edge.To, CanvasIssueCodes.PipelineOrder, "A chunker cannot follow another chunker: the chunks of a document are made once."));
        }

        foreach (var indexer in document.Nodes.Where(node => node.Type == PipelineNodeTypes.Indexer))
        {
            if (document.Edges.Any(edge => edge.From == indexer.Id))
            {
                issues.Add(Error(indexer.Id, CanvasIssueCodes.PipelineOrder, "The Indexer must be the last node of a pipeline."));
            }
        }
    }

    private static ErrorPolicy? Policy(CanvasNode node)
    {
        try
        {
            return ErrorPolicy.FromConfig(node.Config);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static NodeDefinition Definition(CanvasNode node) => new(node.Id, node.Type, ErrorPolicy.WithoutPolicy(node.Config)) { DisplayName = node.Name };

    private static HashSet<string> Reachable(string start, IReadOnlyList<CanvasEdge> edges)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal) { start };
        var waiting = new Queue<string>([start]);
        while (waiting.TryDequeue(out var current))
        {
            foreach (var edge in edges.Where(edge => edge.From == current && reached.Add(edge.To)))
            {
                waiting.Enqueue(edge.To);
            }
        }

        return reached;
    }

    /// <summary>A cycle of the graph, as the node ids along it, or null.</summary>
    private static List<string>? Cycle(IReadOnlyList<CanvasNode> nodes, IReadOnlyList<CanvasEdge> edges)
    {
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        var path = new List<string>();

        List<string>? Visit(string id)
        {
            state[id] = 1;
            path.Add(id);
            foreach (var next in edges.Where(edge => edge.From == id).Select(edge => edge.To))
            {
                if (state.GetValueOrDefault(next) == 1)
                {
                    return [.. path.Skip(path.IndexOf(next)), next];
                }

                if (state.GetValueOrDefault(next) == 0 && Visit(next) is { } found)
                {
                    return found;
                }
            }

            state[id] = 2;
            path.RemoveAt(path.Count - 1);
            return null;
        }

        foreach (var node in nodes)
        {
            if (state.GetValueOrDefault(node.Id) == 0 && Visit(node.Id) is { } cycle)
            {
                return cycle;
            }
        }

        return null;
    }
}
