using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ParsingTextPlugin))]

namespace PrismRag.Plugins.Parsing.Text;

/// <summary>The parsers of plain text, Markdown, JSON, XML and CSV.</summary>
public sealed class ParsingTextPlugin() : PrismRagPluginBase(PluginId, "Text parsers", PortId.DocumentParser)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "parsing.text";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .AddDocumentParser<PlainTextParser>()
            .AddDocumentParser<MarkdownParser>()
            .AddDocumentParser<JsonParser>()
            .AddDocumentParser<XmlParser>()
            .AddDocumentParser<CsvParser>();
    }
}
