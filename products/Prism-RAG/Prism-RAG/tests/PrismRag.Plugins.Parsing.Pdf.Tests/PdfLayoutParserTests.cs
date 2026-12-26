using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Conformance;
using PrismRag.Fixtures.LayoutGolden;
using PrismRag.Plugins.Parsing.Layout.Onnx;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Parsing.Pdf.Tests;

/// <summary>
/// The fixtures of the layout-aware mode: six PDFs made from the generated page set of WP-0.9 when the tests start, with the
/// truth of their pages, which <see cref="TruthAnalyzer"/> answers with in place of the models. The PDFs embed whole fonts
/// and are not committed (they are git-ignored); their golden parsed documents are. Making them needs the fonts that
/// <c>./build.ps1 layout-assets</c> installs.
/// </summary>
internal static class LayoutFixtures
{
    public const string Folder = Pdf.Root + "/layout";

    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<PageTruth>>> _documents = new(Write);

    /// <summary>The six documents by file name, written to the fixture folder, with the truth of their pages.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<PageTruth>> Documents => _documents.Value;

    public static IReadOnlyList<PageTruth> TruthOf(string name) => Documents.GetValueOrDefault(name) ?? [];

    public static ParserOptions Layout(string extra = "") => Pdf.Settings($$"""{"mode":"layout"{{extra}}}""");

    public static string PathOf(string name) => SolutionRoot.Combine($"{Folder}/{name}");

    /// <summary>The models and fonts, as the layout analyser's tests find them, in <c>.layout</c> of the solution.</summary>
    public static string Assets => Environment.GetEnvironmentVariable("PRISM_RAG_LAYOUT_ASSETS") is { Length: > 0 } configured ? configured : SolutionRoot.Combine(".layout");

    public static void RequireFonts()
    {
        if (!GoldenPageSet.FontFiles.All(file => File.Exists(Path.Combine(Assets, "fonts", file))))
        {
            Assert.Skip("The fonts of the page set are not installed; ./build.ps1 layout-assets installs them.");
        }
    }

    public static void RequireModels()
    {
        RequireFonts();
        if (!File.Exists(Path.Combine(Assets, "models", ModelPackManifest.DefaultPack, ModelPackManifest.FileName)))
        {
            Assert.Skip("The default model pack is not installed; ./build.ps1 layout-assets installs it.");
        }
    }

    public static async Task<(ParsedDocument Document, InMemoryBlobStore Blobs)> ParseAsync(string name, ILayoutAnalyzer analyzer, ParserOptions? options = null, IProgress<StageProgress>? progress = null)
    {
        var blobs = new InMemoryBlobStore();
        await using var content = File.OpenRead(PathOf(name));
        var request = new ParseRequest
        {
            Workspace = WorkspaceId.New(),
            Document = DocumentId.New(),
            File = new SourceFileInfo(name, "pdf", content.Length),
            Content = content,
            Options = options ?? Layout(),
        };
        return (await new PdfLayoutParser([analyzer], blobs).ParseAsync(request, progress ?? new Progress<StageProgress>(), TestContext.Current.CancellationToken), blobs);
    }

    public static TruthAnalyzer Truth(string name) => new() { Current = TruthOf(name) };

    private static IReadOnlyDictionary<string, IReadOnlyList<PageTruth>> Write()
    {
        var fonts = Path.Combine(Assets, "fonts");
        if (!GoldenPageSet.FontFiles.All(file => File.Exists(Path.Combine(fonts, file))))
        {
            throw new InvalidOperationException($"The fonts of the page set are not in {fonts}; ./build.ps1 layout-assets installs them.");
        }

        var set = GoldenPageSet.Generate(fonts);
        IReadOnlyList<GoldenPage> Of(string category, bool scanned = false, int count = 3) => [.. set.Where(page => page.Truth.Category == category && page.Truth.Scanned == scanned).Take(count)];
        var documents = new Dictionary<string, IReadOnlyList<GoldenPage>>(StringComparer.Ordinal)
        {
            ["two-column-paper.pdf"] = Of("two-column"),
            ["scanned-letter.pdf"] = Of("single-column", scanned: true, count: 2),
            ["report-with-tables.pdf"] = [.. Of("table-bordered", count: 2), .. Of("table-borderless", count: 1)],
            ["manual-with-figures.pdf"] = Of("figure"),
            ["slide-export.pdf"] = GoldenPdf.Slides(fonts),
            ["mixed-language.pdf"] = [.. set.Where(page => page.Truth.Category == "single-column" && !page.Truth.Scanned).GroupBy(page => page.Truth.Language).Select(group => group.First())],
        };
        Directory.CreateDirectory(SolutionRoot.Combine(Folder));
        foreach (var (name, pages) in documents)
        {
            File.WriteAllBytes(PathOf(name), GoldenPdf.Write(fonts, pages));
        }

        return documents.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<PageTruth>)[.. pair.Value.Select(page => page.Truth)], StringComparer.Ordinal);
    }
}

/// <summary>The layout parser with the truth of each fixture standing for the models, chosen by the name of the file being parsed.</summary>
internal sealed class TruthBackedParser : IDocumentParser
{
    private readonly TruthAnalyzer _analyzer = new();
    private readonly PdfLayoutParser _parser;

    public TruthBackedParser() => _parser = new PdfLayoutParser([_analyzer], new InMemoryBlobStore());

    public ParserDescriptor Descriptor => _parser.Descriptor;

    public bool CanParse(SourceFileInfo file, ParserOptions options) => _parser.CanParse(file, options);

    public Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        _analyzer.Current = LayoutFixtures.TruthOf(request.File.FileName);
        return _parser.ParseAsync(request, progress, cancellationToken);
    }
}

public sealed class PdfLayoutFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = new TruthBackedParser();

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = [.. LayoutFixtures.Documents.Keys.Order(StringComparer.Ordinal).Select(name => new ParserFixtureFile(LayoutFixtures.PathOf(name), LayoutFixtures.Layout()))];

    public override IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs { get; } = [("pdf", Encoding.UTF8.GetBytes("not a PDF at all")), ("pdf", "%PDF-1.7\n"u8.ToArray())];
}

/// <summary><c>TCK-PARSER</c> for the layout-aware mode, on six PDFs: a two-column paper, a scanned letter, a report with tables, a manual with figures, a slide export and a document in three languages.</summary>
[Trait("Category", "Conformance")]
public sealed class PdfLayoutParserConformance(PdfLayoutFixture fixture) : DocumentParserConformanceTests<PdfLayoutFixture>(fixture), IClassFixture<PdfLayoutFixture>;

/// <summary>The layout-aware mode with a perfect analyser: what its own rules make of the pages.</summary>
[Trait("Category", "Component")]
public sealed class PdfLayoutParserTests
{
    [Theory]
    [InlineData("two-column-paper.pdf")]
    [InlineData("manual-with-figures.pdf")]
    [InlineData("mixed-language.pdf")]
    [InlineData("slide-export.pdf")]
    [InlineData("scanned-letter.pdf")]
    public async Task Given_the_true_regions__every_page_is_read_in_its_true_order(string name)
    {
        var analyzer = LayoutFixtures.Truth(name);

        var (document, _) = await LayoutFixtures.ParseAsync(name, analyzer);

        DocumentScore.Score(analyzer.Current, document).ReadingOrder.Should().BeGreaterThanOrEqualTo(0.95);
        document.Blocks.Should().OnlyContain(block => block.Position != null);
    }

    [Fact]
    public async Task A_digital_page_is_analysed_without_reading_text__and_a_scanned_one_with_it()
    {
        var digital = LayoutFixtures.Truth("two-column-paper.pdf");
        var scanned = LayoutFixtures.Truth("scanned-letter.pdf");

        await LayoutFixtures.ParseAsync("two-column-paper.pdf", digital);
        var (letter, _) = await LayoutFixtures.ParseAsync("scanned-letter.pdf", scanned);

        digital.Calls.Should().OnlyContain(call => !call.RecogniseText);
        scanned.Calls.Should().OnlyContain(call => call.RecogniseText);
        letter.Blocks.OfType<ParagraphBlock>().Should().NotBeEmpty();
    }

    [Fact]
    public async Task Tables__are_read_into_their_cells__with_html_and_captions()
    {
        var analyzer = LayoutFixtures.Truth("report-with-tables.pdf");

        var (document, _) = await LayoutFixtures.ParseAsync("report-with-tables.pdf", analyzer);

        var score = DocumentScore.Score(analyzer.Current, document);
        score.Cells.F1.Should().BeGreaterThan(0.95);
        var table = document.Blocks.OfType<TableBlock>().First();
        table.Html.Should().StartWith("<table><thead>");
        table.Caption.Should().NotBeNullOrEmpty("the caption above a table is linked to it");
    }

    [Fact]
    public async Task Figures__are_stored_as_images_with_their_captions()
    {
        var (document, blobs) = await LayoutFixtures.ParseAsync("manual-with-figures.pdf", LayoutFixtures.Truth("manual-with-figures.pdf"));

        var figures = document.Blocks.OfType<FigureBlock>().ToList();
        figures.Should().NotBeEmpty();
        figures.Should().OnlyContain(figure => document.Images.Any(image => image.Id == figure.ImageId));
        figures.Should().Contain(figure => figure.Caption != null);
        foreach (var image in document.Images)
        {
            (await blobs.HeadAsync(image.Key, TestContext.Current.CancellationToken)).Should().NotBeNull();
        }
    }

    [Fact]
    public async Task Running_headers_and_footers__are_removed__unless_asked_to_be_kept__and_headings_have_levels()
    {
        var (removed, _) = await LayoutFixtures.ParseAsync("two-column-paper.pdf", LayoutFixtures.Truth("two-column-paper.pdf"));
        var options = LayoutFixtures.Layout() with { RemoveHeadersAndFooters = false };
        var (kept, _) = await LayoutFixtures.ParseAsync("two-column-paper.pdf", LayoutFixtures.Truth("two-column-paper.pdf"), options);

        removed.Blocks.OfType<HeaderFooterBlock>().Should().BeEmpty();
        kept.Blocks.OfType<HeaderFooterBlock>().Should().NotBeEmpty();
        removed.Blocks.OfType<HeadingBlock>().Should().NotBeEmpty().And.OnlyContain(heading => heading.Level >= 1 && heading.Level <= 6);
    }

    [Fact]
    public async Task Page_ranges__the_page_limit__and_progress_are_honoured()
    {
        var reports = new List<StageProgress>();
        var (ranged, _) = await LayoutFixtures.ParseAsync("two-column-paper.pdf", LayoutFixtures.Truth("two-column-paper.pdf"), LayoutFixtures.Layout(""","pageRanges":"2-3","dpi":150,"multiColumn":false,"removeContents":false""") with { MaximumPages = 1 }, new Recorder(reports));

        ranged.Blocks.Select(block => block.Position!.PageIndex).Distinct().Should().Equal(1);
        reports[^1].Fraction.Should().Be(1);
    }

    [Fact]
    public async Task A_table_without_structure__is_read_as_rows_with_a_warning()
    {
        var analyzer = new WithoutCells(LayoutFixtures.Truth("report-with-tables.pdf"));

        var (document, _) = await LayoutFixtures.ParseAsync("report-with-tables.pdf", analyzer);

        document.Blocks.OfType<TableBlock>().Should().BeEmpty();
        document.Warnings.Should().Contain(warning => warning.Code == PdfLayoutParser.TableWithoutStructure);
    }

    [Fact]
    public async Task The_mode_is_offered_only_with_an_analyser_and_when_asked_for()
    {
        var parser = new PdfLayoutParser([new TruthAnalyzer()], new InMemoryBlobStore());
        var without = new PdfLayoutParser([], new InMemoryBlobStore());
        var file = new SourceFileInfo("a.pdf", "pdf", 10);

        parser.CanParse(file, LayoutFixtures.Layout()).Should().BeTrue();
        parser.CanParse(file, new ParserOptions()).Should().BeFalse("the plain-text mode is the default");
        parser.CanParse(file, Pdf.Settings("""{"parserId":"pdf.layout"}""")).Should().BeTrue("a dataset names the parser by its id");
        parser.CanParse(file, Pdf.Settings("""{"parserId":"pdf.layout","mode":"text"}""")).Should().BeFalse("an explicit mode wins");
        parser.CanParse(file, Pdf.Settings("""{"parserId":"pdf.text"}""")).Should().BeFalse();
        parser.CanParse(file with { Extension = "docx" }, LayoutFixtures.Layout()).Should().BeFalse();
        without.CanParse(file, LayoutFixtures.Layout()).Should().BeFalse();
        parser.Descriptor.Isolation.Should().Be(IsolationMode.ParserHost);
        var request = new ParseRequest { Workspace = WorkspaceId.New(), Document = DocumentId.New(), File = file, Content = new MemoryStream([1]), Options = LayoutFixtures.Layout() };
        await FluentActions.Awaiting(() => without.ParseAsync(request, new Progress<StageProgress>(), TestContext.Current.CancellationToken)).Should().ThrowAsync<PermanentPortException>().WithMessage("*layout.onnx*");
        await FluentActions.Awaiting(() => parser.ParseAsync(request with { Options = LayoutFixtures.Layout(""","dpi":900""") }, new Progress<StageProgress>(), TestContext.Current.CancellationToken)).Should().ThrowAsync<PermanentPortException>().WithMessage("*dpi*");
    }

    private sealed class WithoutCells(TruthAnalyzer truth) : ILayoutAnalyzer
    {
        public LayoutAnalyzerDescriptor Descriptor => truth.Descriptor;

        public async Task<PageLayout> AnalyzeAsync(PageImage page, LayoutOptions options, CancellationToken cancellationToken) =>
            await truth.AnalyzeAsync(page, options with { RecogniseTables = false }, cancellationToken);
    }

    private sealed class Recorder(List<StageProgress> reports) : IProgress<StageProgress>
    {
        public void Report(StageProgress value) => reports.Add(value);
    }
}

/// <summary>
/// The layout-aware mode with the default model pack on the generated page set, as PDFs: reading-order accuracy and table
/// cell F1 against NFR-QUAL-007 (0.95 and 0.90). The hand-labelled real pages wait for a person (P11).
/// </summary>
[Trait("Category", "Eval")]
public sealed class PdfLayoutQualityTests
{
    [Fact]
    public async Task Reading_order_and_table_cells_meet_the_quality_targets_on_the_generated_set()
    {
        LayoutFixtures.RequireModels();
        var fonts = Path.Combine(LayoutFixtures.Assets, "fonts");
        using var analyzer = new OnnxLayoutAnalyzer(new OnnxLayoutOptions { ModelsDirectory = Path.Combine(LayoutFixtures.Assets, "models") }, TimeProvider.System);
        var total = new DocumentScore(0, 0, new Tally());
        foreach (var page in GoldenPageSet.Generate(fonts))
        {
            var pdf = GoldenPdf.Write(fonts, [page]);
            var request = new ParseRequest
            {
                Workspace = WorkspaceId.New(),
                Document = DocumentId.New(),
                File = new SourceFileInfo(page.Truth.Id + ".pdf", "pdf", pdf.Length),
                Content = new MemoryStream(pdf),
                Options = LayoutFixtures.Layout() with { Language = page.Truth.Language },
            };
            var document = await new PdfLayoutParser([analyzer], new InMemoryBlobStore()).ParseAsync(request, new Progress<StageProgress>(), TestContext.Current.CancellationToken);
            total += DocumentScore.Score([page.Truth], document);
        }

        var folder = SolutionRoot.Combine("artifacts/eval");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "pdf-layout.json"), JsonSerializer.Serialize(new { readingOrder = total.ReadingOrder, cellF1 = total.Cells.F1, total.SuccessorPairs, total.SuccessorPairsKept }), TestContext.Current.CancellationToken);
        total.ReadingOrder.Should().BeGreaterThanOrEqualTo(0.95);
        total.Cells.F1.Should().BeGreaterThanOrEqualTo(0.90);
    }
}

/// <summary>Pages a minute of the layout-aware mode with the default pack on this machine, digital and scanned; written to <c>artifacts/eval/pdf-layout-throughput.json</c>.</summary>
[Trait("Category", "Perf")]
public sealed class PdfLayoutThroughputBench
{
    [Fact]
    public async Task Pages_a_minute()
    {
        LayoutFixtures.RequireModels();
        var fonts = Path.Combine(LayoutFixtures.Assets, "fonts");
        using var analyzer = new OnnxLayoutAnalyzer(new OnnxLayoutOptions { ModelsDirectory = Path.Combine(LayoutFixtures.Assets, "models"), CpuBudget = 8 }, TimeProvider.System);
        var set = GoldenPageSet.Generate(fonts);

        async Task<double> RateAsync(bool scanned)
        {
            var pages = set.Where(page => page.Truth.Scanned == scanned).Take(5).ToList();
            var pdf = GoldenPdf.Write(fonts, pages);
            var clock = Stopwatch.StartNew();
            var request = new ParseRequest { Workspace = WorkspaceId.New(), Document = DocumentId.New(), File = new SourceFileInfo("bench.pdf", "pdf", pdf.Length), Content = new MemoryStream(pdf), Options = LayoutFixtures.Layout() };
            await new PdfLayoutParser([analyzer], new InMemoryBlobStore()).ParseAsync(request, new Progress<StageProgress>(), TestContext.Current.CancellationToken);
            return pages.Count * 60 / clock.Elapsed.TotalSeconds;
        }

        await RateAsync(scanned: false);
        var digital = await RateAsync(scanned: false);
        var scannedRate = await RateAsync(scanned: true);
        var folder = SolutionRoot.Combine("artifacts/eval");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "pdf-layout-throughput.json"), JsonSerializer.Serialize(new { digitalPagesPerMinute = digital, scannedPagesPerMinute = scannedRate }), TestContext.Current.CancellationToken);
        digital.Should().BePositive();
    }
}
