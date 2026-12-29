using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Fixtures.LayoutGolden;

namespace PrismRag.Plugins.Parsing.Layout.Onnx.Tests;

/// <summary>
/// Where the tests find the default pack and the fonts of the page set: <c>PRISM_RAG_LAYOUT_ASSETS</c>, or the folder
/// <c>.layout</c> of the solution, with <c>models/c-balanced</c> and <c>fonts</c> inside. <c>./build.ps1 layout-assets</c>
/// installs both there. A test that needs them is skipped when they are missing.
/// </summary>
internal static class LayoutAssets
{
    public static string Root => Environment.GetEnvironmentVariable("PRISM_RAG_LAYOUT_ASSETS") is { Length: > 0 } configured
        ? configured
        : Path.Combine(SolutionRoot(), ".layout");

    public static string Models => Path.Combine(Root, "models");

    public static string Fonts => Path.Combine(Root, "fonts");

    public static void RequireModels()
    {
        if (!File.Exists(Path.Combine(Models, ModelPackManifest.DefaultPack, ModelPackManifest.FileName)))
        {
            Assert.Skip($"The pack {ModelPackManifest.DefaultPack} is not installed in {Models}; ./build.ps1 layout-assets installs it.");
        }
    }

    public static void RequireFonts()
    {
        if (!GoldenPageSet.FontFiles.All(file => File.Exists(Path.Combine(Fonts, file))))
        {
            Assert.Skip($"The fonts of the page set are not in {Fonts}; ./build.ps1 layout-assets installs them.");
        }
    }

    public static OnnxLayoutAnalyzer Analyzer(int cpuBudget = 0) => new(new OnnxLayoutOptions { ModelsDirectory = Models, CpuBudget = cpuBudget }, TimeProvider.System);

    private static string SolutionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PrismRag.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? AppContext.BaseDirectory;
    }
}

/// <summary>
/// The analyser on the generated page set of WP-0.9 (the first of the two parts of <c>tests/fixtures/layout-golden</c>): region
/// F1, character accuracy and table cell F1 against the thresholds below, which the spike's figures for the default pack
/// clear with a margin. The hand-labelled real pages of the second part do not exist yet; until a person labels them, this
/// test cannot stand for NFR-QUAL-007 on real documents. The scores are written to <c>artifacts/eval/layout.json</c>.
/// </summary>
[Trait("Category", "Eval")]
public sealed class LayoutAnalyzerGoldenTests
{
    /// <summary>Region F1 over every class of every page; the spike measured 0.992.</summary>
    public const double RegionF1 = 0.97;

    /// <summary>Character accuracy on scanned pages; the spike measured 0.993.</summary>
    public const double CharacterAccuracy = 0.98;

    /// <summary>Table cell F1 over every table, as NFR-QUAL-007 asks; the spike measured 0.953.</summary>
    public const double CellF1 = 0.90;

    [Fact]
    public async Task The_default_pack__meets_the_thresholds_on_the_generated_page_set()
    {
        LayoutAssets.RequireModels();
        LayoutAssets.RequireFonts();
        var pages = GoldenPageSet.Generate(LayoutAssets.Fonts);
        using var analyzer = LayoutAssets.Analyzer();
        var scores = new List<PageScore>();
        var clock = Stopwatch.StartNew();
        foreach (var page in pages)
        {
            var layout = await analyzer.AnalyzeAsync(
                new PageImage(0, page.Image, page.MediaType, page.PixelWidth, page.PixelHeight, page.Dpi),
                new LayoutOptions { Languages = [page.Truth.Language] },
                TestContext.Current.CancellationToken);
            scores.Add(LayoutScore.Score(page.Truth, layout));
        }

        var regions = scores.Aggregate(new Tally(), (sum, score) => sum + score.Regions);
        var cells = scores.Aggregate(new Tally(), (sum, score) => sum + score.Cells);
        var scanned = scores.Where(score => score.Scanned).ToList();
        var characters = 1 - (scanned.Sum(score => score.CharacterErrors) / (double)scanned.Sum(score => score.TruthCharacters));
        await WriteAsync(new
        {
            pack = ModelPackManifest.DefaultPack,
            pages = scores.Count,
            regionF1 = regions.F1,
            characterAccuracyScanned = characters,
            characterAccuracyDigital = 1 - (scores.Where(score => !score.Scanned).Sum(score => score.CharacterErrors) / (double)scores.Where(score => !score.Scanned).Sum(score => score.TruthCharacters)),
            cellF1 = cells.F1,
            secondsPerPage = clock.Elapsed.TotalSeconds / scores.Count,
            perPage = scores.Select(score => new { score.Id, regionF1 = score.Regions.F1, characterAccuracy = score.CharacterAccuracy, cellF1 = score.Cells.F1 }),
        });

        pages.Should().HaveCount(60);
        regions.F1.Should().BeGreaterThanOrEqualTo(RegionF1);
        characters.Should().BeGreaterThanOrEqualTo(CharacterAccuracy);
        cells.F1.Should().BeGreaterThanOrEqualTo(CellF1);
    }

    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true };

    private static async Task WriteAsync(object result)
    {
        var folder = Path.Combine(Path.GetDirectoryName(LayoutAssets.Root)!, "artifacts", "eval");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "layout.json"), JsonSerializer.Serialize(result, _indented), TestContext.Current.CancellationToken);
    }
}

/// <summary>The analyser with the default pack on real pages: what it finds, and how it says that a pack is missing.</summary>
[Trait("Category", "Component")]
public sealed class OnnxLayoutAnalyzerTests
{
    [Fact]
    public async Task A_pack_that_is_not_installed__is_named_with_the_command_that_installs_it()
    {
        var folder = Directory.CreateTempSubdirectory("prismrag-nomodels-").FullName;
        try
        {
            using var analyzer = new OnnxLayoutAnalyzer(new OnnxLayoutOptions { ModelsDirectory = folder }, TimeProvider.System);

            var analyse = async () => await analyzer.AnalyzeAsync(new PageImage(0, new byte[] { 1 }, "image/png", 1, 1, 72), new LayoutOptions(), TestContext.Current.CancellationToken);

            await analyse.Should().ThrowAsync<ModelPackException>().WithMessage("*'c-balanced'*is missing*prism-rag admin models install c-balanced*");
            analyzer.Descriptor.Should().BeEquivalentTo(new { Id = "layout.onnx", ModelPack = "c-balanced" });
            analyzer.Descriptor.RegionKinds.Should().HaveCount(10);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_page_with_a_table__gives_its_regions__its_lines_and_its_cells_in_page_points()
    {
        LayoutAssets.RequireModels();
        LayoutAssets.RequireFonts();
        var page = GoldenPageSet.Generate(LayoutAssets.Fonts).First(candidate => candidate.Truth.Category == "table-bordered" && candidate.Truth.Language == "en");
        using var analyzer = LayoutAssets.Analyzer();

        var layout = await analyzer.AnalyzeAsync(new PageImage(3, page.Image, page.MediaType, page.PixelWidth, page.PixelHeight, page.Dpi), new LayoutOptions { Languages = ["en"] }, TestContext.Current.CancellationToken);
        var withoutText = await analyzer.AnalyzeAsync(new PageImage(3, page.Image, page.MediaType, page.PixelWidth, page.PixelHeight, page.Dpi), new LayoutOptions { RecogniseText = false, RecogniseTables = false }, TestContext.Current.CancellationToken);

        layout.PageIndex.Should().Be(3);
        var table = layout.Regions.First(region => region.Kind == LayoutRegionKind.Table);
        var truth = page.Truth.Regions.First(region => region.Table is not null);
        table.Box.Left.Should().BeApproximately(truth.Box.X0, 8, "boxes are in page points");
        table.Cells.Should().NotBeEmpty();
        table.Cells.Select(cell => cell.Text).Should().Contain(truth.Table!.Cells[0].Text);
        layout.Regions.Should().Contain(region => region.Kind == LayoutRegionKind.Title && region.Text != null);
        layout.Lines.Should().NotBeEmpty();
        layout.Regions.Select(region => region.Box.Top).Should().BeInAscendingOrder();
        withoutText.Lines.Should().BeEmpty();
        withoutText.Regions.Should().OnlyContain(region => region.Text == null && region.Cells.Count == 0);
        LayoutScore.Score(page.Truth, layout).Regions.F1.Should().BeGreaterThan(0.9);
    }
}

/// <summary>
/// Pages a minute and peak memory of the analyser with the default pack on this machine, with recognition (as for scanned
/// pages) and without it (as for digital pages, whose text the PDF parser reads itself). Not a gate: the figures are written
/// to <c>artifacts/eval/layout-throughput.json</c> for the record; NFR-PERF-011 is judged on the whole PDF pipeline (WP-5.3).
/// </summary>
[Trait("Category", "Perf")]
public sealed class LayoutThroughputBench
{
    [Fact]
    public async Task Pages_a_minute_and_peak_memory()
    {
        LayoutAssets.RequireModels();
        LayoutAssets.RequireFonts();
        var pages = GoldenPageSet.Generate(LayoutAssets.Fonts).Where((_, index) => index % 6 == 0).ToList();
        using var analyzer = LayoutAssets.Analyzer(cpuBudget: 8);
        await analyzer.AnalyzeAsync(new PageImage(0, pages[0].Image, pages[0].MediaType, pages[0].PixelWidth, pages[0].PixelHeight, pages[0].Dpi), new LayoutOptions(), TestContext.Current.CancellationToken);

        async Task<double> PagesPerMinuteAsync(bool recognise)
        {
            var clock = Stopwatch.StartNew();
            foreach (var page in pages)
            {
                await analyzer.AnalyzeAsync(new PageImage(0, page.Image, page.MediaType, page.PixelWidth, page.PixelHeight, page.Dpi), new LayoutOptions { RecogniseText = recognise, Languages = [page.Truth.Language] }, TestContext.Current.CancellationToken);
            }

            return pages.Count * 60 / clock.Elapsed.TotalSeconds;
        }

        var withText = await PagesPerMinuteAsync(recognise: true);
        var withoutText = await PagesPerMinuteAsync(recognise: false);
        using var process = Process.GetCurrentProcess();
        var folder = Path.Combine(Path.GetDirectoryName(LayoutAssets.Root)!, "artifacts", "eval");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(
            Path.Combine(folder, "layout-throughput.json"),
            JsonSerializer.Serialize(new { pages = pages.Count, pagesPerMinuteWithRecognition = withText, pagesPerMinuteWithoutRecognition = withoutText, peakWorkingSetMiB = process.PeakWorkingSet64 / (1024 * 1024), platform = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier }),
            TestContext.Current.CancellationToken);

        withText.Should().BePositive(string.Create(CultureInfo.InvariantCulture, $"{withText:0.0} pages a minute"));
    }
}
