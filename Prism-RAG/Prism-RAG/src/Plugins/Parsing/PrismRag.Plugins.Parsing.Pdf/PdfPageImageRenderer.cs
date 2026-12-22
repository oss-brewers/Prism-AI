using PDFtoImage;
using PDFtoImage.Exceptions;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using SkiaSharp;

namespace PrismRag.Plugins.Parsing.Pdf;

/// <summary>
/// The pages of a PDF as PNG images (WP-5.6), rendered by PDFium at the resolution asked for, for the parsers that read pages
/// as pictures, such as the vision parser. It runs in the parser host, beside the layout-aware parser.
/// </summary>
public sealed class PdfPageImageRenderer : IPageRenderer
{
    /// <inheritdoc />
    public PageRendererDescriptor Descriptor { get; } = new()
    {
        Id = "pdf.pages",
        Formats = ["pdf"],
        Isolation = IsolationMode.ParserHost,
    };

    /// <inheritdoc />
    public async Task<IReadOnlyList<PageImage>> RenderAsync(PageRenderRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var buffer = new MemoryStream();
        await request.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        var pdf = buffer.ToArray();
        var images = new List<PageImage>();
        try
        {
#pragma warning disable CA1416 // PDFium ships for the platforms the parser host runs on: Windows, Linux and macOS (WP-0.9).
            var count = Conversion.GetPageCount(pdf);
            foreach (var index in request.PageIndexes.Where(index => index >= 0 && index < count).Distinct().Order())
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var page = Conversion.ToImage(pdf, index, options: new RenderOptions(Dpi: request.Dpi, WithAnnotations: true));
                using var encoded = page.Encode(SKEncodedImageFormat.Png, 100);
                images.Add(new PageImage(index, encoded.ToArray(), "image/png", page.Width, page.Height, request.Dpi));
            }
#pragma warning restore CA1416
        }
        catch (Exception exception) when (exception is PdfException or ArgumentException or InvalidOperationException)
        {
            throw new PermanentPortException($"The pages of the PDF cannot be rendered: {exception.Message}", exception);
        }

        return images;
    }
}
