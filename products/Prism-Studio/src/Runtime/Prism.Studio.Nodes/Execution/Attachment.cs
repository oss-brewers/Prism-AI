using Microsoft.Agents.AI.Workflows;
using Prism.Studio.Canvas;
using Prism.Studio.Plans;

namespace Prism.Studio.Nodes.Execution;

/// <summary>How a node's executor joins the host (L05, section 4.1).</summary>
public enum NodeAttachment
{
    /// <summary>A step that does work: it appears in the instance's graph, and a tenant's gate policy for it can apply.</summary>
    Work = 0,

    /// <summary>Plumbing (begin, switch, the data nodes, a container's entry and exit): a tenant must not be able to put an approval on it.</summary>
    Plumbing = 1,

    /// <summary>The node is a gate of the host (approval).</summary>
    Gate = 2,
}

/// <summary>The attachment of each node type (L05, section 4.1).</summary>
public static class NodeAttachments
{
    private static readonly HashSet<string> Plumbing = new(StringComparer.Ordinal)
    {
        "begin", "switch", "text", "variable-assigner", "variable-aggregator", "data-operations", "list-operations", "loop", "iteration", "parallel",
    };

    /// <summary>How a node of a type joins the host.</summary>
    public static NodeAttachment Of(string typeId) => typeId switch
    {
        "approval" => NodeAttachment.Gate,
        _ when Plumbing.Contains(typeId) => NodeAttachment.Plumbing,
        _ => NodeAttachment.Work,
    };
}

/// <summary>Joins the executors the wiring makes to the host: Prism AI Workflow's build context in a runtime host (<c>HostAttacher</c> of the
/// runtime pack), or nothing at all on a bare Agent Framework workflow (<see cref="PlainAttacher"/>).</summary>
public interface IExecutorAttacher
{
    /// <summary>Attaches an executor the wiring made, as the attachment says.</summary>
    ExecutorBinding Attach(Executor executor, NodeAttachment attachment);

    /// <summary>Attaches a binding that is a factory rather than an instance, such as a request port.</summary>
    ExecutorBinding Raw(ExecutorBinding binding);
}

/// <summary>Attaches nothing: the bindings of a bare Agent Framework workflow, for tests and the moved compiler tests.</summary>
public sealed class PlainAttacher : IExecutorAttacher
{
    /// <summary>The one instance.</summary>
    public static PlainAttacher Instance { get; } = new();

    /// <inheritdoc />
    public ExecutorBinding Attach(Executor executor, NodeAttachment attachment) => executor;

    /// <inheritdoc />
    public ExecutorBinding Raw(ExecutorBinding binding) => binding;
}

/// <summary>A flow plan as the wiring reads it: a document of kind flow with the plan's graph and variables (L05, section 4.1).</summary>
public static class FlowPlanDocuments
{
    /// <summary>The document of a plan.</summary>
    public static CanvasDocument ToDocument(FlowPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new CanvasDocument { Kind = CanvasKind.Flow, Variables = plan.Variables, Nodes = Graph(plan.Graph).Nodes, Edges = plan.Graph.Edges };
    }

    private static CanvasGraph Graph(FlowPlanGraph graph) =>
        new([.. graph.Nodes.Select(node => new CanvasNode(node.Id, node.Type) { Config = node.Config, Body = node.Body is { } body ? Graph(body) : null })], graph.Edges);
}
