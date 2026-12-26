using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Analysis.Cjk;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(AnalysisCjkPlugin))]

namespace PrismRag.Plugins.Analysis.Cjk;

/// <summary>The CJK text analyser, which serves Chinese, Japanese and Korean; the standard analyser serves every other language.</summary>
public sealed class AnalysisCjkPlugin() : PrismRagPluginBase(PluginId, "CJK text analyser", PortId.TextAnalyzer)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "analysis.cjk";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddTextAnalyzer<CjkTextAnalyzer>();
    }
}
