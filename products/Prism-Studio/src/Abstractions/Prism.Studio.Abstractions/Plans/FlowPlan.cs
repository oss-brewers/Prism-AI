using System.Text.Json;
using System.Text.Json.Serialization;
using Prism.Studio.Canvas;

namespace Prism.Studio.Plans;

/// <summary>What the flow compiler writes and the runtime pack wires into a workflow of Prism AI Workflow (L01, section 5.2). Schema
/// <c>prism.studio/flow/1</c>.</summary>
public sealed record FlowPlan
{
    /// <summary>The schema of this plan.</summary>
    public const string Schema = "prism.studio/flow/1";

    /// <summary>The plan's schema.</summary>
    public string Plan { get; init; } = Schema;

    /// <summary>The workflow's name: <c>&lt;solution&gt;--&lt;design&gt;</c>.</summary>
    public required string Name { get; init; }

    /// <summary><c>&lt;number&gt;.0.0</c>, or <c>0.0.0-test.&lt;hash16&gt;</c> for a test publication.</summary>
    public required string Version { get; init; }

    /// <summary>The hash of the canvas document it was compiled from.</summary>
    public required string DocumentHash { get; init; }

    /// <summary>How the flow starts, from its begin node.</summary>
    public FlowMode Mode { get; init; }

    /// <summary>The flow's limits.</summary>
    public LimitSettings Limits { get; init; } = new();

    /// <summary>The conversation variables and environment entries.</summary>
    public CanvasVariables Variables { get; init; } = new();

    /// <summary>The graph.</summary>
    public required FlowPlanGraph Graph { get; init; }

    /// <summary>Properties this version of the plan does not know, kept.</summary>
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? Extensions { get; init; }
}

/// <summary>How a flow starts.</summary>
public enum FlowMode
{
    /// <summary>A conversation: each turn is a run, with the session's variables.</summary>
    Conversational,

    /// <summary>A task with an input and a result.</summary>
    Task,

    /// <summary>A call from another system.</summary>
    Webhook,
}

/// <summary>A flow's graph, or a container's body.</summary>
public sealed record FlowPlanGraph(IReadOnlyList<FlowPlanNode> Nodes, IReadOnlyList<CanvasEdge> Edges);

/// <summary>A node, with its configuration resolved: no slug of a design or a catalogue item is left in it.</summary>
public sealed record FlowPlanNode(string Id, string Type, string TypeVersion)
{
    /// <summary>The resolved configuration, holding <c>onError</c> where the node has a policy.</summary>
    public JsonElement Config { get; init; } = PlanJson.EmptyObject;

    /// <summary>A container's body.</summary>
    public FlowPlanGraph? Body { get; init; }

    /// <summary>What this node needs at build time.</summary>
    public IReadOnlyList<ResolvedRef> References { get; init; } = [];
}

/// <summary>Something a node needs at build time.</summary>
/// <param name="Kind"><c>agent</c>, <c>workflow</c>, <c>tool</c>, <c>sandbox</c>, <c>context</c> or <c>credential</c>.</param>
/// <param name="Name">Its name.</param>
public sealed record ResolvedRef(string Kind, string Name)
{
    /// <summary>Its version, where it has one.</summary>
    public string? Version { get; init; }

    /// <summary>An inline plan: a tool plan, a sandbox plan.</summary>
    public JsonElement? Inline { get; init; }
}
