using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Chunking;

/// <summary>How a segment is chunked.</summary>
public enum SegmentKind
{
    /// <summary>Text that may be split at delimiters.</summary>
    Splittable = 0,

    /// <summary>Text that is never split, such as code or a formula, but shares a chunk with other text.</summary>
    Atomic = 1,

    /// <summary>A table, which is a chunk of its own.</summary>
    Table = 2,

    /// <summary>A figure, which is a chunk of its own.</summary>
    Figure = 3,
}

/// <summary>A block of a document as the chunker sees it.</summary>
/// <param name="Kind">How it is chunked.</param>
/// <param name="BlockType">The JSON <c>type</c> of the block, such as <c>paragraph</c>.</param>
/// <param name="Text">Its text.</param>
/// <param name="Position">Where it is, for a paged format.</param>
/// <param name="HeadingPath">The headings above it, outermost first; for a heading, the headings above it and itself.</param>
/// <param name="Html">The HTML of a table.</param>
/// <param name="ImageId">The image of a figure.</param>
public sealed record Segment(SegmentKind Kind, string BlockType, string Text, Position? Position, IReadOnlyList<string> HeadingPath, string? Html = null, string? ImageId = null);

/// <summary>
/// Walks the blocks of a document in reading order and turns them into segments (design document 05, section 8.1,
/// step 1): headings, paragraphs, list items, running headers and footers, recording segments and records are text
/// that may be split; code and formulas are never split; tables and figures become chunks of their own. A table's text
/// is its cells, a tab between cells and a line break between rows, and its HTML is kept beside it; a figure's text is
/// its caption, description and recognised text. Blocks without text are left out.
/// </summary>
public static class SegmentLinearizer
{
    /// <summary>The segments of the document, in reading order.</summary>
    public static IReadOnlyList<Segment> Linearize(ParsedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var segments = new List<Segment>();
        var headings = new List<(int Level, string Text)>();
        foreach (var block in document.Blocks.OrderBy(block => block.Order))
        {
            if (block is HeadingBlock heading)
            {
                headings.RemoveAll(open => open.Level >= heading.Level);
                headings.Add((heading.Level, heading.Text));
            }

            var path = headings.Select(open => open.Text).ToList();
            if (Segment(block, path) is { } segment && !string.IsNullOrWhiteSpace(segment.Text))
            {
                segments.Add(segment);
            }
        }

        return segments;
    }

    /// <summary>The segment of one block with the headings above it, or null for a block the chunkers do not read.</summary>
    public static Segment? SegmentOf(Block block, IReadOnlyList<string> path) => Segment(block, path);

    private static Segment? Segment(Block block, IReadOnlyList<string> path) => block switch
    {
        HeadingBlock heading => Text(block, "heading", heading.Text, path),
        ParagraphBlock paragraph => Text(block, "paragraph", paragraph.Text, path),
        ListItemBlock item => Text(block, "listItem", item.Text, path),
        HeaderFooterBlock running => Text(block, "headerFooter", running.Text, path),
        MediaSegmentBlock media => Text(block, "mediaSegment", media.Speaker is null ? media.Text : $"{media.Speaker}: {media.Text}", path),
        RecordBlock record => Text(block, "record", string.Join("; ", record.Fields.Select(field => $"{field.Key}: {field.Value}")), path),
        CodeBlock code => new Segment(SegmentKind.Atomic, "code", code.Text, block.Position, path),
        FormulaBlock formula => new Segment(SegmentKind.Atomic, "formula", formula.Text ?? formula.Latex, block.Position, path),
        TableBlock table => new Segment(SegmentKind.Table, "table", TableText(table), block.Position, path, Html: table.Html),
        FigureBlock figure => new Segment(SegmentKind.Figure, "figure", string.Join("\n", new[] { figure.Caption, figure.Description, figure.OcrText }.Where(part => !string.IsNullOrWhiteSpace(part))), block.Position, path, ImageId: figure.ImageId),
        _ => null,
    };

    private static Segment Text(Block block, string type, string text, IReadOnlyList<string> path) => new(SegmentKind.Splittable, type, text, block.Position, path);

    private static string TableText(TableBlock table)
    {
        var rows = table.Cells.GroupBy(cell => cell.Row).OrderBy(row => row.Key).Select(row => string.Join('\t', row.OrderBy(cell => cell.Column).Select(cell => cell.Text)));
        var cells = string.Join('\n', rows);
        return string.Join('\n', new[] { table.Caption, table.Description, cells }.Where(part => !string.IsNullOrWhiteSpace(part)));
    }
}
