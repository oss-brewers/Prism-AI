using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Nodes;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(NodesPlugin))]

namespace PrismRag.Plugins.Nodes;

/// <summary>The built-in nodes of agent canvases (design document 04, section 5.3): flow and data, and the Agent, Categorize and Retrieval nodes.</summary>
public sealed class NodesPlugin() : PrismRagPluginBase(PluginId, "Agent canvas nodes", PortId.WorkflowNode)
{
    /// <summary>The id of the plugin, as it is listed in <c>PrismRag:Plugins:Load:Enabled</c>.</summary>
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
            .AddNodeFactory<RetrievalNodeFactory>();
    }
}
