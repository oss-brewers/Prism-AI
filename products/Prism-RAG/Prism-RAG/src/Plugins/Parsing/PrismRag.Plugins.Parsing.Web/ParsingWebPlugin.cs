using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Parsing.Web;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ParsingWebPlugin))]

namespace PrismRag.Plugins.Parsing.Web;

/// <summary>The HTML and EPUB parsers.</summary>
public sealed class ParsingWebPlugin() : PrismRagPluginBase(PluginId, "Web page and e-book parsers", PortId.DocumentParser)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "parsing.web";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddDocumentParser<HtmlParser>().AddDocumentParser<EpubParser>();
    }
}
