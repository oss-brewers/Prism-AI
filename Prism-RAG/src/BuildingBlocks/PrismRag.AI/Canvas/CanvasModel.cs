using System.Text.Json;
using System.Text.Json.Serialization;
using PrismRag.Abstractions.Agents;

namespace PrismRag.AI.Canvas;

/// <summary>Which node catalogue a canvas draws from (design document 04, section 4).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CanvasKind>))]
public enum CanvasKind
{
    /// <summary>An agent or conversation workflow.</summary>
    [JsonStringEnumMemberName("agent")]
    Agent = 0,

    /// <summary>An ingestion pipeline.</summary>
    [JsonStringEnumMemberName("pipeline")]
    Pipeline = 1,
}

/// <summary>A variable of a conversation: a value the workflow keeps across turns.</summary>
/// <param name="Key">The name it is referenced by, as <c>{{conv.key}}</c>.</param>
/// <param name="Type">Its type: <c>string</c>, <c>number</c>, <c>boolean</c>, <c>object</c> or <c>array</c>.</param>
/// <param name="Default">Its value before anything sets it.</param>
public sealed record CanvasVariable(string Key, string Type = "string", JsonElement? Default = null);

/// <summary>A variable of the environment, referenced as <c>{{env.key}}</c>. A secret holds a reference to a credential, never its value.</summary>
/// <param name="Key">The name.</param>
/// <param name="Secret">True when it stands for a credential.</param>
public sealed record CanvasEnvironmentVariable(string Key, bool Secret = false);

/// <summary>The variables a canvas declares.</summary>
public sealed record CanvasVariables
{
    /// <summary>The variables of a conversation.</summary>
    public IReadOnlyList<CanvasVariable> Conversation { get; init; } = [];

    /// <summary>The variables of the environment.</summary>
    public IReadOnlyList<CanvasEnvironmentVariable> Environment { get; init; } = [];
}

/// <summary>A node: an instance of a node type with its configuration.</summary>
/// <param name="Id">Unique within the document, and stable across edits, so that checkpoints and logs stay meaningful.</param>
/// <param name="Type">The id of the node type in the catalogue.</param>
public sealed record CanvasNode(string Id, string Type)
{
    /// <summary>The configuration, as the node type's schema describes it. An empty object when the type has none.</summary>
    public JsonElement Config { get; init; } = CanvasJson.EmptyObject;

    /// <summary>The name a person gave the node.</summary>
    public string? Name { get; init; }

    /// <summary>The body of a container node (Loop, Iteration, Parallel), or null.</summary>
    public CanvasGraph? Body { get; init; }
}

/// <summary>A connection from an output port of one node to another node.</summary>
/// <param name="From">The node the edge leaves.</param>
/// <param name="To">The node the edge enters.</param>
public sealed record CanvasEdge(string From, string To)
{
    /// <summary>The default output port, which an edge without a port leaves from.</summary>
    public const string DefaultPort = "default";

    /// <summary>
    /// Whether a port is one a container uses inside itself, such as a Loop's start of its next round: such a port has a
    /// colon, which the ports of a canvas's edges never have. An activation on it does not end a body.
    /// </summary>
    public static bool IsContainerPort(string? port) => port is not null && port.Contains(':', StringComparison.Ordinal);

    /// <summary>Whether an activation ends the node it comes from: it is on a port other than a container's own.</summary>
    public static bool Ends(NodeActivation? activation) => activation is not null && !IsContainerPort(activation.Port);

    /// <summary>The output port of <see cref="From"/>; null for its default port.</summary>
    public string? Port { get; init; }

    /// <summary>The port the edge leaves from, the default port when none is named.</summary>
    [JsonIgnore]
    public string SourcePort => Port ?? DefaultPort;
}

/// <summary>Nodes and the edges between them: a document's graph, or a container's body.</summary>
/// <param name="Nodes">The nodes.</param>
/// <param name="Edges">The edges.</param>
public sealed record CanvasGraph(IReadOnlyList<CanvasNode> Nodes, IReadOnlyList<CanvasEdge> Edges);

/// <summary>
/// A canvas: an agent workflow or an ingestion pipeline as a versioned JSON document (design document 04, section
/// 4). It is immutable; <see cref="CanvasSerializer"/> reads and writes it, and its definition hash identifies what
/// it does, without where its nodes are drawn.
/// </summary>
public sealed record CanvasDocument
{
    /// <summary>The version of the schema this release writes.</summary>
    public const string CurrentSchemaVersion = "1.0";

    /// <summary>The version of the schema the document follows, as major.minor.</summary>
    public string SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>Which node catalogue it draws from.</summary>
    public required CanvasKind Kind { get; init; }

    /// <summary>The variables it declares.</summary>
    public CanvasVariables Variables { get; init; } = new();

    /// <summary>The nodes.</summary>
    public required IReadOnlyList<CanvasNode> Nodes { get; init; }

    /// <summary>The edges.</summary>
    public IReadOnlyList<CanvasEdge> Edges { get; init; } = [];

    /// <summary>Where each node is drawn. Presentation only: the compiler and the definition hash ignore it.</summary>
    public JsonElement? Layout { get; init; }

    /// <summary>The graph of the document.</summary>
    [JsonIgnore]
    public CanvasGraph Graph => new(Nodes, Edges);
}

/// <summary>The JSON values the model shares.</summary>
internal static class CanvasJson
{
    /// <summary>An empty JSON object.</summary>
    public static JsonElement EmptyObject { get; } = JsonDocument.Parse("{}").RootElement.Clone();
}
