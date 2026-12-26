using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Parsing.Docling;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(DoclingPlugin))]

namespace PrismRag.Plugins.Parsing.Docling;

/// <summary>The remote parsing service: the remote parser protocol, or docling-serve; it reads nothing until <c>Endpoint</c> is set.</summary>
public sealed class DoclingPlugin() : PrismRagPluginBase(PluginId, "Remote parsing service", PortId.DocumentParser)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "parsing.docling";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(RemoteParserOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddHttpClient(RemoteParser.ClientName, client => client.Timeout = Timeout.InfiniteTimeSpan);
        builder.AddDocumentParser<RemoteParser>();
    }
}
