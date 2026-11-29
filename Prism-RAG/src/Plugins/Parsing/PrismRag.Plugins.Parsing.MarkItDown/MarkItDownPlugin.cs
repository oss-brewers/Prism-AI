using Microsoft.Extensions.DataIngestion;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Storage;
using PrismRag.Plugins.Parsing.MarkItDown;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(MarkItDownPlugin))]

namespace PrismRag.Plugins.Parsing.MarkItDown;

/// <summary>
/// The MarkItDown reader of <c>Microsoft.Extensions.DataIngestion</c> as a parser: through the <c>markitdown</c> program
/// (<c>ExecutablePath</c>) or a MarkItDown MCP server (<c>McpEndpoint</c>); without either it registers nothing.
/// </summary>
public sealed class MarkItDownPlugin() : PrismRagPluginBase(PluginId, "MarkItDown reader", PortId.DocumentParser)
{
    /// <summary>The id of the plugin, as it is listed in <c>PrismRag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "parsing.markitdown";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(MarkItDownOptions);

    /// <inheritdoc />
    protected override PluginStability Stability => PluginStability.Preview;

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var executable = builder.Configuration[nameof(MarkItDownOptions.ExecutablePath)];
        var mcp = builder.Configuration[nameof(MarkItDownOptions.McpEndpoint)];
        if (string.IsNullOrWhiteSpace(executable) && string.IsNullOrWhiteSpace(mcp))
        {
            return;
        }

        builder.Services.AddSingleton<IDocumentParser>(provider =>
        {
            var options = provider.GetRequiredService<MarkItDownOptions>();
            IngestionDocumentReader reader = options.McpEndpoint is { } endpoint
                ? new MarkItDownMcpReader(endpoint, null)
                : new MarkItDownReader(new FileInfo(options.ExecutablePath!), options.ExtractImages);
            return new IngestionReaderAdapter(reader, provider.GetRequiredService<IBlobStore>(), options.Formats);
        });
    }
}
