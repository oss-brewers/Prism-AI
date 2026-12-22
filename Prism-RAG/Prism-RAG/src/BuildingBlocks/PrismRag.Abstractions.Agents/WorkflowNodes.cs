using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Common;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Agents;

/// <summary>Which kind of graph a node may be used in.</summary>
public enum NodeCategory
{
    /// <summary>Agent and conversation workflows.</summary>
    Agent = 0,

    /// <summary>Ingestion pipelines.</summary>
    Ingestion = 1,

    /// <summary>Both.</summary>
    Shared = 2,
}

/// <summary>A connection point of a node.</summary>
/// <param name="Name">The name of the port, unique among the inputs or the outputs of the node.</param>
/// <param name="DataType">The kind of value that flows through it, for example <c>message</c>, <c>text</c> or <c>chunks</c>.</param>
/// <param name="IsRequired">True when the port must be connected.</param>
/// <param name="AllowsMultiple">True when several edges may be connected to it.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record NodePort(string Name, string DataType, bool IsRequired = true, bool AllowsMultiple = false);

/// <summary>The types a value of a canvas has, as references to it are checked (design document 04, section 4).</summary>
public static class NodeValueTypes
{
    /// <summary>Text.</summary>
    public const string String = "string";

    /// <summary>A number.</summary>
    public const string Number = "number";

    /// <summary>True or false.</summary>
    public const string Boolean = "boolean";

    /// <summary>A JSON object.</summary>
    public const string Object = "object";

    /// <summary>A JSON array.</summary>
    public const string Array = "array";

    /// <summary>Any value: no check is made.</summary>
    public const string Any = "any";
}

/// <summary>The kinds of request a node suspends its run with; each is the prefix of the request port's id.</summary>
public static class NodeRequestKinds
{
    /// <summary>A person supplies input: text or a form.</summary>
    public const string Input = "input";

    /// <summary>A person approves or rejects something: a tool call, or the repeat of an effect.</summary>
    public const string Approval = "approval";

    /// <summary>The id of a node's request port of a kind: <c>&lt;kind&gt;:&lt;nodeId&gt;</c>.</summary>
    public static string PortId(string kind, string nodeId) => $"{kind}:{nodeId}";
}

/// <summary>A named value a node writes when it finishes, or a variable a container gives its body.</summary>
/// <param name="Name">The name it is referenced by, as <c>{{nodeId.name}}</c> or <c>{{loop.name}}</c>.</param>
/// <param name="Type">One of <see cref="NodeValueTypes"/>.</param>
/// <param name="Description">What it holds, for the variable picker.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record NodeValue(string Name, string Type = NodeValueTypes.Any, string? Description = null);

/// <summary>What a node type is: enough for the canvas to draw it and for the platform to validate it.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record NodeDescriptor
{
    /// <summary>The id of the node type, for example <c>agent.llm</c>.</summary>
    public required string TypeId { get; init; }

    /// <summary>The name shown on the canvas.</summary>
    public required string DisplayName { get; init; }

    /// <summary>Which kind of graph it may be used in.</summary>
    public required NodeCategory Category { get; init; }

    /// <summary>What the node does.</summary>
    public string? Description { get; init; }

    /// <summary>The schema of its configuration. The canvas renders the form from it.</summary>
    public JsonSchemaDocument ConfigSchema { get; init; } = JsonSchemaDocument.Empty;

    /// <summary>Its input ports.</summary>
    public IReadOnlyList<NodePort> Inputs { get; init; } = [];

    /// <summary>Its output ports.</summary>
    public IReadOnlyList<NodePort> Outputs { get; init; } = [];

    /// <summary>
    /// The property of the configuration that names further output ports: an array of objects whose <c>name</c> is a
    /// port, such as the cases of a Switch or the categories of a Categorize node; null when the ports are only
    /// <see cref="Outputs"/>.
    /// </summary>
    public string? ConfiguredOutputs { get; init; }

    /// <summary>The named values it writes when it finishes, which later nodes reference as <c>{{nodeId.name}}</c>.</summary>
    public IReadOnlyList<NodeValue> OutputValues { get; init; } = [];

    /// <summary>
    /// For a container (Loop, Iteration), the scope its body reads its variables from: <c>loop</c> or <c>item</c>; null
    /// for any other node.
    /// </summary>
    public string? BodyScope { get; init; }

    /// <summary>The variables a container gives its body under <see cref="BodyScope"/>.</summary>
    public IReadOnlyList<NodeValue> BodyValues { get; init; } = [];

    /// <summary>
    /// The kinds of request the node may suspend its run with (<see cref="NodeRequestKinds"/>): the compiler binds a
    /// request port <c>&lt;kind&gt;:&lt;nodeId&gt;</c> for each.
    /// </summary>
    public IReadOnlyList<string> RequestPorts { get; init; } = [];

    /// <summary>True when the node runs code in the operator's sandbox; a canvas with one is not valid without a sandbox (FR-TOOL-022).</summary>
    public bool RequiresSandbox { get; init; }

    /// <summary>
    /// The property of the configuration that declares further output values, besides <see cref="OutputValues"/>: an
    /// array of <c>{ "name": …, "type": … }</c>, such as the outputs of a Code node; null when there are none.
    /// </summary>
    public string? ConfiguredValues { get; init; }

    /// <summary>
    /// False when the node has an effect that must not happen twice, such as sending an email: after a recovery it asks
    /// for confirmation through an approval request instead of repeating it (design document 04, section 6.4).
    /// </summary>
    public bool Repeatable { get; init; } = true;

    /// <summary>Hints for the canvas, such as <c>icon</c> and <c>colour</c>.</summary>
    public IReadOnlyDictionary<string, string> UiHints { get; init; } = FrozenDictionary<string, string>.Empty;
}

/// <summary>One node of a graph as a person drew it.</summary>
/// <param name="Id">The id of the node, unique in its graph.</param>
/// <param name="TypeId">The id of its node type.</param>
/// <param name="Config">Its configuration, as the schema of the node type describes it.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record NodeDefinition(string Id, string TypeId, JsonElement Config)
{
    /// <summary>The name the person gave the node.</summary>
    public string? DisplayName { get; init; }
}

/// <summary>A connection between an output port of one node and an input port of another.</summary>
/// <param name="SourceNodeId">The node the edge leaves.</param>
/// <param name="SourcePort">The output port it leaves from.</param>
/// <param name="TargetNodeId">The node the edge enters.</param>
/// <param name="TargetPort">The input port it enters at.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record GraphEdge(string SourceNodeId, string SourcePort, string TargetNodeId, string TargetPort);

/// <summary>The graph a node is validated in, so that a node can check what it is connected to.</summary>
public sealed class GraphValidationContext
{
    private readonly FrozenDictionary<string, NodeDefinition> _nodes;

    /// <summary>Creates the context of one graph.</summary>
    /// <exception cref="ArgumentException">Two nodes share an id.</exception>
    public GraphValidationContext(NodeCategory graphKind, IReadOnlyList<NodeDefinition> nodes, IReadOnlyList<GraphEdge> edges)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(edges);

        if (nodes.Select(node => node.Id).Distinct(StringComparer.Ordinal).Count() != nodes.Count)
        {
            throw new ArgumentException("Two nodes of a graph cannot share an id.", nameof(nodes));
        }

        GraphKind = graphKind;
        Nodes = [.. nodes];
        Edges = [.. edges];
        _nodes = Nodes.ToFrozenDictionary(node => node.Id, StringComparer.Ordinal);
    }

    /// <summary>Whether the graph is an agent workflow or an ingestion pipeline.</summary>
    public NodeCategory GraphKind { get; }

    /// <summary>The nodes.</summary>
    public IReadOnlyList<NodeDefinition> Nodes { get; }

    /// <summary>The edges.</summary>
    public IReadOnlyList<GraphEdge> Edges { get; }

    /// <summary>The node with the given id, or null.</summary>
    public NodeDefinition? FindNode(string nodeId) => _nodes.GetValueOrDefault(nodeId);

    /// <summary>The edges that enter a node, at one port or at any.</summary>
    public IReadOnlyList<GraphEdge> IncomingEdges(string nodeId, string? port = null) =>
        [.. Edges.Where(edge => edge.TargetNodeId == nodeId && (port is null || edge.TargetPort == port))];

    /// <summary>The edges that leave a node, from one port or from any.</summary>
    public IReadOnlyList<GraphEdge> OutgoingEdges(string nodeId, string? port = null) =>
        [.. Edges.Where(edge => edge.SourceNodeId == nodeId && (port is null || edge.SourcePort == port))];
}

/// <summary>What the platform hands a node factory when a graph is compiled into a workflow.</summary>
public abstract class NodeBuildContext
{
    /// <summary>The workspace the graph belongs to.</summary>
    public abstract WorkspaceId Workspace { get; }

    /// <summary>The id the executor must have, so that checkpoints and events can be traced back to the node.</summary>
    public abstract string ExecutorId { get; }

    /// <summary>The graph the node is part of.</summary>
    public abstract GraphValidationContext Graph { get; }

    /// <summary>The services the executor may depend on.</summary>
    public abstract IServiceProvider Services { get; }
}

/// <summary>
/// Makes one type of canvas node. The platform validates a node with it when a graph is saved, and asks it
/// for an executor when the graph is compiled into an Agent Framework workflow.
/// </summary>
public interface IWorkflowNodeFactory
{
    /// <summary>What the node type is.</summary>
    NodeDescriptor Descriptor { get; }

    /// <summary>Checks a node and its connections.</summary>
    ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph);

    /// <summary>Creates the executor that runs the node.</summary>
    ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context);
}
