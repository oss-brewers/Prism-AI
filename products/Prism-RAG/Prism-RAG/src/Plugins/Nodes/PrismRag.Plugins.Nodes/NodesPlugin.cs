using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Plugins;
using PrismRag.AI.Canvas;
using PrismRag.Plugins.Nodes;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(NodesPlugin))]

namespace PrismRag.Plugins.Nodes;

/// <summary>The built-in nodes of agent canvases (design document 04, section 5.3): flow and data; the Agent, Categorize and Retrieval nodes; Memory read and Memory write; and the Loop, Iteration and Parallel containers.</summary>
public sealed class NodesPlugin() : PrismRagPluginBase(PluginId, "Agent canvas nodes", PortId.WorkflowNode, PortId.AgentTool)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "nodes.builtin";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .AddNodeFactory<BeginNodeFactory>()
            .AddNodeFactory<MessageNodeFactory>()
            .AddNodeFactory<AwaitResponseNodeFactory>()
            .AddNodeFactory<SwitchNodeFactory>()
            .AddNodeFactory<TextNodeFactory>()
            .AddNodeFactory<VariableAssignerNodeFactory>()
            .AddNodeFactory<VariableAggregatorNodeFactory>()
            .AddNodeFactory<AgentNodeFactory>()
            .AddNodeFactory<CategorizeNodeFactory>()
            .AddNodeFactory<RetrievalNodeFactory>()
            .AddNodeFactory<MemoryReadNodeFactory>()
            .AddNodeFactory<MemoryWriteNodeFactory>()
            .AddNodeFactory<LoopNodeFactory>()
            .AddNodeFactory<IterationNodeFactory>()
            .AddNodeFactory<ParallelNodeFactory>()
            .AddNodeFactory<ToolNodeFactory>()
            .AddNodeFactory<DataOperationsNodeFactory>()
            .AddNodeFactory<ListOperationsNodeFactory>()
            .AddNodeFactory<DocumentGeneratorNodeFactory>()
            .AddNodeFactory<MultiAgentNodeFactory>()
            .AddToolProvider<BuiltInToolProvider>();
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IContainerNodeCompiler, LoopContainerCompiler>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IContainerNodeCompiler, IterationContainerCompiler>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IContainerNodeCompiler, ParallelContainerCompiler>());
    }
}
