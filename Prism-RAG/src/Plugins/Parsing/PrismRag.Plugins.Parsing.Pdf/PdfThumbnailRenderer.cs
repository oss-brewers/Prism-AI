using PDFtoImage;
using PDFtoImage.Exceptions;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using SkiaSharp;

namespace PrismRag.Plugins.Parsing.Pdf;

/// <summary>
/// The thumbnail of a PDF (FR-PARSE-032): its first page rendered by PDFium at the resolution that makes its longest side
/// fit, as PNG. It runs in the parser host, beside the layout-aware parser.
/// </summary>
public sealed class PdfThumbnailRenderer : IThumbnailRenderer
{
    /// <inheritdoc />
    public ThumbnailRendererDescriptor Descriptor { get; } = new()
    {
        Id = "pdf.thumbnail",
        Formats = ["pdf"],
        Isolation = IsolationMode.ParserHost,
    };

    /// <inheritdoc />
    public async Task<Thumbnail?> RenderAsync(ThumbnailRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var buffer = new MemoryStream();
        await request.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        var pdf = buffer.ToArray();
        SKBitmap page;
        try
        {
#pragma warning disable CA1416 // PDFium ships for the platforms the parser host runs on: Windows, Linux and macOS (WP-0.9).
            var size = Conversion.GetPageSize(pdf, 0);
            var dpi = Math.Clamp((int)Math.Ceiling(request.MaximumEdge * 72.0 / Math.Max(size.Width, size.Height)), 8, 300);
            page = Conversion.ToImage(pdf, 0, options: new RenderOptions(Dpi: dpi, WithAnnotations: true));
#pragma warning restore CA1416
        }
        catch (Exception exception) when (exception is PdfException or ArgumentException or InvalidOperationException)
        {
            throw new PermanentPortException($"The first page of the PDF cannot be rendered: {exception.Message}", exception);
        }

        using (page)
        {
            var scale = Math.Min(1.0, (double)request.MaximumEdge / Math.Max(page.Width, page.Height));
            var width = Math.Max(1, (int)Math.Round(page.Width * scale));
            var height = Math.Max(1, (int)Math.Round(page.Height * scale));
            using var small = scale < 1.0 ? page.Resize(new SKImageInfo(width, height), new SKSamplingOptions(SKCubicResampler.Mitchell)) : page.Copy();
            using var encoded = small.Encode(SKEncodedImageFormat.Png, 100);
            return new Thumbnail(encoded.ToArray(), "image/png", width, height);
        }
    }
}
