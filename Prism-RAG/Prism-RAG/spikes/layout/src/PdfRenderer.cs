using PDFtoImage;
using SkiaSharp;

namespace LayoutSpike;

/// <summary>Renders PDF pages with PDFium, through the PDFtoImage wrapper.</summary>
public static class PdfRenderer
{
    /// <summary>The longest side a rendered page may have, in pixels (design document 05, section 6.2, step 2).</summary>
    public const int MaximumSide = 4000;

    public static SKBitmap Render(string path, int page, int dpi) => Render(File.ReadAllBytes(path), page, dpi);

    public static SKBitmap Render(byte[] pdf, int page, int dpi)
    {
        var size = Conversion.GetPageSize(pdf, page);
        var longest = Math.Max(size.Width, size.Height) * dpi / 72.0;
        if (longest > MaximumSide)
        {
            dpi = (int)Math.Floor(dpi * MaximumSide / longest);
        }

        return Conversion.ToImage(pdf, page, options: new RenderOptions(Dpi: dpi));
    }

    public static int PageCount(byte[] pdf) => Conversion.GetPageCount(pdf);
}
