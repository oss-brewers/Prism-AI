using Microsoft.ML.OnnxRuntime;
using PrismRag.Abstractions.Documents;
using SkiaSharp;

namespace PrismRag.Plugins.Parsing.Layout.Onnx;

/// <summary>
/// The layout analyser of a model pack (design document 05, sections 6.2 and 6.3). For one page image it finds the regions
/// (step 3), reads the text lines when asked (step 4, for scanned pages), gives each line to the region that holds it
/// (step 5), and recognises the structure of every table with its text in the cells (step 6). The regions come in the
/// order of their tops; reading order is the parser's (step 7). Boxes are in page points at the image's resolution.
/// The pack is loaded and its checksums verified on first use.
/// </summary>
public sealed class OnnxLayoutAnalyzer : ILayoutAnalyzer, IDisposable
{
    private static readonly IReadOnlyDictionary<string, LayoutRegionKind> _kinds = new Dictionary<string, LayoutRegionKind>(StringComparer.Ordinal)
    {
        ["title"] = LayoutRegionKind.Title,
        ["text"] = LayoutRegionKind.Text,
        ["list"] = LayoutRegionKind.ListItem,
        ["table"] = LayoutRegionKind.Table,
        ["figure"] = LayoutRegionKind.Figure,
        ["formula"] = LayoutRegionKind.Formula,
        ["caption"] = LayoutRegionKind.Caption,
        ["header"] = LayoutRegionKind.Header,
        ["footer"] = LayoutRegionKind.Footer,
        ["code"] = LayoutRegionKind.Code,
    };

    private readonly OnnxLayoutOptions _options;
    private readonly TimeProvider _time;
    private readonly string _modelsDirectory;
    private readonly SemaphoreSlim _loading = new(1, 1);
    private LoadedPack? _pack;

    /// <summary>Creates the analyser; nothing is loaded before the first page.</summary>
    public OnnxLayoutAnalyzer(OnnxLayoutOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _options = options;
        _time = time;
        _modelsDirectory = Path.GetFullPath(options.ModelsDirectory, AppContext.BaseDirectory);
        Descriptor = new LayoutAnalyzerDescriptor
        {
            Id = LayoutOnnxPlugin.PluginId,
            DisplayName = "ONNX model pack",
            ModelPack = options.Pack,
            RegionKinds = [.. _kinds.Values],
        };
    }

    /// <inheritdoc />
    public LayoutAnalyzerDescriptor Descriptor { get; }

    /// <inheritdoc />
    public async Task<PageLayout> AnalyzeAsync(PageImage page, LayoutOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(options);
        var pack = await LoadAsync(cancellationToken).ConfigureAwait(false);
        using var bitmap = ImageOps.Decode(page.Data.Span);
        var regions = await pack.Layout.DetectAsync(bitmap, page.Dpi, cancellationToken).ConfigureAwait(false);

        IReadOnlyList<(PixelBox Box, RecognisedText Text)> lines = [];
        if (options.RecogniseText)
        {
            lines = await ReadLinesAsync(pack, bitmap, options.Languages.Count > 0 ? options.Languages[0] : null, cancellationToken).ConfigureAwait(false);
        }

        var assigned = LayoutAssembly.AssignLines(regions, lines, _options.LineInRegion);
        var result = new List<LayoutRegion>(regions.Count);
        for (var index = 0; index < regions.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var region = regions[index];
            var own = assigned[index];
            IReadOnlyList<TableCell> cells = [];
            if (region.Kind == "table" && options.RecogniseTables)
            {
                cells = await CellsAsync(pack, bitmap, region.Box, own, page.Dpi, cancellationToken).ConfigureAwait(false);
            }

            result.Add(new LayoutRegion(_kinds[region.Kind], region.Box.ToPoints(page.Dpi), region.Score)
            {
                Text = own.Count == 0 ? null : LayoutAssembly.TextOf(own),
                Cells = cells,
            });
        }

        return new PageLayout(page.PageIndex, [.. result.OrderBy(region => region.Box.Top).ThenBy(region => region.Box.Left)])
        {
            Lines = [.. lines.OrderBy(line => line.Box.Y0).ThenBy(line => line.Box.X0).Select(line => new LayoutLine(line.Box.ToPoints(page.Dpi), line.Text.Text, line.Text.Confidence))],
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _pack?.Dispose();
        _loading.Dispose();
    }

    private async Task<IReadOnlyList<(PixelBox Box, RecognisedText Text)>> ReadLinesAsync(LoadedPack pack, SKBitmap bitmap, string? language, CancellationToken cancellationToken)
    {
        var detected = await pack.Text.DetectAsync(bitmap, cancellationToken).ConfigureAwait(false);
        var crops = detected.Select(line => line.Cut(bitmap)).ToList();
        try
        {
            var recognised = await pack.RecognizerFor(language).RecogniseAsync(crops, cancellationToken).ConfigureAwait(false);
            return [.. detected.Zip(recognised)
                .Select(pair => (pair.First.Bounds, new RecognisedText(pair.Second.Text.Trim(), pair.Second.Confidence)))
                .Where(line => line.Item2.Text.Length > 0 && line.Item2.Confidence >= _options.LineConfidence)];
        }
        finally
        {
            foreach (var crop in crops)
            {
                crop.Dispose();
            }
        }
    }

    private static async Task<IReadOnlyList<TableCell>> CellsAsync(LoadedPack pack, SKBitmap bitmap, PixelBox region, IReadOnlyList<(PixelBox Box, RecognisedText Text)> lines, int dpi, CancellationToken cancellationToken)
    {
        var padding = pack.Table.Padding * (dpi > 0 ? dpi / 72.0 : 1.0);
        var (x0, y0, x1, y1) = ImageOps.PixelBounds(region.Inflate(padding), bitmap.Width, bitmap.Height);
        using var crop = ImageOps.Crop(bitmap, new PixelBox(x0, y0, x1, y1));
        var grid = await pack.Table.RecogniseAsync(crop, cancellationToken).ConfigureAwait(false);
        if (grid is null)
        {
            return [];
        }

        // The cells were found in the cut-out; on the page they lie where it was cut from.
        var placed = grid with { Cells = [.. grid.Cells.Select(cell => cell with { Box = cell.Box.Offset(x0, y0) })] };
        return LayoutAssembly.FillCells(placed, lines, dpi);
    }

    private async Task<LoadedPack> LoadAsync(CancellationToken cancellationToken)
    {
        if (_pack is { } loaded)
        {
            return loaded;
        }

        await _loading.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_pack is null)
            {
                var (manifest, directory) = await ModelPackLoader.LoadAsync(_modelsDirectory, _options.Pack, cancellationToken).ConfigureAwait(false);
                _pack = new LoadedPack(manifest, directory, _options, _time);
            }

            return _pack;
        }
        finally
        {
            _loading.Release();
        }
    }

    /// <summary>The models of a pack, each behind its pool of sessions; a recogniser is made on first use for its language.</summary>
    private sealed class LoadedPack : IDisposable
    {
        private readonly ModelPackManifest _manifest;
        private readonly string _directory;
        private readonly OnnxLayoutOptions _options;
        private readonly TimeProvider _time;
        private readonly int _threads;
        private readonly Dictionary<string, TextRecognizer> _recognizers = new(StringComparer.Ordinal);
        private readonly Lock _lock = new();

        public LoadedPack(ModelPackManifest manifest, string directory, OnnxLayoutOptions options, TimeProvider time)
        {
            _manifest = manifest;
            _directory = directory;
            _options = options;
            _time = time;
            var budget = options.CpuBudget > 0 ? options.CpuBudget : Environment.ProcessorCount;
            _threads = Math.Max(1, budget / options.SessionsPerModel);
            Layout = new LayoutDetector(manifest.Layout, Pool(manifest.Layout.Model), options);
            Text = new TextDetector(manifest.TextDetection, Pool(manifest.TextDetection.Model));
            var tableModel = manifest.TableStructure.Model;
            IReadOnlyList<string>? tokens = null;
            if (manifest.TableStructure.Kind == "sequence")
            {
                using var probe = InferenceSessions.Open(ModelPackLoader.PathOf(directory, tableModel), 1, useMemoryArena: false);
                tokens = TableGridBuilder.SequenceTokens(probe.ModelMetadata.CustomMetadataMap["character"]);
            }

            Table = new TableStructureRecognizer(manifest.TableStructure, Pool(tableModel), tokens);
        }

        public LayoutDetector Layout { get; }

        public TextDetector Text { get; }

        public TableStructureRecognizer Table { get; }

        public TextRecognizer RecognizerFor(string? language)
        {
            var spec = _manifest.RecognitionFor(language);
            lock (_lock)
            {
                if (!_recognizers.TryGetValue(spec.Model.File, out var recognizer))
                {
                    var path = ModelPackLoader.PathOf(_directory, spec.Model);
                    IReadOnlyList<string> dictionary;
                    int classes;
                    using (var probe = InferenceSessions.Open(path, 1, useMemoryArena: false))
                    {
                        classes = probe.OutputMetadata.Values.First().Dimensions[2];
                        dictionary = spec.Dictionary is { } file
                            ? RecognitionDictionary.Read(ModelPackLoader.PathOf(_directory, file))
                            : RecognitionDictionary.FromMetadata(probe.ModelMetadata.CustomMetadataMap["character"]);
                    }

                    recognizer = new TextRecognizer(Pool(spec.Model), RecognitionDictionary.Characters(dictionary, classes, spec.Model.File), spec.BatchSize);
                    _recognizers[spec.Model.File] = recognizer;
                }

                return recognizer;
            }
        }

        public void Dispose()
        {
            Layout.Dispose();
            Text.Dispose();
            Table.Dispose();
            foreach (var recognizer in _recognizers.Values)
            {
                recognizer.Dispose();
            }
        }

        private InferenceSessionPool<InferenceSession> Pool(ModelFileEntry model)
        {
            var path = ModelPackLoader.PathOf(_directory, model);
            return new InferenceSessionPool<InferenceSession>(() => InferenceSessions.Open(path, _threads, _options.UseMemoryArena), _options.SessionsPerModel, _options.IdleUnload, _time);
        }
    }
}

/// <summary>The placement of recognised lines in regions and in table cells (steps 5 and 6 of design document 05, section 6.2).</summary>
public static class LayoutAssembly
{
    /// <summary>
    /// The lines of each region, by index: a line goes to the region that holds the given share of it or more, the one that
    /// holds most when several do, the smaller on a tie; a line no region holds goes to none. Each region's lines come top to
    /// bottom, left to right.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<(PixelBox Box, RecognisedText Text)>> AssignLines(IReadOnlyList<DetectedRegion> regions, IReadOnlyList<(PixelBox Box, RecognisedText Text)> lines, double share)
    {
        ArgumentNullException.ThrowIfNull(regions);
        ArgumentNullException.ThrowIfNull(lines);
        var assigned = regions.Select(_ => new List<(PixelBox Box, RecognisedText Text)>()).ToList();
        foreach (var line in lines)
        {
            var home = -1;
            var best = 0.0;
            for (var index = 0; index < regions.Count; index++)
            {
                var covered = line.Box.CoveredBy(regions[index].Box);
                if (covered >= share && (covered > best || (covered == best && home >= 0 && regions[index].Box.Area < regions[home].Box.Area)))
                {
                    home = index;
                    best = covered;
                }
            }

            if (home >= 0)
            {
                assigned[home].Add(line);
            }
        }

        return [.. assigned.Select(own => (IReadOnlyList<(PixelBox, RecognisedText)>)[.. own.OrderBy(line => line.Box.Y0).ThenBy(line => line.Box.X0)])];
    }

    /// <summary>The text of lines in order: a line break between lines.</summary>
    public static string TextOf(IEnumerable<(PixelBox Box, RecognisedText Text)> lines) => string.Join('\n', lines.Select(line => line.Text.Text));

    /// <summary>
    /// The cells of a grid with their text: a line goes to the cell that holds its centre when the boxes are the cells'
    /// areas, to the cell it overlaps most when they are the areas of the text, and to the nearest cell when neither; the
    /// lines of a cell are joined by spaces. Every cell is kept, empty ones too. Boxes are given in page points.
    /// </summary>
    public static IReadOnlyList<TableCell> FillCells(TableGrid grid, IReadOnlyList<(PixelBox Box, RecognisedText Text)> lines, int dpi)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(lines);
        var texts = grid.Cells.Select(_ => new List<(PixelBox Box, RecognisedText Text)>()).ToList();
        foreach (var line in lines)
        {
            var target = -1;
            for (var index = 0; index < grid.Cells.Count; index++)
            {
                var box = grid.Cells[index].Box;
                var better = grid.CellBoxesAreGridAreas
                    ? box.Contains(line.Box.CentreX, line.Box.CentreY) && (target < 0 || box.Area < grid.Cells[target].Box.Area)
                    : box.IntersectionArea(line.Box) > 0 && (target < 0 || box.IntersectionArea(line.Box) > grid.Cells[target].Box.IntersectionArea(line.Box));
                if (better)
                {
                    target = index;
                }
            }

            if (target < 0 && grid.Cells.Count > 0)
            {
                target = Enumerable.Range(0, grid.Cells.Count)
                    .OrderBy(index => Math.Pow(grid.Cells[index].Box.CentreX - line.Box.CentreX, 2) + Math.Pow(grid.Cells[index].Box.CentreY - line.Box.CentreY, 2))
                    .First();
            }

            if (target >= 0)
            {
                texts[target].Add(line);
            }
        }

        return [.. grid.Cells.Select((cell, index) => new TableCell(
            cell.Row,
            cell.Column,
            string.Join(' ', texts[index].OrderBy(line => line.Box.Y0).ThenBy(line => line.Box.X0).Select(line => line.Text.Text)),
            cell.RowSpan,
            cell.ColumnSpan,
            cell.IsHeader)
        {
            Box = cell.Box.ToPoints(dpi),
        })];
    }
}
