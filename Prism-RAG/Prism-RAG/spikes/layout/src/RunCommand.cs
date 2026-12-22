using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using LayoutSpike.Golden;

namespace LayoutSpike;

/// <summary>Runs a pack over a page set and writes the scores, the timings and the memory it took.</summary>
public static class RunCommand
{
    public static int Run(Options options)
    {
        var manifest = PackManifest.Load(options.Require("pack"));
        var models = options.Require("models");
        var set = options.Require("set");
        var threads = options.Get("threads", Math.Min(8, Environment.ProcessorCount));
        var processors = options.Get("processors", 0);
        if (processors > 0 && (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()))
        {
            // The first so many logical processors: a stand-in for a machine that has no more.
            Process.GetCurrentProcess().ProcessorAffinity = (nint)((1L << processors) - 1);
        }

        var prefix = options.Get("pages", string.Empty);
        var overlay = options.Get("overlay");
        var givenTables = options.Has("given-tables");
        LayoutSpike.Models.Sessions.UseArena = !options.Has("no-arena");
        var pipelineOptions = new PipelineOptions { MultiColumn = !options.Has("no-columns"), Dpi = options.Get("dpi", 200), WordSnap = options.Get("word-snap", 1.5) };

        if (!options.Has("skip-checksums"))
        {
            foreach (var file in manifest.Files())
            {
                var actual = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(models, file.File))));
                if (actual != file.Sha256)
                {
                    Console.Error.WriteLine($"Checksum of {file.File} is {actual}; the manifest says {file.Sha256}.");
                    return 3;
                }
            }
        }

        var loadClock = Stopwatch.StartNew();
        using var pack = new Pack(manifest, models, threads);
        var pipeline = new Pipeline(pack, pipelineOptions);
        var pages = TruthJson.Load(set).Where(page => page.Id.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        if (options.Has("merge-truth-lists"))
        {
            // A truth that marks every list item on its own is brought to the form of the design, one
            // region per list, by the rule the pipeline applies to a model that does the same.
            pages = [.. pages.Select(page => page with { Regions = MergeTruthLists(page.Regions) })];
        }
        var loadMilliseconds = loadClock.Elapsed.TotalMilliseconds;

        // One page of each kind and language first, unmeasured: the first run of a model pays for its start.
        var warmClock = Stopwatch.StartNew();
        foreach (var page in pages.GroupBy(page => (page.Scanned, page.Language)).Select(group => group.First()))
        {
            pipeline.Process(File.ReadAllBytes(Path.Combine(set, page.File)), 0, page.Language);
        }

        var warmMilliseconds = warmClock.Elapsed.TotalMilliseconds;
        if (overlay is not null)
        {
            Directory.CreateDirectory(overlay);
        }

        var scores = new List<PageScore>();
        var process = Process.GetCurrentProcess();
        long peakSampled = 0;
        var wall = Stopwatch.StartNew();
        foreach (var page in pages)
        {
            var pdf = File.ReadAllBytes(Path.Combine(set, page.File));
            var clock = Stopwatch.StartNew();
            var result = pipeline.Process(pdf, 0, page.Language, givenTables ? page.Regions.Where(region => region.Table is not null).Select(region => region.Box).ToList() : null);
            var elapsed = clock.Elapsed.TotalMilliseconds;
            var score = Metrics.Score(page, result);
            score.TotalMilliseconds = elapsed;
            foreach (var (stage, value) in result.Milliseconds)
            {
                score.Milliseconds[stage] = value;
            }

            scores.Add(score);
            process.Refresh();
            peakSampled = Math.Max(peakSampled, process.WorkingSet64);
            if (options.Has("verbose"))
            {
                Console.WriteLine($"{page.Id,-34} {elapsed,7:0} ms  regions F1 {Sum(score.Regions.Values).F1:0.00}  order {score.SuccessorPairsKept}/{score.SuccessorPairs}  chars {1 - (score.CharacterErrors / (double)Math.Max(1, score.TruthCharacters)):0.000}  cells {score.CellContent.F1:0.00}{(score.ClassifiedScanned != score.Scanned ? "  MISCLASSIFIED" : string.Empty)}");
            }

            if (options.Has("dump"))
            {
                foreach (var region in result.Regions)
                {
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"    {region.Class,-8} {region.Score:0.00} [{region.Box.X0:0},{region.Box.Y0:0},{region.Box.X1:0},{region.Box.Y1:0}] lines {region.Lines.Count}: {(region.Lines.Count > 0 ? region.Lines[0].Text : string.Empty)}"));
                    if (region.Table is not null)
                    {
                        Console.WriteLine("             " + string.Join(" ", region.Lines.Take(14).Select(line => string.Create(CultureInfo.InvariantCulture, $"{line.Text}[{line.Box.X0:0.0},{line.Box.Y0:0.0},{line.Box.X1:0.0},{line.Box.Y1:0.0}]"))));
                        Console.WriteLine($"             table {region.Table.Rows} x {region.Table.Columns}: {string.Join(" | ", region.Table.Cells.Take(12).Select(cell => $"{cell.Row},{cell.Column}{(cell.RowSpan > 1 || cell.ColumnSpan > 1 ? $"+{cell.RowSpan}x{cell.ColumnSpan}" : string.Empty)}:{cell.Text}"))}");
                    }
                }
            }

            if (options.Has("diff"))
            {
                Metrics.PrintDifferences(page, result);
            }

            if (overlay is not null)
            {
                using var bitmap = PdfRenderer.Render(pdf, 0, 100);
                var boxes = result.Regions.Select((region, index) => (region.Box, region.Class, Label: $"{index} {region.Class} {region.Score:0.00}")).ToList();
                var thin = result.Regions.Where(region => region.Table is not null).SelectMany(region => region.Table!.Cells).Select(cell => cell.Box)
                    .Concat(result.Regions.Where(region => region.Table is null).SelectMany(region => region.Lines).Select(line => line.Box)).ToList();
                Overlay.Save(bitmap, 100 / 72.0, boxes, thin, Path.Combine(overlay, page.Id + ".png"));
            }
        }

        var wallSeconds = wall.Elapsed.TotalSeconds;
        process.Refresh();
        var report = new Dictionary<string, object?>
        {
            ["pack"] = manifest.Id,
            ["set"] = Path.GetFileName(Path.TrimEndingDirectorySeparator(set)),
            ["pages"] = scores.Count,
            ["givenTables"] = givenTables,
            ["truthListsMerged"] = options.Has("merge-truth-lists"),
            ["multiColumn"] = pipelineOptions.MultiColumn,
            ["dpi"] = pipelineOptions.Dpi,
            ["wordSnap"] = pipelineOptions.WordSnap,
            ["environment"] = new Dictionary<string, object?>
            {
                ["os"] = RuntimeInformation.OSDescription,
                ["architecture"] = RuntimeInformation.ProcessArchitecture.ToString(),
                ["runtime"] = RuntimeInformation.FrameworkDescription,
                ["processors"] = Environment.ProcessorCount,
                ["threads"] = threads,
                ["processorsAllowed"] = processors > 0 ? processors : Environment.ProcessorCount,
                ["memoryArena"] = LayoutSpike.Models.Sessions.UseArena,
                ["onnxRuntime"] = Microsoft.ML.OnnxRuntime.OrtEnv.Instance().GetVersionString(),
            },
            ["loadMilliseconds"] = Math.Round(loadMilliseconds),
            ["warmUpMilliseconds"] = Math.Round(warmMilliseconds),
            ["wallSeconds"] = Math.Round(wallSeconds, 1),
            ["peakWorkingSetMiB"] = Math.Round(Math.Max(peakSampled, process.PeakWorkingSet64) / 1048576.0),
            ["summary"] = Summarise(scores),
            ["perPage"] = scores,
        };

        var output = options.Get("out");
        if (output is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            File.WriteAllText(output, JsonSerializer.Serialize(report, TruthJson.Options));
        }

        Print(manifest.Id, report, scores);
        return 0;
    }

    private static List<RegionTruth> MergeTruthLists(List<RegionTruth> regions)
    {
        var merged = Pipeline.MergeLists([.. regions.Where(region => region.Class == "list").Select(region => new OutRegion { Class = "list", Box = region.Box, Score = 1 })]);
        return [.. regions.Where(region => region.Class != "list"), .. merged.Select(region => new RegionTruth { Class = "list", Box = region.Box, Order = -1 })];
    }

    private static Tally Sum(IEnumerable<Tally> tallies) => tallies.Aggregate(new Tally(), (a, b) => a + b);

    private static Dictionary<string, object?> Summarise(List<PageScore> scores)
    {
        var summary = new Dictionary<string, object?>();
        foreach (var (name, subset) in new (string, List<PageScore>)[]
        {
            ("all", scores),
            ("digital", scores.Where(score => !score.Scanned).ToList()),
            ("scanned", scores.Where(score => score.Scanned).ToList()),
        })
        {
            if (subset.Count == 0)
            {
                continue;
            }

            var regions = subset.SelectMany(score => score.Regions).GroupBy(pair => pair.Key, pair => pair.Value).ToDictionary(group => group.Key, Sum);
            var cellsStructure = Sum(subset.Select(score => score.CellStructure));
            var cellsContent = Sum(subset.Select(score => score.CellContent));
            var part = new Dictionary<string, object?>
            {
                ["pages"] = subset.Count,
                ["misclassified"] = subset.Count(score => score.Scanned != score.ClassifiedScanned),
                ["regionF1"] = Round(Sum(regions.Values).F1),
                ["regionF1AnyClass"] = Round(Sum(subset.Select(score => score.RegionsAnyClass)).F1),
                ["regionF1ByClass"] = regions.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => (object)new { f1 = Round(pair.Value.F1), precision = Round(pair.Value.Precision), recall = Round(pair.Value.Recall), truth = pair.Value.Right + pair.Value.Missed }),
                ["readingOrderSuccessor"] = Round(subset.Sum(score => score.SuccessorPairsKept) / (double)Math.Max(1, subset.Sum(score => score.SuccessorPairs))),
                ["readingOrderPairwise"] = Round(subset.Sum(score => score.OrderedPairsKept) / (double)Math.Max(1, subset.Sum(score => score.OrderedPairs))),
                ["pagesInPerfectOrder"] = subset.Count(score => score.SuccessorPairsKept == score.SuccessorPairs),
                ["readingOrderByCategory"] = subset.GroupBy(score => score.Category).OrderBy(group => group.Key, StringComparer.Ordinal).ToDictionary(group => group.Key, group => (object)Round(group.Sum(score => score.SuccessorPairsKept) / (double)Math.Max(1, group.Sum(score => score.SuccessorPairs)))),
                ["characterAccuracy"] = subset.Sum(score => score.TruthCharacters) == 0 ? null : Round(1 - (subset.Sum(score => score.CharacterErrors) / (double)subset.Sum(score => score.TruthCharacters))),
                ["characterAccuracyByLanguage"] = subset.Where(score => score.TruthCharacters > 0).GroupBy(score => score.Language).OrderBy(group => group.Key, StringComparer.Ordinal).ToDictionary(group => group.Key, group => (object)Round(1 - (group.Sum(score => score.CharacterErrors) / (double)group.Sum(score => score.TruthCharacters)))),
                ["tables"] = subset.Sum(score => score.TruthTables),
                ["tablesFound"] = subset.Sum(score => score.TablesFound),
                ["cellStructureF1"] = Round(cellsStructure.F1),
                ["cellContentF1"] = Round(cellsContent.F1),
                ["cellContentF1ByKind"] = subset.Where(score => score.TruthTables > 0).GroupBy(score => score.Category).OrderBy(group => group.Key, StringComparer.Ordinal).ToDictionary(group => group.Key, group => (object)Round(Sum(group.Select(score => score.CellContent)).F1)),
                ["meanMilliseconds"] = Math.Round(subset.Average(score => score.TotalMilliseconds)),
                ["medianMilliseconds"] = Math.Round(subset.Select(score => score.TotalMilliseconds).Order().ElementAt(subset.Count / 2)),
                ["slowestMilliseconds"] = Math.Round(subset.Max(score => score.TotalMilliseconds)),
                ["pagesPerMinute"] = Math.Round(60000 / subset.Average(score => score.TotalMilliseconds), 1),
                ["meanMillisecondsByStage"] = subset.SelectMany(score => score.Milliseconds).GroupBy(pair => pair.Key, pair => pair.Value).ToDictionary(group => group.Key, group => (object)Math.Round(group.Sum() / subset.Count)),
            };
            summary[name] = part;
        }

        return summary;
    }

    private static double Round(double value) => Math.Round(value, 4);

    private static void Print(string pack, Dictionary<string, object?> report, List<PageScore> scores)
    {
        var summary = (Dictionary<string, object?>)report["summary"]!;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"pack {pack}: {scores.Count} pages, load {report["loadMilliseconds"]} ms, warm-up {report["warmUpMilliseconds"]} ms, peak working set {report["peakWorkingSetMiB"]} MiB"));
        foreach (var (name, value) in summary)
        {
            var part = (Dictionary<string, object?>)value!;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {name,-8} pages {part["pages"],3}  regions F1 {part["regionF1"]:0.000} (any class {part["regionF1AnyClass"]:0.000})  order {part["readingOrderSuccessor"]:0.000} (pairwise {part["readingOrderPairwise"]:0.000}, perfect pages {part["pagesInPerfectOrder"]})  characters {part["characterAccuracy"]:0.0000}  tables {part["tablesFound"]}/{part["tables"]} cells F1 {part["cellContentF1"]:0.000} (structure {part["cellStructureF1"]:0.000})  {part["meanMilliseconds"]} ms/page = {part["pagesPerMinute"]} pages/min  misclassified {part["misclassified"]}"));
            Console.WriteLine($"           stages: {string.Join(", ", ((Dictionary<string, object>)part["meanMillisecondsByStage"]!).Select(pair => $"{pair.Key} {pair.Value}"))}");
            Console.WriteLine($"           classes: {string.Join(", ", ((Dictionary<string, object>)part["regionF1ByClass"]!).Select(pair => $"{pair.Key} {JsonSerializer.Serialize(pair.Value)}"))}");
            Console.WriteLine($"           characters by language: {JsonSerializer.Serialize(part["characterAccuracyByLanguage"])}; order by category: {JsonSerializer.Serialize(part["readingOrderByCategory"])}; cells by kind: {JsonSerializer.Serialize(part["cellContentF1ByKind"])}");
        }
    }
}
