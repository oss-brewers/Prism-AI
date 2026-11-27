using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Plugins.Parsing.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;

namespace PrismRag.Plugins.Parsing.Pdf;

/// <summary>
/// The plain-text mode for PDF (design document 05, section 6.1): the embedded text through PdfPig, without OCR or
/// layout models. Words are grouped into lines by their baseline, and lines into paragraphs by the gap between them,
/// a first-line indent, the font size and a change between bold and regular text; a line broken after a hyphen is
/// joined again. A paragraph whose text is an entry of the outline becomes a heading of that entry's level, and one in
/// a font larger than the body text becomes a heading ranked by its size. Blocks carry their page and their box in
/// page points from the top left. A page without text gives the warning <c>parse.no-text-layer</c>.
/// </summary>
public sealed class PdfTextParser : IDocumentParser
{
    /// <summary>The largest file the parser reads.</summary>
    public const long MaximumBytes = 512L * 1024 * 1024;

    /// <summary>The code of the warning for a page without embedded text.</summary>
    public const string NoTextLayer = "parse.no-text-layer";

    private const string Stage = "parse";

    // A font this much larger than the body text is a heading's; a gap of more than this many times the font size between
    // baselines ends a paragraph, and an indent of more than this many times it starts one.
    private const double HeadingRatio = 1.15;
    private const double ParagraphGap = 1.5;
    private const double Indent = 0.8;
    private const int LongestHeading = 200;
    private const int DeepestHeading = 6;

    /// <inheritdoc />
    public ParserDescriptor Descriptor { get; } = new()
    {
        Id = "pdf.text",
        DisplayName = "PDF (plain text)",
        Version = "1.0",
        Formats = ["pdf"],
        Isolation = IsolationMode.InProcess,
        ProducesPositions = true,
        OptionsSchema = PdfParserOptions.Schema,
    };

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(options);
        var mode = options.Settings is { ValueKind: JsonValueKind.Object } settings && settings.TryGetProperty("mode", out var value) ? value.GetString() : null;
        return string.Equals(file.Extension, "pdf", StringComparison.OrdinalIgnoreCase)
            && file.Length <= MaximumBytes
            && (mode is null || mode == PdfParserOptions.TextMode);
    }

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        var options = PdfParserOptions.From(request.Options.Settings);
        if (options.Mode != PdfParserOptions.TextMode)
        {
            throw new PermanentPortException($"The PDF mode '{options.Mode}' is not available; this parser reads the plain text only.");
        }

        using var buffer = new MemoryStream();
        await request.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (buffer.Length > MaximumBytes)
        {
            throw new PermanentPortException($"The file has {buffer.Length} bytes; the PDF parser reads at most {MaximumBytes}.");
        }

        progress.Report(new StageProgress(Stage, 0.05, "Read"));
        using var document = Open(buffer.ToArray());
        var outline = PdfOutlineReader.Read(document);
        var warnings = new List<StageWarning>();
        var pages = options.Pages.Pages(document.NumberOfPages).Take(request.Options.MaximumPages ?? int.MaxValue).ToList();
        var lines = new List<Line>();
        for (var index = 0; index < pages.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = document.GetPage(pages[index]);
            var pageLines = Lines(page);
            if (pageLines.Count == 0)
            {
                warnings.Add(new StageWarning(NoTextLayer, $"Page {page.Number} has no text layer; it may be a scanned image, which the plain-text mode cannot read.", page.Number - 1));
            }

            lines.AddRange(pageLines);
            progress.Report(new StageProgress(Stage, 0.05 + (0.9 * (index + 1) / pages.Count), $"Page {page.Number} of {document.NumberOfPages}"));
        }

        var builder = new DocumentBuilder();
        var placed = Emit(Paragraphs(lines), options.OutlineAsHeadings ? outline : [], builder);
        progress.Report(new StageProgress(Stage, 1, "Parsed"));
        return new ParsedDocument
        {
            Info = new DocumentInfo
            {
                SourceFormat = request.File.Extension,
                ParserId = Descriptor.Id,
                ParserVersion = Descriptor.Version,
                Title = Blank(document.Information.Title),
                Author = Blank(document.Information.Author),
                PageCount = document.NumberOfPages,
            },
            Blocks = builder.Blocks,
            Outline = [.. outline.Select((entry, index) => placed.TryGetValue(index, out var order) ? entry with { BlockOrder = order } : entry)],
            Warnings = warnings,
        };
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

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // The words of a page grouped into lines by their baseline, in reading order from the top.
    private static List<Line> Lines(Page page)
    {
        var words = page.GetWords()
            .Where(word => !string.IsNullOrWhiteSpace(word.Text))
            .Select(word => new PlacedWord(word.Text.Trim(), Box(page, word.BoundingBox), page.Height - word.Letters[0].StartBaseLine.Y, word.Letters.Max(letter => letter.PointSize), word.FontName?.Contains("Bold", StringComparison.OrdinalIgnoreCase) == true))
            .OrderBy(word => word.Baseline)
            .ThenBy(word => word.Box.Left)
            .ToList();
        var lines = new List<Line>();
        var current = new List<PlacedWord>();
        foreach (var word in words)
        {
            if (current.Count > 0 && Math.Abs(word.Baseline - current[0].Baseline) > 0.4 * Math.Max(word.Size, current[0].Size))
            {
                lines.Add(Line.Of(page.Number - 1, current));
                current = [];
            }

            current.Add(word);
        }

        if (current.Count > 0)
        {
            lines.Add(Line.Of(page.Number - 1, current));
        }

        return lines;
    }

    private static BoundingBox Box(Page page, PdfRectangle box) => new(
        Clamp(box.Left, page.Width),
        Clamp(page.Height - box.Top, page.Height),
        Clamp(box.Right, page.Width),
        Clamp(page.Height - box.Bottom, page.Height));

    private static double Clamp(double value, double limit) => Math.Round(Math.Clamp(value, 0, limit), 2);

    // Consecutive lines of one page joined into paragraphs.
    private static List<Paragraph> Paragraphs(List<Line> lines)
    {
        var paragraphs = new List<Paragraph>();
        Paragraph? current = null;
        Line? previous = null;
        foreach (var line in lines)
        {
            if (current is not null && previous is not null && Continues(previous, line))
            {
                current.Add(line);
            }
            else
            {
                current = new Paragraph(line);
                paragraphs.Add(current);
            }

            previous = line;
        }

        return paragraphs;
    }

    private static bool Continues(Line previous, Line line) =>
        line.PageIndex == previous.PageIndex
        && line.SizeClass == previous.SizeClass
        && line.Bold == previous.Bold
        && line.Baseline - previous.Baseline <= ParagraphGap * previous.Size
        && line.Box.Left - previous.Box.Left <= Indent * previous.Size;

    // The paragraphs as blocks, headings from the outline first and then from the font sizes larger than the body text.
    // Returns, for each outline entry that became a heading, the order of its block.
    private static Dictionary<int, int> Emit(List<Paragraph> paragraphs, IReadOnlyList<OutlineEntry> outline, DocumentBuilder builder)
    {
        var body = paragraphs
            .SelectMany(paragraph => paragraph.Lines)
            .GroupBy(line => line.SizeClass)
            .OrderByDescending(group => group.Sum(line => line.Text.Length))
            .ThenBy(group => group.Key)
            .Select(group => group.Key)
            .FirstOrDefault();
        var headingSizes = paragraphs
            .Select(paragraph => paragraph.SizeClass)
            .Where(size => size > body * HeadingRatio)
            .Distinct()
            .OrderDescending()
            .ToList();
        var placed = new Dictionary<int, int>();
        foreach (var paragraph in paragraphs)
        {
            var text = paragraph.Text();
            var position = new Position(paragraph.PageIndex, paragraph.Box);
            var entry = Match(outline, placed, paragraph.PageIndex, text);
            var rank = headingSizes.IndexOf(paragraph.SizeClass);
            if (entry >= 0)
            {
                placed[entry] = builder.Next;
                builder.Add(order => new HeadingBlock(Math.Min(outline[entry].Level, DeepestHeading), text) { Order = order, Position = position });
            }
            else if (rank >= 0 && text.Length <= LongestHeading)
            {
                builder.Add(order => new HeadingBlock(Math.Min(rank + 1, DeepestHeading), text) { Order = order, Position = position });
            }
            else
            {
                builder.Add(order => new ParagraphBlock(text) { Order = order, Position = position });
            }
        }

        return placed;
    }

    private static int Match(IReadOnlyList<OutlineEntry> outline, Dictionary<int, int> placed, int pageIndex, string text)
    {
        for (var index = 0; index < outline.Count; index++)
        {
            var entry = outline[index];
            if (!placed.ContainsKey(index) && (entry.PageIndex is null || entry.PageIndex == pageIndex) && string.Equals(entry.Title, text, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    private sealed record PlacedWord(string Text, BoundingBox Box, double Baseline, double Size, bool Bold);

    private sealed record Line(int PageIndex, string Text, BoundingBox Box, double Baseline, double Size, bool Bold)
    {
        // The size rounded to half a point, so that the sizes of one font compare equal.
        public double SizeClass => Math.Round(Size * 2, MidpointRounding.AwayFromZero) / 2;

        public static Line Of(int pageIndex, List<PlacedWord> words)
        {
            words.Sort((left, right) => left.Box.Left.CompareTo(right.Box.Left));
            var size = words.GroupBy(word => word.Size).OrderByDescending(group => group.Sum(word => word.Text.Length)).First().Key;
            return new Line(
                pageIndex,
                string.Join(' ', words.Select(word => word.Text)),
                Union(words.Select(word => word.Box)),
                words.Average(word => word.Baseline),
                size,
                words.All(word => word.Bold));
        }
    }

    private sealed class Paragraph(Line first)
    {
        private readonly List<Line> _lines = [first];

        public IReadOnlyList<Line> Lines => _lines;

        public int PageIndex => first.PageIndex;

        public double SizeClass => first.SizeClass;

        public BoundingBox Box => Union(_lines.Select(line => line.Box));

        public void Add(Line line) => _lines.Add(line);

        // The lines joined by spaces, a word broken after a hyphen at the end of a line joined again.
        public string Text()
        {
            var text = new StringBuilder(_lines[0].Text);
            foreach (var line in _lines.Skip(1))
            {
                if (text.Length > 1 && text[^1] == '-' && char.IsLetter(text[^2]) && char.IsLower(line.Text[0]))
                {
                    text.Length--;
                }
                else
                {
                    text.Append(' ');
                }

                text.Append(line.Text);
            }

            return text.ToString();
        }
    }

    private static BoundingBox Union(IEnumerable<BoundingBox> boxes)
    {
        var all = boxes.ToList();
        return new BoundingBox(all.Min(box => box.Left), all.Min(box => box.Top), all.Max(box => box.Right), all.Max(box => box.Bottom));
    }
}
