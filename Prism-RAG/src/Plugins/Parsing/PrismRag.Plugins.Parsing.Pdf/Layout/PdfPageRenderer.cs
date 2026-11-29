using System.Security.Cryptography;
using PDFtoImage;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Storage;
using PrismRag.SharedKernel.Ids;
using SkiaSharp;

namespace PrismRag.Plugins.Parsing.Pdf.Layout;

/// <summary>Step 2: a page rasterised by PDFium at the configured resolution, its longest side capped.</summary>
internal static class PdfPageRenderer
{
    /// <summary>The resolution a page of the size is rendered at: the configured one, lowered until the longest side fits the cap.</summary>
    public static int DpiFor(double widthPoints, double heightPoints, int dpi, int maximumSide)
    {
        var longest = Math.Max(widthPoints, heightPoints) * dpi / 72.0;
        return longest > maximumSide ? Math.Max(1, (int)Math.Floor(dpi * maximumSide / longest)) : dpi;
    }

    /// <summary>Renders a page, counted from zero, of the PDF; answers the bitmap and the resolution it has.</summary>
    public static (SKBitmap Bitmap, int Dpi) Render(byte[] pdf, int pageIndex, double widthPoints, double heightPoints, PdfLayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        ArgumentNullException.ThrowIfNull(options);
        var dpi = DpiFor(widthPoints, heightPoints, options.Dpi, options.MaximumSide);
#pragma warning disable CA1416 // PDFium ships for the platforms the parser host runs on: Windows, Linux and macOS (WP-0.9).
        return (Conversion.ToImage(pdf, pageIndex, options: new RenderOptions(Dpi: dpi, WithAnnotations: true)), dpi);
#pragma warning restore CA1416
    }
}

/// <summary>Step 9, figures: a figure's region cut from the rendered page and stored as an image of the document.</summary>
internal static class FigureExtractor
{
    /// <summary>The figure as PNG, stored under the document by its content; answers the image asset, which has the given id.</summary>
    public static async Task<ImageAsset> ExtractAsync(SKBitmap page, Box figure, int dpi, string id, IBlobStore blobs, WorkspaceId workspace, DocumentId document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(blobs);
        var scale = dpi / 72.0;
        var x0 = (int)Math.Clamp(Math.Floor(figure.X0 * scale), 0, page.Width - 1);
        var y0 = (int)Math.Clamp(Math.Floor(figure.Y0 * scale), 0, page.Height - 1);
        var x1 = (int)Math.Clamp(Math.Ceiling(figure.X1 * scale), x0 + 1, page.Width);
        var y1 = (int)Math.Clamp(Math.Ceiling(figure.Y1 * scale), y0 + 1, page.Height);
        using var crop = new SKBitmap(new SKImageInfo(x1 - x0, y1 - y0, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(crop))
        {
            using var image = SKImage.FromBitmap(page);
            canvas.DrawImage(image, new SKRect(x0, y0, x1, y1), new SKRect(0, 0, x1 - x0, y1 - y0), new SKSamplingOptions(SKFilterMode.Nearest));
        }

        using var encoded = crop.Encode(SKEncodedImageFormat.Png, 100);
        var bytes = encoded.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var key = BlobKey.DocumentImage(workspace, document, hash, "png");
        using var content = new MemoryStream(bytes);
        await blobs.PutAsync(key, content, new BlobPutOptions { ContentType = "image/png" }, cancellationToken).ConfigureAwait(false);
        return new ImageAsset(id, key, "image/png", crop.Width, crop.Height);
    }
}
