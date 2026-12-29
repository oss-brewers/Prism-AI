using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ChunkingPlugin))]

namespace PrismRag.Plugins.Chunking;

/// <summary>The built-in chunkers: the token chunker, the title chunker, and the chunkers of the built-in templates (design document 05, section 8.3).</summary>
public sealed class ChunkingPlugin() : PrismRagPluginBase(PluginId, "Built-in chunkers", PortId.Chunker)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "chunking.builtin";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddChunker<TokenChunker>().AddChunker<OneChunker>().AddChunker<TitleChunker>()
            .AddChunker<QaChunker>().AddChunker<TableRowChunker>().AddChunker<ManualChunker>().AddChunker<PaperChunker>()
            .AddChunker<BookChunker>().AddChunker<LawsChunker>().AddChunker<PresentationChunker>().AddChunker<PictureChunker>()
            .AddChunker<AudioChunker>().AddChunker<EmailChunker>();
    }
}
