using System.Text.Json;
using System.Text.Json.Serialization;

namespace Prism.Studio.Canvas;

/// <summary>The kind of a design, and so the shape its canvas has (design 03, section 2; L01, section 2). It never changes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CanvasKind>))]
public enum CanvasKind
{
    /// <summary>One agent and its attachments.</summary>
    [JsonStringEnumMemberName("agent")]
    Agent = 0,

    /// <summary>Agents and teams working together by a pattern.</summary>
    [JsonStringEnumMemberName("team")]
    Team = 1,

    /// <summary>A directed graph of steps from one <c>begin</c>; the kind <c>agent</c> of schema 1.0.</summary>
    [JsonStringEnumMemberName("flow")]
    Flow = 2,

    /// <summary>A context layer: ingestion and retrieval; the kind <c>pipeline</c> of schema 1.0.</summary>
    [JsonStringEnumMemberName("context")]
    Context = 3,
}

/// <summary>A node: an instance of a node type with its configuration (L01, section 2).</summary>
/// <param name="Id">Unique in the whole document, bodies included, and stable across edits.</param>
/// <param name="Type">The node type's id in the catalogue.</param>
public sealed record CanvasNode(string Id, string Type)
{
    /// <summary>The configuration, as the type's schema describes it; it holds <c>onError</c> where the node has an error policy.</summary>
    public JsonElement Config { get; init; } = CanvasJson.EmptyObject;

    /// <summary>The name a person gave the node. It is part of the document's hash: a run's events and a delegate's description show it.</summary>
    public string? Name { get; init; }

    /// <summary>A container's inner graph, or null.</summary>
    public CanvasGraph? Body { get; init; }

    /// <summary>Properties this release does not know, kept and written back.</summary>
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>Nodes and the edges between them: a document's graph, or a container's body.</summary>
/// <param name="Nodes">The nodes.</param>
/// <param name="Edges">The edges.</param>
public sealed record CanvasGraph(IReadOnlyList<CanvasNode> Nodes, IReadOnlyList<CanvasEdge> Edges)
{
    /// <summary>Properties this release does not know, kept and written back.</summary>
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>A design's document, schema 2.0 (design 03, section 1; L01, section 2). Immutable; the canvas library reads, writes and hashes it.
/// Unknown properties are kept at every level, so that a document written by a newer client survives an older one.</summary>
public sealed record CanvasDocument
{
    /// <summary>The schema version this release writes.</summary>
    public const string CurrentSchemaVersion = "2.0";

    /// <summary>The schema version the document follows, as major.minor.</summary>
    public string SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>The kind of the design.</summary>
    public required CanvasKind Kind { get; init; }

    /// <summary>What belongs to the design as a whole: limits, a team's pattern, a context layer's binding. Its schema depends on the kind.</summary>
    public JsonElement Settings { get; init; } = CanvasJson.EmptyObject;

    /// <summary>The variables it declares.</summary>
    public CanvasVariables Variables { get; init; } = new();

    /// <summary>The nodes.</summary>
    public required IReadOnlyList<CanvasNode> Nodes { get; init; }

    /// <summary>The edges.</summary>
    public IReadOnlyList<CanvasEdge> Edges { get; init; } = [];

    /// <summary>Where each node is drawn. It never affects behaviour and is left out of the hash.</summary>
    public JsonElement? Layout { get; init; }

    /// <summary>Properties this release does not know, kept and written back.</summary>
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? Extra { get; init; }

    /// <summary>The document's graph.</summary>
    [JsonIgnore]
    public CanvasGraph Graph => new(Nodes, Edges);
}

/// <summary>The JSON values the canvas types share.</summary>
internal static class CanvasJson
{
    /// <summary>An empty JSON object.</summary>
    public static JsonElement EmptyObject { get; } = JsonElement.Parse("{}");
}
