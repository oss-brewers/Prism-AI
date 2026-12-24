using Microsoft.Extensions.DataIngestion;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Parsing.MarkItDown.Tests;

/// <summary>A reader that answers the document the test builds, or fails as the test says.</summary>
internal sealed class ScriptedReader(Func<IngestionDocument> read) : IngestionDocumentReader
{
    public string? LastIdentifier { get; private set; }

    public override Task<IngestionDocument> ReadAsync(Stream source, string identifier, string mediaType, CancellationToken cancellationToken = default)
    {
        LastIdentifier = identifier;
        return Task.FromResult(read());
    }
}

[Trait("Category", "Unit")]
public sealed class IngestionReaderAdapterTests
{
    private readonly InMemoryBlobStore _blobs = new();

    private static readonly byte[] _png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAFklEQVR4nGP8z8DAwMDAxMDAwMDAAAANHQEDasKb6QAAAABJRU5ErkJggg==");

    private static IngestionDocument Sample()
    {
        var document = new IngestionDocument("handbook.docx");
        var section = new IngestionDocumentSection();
        section.Elements.Add(new IngestionDocumentHeader("# Leave") { Text = "Leave", Level = 1, PageNumber = 1 });
        section.Elements.Add(new IngestionDocumentParagraph("Staff have twenty-five days.") { Text = "Staff have twenty-five days.", PageNumber = 1 });
        var cells = new IngestionDocumentElement[2, 2];
        cells[0, 0] = new IngestionDocumentParagraph("Grade") { Text = "Grade" };
        cells[0, 1] = new IngestionDocumentParagraph("Days") { Text = "Days" };
        cells[1, 0] = new IngestionDocumentParagraph("A") { Text = "A" };
        cells[1, 1] = new IngestionDocumentParagraph("25") { Text = "25" };
        section.Elements.Add(new IngestionDocumentTable("| Grade | Days |", cells) { PageNumber = 2 });
        section.Elements.Add(new IngestionDocumentImage("![chart](chart.png)") { Content = _png, MediaType = "image/png", AlternativeText = "A chart of leave", PageNumber = 2 });
        section.Elements.Add(new IngestionDocumentFooter("Page 2") { Text = "Page 2", PageNumber = 2 });
        document.Sections.Add(section);
        return document;
    }

    private static async Task<ParsedDocument> ParseAsync(IDocumentParser parser, ParserOptions? options = null)
    {
        using var content = new MemoryStream([1, 2, 3]);
        return await parser.ParseAsync(
            new ParseRequest { Workspace = WorkspaceId.New(), Document = DocumentId.New(), File = new SourceFileInfo("handbook.docx", "docx", 3), Content = content, Options = options ?? new ParserOptions() },
            new Progress<StageProgress>(),
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_elements__become_blocks_of_the_common_model()
    {
        var reader = new ScriptedReader(Sample);

        var document = await ParseAsync(new IngestionReaderAdapter(reader, _blobs, ["docx"]));

        document.Blocks.Select(block => block.GetType().Name).Should().Equal(nameof(HeadingBlock), nameof(ParagraphBlock), nameof(TableBlock), nameof(FigureBlock));
        document.Blocks.OfType<HeadingBlock>().Single().Should().Match<HeadingBlock>(heading => heading.Level == 1 && heading.Text == "Leave");
        document.Blocks.OfType<TableBlock>().Single().Cells.Should().Contain(new TableCell(0, 1, "Days", IsHeader: true)).And.Contain(new TableCell(1, 1, "25"));
        var figure = document.Blocks.OfType<FigureBlock>().Single();
        figure.Caption.Should().Be("A chart of leave");
        (await _blobs.HeadAsync(document.Images.Single().Key, TestContext.Current.CancellationToken)).Should().NotBeNull();
        (document.Info.PageCount, document.Info.ParserId).Should().Be((2, "markitdown.reader"));
        reader.LastIdentifier.Should().Be("handbook.docx");
    }

    [Fact]
    public async Task A_footer__is_kept_only_when_running_headers_and_footers_are()
    {
        var document = await ParseAsync(new IngestionReaderAdapter(new ScriptedReader(Sample), _blobs, ["docx"]), new ParserOptions { RemoveHeadersAndFooters = false });

        document.Blocks.OfType<HeaderFooterBlock>().Single().Text.Should().Be("Page 2");
    }

    [Fact]
    public async Task A_nested_section_a_header_without_a_level_a_blank_header_and_images_without_alternative_text__are_read()
    {
        IngestionDocument Nested()
        {
            var document = new IngestionDocument("notes.docx");
            var outer = new IngestionDocumentSection();
            var inner = new IngestionDocumentSection();
            inner.Elements.Add(new IngestionDocumentHeader("Inner") { Text = "Inner" });
            inner.Elements.Add(new IngestionDocumentHeader(" ") { Text = " ", Level = 2 });
            inner.Elements.Add(new IngestionDocumentImage("![](photo.jpg)") { Content = _png, MediaType = "image/jpeg" });
            inner.Elements.Add(new IngestionDocumentImage("![](empty.png)"));
            inner.Elements.Add(new IngestionDocumentParagraph(" ") { Text = " " });
            outer.Elements.Add(inner);
            document.Sections.Add(outer);
            return document;
        }

        var parsed = await ParseAsync(new IngestionReaderAdapter(new ScriptedReader(Nested), _blobs, ["docx"]));

        parsed.Blocks.Select(block => block.GetType().Name).Should().Equal(nameof(HeadingBlock), nameof(FigureBlock));
        parsed.Blocks.OfType<HeadingBlock>().Single().Level.Should().Be(1);
        parsed.Blocks.OfType<FigureBlock>().Single().Caption.Should().BeNull();
        parsed.Images.Single().Key.ToString().Should().EndWith(".jpg");
        parsed.Info.PageCount.Should().BeNull();
    }

    [Fact]
    public async Task A_reader_that_fails__fails_the_parse_as_permanent()
    {
        var act = () => ParseAsync(new IngestionReaderAdapter(new ScriptedReader(() => throw new InvalidOperationException("markitdown exited with 1")), _blobs, ["docx"]));

        (await act.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain("markitdown exited with 1");
    }

    [Fact]
    public void Descriptor__names_the_formats_in_lower_case_once()
    {
        var adapter = new IngestionReaderAdapter(new ScriptedReader(Sample), _blobs, ["DOCX", "docx", "Pdf"]);

        adapter.Descriptor.Formats.Should().Equal("docx", "pdf");
        adapter.CanParse(new SourceFileInfo("a.pdf", "pdf", 1), new ParserOptions()).Should().BeTrue();
        adapter.CanParse(new SourceFileInfo("a.txt", "txt", 1), new ParserOptions()).Should().BeFalse();
    }
}
