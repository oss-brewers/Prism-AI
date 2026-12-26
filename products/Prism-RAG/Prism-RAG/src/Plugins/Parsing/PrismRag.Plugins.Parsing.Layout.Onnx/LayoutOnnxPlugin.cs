using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Parsing.Layout.Onnx;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(LayoutOnnxPlugin))]

namespace PrismRag.Plugins.Parsing.Layout.Onnx;

/// <summary>The layout analyser on a model pack of ONNX models.</summary>
public sealed class LayoutOnnxPlugin() : PrismRagPluginBase(PluginId, "Layout analyser (ONNX model pack)", PortId.LayoutAnalyzer)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "layout.onnx";

    /// <inheritdoc />
    protected override string? License => "MIT";

    /// <inheritdoc />
    protected override bool HasNativeDependencies => true;

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(OnnxLayoutOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddLayoutAnalyzer<OnnxLayoutAnalyzer>();
    }
}
