using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Plugins.Parsing.Pdf.Layout;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;

namespace PrismRag.Plugins.Parsing.Pdf;

/// <summary>
/// The layout-aware mode for PDF (design document 05, sections 6.1 and 6.2), chosen with <c>"mode": "layout"</c>. Each page
/// is read for its embedded words (PdfPig), rendered (PDFium) and analysed by the layout analyser of the deployment, which
/// also reads the text of a scanned page; the words or lines go to the regions that hold them, tables into their cells,
/// figures into images, and the regions into reading order, paragraphs and captions. Across the document, paragraphs and
/// tables that run on are merged, running headers and footers and leading contents pages removed, and headings given levels.
/// It loads native code and runs in the parser host.
/// </summary>
/// <param name="analyzers">The layout analysers of the deployment; the first is used, and without one the mode is not offered.</param>
/// <param name="blobs">Where the images of figures go.</param>
public sealed class PdfLayoutParser(IEnumerable<ILayoutAnalyzer> analyzers, IBlobStore blobs) : IDocumentParser
{
    /// <summary>The mode that selects this parser.</summary>
    public const string LayoutMode = "layout";

    /// <summary>The code of the warning for a table read as rows of text, without its structure.</summary>
    public const string TableWithoutStructure = "parse.table-without-structure";

    private const string Stage = "parse";

    // The characters that start an item of a bulleted list.
    private const string Bullets = "•·-–*▪◦";

    private readonly ILayoutAnalyzer? _analyzer = analyzers.FirstOrDefault();

    /// <inheritdoc />
    public ParserDescriptor Descriptor { get; } = new()
    {
        Id = "pdf.layout",
        DisplayName = "PDF (layout-aware)",
        Version = "1.0",
        Formats = ["pdf"],
        Isolation = IsolationMode.ParserHost,
        ProducesPositions = true,
        OptionsSchema = JsonSchemaDocument.Parse($$"""
            {"type":"object","properties":{
              "mode":{"type":"string","enum":["text","layout"],"default":"text"},
              "pageRanges":{"type":"string","description":"Pages to read, counted from 1, for example 1-5,8,10-"},
              "outlineAsHeadings":{"type":"boolean","default":true},
              {{PdfLayoutOptions.SchemaProperties}}
            },"additionalProperties":false}
            """),
    };

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(options);
        // The layout mode, or this parser named by its id in the dataset's parser settings without another mode (WP-5.14),
        // as a dataset names the vision and remote parsers.
        var mode = Text(options.Settings, "mode");
        var chosen = mode == LayoutMode || (mode is null && Text(options.Settings, "parserId") == Descriptor.Id);
        return _analyzer is not null && string.Equals(file.Extension, "pdf", StringComparison.OrdinalIgnoreCase) && file.Length <= PdfTextParser.MaximumBytes && chosen;
    }

    private static string? Text(JsonElement? settings, string name) =>
        settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        var analyzer = _analyzer ?? throw new PermanentPortException("The layout-aware PDF mode needs a layout analyser, and this deployment has none: enable the plugin layout.onnx and install its model pack.");
        var options = PdfParserOptions.From(request.Options.Settings);
        var layout = PdfLayoutOptions.From(request.Options.Settings, request.Options.RemoveHeadersAndFooters, request.Options.Language);

        using var buffer = new MemoryStream();
        await request.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (buffer.Length > PdfTextParser.MaximumBytes)
        {
            throw new PermanentPortException($"The file has {buffer.Length} bytes; the PDF parser reads at most {PdfTextParser.MaximumBytes}.");
        }

        var bytes = buffer.ToArray();
        using var document = Open(bytes);
        var outline = options.OutlineAsHeadings ? PdfOutlineReader.Read(document) : [];
        var numbers = options.Pages.Pages(document.NumberOfPages).Take(request.Options.MaximumPages ?? int.MaxValue).ToList();
        var warnings = new List<StageWarning>();
        var images = new List<ImageAsset>();
        var pages = new List<PageItems>();
        progress.Report(new StageProgress(Stage, 0.02, "Read"));
        for (var index = 0; index < numbers.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = document.GetPage(numbers[index]);
            pages.Add(await PageAsync(bytes, page, analyzer, layout, request, images, warnings, cancellationToken).ConfigureAwait(false));
            progress.Report(new StageProgress(Stage, 0.02 + (0.93 * (index + 1) / numbers.Count), $"Page {page.Number} of {document.NumberOfPages}"));
        }

        var kept = HeaderFooterRemover.Remove(ContentsPageRemover.Remove(pages, layout.ContentsShare, layout.RemoveContents), layout.RecurrenceShare, layout.RemoveHeadersAndFooters);
        var items = HeadingLevelAssigner.Assign(CrossPageMerger.Merge(kept), [.. outline.Select(entry => (entry.Level, entry.Title))]);
        var (blocks, placed) = Emit(items, outline);
        progress.Report(new StageProgress(Stage, 1, "Parsed"));
        var used = blocks.OfType<FigureBlock>().Select(block => block.ImageId).ToHashSet(StringComparer.Ordinal);
        return new ParsedDocument
        {
            Info = new DocumentInfo
            {
                SourceFormat = request.File.Extension,
                ParserId = Descriptor.Id,
                ParserVersion = Descriptor.Version,
                Title = string.IsNullOrWhiteSpace(document.Information.Title) ? null : document.Information.Title.Trim(),
                Author = string.IsNullOrWhiteSpace(document.Information.Author) ? null : document.Information.Author.Trim(),
                PageCount = document.NumberOfPages,
            },
            Blocks = blocks,
            Outline = [.. outline.Select((entry, index) => placed.TryGetValue(index, out var order) ? entry with { BlockOrder = order } : entry)],
            Images = [.. images.Where(image => used.Contains(image.Id)).DistinctBy(image => image.Id)],
            Warnings = warnings,
        };
    }

    /// <summary>
    /// One page through steps 1 to 9: its regions from the analyser, its words or the lines read from its image, their
    /// regions, its tables, figures, reading order, paragraphs and captions.
    /// </summary>
    internal static IReadOnlyList<LayoutItem> ItemsOf(int pageIndex, IReadOnlyList<PageRegion> analysed, IReadOnlyList<TextLine> words, IReadOnlyList<TextLine> readLines, bool scanned, PdfLayoutOptions options, List<StageWarning> warnings)
    {
        var regions = analysed.ToList();
        var loose = scanned ? RegionAssigner.AssignLines(regions, readLines, options.LineInRegion) : RegionAssigner.AssignWords(regions, words, options.WordSnap);
        var lost = RegionAssigner.SettleFigures(regions, options.FigureTextShare);
        regions.AddRange(RegionAssigner.ParagraphsOf([.. loose, .. lost]));

        var furniture = regions.Where(region => region.Kind is LayoutRegionKind.Header or LayoutRegionKind.Footer).OrderBy(region => region.Box.Y0).ToList();
        var body = ReadingOrderResolver.Order([.. regions.Except(furniture)], options.MultiColumn);
        var items = new List<LayoutItem>();
        foreach (var region in furniture.Where(region => region.Kind == LayoutRegionKind.Header).Concat(body).Concat(furniture.Where(region => region.Kind == LayoutRegionKind.Footer)))
        {
            items.AddRange(ItemsOfRegion(pageIndex, region, options, warnings));
        }

        var links = CaptionLinker.Link(items, options.CaptionDistance);
        return [.. items
            .Select((item, index) => links.Values.Contains(index) ? item with { Caption = items[links.Single(link => link.Value == index).Key].Text } : item)
            .Where((_, index) => !links.ContainsKey(index))];
    }

    private static IEnumerable<LayoutItem> ItemsOfRegion(int pageIndex, PageRegion region, PdfLayoutOptions options, List<StageWarning> warnings)
    {
        string TextOf(IEnumerable<TextLine> lines) => string.Join(' ', lines.Select(line => line.Text.Trim()).Where(text => text.Length > 0));
        LayoutItem Item(ItemKind kind, Box box, string text, IReadOnlyList<TextLine>? lines = null) => new()
        {
            Kind = kind,
            PageIndex = pageIndex,
            Box = box,
            Text = text,
            FontSize = lines is { Count: > 0 } ? lines.Max(line => line.FontSize) : 0,
            Bold = lines is { Count: > 0 } && lines.All(line => line.Bold),
        };

        switch (region.Kind)
        {
            case LayoutRegionKind.Title:
                if (region.Lines.Count > 0)
                {
                    yield return Item(ItemKind.Heading, region.Box, TextOf(region.Lines), region.Lines);
                }

                break;
            case LayoutRegionKind.Table:
                if (TableAssembler.Assemble(region) is { } table)
                {
                    yield return Item(ItemKind.Table, region.Box, string.Join('\n', table.Cells.GroupBy(cell => cell.Row).Select(row => string.Join('\t', row.Select(cell => cell.Text))))) with { Cells = table.Cells };
                }
                else
                {
                    warnings.Add(new StageWarning(TableWithoutStructure, $"A table on page {pageIndex + 1} was read as rows of text: its structure was not recognised.", pageIndex));
                    foreach (var row in RegionAssigner.GroupIntoLines(region.Lines, splitAtGaps: false))
                    {
                        yield return Item(ItemKind.Paragraph, row.Box, row.Text, [row]);
                    }
                }

                break;
            case LayoutRegionKind.Figure:
                yield return Item(ItemKind.Figure, region.Box, string.Empty) with { InnerText = region.Inner.Count == 0 ? null : TextOf(region.Inner) };
                break;
            case LayoutRegionKind.ListItem:
                foreach (var entry in ListEntries(region.Lines))
                {
                    yield return Item(ItemKind.ListItem, Box.UnionOf(entry.Select(line => line.Box)), TextOf(entry), entry);
                }

                break;
            case LayoutRegionKind.Caption or LayoutRegionKind.Formula or LayoutRegionKind.Code or LayoutRegionKind.Header or LayoutRegionKind.Footer:
                if (region.Lines.Count > 0)
                {
                    var kind = region.Kind switch
                    {
                        LayoutRegionKind.Caption => ItemKind.Caption,
                        LayoutRegionKind.Formula => ItemKind.Formula,
                        LayoutRegionKind.Code => ItemKind.Code,
                        LayoutRegionKind.Header => ItemKind.Header,
                        _ => ItemKind.Footer,
                    };
                    yield return Item(kind, region.Box, kind == ItemKind.Code ? string.Join('\n', region.Lines.Select(line => line.Text)) : TextOf(region.Lines), region.Lines);
                }

                break;
            default:
                foreach (var paragraph in ParagraphMerger.Paragraphs(region.Lines, options))
                {
                    yield return Item(ItemKind.Paragraph, paragraph.Box, paragraph.Text, [paragraph]);
                }

                break;
        }
    }

    // The items of a list region: a line that starts with a bullet or a number starts an item; the lines after it join it.
    private static IEnumerable<List<TextLine>> ListEntries(IReadOnlyList<TextLine> lines)
    {
        List<TextLine>? current = null;
        foreach (var line in lines)
        {
            var text = line.Text.TrimStart();
            var marker = text.Length > 0 && (Bullets.Contains(text[0], StringComparison.Ordinal) || (char.IsDigit(text[0]) && text.TakeWhile(char.IsDigit).Count() is var digits && digits < text.Length && text[digits] is '.' or ')'));
            if (current is null || marker)
            {
                if (current is not null)
                {
                    yield return current;
                }

                current = [line];
            }
            else
            {
                current.Add(line);
            }
        }

        if (current is not null)
        {
            yield return current;
        }
    }

    private static (IReadOnlyList<Block> Blocks, Dictionary<int, int> Placed) Emit(IReadOnlyList<LayoutItem> items, IReadOnlyList<OutlineEntry> outline)
    {
        var blocks = new List<Block>();
        var placed = new Dictionary<int, int>();
        foreach (var item in items)
        {
            var order = blocks.Count;
            var position = new Position(item.PageIndex, item.Box.ToBoundingBox());
            Block block = item.Kind switch
            {
                ItemKind.Heading => new HeadingBlock(item.Level, item.Text) { Order = order, Position = position },
                ItemKind.ListItem => ListItem(item.Text) with { Order = order, Position = position },
                ItemKind.Table => new TableBlock(TableAssembler.Html(item.Cells), item.Cells, item.Caption) { Order = order, Position = position },
                ItemKind.Figure => new FigureBlock(item.ImageId ?? string.Empty, item.Caption, null, item.InnerText) { Order = order, Position = position },
                ItemKind.Formula => new FormulaBlock(item.Text, item.Text) { Order = order, Position = position },
                ItemKind.Code => new CodeBlock(string.Empty, item.Text) { Order = order, Position = position },
                ItemKind.Header => new HeaderFooterBlock(true, item.Text) { Order = order, Position = position },
                ItemKind.Footer => new HeaderFooterBlock(false, item.Text) { Order = order, Position = position },
                _ => new ParagraphBlock(item.Text) { Order = order, Position = position },
            };
            blocks.Add(block);
            if (item.Kind == ItemKind.Heading)
            {
                for (var entry = 0; entry < outline.Count; entry++)
                {
                    if (!placed.ContainsKey(entry) && string.Equals(outline[entry].Title.Trim(), item.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        placed[entry] = order;
                        break;
                    }
                }
            }
        }

        return (blocks, placed);
    }

    // A list item without its marker: a bullet goes, a number goes and makes the item ordered.
    private static ListItemBlock ListItem(string text)
    {
        var trimmed = text.TrimStart();
        if (trimmed.Length > 0 && Bullets.Contains(trimmed[0], StringComparison.Ordinal))
        {
            return new ListItemBlock(0, false, trimmed[1..].TrimStart()) { Order = 0 };
        }

        var digits = trimmed.TakeWhile(char.IsDigit).Count();
        return digits > 0 && digits < trimmed.Length && trimmed[digits] is '.' or ')'
            ? new ListItemBlock(0, true, trimmed[(digits + 1)..].TrimStart()) { Order = 0 }
            : new ListItemBlock(0, false, trimmed) { Order = 0 };
    }

    private static PdfDocument Open(byte[] content)
    {
        try
        {
            return PdfDocument.Open(content, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
        }
        catch (PdfDocumentEncryptedException exception)
        {
            throw new PermanentPortException("The PDF is protected by a password, so its text cannot be read. Remove the password and upload it again.", exception);
        }
        catch (PdfDocumentFormatException exception)
        {
            throw new PermanentPortException($"The file is not a PDF that can be read: {exception.Message}", exception);
        }
    }

    private async Task<PageItems> PageAsync(byte[] pdf, UglyToad.PdfPig.Content.Page page, ILayoutAnalyzer analyzer, PdfLayoutOptions options, ParseRequest request, List<ImageAsset> images, List<StageWarning> warnings, CancellationToken cancellationToken)
    {
        var pageIndex = page.Number - 1;
        var words = EmbeddedTextExtractor.Words(page);
        var (bitmap, dpi) = PdfPageRenderer.Render(pdf, pageIndex, page.Width, page.Height, options);
        using (bitmap)
        {
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            var image = new PageImage(pageIndex, encoded.ToArray(), "image/png", bitmap.Width, bitmap.Height, dpi);
            var languages = options.Language is { Length: > 0 } language ? new[] { language } : [];

            // A page without words is read from its image at once; one with words is read from its image only when they
            // turn out not to cover its text regions.
            var analysed = await analyzer.AnalyzeAsync(image, new LayoutOptions { Languages = languages, RecogniseText = words.Count == 0 }, cancellationToken).ConfigureAwait(false);
            var regions = Regions(analysed);
            var scanned = PageClassifier.IsScanned(regions, words, options.DigitalCoverage);
            if (scanned && words.Count > 0)
            {
                analysed = await analyzer.AnalyzeAsync(image, new LayoutOptions { Languages = languages, RecogniseText = true }, cancellationToken).ConfigureAwait(false);
                regions = Regions(analysed);
            }

            var read = scanned ? analysed.Lines.Select(line => new TextLine(Box.Of(line.Box), line.Text)).ToList() : [];
            var items = ItemsOf(pageIndex, regions, words, read, scanned, options, warnings);
            var withImages = new List<LayoutItem>(items.Count);
            var figures = 0;
            foreach (var item in items)
            {
                if (item.Kind == ItemKind.Figure)
                {
                    // The id names the figure's place, so that it is the same whatever the renderer's pixels are.
                    var id = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"fig-p{pageIndex + 1}-{++figures}");
                    var asset = await FigureExtractor.ExtractAsync(bitmap, item.Box, dpi, id, blobs, request.Workspace, request.Document, cancellationToken).ConfigureAwait(false);
                    images.Add(asset);
                    withImages.Add(item with { ImageId = asset.Id });
                }
                else
                {
                    withImages.Add(item);
                }
            }

            var lines = scanned ? read : RegionAssigner.GroupIntoLines(words, splitAtGaps: true);
            return new PageItems(pageIndex, page.Width, page.Height, scanned, withImages) { Lines = [.. lines.OrderBy(line => line.Box.Y0).Select(line => line.Text)] };
        }
    }

    // The analyser's regions, without the text it read: the pipeline places the page's words or lines itself.
    private static List<PageRegion> Regions(PageLayout layout) =>
        [.. layout.Regions.Select(region => new PageRegion { Kind = region.Kind, Box = Box.Of(region.Box), Confidence = region.Confidence, Cells = region.Cells })];
}
