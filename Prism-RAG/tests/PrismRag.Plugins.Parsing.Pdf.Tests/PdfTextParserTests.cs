using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Parsing.Pdf.Tests;

internal static class Pdf
{
    public const string Root = "tests/PrismRag.Plugins.Parsing.Pdf.Tests/Fixtures";

    public static string PathOf(string name) => SolutionRoot.Combine($"{Root}/{name}");

    public static ParserOptions Settings(string json, int? maximumPages = null) => new() { Settings = JsonDocument.Parse(json).RootElement, MaximumPages = maximumPages };

    public static async Task<ParsedDocument> ParseAsync(Stream content, ParserOptions? options = null, IProgress<StageProgress>? progress = null)
    {
        var request = new ParseRequest
        {
            Workspace = WorkspaceId.New(),
            Document = DocumentId.New(),
            File = new SourceFileInfo("file.pdf", "pdf", content.Length),
            Content = content,
            Options = options ?? new ParserOptions(),
        };
        return await new PdfTextParser().ParseAsync(request, progress ?? new Progress<StageProgress>(), TestContext.Current.CancellationToken);
    }

    public static async Task<ParsedDocument> ParseFixtureAsync(string name, ParserOptions? options = null)
    {
        await using var content = File.OpenRead(PathOf(name));
        return await ParseAsync(content, options);
    }

    public static IEnumerable<string> Texts(ParsedDocument document) => document.Blocks.Select(block => block switch
    {
        HeadingBlock heading => heading.Text,
        ParagraphBlock paragraph => paragraph.Text,
        _ => string.Empty,
    });
}

public sealed class PdfFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = new PdfTextParser();

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = ParserFixtureFile.In(Pdf.Root, "*.pdf");
}

[Trait("Category", "Conformance")]
public sealed class PdfTextParserConformance(PdfFixture fixture) : DocumentParserConformanceTests<PdfFixture>(fixture), IClassFixture<PdfFixture>;

[Trait("Category", "Unit")]
public sealed class PdfTextParserTests
{
    [Fact]
    public async Task Lines_of_one_paragraph__are_merged__and_a_word_broken_after_a_hyphen_is_joined_again()
    {
        var document = await Pdf.ParseFixtureAsync("report.pdf");

        Pdf.Texts(document).Should().Contain(
            "The report covers the energy sources of the region and the way they are used in homes and in industry. It compares the production of each source with that of the year before.");
        Pdf.Texts(document).Should().Contain("Figures are given in gigawatt hours unless a table says otherwise.");
    }

    [Fact]
    public async Task A_first_line_indent__starts_a_paragraph_without_a_gap()
    {
        var document = await Pdf.ParseFixtureAsync("letter.pdf");

        Pdf.Texts(document).Should().ContainInOrder(
            "Dear reader,",
            "Thank you for your letter about the new tariff. We have read it with care and agree that the change was explained too briefly.",
            "From next month every bill will show the old and the new price side by side, so that the difference is plain.");
        document.Blocks.Should().AllBeOfType<ParagraphBlock>("the letter has a single font size");
    }

    [Fact]
    public async Task Every_block__has_a_box_within_its_page()
    {
        foreach (var name in new[] { "report.pdf", "letter.pdf", "chapters.pdf" })
        {
            var document = await Pdf.ParseFixtureAsync(name);

            document.Blocks.Should().NotBeEmpty().And.AllSatisfy(block =>
            {
                block.Position.Should().NotBeNull();
                var box = block.Position!.Box;
                block.Position.PageIndex.Should().BeInRange(0, document.Info.PageCount!.Value - 1);
                box.Left.Should().BeGreaterThanOrEqualTo(0);
                box.Top.Should().BeGreaterThanOrEqualTo(0);
                box.Right.Should().BeGreaterThan(box.Left).And.BeLessThanOrEqualTo(595);
                box.Bottom.Should().BeGreaterThan(box.Top).And.BeLessThanOrEqualTo(842);
            });
        }
    }

    [Fact]
    public async Task A_page_range__limits_the_output_to_its_pages__as_does_the_page_limit()
    {
        var ranged = await Pdf.ParseFixtureAsync("chapters.pdf", Pdf.Settings("""{"pageRanges":"3-4"}"""));
        var limited = await Pdf.ParseFixtureAsync("chapters.pdf", Pdf.Settings("""{"pageRanges":"2,4-"}""", maximumPages: 2));

        ranged.Blocks.Select(block => block.Position!.PageIndex).Distinct().Should().Equal(2, 3);
        ranged.Blocks.OfType<HeadingBlock>().Select(heading => heading.Text).Should().Equal("Chapter 3", "Chapter 4");
        ranged.Info.PageCount.Should().Be(5);
        limited.Blocks.Select(block => block.Position!.PageIndex).Distinct().Should().Equal(1, 3);
    }

    [Fact]
    public async Task Headings__take_their_levels_from_the_outline__or_else_from_the_font_size()
    {
        var report = await Pdf.ParseFixtureAsync("report.pdf");
        var withoutOutline = await Pdf.ParseFixtureAsync("report.pdf", Pdf.Settings("""{"outlineAsHeadings":false}"""));
        var chapters = await Pdf.ParseFixtureAsync("chapters.pdf");

        var expected = new[] { (1, "Annual energy report"), (2, "1 Introduction"), (3, "1.1 Scope"), (2, "2 Sources"), (3, "2.1 Solar") };
        report.Blocks.OfType<HeadingBlock>().Select(heading => (heading.Level, heading.Text)).Should().Equal(expected);
        report.Outline.Select(entry => (entry.Level, entry.Title, entry.PageIndex)).Should().Equal(
            (1, "Annual energy report", 0), (2, "1 Introduction", 0), (3, "1.1 Scope", 0), (2, "2 Sources", 1), (3, "2.1 Solar", 1));
        report.Outline.Should().AllSatisfy(entry => report.Blocks[entry.BlockOrder!.Value].Should().BeOfType<HeadingBlock>().Which.Text.Should().Be(entry.Title));
        withoutOutline.Blocks.OfType<HeadingBlock>().Select(heading => (heading.Level, heading.Text)).Should().Equal(expected, "the three sizes rank the same");
        withoutOutline.Outline.Should().HaveCount(5).And.AllSatisfy(entry => entry.BlockOrder.Should().BeNull());
        chapters.Blocks.OfType<HeadingBlock>().Should().HaveCount(5).And.AllSatisfy(heading => heading.Level.Should().Be(1));
        chapters.Outline.Should().BeEmpty();
    }

    [Fact]
    public async Task The_title__author_and_page_count__come_from_the_file__and_progress_is_reported_per_page()
    {
        var reports = new List<StageProgress>();
        await using var content = File.OpenRead(Pdf.PathOf("chapters.pdf"));
        var document = await Pdf.ParseAsync(content, progress: new Synchronous(reports.Add));
        var report = await Pdf.ParseFixtureAsync("report.pdf");

        report.Info.Should().BeEquivalentTo(new { Title = "Annual energy report", Author = "Ada Lovelace", PageCount = 2, SourceFormat = "pdf", ParserId = "pdf.text" });
        document.Info.Title.Should().BeNull();
        reports.Select(progress => progress.Message).Should().Contain(["Page 1 of 5", "Page 5 of 5", "Parsed"]);
        reports.Select(progress => progress.Fraction).Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task An_encrypted_pdf__fails_permanently__saying_it_has_a_password()
    {
        var act = () => Pdf.ParseFixtureAsync("Special/encrypted.pdf");

        await act.Should().ThrowAsync<PermanentPortException>().WithMessage("*protected by a password*");
    }

    [Fact]
    public async Task A_scanned_pdf__gives_a_no_text_layer_warning_and_no_blocks()
    {
        var document = await Pdf.ParseFixtureAsync("Special/scanned.pdf");

        document.Blocks.Should().BeEmpty();
        document.Warnings.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Code = PdfTextParser.NoTextLayer, PageIndex = 0 });
        document.Warnings[0].Message.Should().Contain("no text layer");
    }

    [Fact]
    public async Task A_file_that_is_not_a_pdf__an_invalid_page_range__and_the_layout_mode__are_refused()
    {
        using var garbage = new MemoryStream("this is not a PDF"u8.ToArray());

        await FluentActions.Awaiting(() => Pdf.ParseAsync(garbage)).Should().ThrowAsync<PermanentPortException>().WithMessage("*not a PDF*");
        await FluentActions.Awaiting(() => Pdf.ParseFixtureAsync("letter.pdf", Pdf.Settings("""{"pageRanges":"5-3"}"""))).Should().ThrowAsync<PermanentPortException>().WithMessage("*page ranges*");
        await FluentActions.Awaiting(() => Pdf.ParseFixtureAsync("letter.pdf", Pdf.Settings("""{"mode":"layout"}"""))).Should().ThrowAsync<PermanentPortException>().WithMessage("*layout*");
    }

    [Fact]
    public void The_parser__reads_pdf_files_in_the_text_mode_only()
    {
        var parser = new PdfTextParser();
        var file = new SourceFileInfo("a.pdf", "PDF", 1_000);

        parser.CanParse(file, new ParserOptions()).Should().BeTrue();
        parser.CanParse(file, Pdf.Settings("""{"mode":"text"}""")).Should().BeTrue();
        parser.CanParse(file, Pdf.Settings("""{"mode":"layout"}""")).Should().BeFalse();
        parser.CanParse(file with { Extension = "docx" }, new ParserOptions()).Should().BeFalse();
        parser.CanParse(file with { Length = PdfTextParser.MaximumBytes + 1 }, new ParserOptions()).Should().BeFalse();
        parser.Descriptor.Should().BeEquivalentTo(new { Id = "pdf.text", ProducesPositions = true, Isolation = IsolationMode.InProcess });
        new ParsingPdfPlugin().Manifest.Id.Should().Be(ParsingPdfPlugin.PluginId);
    }

    private sealed class Synchronous(Action<StageProgress> report) : IProgress<StageProgress>
    {
        public void Report(StageProgress value) => report(value);
    }
}
