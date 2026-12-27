using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;

namespace Prism.Studio.Nodes.Execution;

/// <summary>One node of a flow as the wiring hands it to its factory: its id, its type and its configuration.</summary>
/// <param name="Id">The id of the node, unique in its graph.</param>
/// <param name="TypeId">The id of its node type.</param>
/// <param name="Config">Its configuration, as the type's schema describes it.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record NodeDefinition(string Id, string TypeId, JsonElement Config)
{
    /// <summary>The name the builder gave the node.</summary>
    public string? DisplayName { get; init; }
}

/// <summary>What the wiring hands a node factory when a flow is built into a workflow.</summary>
public abstract class NodeBuildContext
{
    /// <summary>The workspace the flow belongs to.</summary>
    public abstract WorkspaceId Workspace { get; }

    /// <summary>The id the executor must have, so that checkpoints and events can be traced back to the node.</summary>
    public abstract string ExecutorId { get; }

    /// <summary>The services the executor may depend on.</summary>
    public abstract IServiceProvider Services { get; }
}

/// <summary>Makes the executor of one node type when a flow is built into an Agent Framework workflow (L05, section 4.1). Its descriptor is the
/// built-in one (L01, section 3); a flow plan is valid by the time it is built, so a factory validates nothing.</summary>
public interface IWorkflowNodeFactory
{
    /// <summary>The node type it makes.</summary>
    string TypeId { get; }

    /// <summary>Creates the executor that runs the node; the wiring attaches it to the host.</summary>
    Executor CreateExecutor(NodeDefinition node, NodeBuildContext context);
}

/// <summary>A factory of a type whose descriptor is not built in, such as an extension's: it carries its descriptor itself.</summary>
public interface IDescribedNodeFactory : IWorkflowNodeFactory
{
    /// <summary>The type's descriptor.</summary>
    NodeDescriptor Descriptor { get; }
}

