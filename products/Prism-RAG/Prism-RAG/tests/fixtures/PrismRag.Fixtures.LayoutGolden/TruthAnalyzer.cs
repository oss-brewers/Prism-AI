using PrismRag.Abstractions.Documents;

namespace PrismRag.Fixtures.LayoutGolden;

/// <summary>
/// A layout analyser that answers with the truth of the generated pages instead of running models: the regions with their
/// classes, the lines and the text of every region when asked to read text, and the cells of every table with their boxes.
/// It stands for a perfect model, so that a parser's own rules can be tested without the models and with the same result
/// on every machine. The pages it answers for are those of <see cref="Current"/>, by page index.
/// </summary>
public sealed class TruthAnalyzer : ILayoutAnalyzer
{
    private static readonly IReadOnlyDictionary<string, LayoutRegionKind> _kinds = new Dictionary<string, LayoutRegionKind>(StringComparer.Ordinal)
    {
        ["title"] = LayoutRegionKind.Title,
        ["text"] = LayoutRegionKind.Text,
        ["list"] = LayoutRegionKind.ListItem,
        ["table"] = LayoutRegionKind.Table,
        ["figure"] = LayoutRegionKind.Figure,
        ["caption"] = LayoutRegionKind.Caption,
        ["header"] = LayoutRegionKind.Header,
        ["footer"] = LayoutRegionKind.Footer,
    };

    /// <inheritdoc />
    public LayoutAnalyzerDescriptor Descriptor { get; } = new() { Id = "fixture.truth", DisplayName = "The truth of the generated pages" };

    /// <summary>The truth of the document being parsed, page by page; an empty layout for a page it does not hold.</summary>
    public IReadOnlyList<PageTruth> Current { get; set; } = [];

    /// <summary>The pages analysed, with whether text was asked for.</summary>
    public System.Collections.ObjectModel.Collection<(int PageIndex, bool RecogniseText)> Calls { get; } = [];

    /// <inheritdoc />
    public Task<PageLayout> AnalyzeAsync(PageImage page, LayoutOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        Calls.Add((page.PageIndex, options.RecogniseText));
        if (page.PageIndex >= Current.Count)
        {
            return Task.FromResult(new PageLayout(page.PageIndex, []));
        }

        var truth = Current[page.PageIndex];
        var regions = truth.Regions.Where(region => _kinds.ContainsKey(region.Class)).Select(region => new LayoutRegion(_kinds[region.Class], Of(region.Box), 1)
        {
            Text = options.RecogniseText && region.Lines.Count > 0 ? string.Join('\n', region.Lines.Select(line => line.Text)) : null,
            Cells = options.RecogniseTables && region.Table is { } table
                ? [.. table.Cells.Select(cell => new TableCell(cell.Row, cell.Column, options.RecogniseText ? cell.Text : string.Empty, cell.RowSpan, cell.ColumnSpan, cell.Row < table.HeaderRows) { Box = Of(cell.Box) })]
                : [],
        });
        var lines = options.RecogniseText ? truth.Regions.SelectMany(region => region.Lines).Select(line => new LayoutLine(Of(line.Box), line.Text, 1)).ToList() : [];
        return Task.FromResult(new PageLayout(page.PageIndex, [.. regions]) { Lines = lines });
    }

    private static BoundingBox Of(Box box) => new(box.X0, box.Y0, box.X1, box.Y1);
}
