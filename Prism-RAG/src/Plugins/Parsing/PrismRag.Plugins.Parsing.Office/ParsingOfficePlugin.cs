using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Parsing.Office;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ParsingOfficePlugin))]

namespace PrismRag.Plugins.Parsing.Office;

/// <summary>The Word and Excel parsers.</summary>
public sealed class ParsingOfficePlugin() : PrismRagPluginBase(PluginId, "Office parsers", PortId.DocumentParser)
{
    /// <summary>The id of the plugin, as it is listed in <c>PrismRag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "parsing.office";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddDocumentParser<DocxParser>().AddDocumentParser<XlsxParser>();
    }
}
