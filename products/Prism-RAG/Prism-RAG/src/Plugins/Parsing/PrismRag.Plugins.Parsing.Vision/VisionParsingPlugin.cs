using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Parsing.Vision;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(VisionParsingPlugin))]

namespace PrismRag.Plugins.Parsing.Vision;

/// <summary>PDF transcribed page by page by a vision model.</summary>
public sealed class VisionParsingPlugin() : PrismRagPluginBase(PluginId, "Vision-model PDF parser", PortId.DocumentParser)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "parsing.vision";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddDocumentParser<VisionPdfParser>();
    }
}
