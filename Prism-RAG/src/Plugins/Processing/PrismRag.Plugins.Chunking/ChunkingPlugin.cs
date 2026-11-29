using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ChunkingPlugin))]

namespace PrismRag.Plugins.Chunking;

/// <summary>The built-in chunkers: the token chunker of the General template and the title chunker (WP-5.7) and the chunker of the One template.</summary>
public sealed class ChunkingPlugin() : PrismRagPluginBase(PluginId, "Built-in chunkers", PortId.Chunker)
{
    /// <summary>The id of the plugin, as it is listed in <c>PrismRag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "chunking.builtin";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddChunker<TokenChunker>().AddChunker<OneChunker>().AddChunker<TitleChunker>();
    }
}
