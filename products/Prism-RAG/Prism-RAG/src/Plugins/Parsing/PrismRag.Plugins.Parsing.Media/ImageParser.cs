using System.Globalization;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.SharedKernel;
using SkiaSharp;

namespace PrismRag.Plugins.Parsing.Media;

/// <summary>
/// Images (design document 05, section 7; FR-PARSE-026): the image is stored and becomes one figure, whose text the layout
/// analyser of the deployment recognises (setting <c>ocr</c>, on unless set off) and which vision enhancement describes
/// when the shared setting <c>vision.enabled</c> is on; at least one of the two must be. A format the decoder cannot read
/// (TIFF, SVG) is kept as a figure for the vision model, without recognised text. It runs in the parser host, because the
/// decoder and the analyser are native code.
/// </summary>
/// <param name="analyzers">The layout analysers of the deployment; the first recognises the text.</param>
/// <param name="blobs">Where the image goes.</param>
public sealed class ImageParser(IEnumerable<ILayoutAnalyzer> analyzers, IBlobStore blobs) : IDocumentParser
{
    /// <summary>The largest image the parser reads.</summary>
    public const long MaximumBytes = 64L * 1024 * 1024;

    /// <summary>
    /// The most pixels an image may have for the parser to decode it (WP-9.10, image bombs): a small file may declare a
    /// size whose decoding would take gigabytes. The upload refuses such an image before it is kept; this guards the
    /// images that arrive another way.
    /// </summary>
    public const long MaximumPixels = 100_000_000;

    /// <summary>The code of the warning for an image whose text was not recognised.</summary>
    public const string OcrSkipped = "parse.ocr-skipped";

    private const string Stage = "parse";

    private static readonly Dictionary<string, string> _mediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["png"] = "image/png",
        ["jpg"] = "image/jpeg",
        ["jpeg"] = "image/jpeg",
        ["gif"] = "image/gif",
        ["bmp"] = "image/bmp",
        ["webp"] = "image/webp",
        ["tif"] = "image/tiff",
        ["tiff"] = "image/tiff",
        ["svg"] = "image/svg+xml",
    };

    private readonly ILayoutAnalyzer? _analyzer = analyzers.FirstOrDefault();

    /// <inheritdoc />
    public ParserDescriptor Descriptor { get; } = new()
    {
        Id = "media.image",
        DisplayName = "Image",
        Version = "1.0",
        Formats = ["png", "jpg", "jpeg", "gif", "bmp", "webp", "tif", "tiff", "svg"],
        Isolation = IsolationMode.ParserHost,
        OptionsSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "ocr":{"type":"boolean","default":true,"description":"Recognise the text of the image with the layout analyser"},
              "vision":{"type":"object","properties":{"enabled":{"type":"boolean","default":false},"model":{"type":"string"},"prompt":{"type":"string"},"tables":{"type":"boolean","default":false}}}
            }}
            """),
    };

    /// <summary>True when the settings turn recognition on (the default).</summary>
    public static bool OcrEnabled(JsonElement? settings) =>
        settings is not { ValueKind: JsonValueKind.Object } given || !given.TryGetProperty("ocr", out var ocr) || ocr.ValueKind != JsonValueKind.False;

    /// <summary>True when the shared vision setting is on.</summary>
    public static bool VisionEnabled(JsonElement? settings) =>
        settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty("vision", out var vision) && vision.ValueKind == JsonValueKind.Object
        && vision.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.True;

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options)
    {
        ArgumentNullException.ThrowIfNull(file);
        return _mediaTypes.ContainsKey(file.Extension) && file.Length <= MaximumBytes;
    }

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        cancellationToken.ThrowIfCancellationRequested();
        var ocr = OcrEnabled(request.Options.Settings);
        var vision = VisionEnabled(request.Options.Settings);
        if (!ocr && !vision)
        {
            throw new PermanentPortException("An image is read by text recognition (ocr) or described by a vision model (vision.enabled); turn on at least one.");
        }

        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            await request.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            bytes = buffer.ToArray();
        }

        var extension = string.Concat(request.File.Extension.Select(char.ToLowerInvariant));
        var mediaType = _mediaTypes.GetValueOrDefault(extension, "application/octet-stream");
        var (width, height, decodable) = Measure(bytes, extension);
        progress.Report(new StageProgress(Stage, 0.2, "Read"));

        var warnings = new List<StageWarning>();
        string? text = null;
        if (ocr && decodable && _analyzer is not null)
        {
            var layout = await _analyzer.AnalyzeAsync(
                new PageImage(0, bytes, mediaType, width, height, 72),
                new LayoutOptions { RecogniseTables = false, RecogniseText = true, Languages = request.Options.Language is { } language ? [language] : [] },
                cancellationToken).ConfigureAwait(false);
            text = Text(layout);
        }
        else if (ocr)
        {
            var reason = decodable ? "the deployment has no layout analyser" : $"images of the format .{extension} cannot be decoded for it";
            if (!vision)
            {
                throw new PermanentPortException($"The text of the image cannot be recognised: {reason}. Turn on vision.enabled to have it described instead.");
            }

            warnings.Add(new StageWarning(OcrSkipped, $"The text of the image was not recognised: {reason}; the vision model describes it."));
        }

        progress.Report(new StageProgress(Stage, 0.8, "Recognised"));
        var key = BlobKey.DocumentImage(request.Workspace, request.Document, ContentHash.OfBytes(bytes).ToHex(), extension);
        using (var content = new MemoryStream(bytes, writable: false))
        {
            await blobs.PutAsync(key, content, new BlobPutOptions { ContentType = mediaType }, cancellationToken).ConfigureAwait(false);
        }

        progress.Report(new StageProgress(Stage, 1, "Parsed"));
        return new ParsedDocument
        {
            Info = new DocumentInfo { SourceFormat = extension, ParserId = Descriptor.Id, ParserVersion = Descriptor.Version, PageCount = 1 },
            Blocks = [new FigureBlock("img-1", Caption: null, OcrText: string.IsNullOrWhiteSpace(text) ? null : text) { Order = 0 }],
            Images = [new ImageAsset("img-1", key, mediaType, width, height)],
            Warnings = warnings,
        };
    }

    /// <summary>The text of a page layout: its regions in reading order, or else its lines from top to bottom.</summary>
    public static string Text(PageLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var regions = layout.Regions.Where(region => !string.IsNullOrWhiteSpace(region.Text))
            .OrderBy(region => region.ReadingOrder ?? int.MaxValue).ThenBy(region => region.Box.Top).ThenBy(region => region.Box.Left)
            .Select(region => region.Text!.Trim()).ToList();
        return regions.Count > 0
            ? string.Join('\n', regions)
            : string.Join('\n', layout.Lines.Select(line => line.Text.Trim()).Where(line => line.Length > 0));
    }

    // The size of a raster image, and whether the decoder reads it; TIFF and SVG it does not.
    private static (int Width, int Height, bool Decodable) Measure(byte[] bytes, string extension)
    {
        if (extension is "tif" or "tiff" or "svg")
        {
            return (0, 0, false);
        }

        var info = SKBitmap.DecodeBounds(bytes);
        if (info.Width <= 0 || info.Height <= 0)
        {
            throw new PermanentPortException(string.Create(CultureInfo.InvariantCulture, $"The file is not a .{extension} image that can be read."));
        }

        EnsureDecodable(info.Width, info.Height);
        return (info.Width, info.Height, true);
    }

    /// <summary>Refuses an image of more pixels than <see cref="MaximumPixels"/>, before anything decodes it.</summary>
    /// <exception cref="PermanentPortException">The image has too many pixels.</exception>
    public static void EnsureDecodable(int width, int height)
    {
        if ((long)width * height > MaximumPixels)
        {
            throw new PermanentPortException(string.Create(CultureInfo.InvariantCulture, $"The image has {width} × {height} pixels, more than the {MaximumPixels:N0} the parser decodes."));
        }
    }
}
