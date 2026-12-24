using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Conformance;
using SkiaSharp;

namespace PrismRag.Plugins.Parsing.Pdf.Tests;

[Trait("Category", "Unit")]
public sealed class PdfThumbnailRendererTests
{
    [Fact]
    public async Task The_first_page__is_rendered_to_fit_the_longest_edge()
    {
        await using var content = File.OpenRead(SolutionRoot.Combine("tests/PrismRag.Plugins.Parsing.Pdf.Tests/Fixtures/report.pdf"));

        var thumbnail = await new PdfThumbnailRenderer().RenderAsync(new ThumbnailRequest(new SourceFileInfo("report.pdf", "pdf", content.Length), content, 200), TestContext.Current.CancellationToken);

        thumbnail!.MediaType.Should().Be("image/png");
        Math.Max(thumbnail.Width, thumbnail.Height).Should().Be(200);
        SKBitmap.DecodeBounds(thumbnail.Data.ToArray()).Should().Match<SKImageInfo>(info => info.Width == thumbnail.Width && info.Height == thumbnail.Height);
    }

    [Fact]
    public async Task Bytes_that_are_not_a_pdf__are_refused()
    {
        using var content = new MemoryStream("not a pdf"u8.ToArray());

        var act = () => new PdfThumbnailRenderer().RenderAsync(new ThumbnailRequest(new SourceFileInfo("a.pdf", "pdf", 9), content), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public void Descriptor__runs_in_the_parser_host() => new PdfThumbnailRenderer().Descriptor.Should().Match<ThumbnailRendererDescriptor>(descriptor => descriptor.Isolation == IsolationMode.ParserHost && descriptor.Formats.Single() == "pdf");
}
