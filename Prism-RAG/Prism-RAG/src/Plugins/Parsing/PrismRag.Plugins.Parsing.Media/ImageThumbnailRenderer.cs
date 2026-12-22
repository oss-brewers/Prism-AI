using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using SkiaSharp;

namespace PrismRag.Plugins.Parsing.Media;

/// <summary>
/// The thumbnails of images (FR-PARSE-031, 032): the image made small enough that its longest side fits, as PNG; an image
/// already that small is encoded as it is. It runs in the parser host, beside the image parser.
/// </summary>
public sealed class ImageThumbnailRenderer : IThumbnailRenderer
{
    /// <inheritdoc />
    public ThumbnailRendererDescriptor Descriptor { get; } = new()
    {
        Id = "media.image.thumbnail",
        Formats = ["png", "jpg", "jpeg", "gif", "bmp", "webp"],
        Isolation = IsolationMode.ParserHost,
    };

    /// <summary>Makes a bitmap small enough that its longest side is at most the given edge, and encodes it as PNG.</summary>
    public static Thumbnail Shrink(SKBitmap bitmap, int maximumEdge)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var scale = Math.Min(1.0, (double)maximumEdge / Math.Max(bitmap.Width, bitmap.Height));
        var width = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
        var height = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
        using var small = scale < 1.0 ? bitmap.Resize(new SKImageInfo(width, height), new SKSamplingOptions(SKCubicResampler.Mitchell)) : bitmap.Copy();
        using var encoded = small.Encode(SKEncodedImageFormat.Png, 100);
        return new Thumbnail(encoded.ToArray(), "image/png", width, height);
    }

    /// <inheritdoc />
    public async Task<Thumbnail?> RenderAsync(ThumbnailRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var buffer = new MemoryStream();
        await request.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        var bytes = buffer.ToArray();

        // The decoder throws, rather than answering null, on bytes it does not know; their bounds tell first.
        var bounds = SKBitmap.DecodeBounds(bytes);
        if (bounds.Width <= 0)
        {
            throw new PermanentPortException($"The file {request.File.FileName} is not an image that can be read.");
        }

        ImageParser.EnsureDecodable(bounds.Width, bounds.Height);

        using var bitmap = SKBitmap.Decode(bytes) ?? throw new PermanentPortException($"The file {request.File.FileName} is not an image that can be read.");
        return Shrink(bitmap, request.MaximumEdge);
    }
}
