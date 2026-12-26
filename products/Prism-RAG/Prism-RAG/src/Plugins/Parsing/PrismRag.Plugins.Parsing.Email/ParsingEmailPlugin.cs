using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Parsing.Email;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ParsingEmailPlugin))]

namespace PrismRag.Plugins.Parsing.Email;

/// <summary>The email parsers: Internet messages (EML) and Outlook messages (MSG), with their attachments.</summary>
public sealed class ParsingEmailPlugin() : PrismRagPluginBase(PluginId, "Email parsers", PortId.DocumentParser)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "parsing.email";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddDocumentParser<EmlParser>().AddDocumentParser<MsgParser>();
    }
}
