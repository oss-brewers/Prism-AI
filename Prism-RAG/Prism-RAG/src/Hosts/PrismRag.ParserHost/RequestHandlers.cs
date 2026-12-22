using System.Collections.Frozen;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Infrastructure.ParserHosting;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.ParserHost;

/// <summary>
/// The operation <c>parse</c>: runs the named parser on the source, with the page limit of the host, writes the parsed
/// document to <see cref="ResultFile"/> in the output folder, and names the blobs the parser stored there.
/// </summary>
internal sealed class ParseRequestHandler(IEnumerable<IDocumentParser> parsers, RequestBlobStore blobs, ParserHostOptions limits)
{
    /// <summary>The file of the parsed document in the output folder.</summary>
    public const string ResultFile = "parsed.json";

    private readonly FrozenDictionary<string, IDocumentParser> _parsers = parsers.ToFrozenDictionary(parser => parser.Descriptor.Id, StringComparer.Ordinal);

    /// <summary>The ids of the parsers, in order.</summary>
    public IReadOnlyList<string> ParserIds => [.. _parsers.Keys.Order(StringComparer.Ordinal)];

    public async Task<ParserHostMessage> RunAsync(ParseMessage message, IProgress<ProgressMessage> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var parser = _parsers.GetValueOrDefault(message.ParserId)
            ?? throw new PermanentPortException($"The parser host has no parser '{message.ParserId}'. It loads: {string.Join(", ", ParserIds)}.");
        if (!File.Exists(message.SourcePath))
        {
            throw new PermanentPortException("The parser host was given a source that does not exist.");
        }

        Directory.CreateDirectory(message.OutputDirectory);
        using var scope = blobs.Begin(message.OutputDirectory);
        var content = File.OpenRead(message.SourcePath);
        await using (content.ConfigureAwait(false))
        {
            var request = new ParseRequest
            {
                Workspace = WorkspaceId.Parse(message.Workspace),
                Document = DocumentId.Parse(message.Document),
                File = new SourceFileInfo(message.File.FileName, message.File.Extension, message.File.Length, message.File.MediaType)
                {
                    Hash = message.File.Hash is { Length: 64 } hex ? ContentHash.FromBytes(Convert.FromHexString(hex)) : null,
                },
                Content = content,
                Options = new ParserOptions
                {
                    Settings = message.Options.Settings,
                    Language = message.Options.Language,
                    MaximumPages = Math.Min(message.Options.MaximumPages ?? int.MaxValue, limits.MaximumPages),
                    RemoveHeadersAndFooters = message.Options.RemoveHeadersAndFooters,
                },
            };

            var parsed = await parser.ParseAsync(request, new StageRelay(progress), cancellationToken).ConfigureAwait(false);
            await File.WriteAllBytesAsync(Path.Combine(message.OutputDirectory, ResultFile), ParsedDocumentSerializer.SerializeToUtf8Bytes(parsed), cancellationToken).ConfigureAwait(false);
        }

        return new ResultMessage { ResultFile = ResultFile, Blobs = scope.Blobs };
    }

    private sealed class StageRelay(IProgress<ProgressMessage> progress) : IProgress<StageProgress>
    {
        public void Report(StageProgress value) => progress.Report(new ProgressMessage(value.Stage, value.Fraction, value.Message));
    }
}

/// <summary>
/// The operation <c>analyze-page</c>: runs the named layout analyser on a page image within the pixel limit of the host,
/// and writes the <see cref="PageLayout"/> to <see cref="ResultFile"/> in the output folder.
/// </summary>
internal sealed class AnalyzePageRequestHandler(IEnumerable<ILayoutAnalyzer> analyzers, ParserHostOptions limits)
{
    /// <summary>The file of the page layout in the output folder.</summary>
    public const string ResultFile = "layout.json";

    private readonly FrozenDictionary<string, ILayoutAnalyzer> _analyzers = analyzers.ToFrozenDictionary(analyzer => analyzer.Descriptor.Id, StringComparer.Ordinal);

    /// <summary>The ids of the layout analysers, in order.</summary>
    public IReadOnlyList<string> AnalyzerIds => [.. _analyzers.Keys.Order(StringComparer.Ordinal)];

    public async Task<ParserHostMessage> RunAsync(AnalyzePageMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var analyzer = _analyzers.GetValueOrDefault(message.AnalyzerId)
            ?? throw new PermanentPortException($"The parser host has no layout analyser '{message.AnalyzerId}'.");
        var pixels = (long)message.Width * message.Height;
        if (pixels > limits.MaximumPixelsPerPage)
        {
            throw new PermanentPortException($"The page image has {pixels} pixels, more than the limit of {limits.MaximumPixelsPerPage}.");
        }

        var data = await File.ReadAllBytesAsync(message.ImagePath, cancellationToken).ConfigureAwait(false);
        var layout = await analyzer.AnalyzeAsync(
            new PageImage(message.PageIndex, data, message.MediaType, message.Width, message.Height, message.Dpi),
            new LayoutOptions { Languages = message.Languages, RecogniseTables = message.RecogniseTables, RecogniseText = message.RecogniseText },
            cancellationToken).ConfigureAwait(false);
        Directory.CreateDirectory(message.OutputDirectory);
        await File.WriteAllBytesAsync(Path.Combine(message.OutputDirectory, ResultFile), JsonSerializer.SerializeToUtf8Bytes(layout, ParserHostProtocol.SerializerOptions), cancellationToken).ConfigureAwait(false);
        return new ResultMessage { ResultFile = ResultFile };
    }
}

/// <summary>
/// The operation <c>thumbnail</c>: runs the named thumbnail renderer on the source and writes the image and its
/// <see cref="ThumbnailResult"/> (<see cref="ResultFile"/>) into the output folder; a file with nothing to show gives a
/// result without a file.
/// </summary>
internal sealed class ThumbnailRequestHandler(IEnumerable<IThumbnailRenderer> renderers)
{
    /// <summary>The file of the thumbnail's description in the output folder.</summary>
    public const string ResultFile = "thumbnail.json";

    private readonly FrozenDictionary<string, IThumbnailRenderer> _renderers = renderers.ToFrozenDictionary(renderer => renderer.Descriptor.Id, StringComparer.Ordinal);

    public async Task<ParserHostMessage> RunAsync(ThumbnailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var renderer = _renderers.GetValueOrDefault(message.RendererId)
            ?? throw new PermanentPortException($"The parser host has no thumbnail renderer '{message.RendererId}'.");
        if (!File.Exists(message.SourcePath))
        {
            throw new PermanentPortException("The parser host was given a source that does not exist.");
        }

        Thumbnail? thumbnail;
        var content = File.OpenRead(message.SourcePath);
        await using (content.ConfigureAwait(false))
        {
            thumbnail = await renderer.RenderAsync(
                new ThumbnailRequest(new SourceFileInfo(message.File.FileName, message.File.Extension, message.File.Length, message.File.MediaType), content, message.MaximumEdge),
                cancellationToken).ConfigureAwait(false);
        }

        if (thumbnail is null)
        {
            return new ResultMessage();
        }

        Directory.CreateDirectory(message.OutputDirectory);
        const string image = "thumbnail.bin";
        await File.WriteAllBytesAsync(Path.Combine(message.OutputDirectory, image), thumbnail.Data.ToArray(), cancellationToken).ConfigureAwait(false);
        await File.WriteAllBytesAsync(
            Path.Combine(message.OutputDirectory, ResultFile),
            JsonSerializer.SerializeToUtf8Bytes(new ThumbnailResult(image, thumbnail.MediaType, thumbnail.Width, thumbnail.Height), ParserHostProtocol.SerializerOptions),
            cancellationToken).ConfigureAwait(false);
        return new ResultMessage { ResultFile = ResultFile };
    }
}

/// <summary>
/// The operation <c>render-pages</c>: runs the named page renderer on the source, within the page and pixel limits of the
/// host, and writes each page's image and the list of <see cref="RenderedPage"/>s (<see cref="ResultFile"/>) into the output
/// folder.
/// </summary>
internal sealed class RenderPagesRequestHandler(IEnumerable<IPageRenderer> renderers, ParserHostOptions limits)
{
    /// <summary>The file of the list of pages in the output folder.</summary>
    public const string ResultFile = "pages.json";

    private readonly FrozenDictionary<string, IPageRenderer> _renderers = renderers.ToFrozenDictionary(renderer => renderer.Descriptor.Id, StringComparer.Ordinal);

    public async Task<ParserHostMessage> RunAsync(RenderPagesMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var renderer = _renderers.GetValueOrDefault(message.RendererId)
            ?? throw new PermanentPortException($"The parser host has no page renderer '{message.RendererId}'.");
        if (!File.Exists(message.SourcePath))
        {
            throw new PermanentPortException("The parser host was given a source that does not exist.");
        }

        IReadOnlyList<PageImage> images;
        var content = File.OpenRead(message.SourcePath);
        await using (content.ConfigureAwait(false))
        {
            images = await renderer.RenderAsync(
                new PageRenderRequest(new SourceFileInfo(message.File.FileName, message.File.Extension, message.File.Length, message.File.MediaType), content, [.. message.PageIndexes.Where(index => index < limits.MaximumPages)], message.Dpi),
                cancellationToken).ConfigureAwait(false);
        }

        Directory.CreateDirectory(message.OutputDirectory);
        var pages = new List<RenderedPage>();
        foreach (var image in images)
        {
            if ((long)image.Width * image.Height > limits.MaximumPixelsPerPage)
            {
                throw new PermanentPortException($"Page {image.PageIndex + 1} has {(long)image.Width * image.Height} pixels, more than the limit of {limits.MaximumPixelsPerPage}; render it at a lower resolution.");
            }

            var file = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"page-{image.PageIndex:D5}.png");
            await File.WriteAllBytesAsync(Path.Combine(message.OutputDirectory, file), image.Data.ToArray(), cancellationToken).ConfigureAwait(false);
            pages.Add(new RenderedPage(image.PageIndex, file, image.MediaType, image.Width, image.Height, image.Dpi));
        }

        await File.WriteAllBytesAsync(Path.Combine(message.OutputDirectory, ResultFile), JsonSerializer.SerializeToUtf8Bytes(pages, ParserHostProtocol.SerializerOptions), cancellationToken).ConfigureAwait(false);
        return new ResultMessage { ResultFile = ResultFile };
    }
}

/// <summary>The operation <c>ping</c>: an empty result, from a process that reads its input.</summary>
internal static class PingHandler
{
    public static ResultMessage Answer(PingMessage message) => new() { Id = message.Id };
}
