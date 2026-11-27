using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Parsing.Pdf;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ParsingPdfPlugin))]

namespace PrismRag.Plugins.Parsing.Pdf;

/// <summary>The PDF plain-text parser.</summary>
public sealed class ParsingPdfPlugin() : PrismRagPluginBase(PluginId, "PDF plain-text parser", PortId.DocumentParser)
{
    /// <summary>The id of the plugin, as it is listed in <c>PrismRag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "parsing.pdf";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddDocumentParser<PdfTextParser>();
    }
}
