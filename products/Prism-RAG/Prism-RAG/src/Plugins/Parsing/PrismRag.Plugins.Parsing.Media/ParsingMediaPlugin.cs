using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Parsing.Media;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ParsingMediaPlugin))]

namespace PrismRag.Plugins.Parsing.Media;

/// <summary>The media parsers: images (OCR and figures for vision enhancement) and audio (transcription), with the thumbnails of images.</summary>
public sealed class ParsingMediaPlugin() : PrismRagPluginBase(PluginId, "Image and audio parsers", PortId.DocumentParser)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "parsing.media";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override bool HasNativeDependencies => true;

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(MediaParsingOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddHttpClient(HttpSpeechToText.ClientName, client => client.Timeout = Timeout.InfiniteTimeSpan);
        builder.AddDocumentParser<ImageParser>().AddDocumentParser<AudioParser>();
        builder.Services.AddSingleton<IThumbnailRenderer, ImageThumbnailRenderer>();
    }
}
