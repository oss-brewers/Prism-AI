using PrismRag.Abstractions.Documents;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Outline;
using UglyToad.PdfPig.Outline.Destinations;

namespace PrismRag.Plugins.Parsing.Pdf.Tests;

[Trait("Category", "Unit")]
public sealed class PdfOutlineReaderTests
{
    private static DocumentBookmarkNode Node(string title, int level, int page, params BookmarkNode[] children) =>
        new(title, level, new ExplicitDestination(page, ExplicitDestinationType.FitPage, ExplicitDestinationCoordinates.Empty), children);

    [Fact]
    public void Nested_bookmarks__are_mapped_with_their_levels_and_pages__depth_first()
    {
        var roots = new BookmarkNode[]
        {
            Node("Part  one", 0, 1, Node("Chapter 1", 1, 2, Node("Section 1.1", 2, 3)), Node("Chapter 2", 1, 5)),
            new UriBookmarkNode("Website", 0, "https://example.org/", []),
            new ContainerBookmarkNode("  ", 0, [Node("Appendix", 1, 9)]),
        };

        PdfOutlineReader.Read(roots).Should().Equal(
            new OutlineEntry(1, "Part one", 0),
            new OutlineEntry(2, "Chapter 1", 1),
            new OutlineEntry(3, "Section 1.1", 2),
            new OutlineEntry(2, "Chapter 2", 4),
            new OutlineEntry(1, "Website"),
            new OutlineEntry(2, "Appendix", 8));
    }

    [Fact]
    public void The_outline_of_a_file__is_read__and_a_file_without_one_has_none()
    {
        using var report = PdfDocument.Open(Pdf.PathOf("report.pdf"));
        using var letter = PdfDocument.Open(Pdf.PathOf("letter.pdf"));

        PdfOutlineReader.Read(report).Select(entry => (entry.Level, entry.Title, entry.PageIndex)).Should().Equal(
            (1, "Annual energy report", 0), (2, "1 Introduction", 0), (3, "1.1 Scope", 0), (2, "2 Sources", 1), (3, "2.1 Solar", 1));
        PdfOutlineReader.Read(letter).Should().BeEmpty();
    }
}
