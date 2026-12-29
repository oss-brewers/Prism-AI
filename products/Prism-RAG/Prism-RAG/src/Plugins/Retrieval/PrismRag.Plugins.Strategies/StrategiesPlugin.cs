using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Strategies;

[assembly: PrismRagPlugin(typeof(StrategiesPlugin))]

namespace PrismRag.Plugins.Strategies;

/// <summary>The retrieval strategies beyond <c>hybrid</c> (L08): <c>corrective</c>.</summary>
public sealed class StrategiesPlugin() : PrismRagPluginBase(PluginId, "Built-in retrieval strategies", PortId.RetrievalStrategy)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "strategies.builtin";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddRetrievalStrategy<CorrectiveStrategy>().AddRetrievalStrategy<GraphStrategy>().AddRetrievalStrategy<AgenticStrategy>();
    }
}
