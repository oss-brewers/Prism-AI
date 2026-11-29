using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Conformance;
using SkiaSharp;

namespace PrismRag.Plugins.Parsing.Pdf.Tests;

[Trait("Category", "Unit")]
public sealed class PdfPageImageRendererTests
{
    [Fact]
    public async Task The_pages_asked_for__are_rendered_at_the_resolution_and_those_past_the_end_left_out()
    {
        await using var content = File.OpenRead(SolutionRoot.Combine("tests/PrismRag.Plugins.Parsing.Pdf.Tests/Fixtures/report.pdf"));

        var pages = await new PdfPageImageRenderer().RenderAsync(new PageRenderRequest(new SourceFileInfo("report.pdf", "pdf", content.Length), content, [1, 0, 7, 1], 72), TestContext.Current.CancellationToken);

        pages.Select(page => page.PageIndex).Should().Equal(0, 1);
        pages.Should().OnlyContain(page => page.Dpi == 72 && page.MediaType == "image/png" && page.Width > 500 && page.Width < 700);
        SKBitmap.DecodeBounds(pages[0].Data.ToArray()).Width.Should().Be(pages[0].Width);
    }

    [Fact]
    public async Task Bytes_that_are_not_a_pdf__are_refused()
    {
        using var content = new MemoryStream("not a pdf"u8.ToArray());

        var act = () => new PdfPageImageRenderer().RenderAsync(new PageRenderRequest(new SourceFileInfo("a.pdf", "pdf", 9), content, [0], 72), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<PermanentPortException>();
    }
}
