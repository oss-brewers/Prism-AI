using System.Diagnostics;
using System.Globalization;
using PrismRag.Abstractions.Documents;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace PrismRag.Plugins.Parsing.Pdf.Tests;

/// <summary>
/// NFR-PERF-010 for parsing alone: a text PDF parses at 60 pages a minute or more. The tier <c>Perf</c> runs with the
/// benchmarks (WP-9.9), not with every build; the rate it prints is the baseline. A shared runner only reports it.
/// </summary>
[Trait("Category", "Perf")]
public sealed class PdfTextThroughputBench
{
    private const int Pages = 200;

    [Fact]
    public async Task A_text_pdf__parses_at_60_pages_a_minute_or_more()
    {
        await using var content = new MemoryStream(Build());
        await Pdf.ParseAsync(content);
        content.Position = 0;

        var clock = Stopwatch.StartNew();
        var document = await Pdf.ParseAsync(content);
        clock.Stop();

        var perMinute = Pages / clock.Elapsed.TotalMinutes;
        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{Pages} pages in {clock.Elapsed.TotalSeconds:0.00} s: {perMinute:0} pages/min"));
        document.Blocks.OfType<HeadingBlock>().Should().HaveCount(Pages);

        // On GitHub's shared machines a speed target is reported, above, and not enforced (D-R1-77).
        if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            perMinute.Should().BeGreaterThanOrEqualTo(60);
        }
    }

    // A document of numbered pages, each a heading and four paragraphs of eight lines, about 500 words a page.
    private static byte[] Build()
    {
        var builder = new PdfDocumentBuilder();
        var regular = builder.AddStandard14Font(Standard14Font.Helvetica);
        var bold = builder.AddStandard14Font(Standard14Font.HelveticaBold);
        for (var number = 1; number <= Pages; number++)
        {
            var page = builder.AddPage(PageSize.A4);
            var y = 770.0;
            page.AddText(string.Create(CultureInfo.InvariantCulture, $"Section {number}"), 16, new PdfPoint(72, y), bold);
            for (var paragraph = 0; paragraph < 4; paragraph++)
            {
                y -= 30;
                for (var line = 0; line < 8; line++, y -= 14)
                {
                    page.AddText("The grid carried more power from the wind farms than in any year before this one.", 11, new PdfPoint(72, y), regular);
                }
            }
        }

        return builder.Build();
    }
}
