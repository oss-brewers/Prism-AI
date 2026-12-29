using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Analysis.Standard;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(AnalysisStandardPlugin))]

namespace PrismRag.Plugins.Analysis.Standard;

/// <summary>The standard text analyser, the fallback for every language no other analyser serves.</summary>
public sealed class AnalysisStandardPlugin() : PrismRagPluginBase(PluginId, "Standard text analyser", PortId.TextAnalyzer)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "analysis.standard";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddTextAnalyzer<StandardTextAnalyzer>();
    }
}
