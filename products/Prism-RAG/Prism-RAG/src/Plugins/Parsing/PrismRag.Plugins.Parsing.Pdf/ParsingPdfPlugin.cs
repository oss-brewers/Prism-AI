using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Parsing.Pdf;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ParsingPdfPlugin))]

namespace PrismRag.Plugins.Parsing.Pdf;

/// <summary>The PDF parsers: the plain-text mode, in process, and the layout-aware mode, in the parser host (WP-5.3); and the thumbnail of a PDF's first page (WP-5.5).</summary>
public sealed class ParsingPdfPlugin() : PrismRagPluginBase(PluginId, "PDF parsers", PortId.DocumentParser)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "parsing.pdf";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override bool HasNativeDependencies => true;

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddDocumentParser<PdfTextParser>();
        builder.AddDocumentParser<PdfLayoutParser>();
        builder.Services.AddSingleton<IThumbnailRenderer, PdfThumbnailRenderer>();
        builder.Services.AddSingleton<IPageRenderer, PdfPageImageRenderer>();
    }
}
