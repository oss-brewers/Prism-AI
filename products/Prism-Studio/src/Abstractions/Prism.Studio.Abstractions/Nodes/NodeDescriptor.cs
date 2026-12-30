using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Prism.Studio.Canvas;

namespace Prism.Studio.Nodes;

/// <summary>A connection point of a node (moved from <c>WorkflowNodes.cs</c>).</summary>
/// <param name="Name">Unique among the node's inputs, or its outputs.</param>
/// <param name="DataType">What flows through it, such as <c>message</c> or <c>attachment</c>; <c>any</c> for anything.</param>
/// <param name="IsRequired">True when the port must be connected.</param>
/// <param name="AllowsMultiple">True when several edges may enter it.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record NodePort(string Name, string DataType, bool IsRequired = true, bool AllowsMultiple = false);

/// <summary>A value a node writes when it finishes, or one a container gives its body (moved).</summary>
/// <param name="Name">Referred to as <c>{{nodeId.name}}</c>, or <c>{{loop.name}}</c> and <c>{{item.name}}</c>.</param>
/// <param name="Type">One of <see cref="NodeValueTypes"/>.</param>
/// <param name="Description">What it holds, for the reference picker.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record NodeValue(string Name, string Type = NodeValueTypes.Any, string? Description = null);

/// <summary>The types of a value of a canvas, as references to it are checked (L03, section 2.4).</summary>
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

    /// <summary>A blob handle (new in Studio).</summary>
    public const string File = "file";

    /// <summary>Any value: no check is made.</summary>
    public const string Any = "any";

    /// <summary>Every type, in the order above.</summary>
    public static IReadOnlyList<string> All { get; } = [String, Number, Boolean, Object, Array, File, Any];
}

/// <summary>The kinds of request a node suspends its run with; each is the prefix of the request port's id (moved).</summary>
public static class NodeRequestKinds
{
    /// <summary>A person supplies input.</summary>
    public const string Input = "input";

    /// <summary>A person approves or rejects.</summary>
    public const string Approval = "approval";

    /// <summary>The run waits for something outside it: a child flow to end, a time to come, an event to arrive (T7.3). The runtime answers.</summary>
    public const string Wait = "wait";

    /// <summary>The id of a node's request port of a kind: <c>&lt;kind&gt;:&lt;nodeId&gt;</c>.</summary>
    public static string PortId(string kind, string nodeId) => $"{kind}:{nodeId}";
}

/// <summary>What a node is on its canvas, which decides how it is drawn and which structural rules apply (L01, section 3).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NodeRole>))]
public enum NodeRole
{
    /// <summary>A step of a flow, or a node of a context canvas's lanes.</summary>
    [JsonStringEnumMemberName("step")]
    Step = 0,

    /// <summary>A node with a body: loop, iteration, parallel.</summary>
    [JsonStringEnumMemberName("container")]
    Container = 1,

    /// <summary>The one agent node of an agent canvas, that attachments connect to.</summary>
    [JsonStringEnumMemberName("hub")]
    Hub = 2,

    /// <summary>A node connected to the hub on one of its ports.</summary>
    [JsonStringEnumMemberName("attachment")]
    Attachment = 3,

    /// <summary>A node of a team canvas: lead, entry, member, combine, manager.</summary>
    [JsonStringEnumMemberName("member")]
    Member = 4,

    /// <summary>A stage of an ingestion route.</summary>
    [JsonStringEnumMemberName("stage")]
    Stage = 5,
}

/// <summary>The capabilities a node type may require (design 03, section 3).</summary>
public static class NodeCapabilities
{
    /// <summary>A context plane: Prism-RAG is bound.</summary>
    public const string Context = "context";

    /// <summary>Sandboxes, for code.</summary>
    public const string Sandbox = "sandbox";

    /// <summary>Memories of a context layer.</summary>
    public const string Memory = "memory";
}

/// <summary>The ids of the catalogue's categories, which the palette groups node types by.</summary>
public static class NodeCategories
{
    /// <summary>The categories, with the names a person reads, in the palette's order.</summary>
    public static IReadOnlyList<(string Id, string Name)> All { get; } =
    [
        ("control", "Control"), ("ai", "AI"), ("logic", "Logic"), ("people", "People"), ("integration", "Integration"), ("output", "Output"),
        ("data", "Data"), ("context", "Context"), ("attachments", "Attachments"), ("team", "Team"), ("ingestion", "Ingestion"), ("retrieval", "Retrieval"),
    ];
}

/// <summary>What a node type is: enough for the canvas to draw it and for the validator to check it (L01, section 3; design 03, section 3).
/// Moved from <c>WorkflowNodes.cs</c> and extended with the kinds it belongs to, its version, provider, requirements and role.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record NodeDescriptor
{
    /// <summary>The type's id, such as <c>switch</c>; unique within each kind it belongs to.</summary>
    public required string TypeId { get; init; }

    /// <summary>The name shown on the canvas.</summary>
    public required string DisplayName { get; init; }

    /// <summary>The id of its category (<see cref="NodeCategories"/>).</summary>
    public required string Category { get; init; }

    /// <summary>What the node does.</summary>
    public string? Description { get; init; }

    /// <summary>The kinds of design it may be drawn in.</summary>
    public IReadOnlyList<CanvasKind> Kinds { get; init; } = [CanvasKind.Flow];

    /// <summary>The version of the type, which the runtime pack must support (<c>CNV-306</c>).</summary>
    public string TypeVersion { get; init; } = "1";

    /// <summary>Where it comes from: <c>studio</c>, <c>prism-rag</c>, or an extension package's id.</summary>
    public string Provider { get; init; } = "studio";

    /// <summary>The capabilities it needs (<see cref="NodeCapabilities"/>).</summary>
    public IReadOnlyList<string> Requires { get; init; } = [];

    /// <summary>What it is on its canvas.</summary>
    public NodeRole Role { get; init; } = NodeRole.Step;

    /// <summary>The JSON Schema of its configuration, with the annotations of L01, section 3 (<c>x-accepts</c> and the others). The panel is
    /// generated from it.</summary>
    public JsonElement ConfigSchema { get; init; } = EmptySchema;

    /// <summary>Its input ports.</summary>
    public IReadOnlyList<NodePort> Inputs { get; init; } = [];

    /// <summary>Its output ports.</summary>
    public IReadOnlyList<NodePort> Outputs { get; init; } = [];

    /// <summary>A pointer into the configuration whose items each add an output port, named by the item's <c>name</c>, such as a switch's
    /// cases; null when the ports are only <see cref="Outputs"/>.</summary>
    public string? ConfiguredOutputs { get; init; }

    /// <summary>The values it writes when it finishes.</summary>
    public IReadOnlyList<NodeValue> OutputValues { get; init; } = [];

    /// <summary>A pointer into the configuration whose items each add an output value (<c>name</c>, <c>type</c>); null when none.</summary>
    public string? ConfiguredValues { get; init; }

    /// <summary>For a container, the scope its body reads: <c>loop</c> or <c>item</c>; null otherwise.</summary>
    public string? BodyScope { get; init; }

    /// <summary>The values a container gives its body under <see cref="BodyScope"/>.</summary>
    public IReadOnlyList<NodeValue> BodyValues { get; init; } = [];

    /// <summary>The kinds of request it may suspend its run with (<see cref="NodeRequestKinds"/>).</summary>
    public IReadOnlyList<string> RequestPorts { get; init; } = [];

    /// <summary>False when the node may appear only once in a document (<c>CNV-204</c>).</summary>
    public bool Repeatable { get; init; } = true;

    /// <summary>Hints for the canvas and for the kinds' structural rules: <c>icon</c>; an attachment's <c>port</c> and <c>side</c>; a
    /// member's <c>teamRole</c>; a context node's <c>lane</c>, <c>column</c>, <c>stage</c>, <c>stageRequired</c>, <c>source</c>, <c>route</c>,
    /// <c>strategy</c> (<c>true</c> on a retrieval strategy, the node a retrieval is tried with and compared by), and a function's
    /// <c>attachesTo</c>; a flow node's <c>answers</c>.</summary>
    public IReadOnlyDictionary<string, string> UiHints { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>The schema of a type without configuration: an object.</summary>
    public static JsonElement EmptySchema { get; } = JsonElement.Parse("""{"type":"object"}""");
}

/// <summary>Node types that are drawn but never executed, or whose executors are not loaded: the attachments of an agent canvas, the members
/// of a team, the stages of a context canvas, a node pack's descriptor file (L01, section 3).</summary>
public interface INodeDescriptorSource
{
    /// <summary>The descriptors it contributes.</summary>
    IReadOnlyList<NodeDescriptor> Describe();
}
