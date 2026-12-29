using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Parsing.DocumentIntelligence;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(DocumentIntelligencePlugin))]

namespace PrismRag.Plugins.Parsing.DocumentIntelligence;

/// <summary>The cloud document-analysis parser; it reads nothing until <c>Endpoint</c> is set.</summary>
public sealed class DocumentIntelligencePlugin() : PrismRagPluginBase(PluginId, "Document Intelligence parser", PortId.DocumentParser)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "parsing.document-intelligence";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(DocumentIntelligenceOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddHttpClient(DocumentIntelligenceParser.ClientName, client => client.Timeout = Timeout.InfiniteTimeSpan);
        builder.AddDocumentParser<DocumentIntelligenceParser>();
    }
}
