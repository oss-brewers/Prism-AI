using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Parsing.Pdf.Layout;

/// <summary>An axis-aligned box in page points, with the origin at the top left of the page.</summary>
/// <param name="X0">The left edge.</param>
/// <param name="Y0">The top edge.</param>
/// <param name="X1">The right edge.</param>
/// <param name="Y1">The bottom edge.</param>
internal readonly record struct Box(double X0, double Y0, double X1, double Y1)
{
    /// <summary>The width, never negative.</summary>
    public double Width => Math.Max(0, X1 - X0);

    /// <summary>The height, never negative.</summary>
    public double Height => Math.Max(0, Y1 - Y0);

    /// <summary>The area.</summary>
    public double Area => Width * Height;

    /// <summary>The horizontal centre.</summary>
    public double CentreX => (X0 + X1) / 2;

    /// <summary>The vertical centre.</summary>
    public double CentreY => (Y0 + Y1) / 2;

    /// <summary>The box of the contract.</summary>
    public BoundingBox ToBoundingBox() => new(X0, Y0, X1, Y1);

    /// <summary>The box of a contract box.</summary>
    public static Box Of(BoundingBox box) => new(box.Left, box.Top, box.Right, box.Bottom);

    /// <summary>The smallest box holding both.</summary>
    public Box Union(Box other) => new(Math.Min(X0, other.X0), Math.Min(Y0, other.Y0), Math.Max(X1, other.X1), Math.Max(Y1, other.Y1));

    /// <summary>The smallest box holding all; the default box when there are none.</summary>
    public static Box UnionOf(IEnumerable<Box> boxes)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        Box? result = null;
        foreach (var box in boxes)
        {
            result = result is null ? box : result.Value.Union(box);
        }

        return result ?? default;
    }

    /// <summary>The area both cover.</summary>
    public double IntersectionArea(Box other)
    {
        var width = Math.Min(X1, other.X1) - Math.Max(X0, other.X0);
        var height = Math.Min(Y1, other.Y1) - Math.Max(Y0, other.Y0);
        return width <= 0 || height <= 0 ? 0 : width * height;
    }

    /// <summary>The share of this box inside the other.</summary>
    public double CoveredBy(Box other) => Area <= 0 ? 0 : IntersectionArea(other) / Area;

    /// <summary>True when the point lies inside.</summary>
    public bool Contains(double x, double y) => x >= X0 && x <= X1 && y >= Y0 && y <= Y1;

    /// <summary>How far the two overlap horizontally, never negative.</summary>
    public double HorizontalOverlap(Box other) => Math.Max(0, Math.Min(X1, other.X1) - Math.Max(X0, other.X0));

    /// <summary>How far the two overlap vertically, never negative.</summary>
    public double VerticalOverlap(Box other) => Math.Max(0, Math.Min(Y1, other.Y1) - Math.Max(Y0, other.Y0));
}

/// <summary>A line of text on a page: its box, its text, its font size in points and whether it is set in bold.</summary>
/// <param name="Box">Where it is.</param>
/// <param name="Text">What it says.</param>
/// <param name="FontSize">Its font size, or 0 when it was read from an image.</param>
/// <param name="Bold">True when it is set in bold.</param>
internal sealed record TextLine(Box Box, string Text, double FontSize = 0, bool Bold = false);

/// <summary>A region of one page as the pipeline works on it.</summary>
internal sealed class PageRegion
{
    /// <summary>What it holds.</summary>
    public required LayoutRegionKind Kind { get; set; }

    /// <summary>Where it is.</summary>
    public required Box Box { get; set; }

    /// <summary>How sure the layout model is; 0 for a region the pipeline formed itself.</summary>
    public double Confidence { get; init; }

    /// <summary>Its lines, or the words of a table, in reading order.</summary>
    public List<TextLine> Lines { get; set; } = [];

    /// <summary>The cells the analyser found for a table, with their boxes.</summary>
    public IReadOnlyList<TableCell> Cells { get; init; } = [];

    /// <summary>Text inside a figure: axis labels, legends. It stays with the figure and is not body text.</summary>
    public List<TextLine> Inner { get; set; } = [];
}

/// <summary>What a page became: the items in reading order, with the page's size and whether it was read from its image.</summary>
/// <param name="PageIndex">The page, counted from zero.</param>
/// <param name="Width">Its width in points.</param>
/// <param name="Height">Its height in points.</param>
/// <param name="Scanned">True when its text was read from its image.</param>
/// <param name="Items">The items in reading order.</param>
internal sealed record PageItems(int PageIndex, double Width, double Height, bool Scanned, IReadOnlyList<LayoutItem> Items)
{
    /// <summary>The text of the page's lines before they became paragraphs, top to bottom, for the rules that read lines.</summary>
    public IReadOnlyList<string> Lines { get; init; } = [];
}

/// <summary>What an item of a page is.</summary>
internal enum ItemKind
{
    /// <summary>A paragraph of body text.</summary>
    Paragraph = 0,

    /// <summary>A title or heading; its level is set once the document is known.</summary>
    Heading = 1,

    /// <summary>An item of a list.</summary>
    ListItem = 2,

    /// <summary>A table.</summary>
    Table = 3,

    /// <summary>A figure.</summary>
    Figure = 4,

    /// <summary>A caption that no figure or table took.</summary>
    Caption = 5,

    /// <summary>A formula.</summary>
    Formula = 6,

    /// <summary>Source code.</summary>
    Code = 7,

    /// <summary>A running header.</summary>
    Header = 8,

    /// <summary>A running footer.</summary>
    Footer = 9,
}

/// <summary>One item of a page, on its way to becoming a block.</summary>
internal sealed record LayoutItem
{
    /// <summary>What it is.</summary>
    public required ItemKind Kind { get; init; }

    /// <summary>The page, counted from zero.</summary>
    public required int PageIndex { get; init; }

    /// <summary>Where it is.</summary>
    public required Box Box { get; init; }

    /// <summary>Its text; for a table its cells row by row, for a figure its caption.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>The font size of its text, or 0 when not known.</summary>
    public double FontSize { get; init; }

    /// <summary>True when its text is set in bold.</summary>
    public bool Bold { get; init; }

    /// <summary>The level of a heading, once known.</summary>
    public int Level { get; init; }

    /// <summary>The cells of a table, with their positions in the grid.</summary>
    public IReadOnlyList<TableCell> Cells { get; init; } = [];

    /// <summary>The caption of a figure or table.</summary>
    public string? Caption { get; init; }

    /// <summary>The text found inside a figure.</summary>
    public string? InnerText { get; init; }

    /// <summary>The image of a figure, among the images of the document.</summary>
    public string? ImageId { get; init; }

    /// <summary>The pages a merged item spans beyond its first, with their boxes.</summary>
    public IReadOnlyList<(int PageIndex, Box Box)> Continuations { get; init; } = [];
}
