using System.Globalization;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace PrismRag.Plugins.Parsing.Layout.Onnx;

/// <summary>A cell of a recognised table, in pixels of the table image.</summary>
/// <param name="Row">Its first row, from zero.</param>
/// <param name="Column">Its first column, from zero.</param>
/// <param name="RowSpan">The rows it covers.</param>
/// <param name="ColumnSpan">The columns it covers.</param>
/// <param name="Box">Its box: the area of the grid cell, or the area of its text, as <see cref="TableGrid.CellBoxesAreGridAreas"/> says.</param>
/// <param name="IsHeader">True in a header row.</param>
public sealed record GridCell(int Row, int Column, int RowSpan, int ColumnSpan, PixelBox Box, bool IsHeader);

/// <summary>The logical grid of a table.</summary>
/// <param name="Rows">The rows.</param>
/// <param name="Columns">The columns.</param>
/// <param name="Cells">Every cell, each grid position covered by one.</param>
/// <param name="CellBoxesAreGridAreas">True when a box is the cell's area, false when it is the area of the cell's text.</param>
public sealed record TableGrid(int Rows, int Columns, IReadOnlyList<GridCell> Cells, bool CellBoxesAreGridAreas);

/// <summary>
/// Step 6 of design document 05, section 6.2: the structure of a table image from the pack's table model, an object model
/// (rows, columns, header and spanning cells as objects) or a sequence model (HTML tokens with a box per cell).
/// </summary>
public sealed class TableStructureRecognizer : IDisposable
{
    private const int SequenceSize = 488;
    private readonly TableStructureSpec _spec;
    private readonly InferenceSessionPool<InferenceSession> _sessions;
    private readonly IReadOnlyList<string>? _tokens;

    /// <summary>Creates the recogniser; a sequence model needs its tokens, an object model none.</summary>
    public TableStructureRecognizer(TableStructureSpec spec, InferenceSessionPool<InferenceSession> sessions, IReadOnlyList<string>? tokens = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(sessions);
        _spec = spec;
        _sessions = sessions;
        _tokens = tokens;
    }

    /// <summary>How far around a table region the image is cut, in points.</summary>
    public double Padding => _spec.Padding;

    /// <summary>The grid of a table image, or null when no structure is found.</summary>
    public async Task<TableGrid?> RecogniseAsync(SKBitmap table, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(table);
        using var lease = await _sessions.LeaseAsync(cancellationToken).ConfigureAwait(false);
        return _spec.Kind == "sequence" ? RecogniseSequence(lease.Session, table) : RecogniseObjects(lease.Session, table);
    }

    /// <inheritdoc />
    public void Dispose() => _sessions.Dispose();

    private TableGrid? RecogniseObjects(InferenceSession session, SKBitmap table)
    {
        var scale = Math.Min(800.0 / Math.Min(table.Width, table.Height), 1000.0 / Math.Max(table.Width, table.Height));
        var width = Math.Max(16, (int)Math.Round(table.Width * scale));
        var height = Math.Max(16, (int)Math.Round(table.Height * scale));
        using var resized = ImageOps.Resize(table, width, height);
        var input = new DenseTensor<float>([1, 3, height, width]);
        ImageOps.Fill(input, 0, resized, PixelNormalisation.ImageNet);
        using var results = session.Run([NamedOnnxValue.CreateFromTensor("pixel_values", input)]);
        var objects = TableGridBuilder.DecodeObjects(
            InferenceSessions.Floats(results.First(result => result.Name == "logits")),
            InferenceSessions.Floats(results.First(result => result.Name == "pred_boxes")),
            _spec.Threshold,
            table.Width,
            table.Height);
        return TableGridBuilder.FromObjects(objects);
    }

    private TableGrid? RecogniseSequence(InferenceSession session, SKBitmap table)
    {
        var tokens = _tokens ?? throw new ModelPackException("A sequence table model needs its tokens.");
        var (width, height, _) = ImageOps.Fit(table.Width, table.Height, SequenceSize, SequenceSize);
        using var resized = ImageOps.Resize(table, width, height);
        var input = new DenseTensor<float>([1, 3, SequenceSize, SequenceSize]);
        ImageOps.Fill(input, 0, resized, PixelNormalisation.ImageNetBlueFirst);
        using var results = session.Run([NamedOnnxValue.CreateFromTensor(session.InputMetadata.Keys.First(), input)]);
        var locations = InferenceSessions.Floats(results.First(result => result.AsTensor<float>().Dimensions[^1] == 4));
        var probabilities = InferenceSessions.Floats(results.First(result => result.AsTensor<float>().Dimensions[^1] == tokens.Count));
        var steps = probabilities.Length / tokens.Count;
        var decoded = new List<(string Token, PixelBox Box)>();
        for (var step = 0; step < steps; step++)
        {
            var distribution = probabilities.Slice(step * tokens.Count, tokens.Count);
            var best = 0;
            for (var c = 1; c < distribution.Length; c++)
            {
                if (distribution[c] > distribution[best])
                {
                    best = c;
                }
            }

            if (step > 0 && best == tokens.Count - 1)
            {
                break;
            }

            // The boxes are shares of the width and height of the table image, not of the padded square.
            decoded.Add((tokens[best], new PixelBox(locations[step * 4] * table.Width, locations[(step * 4) + 1] * table.Height, locations[(step * 4) + 2] * table.Width, locations[(step * 4) + 3] * table.Height)));
        }

        return TableGridBuilder.FromSequence(decoded);
    }
}

/// <summary>An object a table model found: its class and score, and its box in pixels of the table image.</summary>
/// <param name="Class">The class: <see cref="TableGridBuilder.Row"/>, <see cref="TableGridBuilder.Column"/>, …</param>
/// <param name="Score">The score.</param>
/// <param name="Box">The box.</param>
public sealed record TableObject(int Class, double Score, PixelBox Box);

/// <summary>Builds the logical grid of a table from the objects or the tokens of a table model.</summary>
public static class TableGridBuilder
{
    /// <summary>The class of the whole table.</summary>
    public const int Table = 0;

    /// <summary>The class of a column.</summary>
    public const int Column = 1;

    /// <summary>The class of a row.</summary>
    public const int Row = 2;

    /// <summary>The class of the column header.</summary>
    public const int ColumnHeader = 3;

    /// <summary>The class of a row header that runs across the table.</summary>
    public const int ProjectedRowHeader = 4;

    /// <summary>The class of a spanning cell.</summary>
    public const int SpanningCell = 5;

    /// <summary>The class of no object.</summary>
    public const int NoObject = 6;

    /// <summary>
    /// The objects of an object model's outputs: per query, the softmax over the seven classes, the best class kept when it is
    /// an object scoring the threshold or more, its centre-size box scaled to the table image.
    /// </summary>
    public static IReadOnlyList<TableObject> DecodeObjects(ReadOnlySpan<float> logits, ReadOnlySpan<float> boxes, double threshold, int width, int height)
    {
        var found = new List<TableObject>();
        for (var query = 0; query < logits.Length / 7; query++)
        {
            var row = logits.Slice(query * 7, 7);
            var max = float.MinValue;
            var best = 0;
            for (var c = 0; c < 7; c++)
            {
                if (row[c] > max)
                {
                    max = row[c];
                    best = c;
                }
            }

            double sum = 0;
            foreach (var value in row)
            {
                sum += Math.Exp(value - max);
            }

            var score = 1 / sum;
            if (best == NoObject || score < threshold)
            {
                continue;
            }

            var cx = boxes[query * 4] * width;
            var cy = boxes[(query * 4) + 1] * height;
            var w = boxes[(query * 4) + 2] * width;
            var h = boxes[(query * 4) + 3] * height;
            found.Add(new TableObject(best, score, new PixelBox(cx - (w / 2), cy - (h / 2), cx + (w / 2), cy + (h / 2))));
        }

        return found;
    }

    /// <summary>
    /// The grid of the objects: of overlapping rows (or columns) the best stays, and the edge between neighbours moves to the
    /// middle of their gap, so that they tile the table; the header rows are the leading rows a header object covers by half;
    /// a spanning cell takes the grid cells it covers by half, unless one of them is taken; every other position is a cell
    /// of its own. Null without a row or a column.
    /// </summary>
    public static TableGrid? FromObjects(IReadOnlyList<TableObject> objects)
    {
        ArgumentNullException.ThrowIfNull(objects);
        var rows = Separate([.. objects.Where(item => item.Class == Row)], vertical: true);
        var columns = Separate([.. objects.Where(item => item.Class == Column)], vertical: false);
        if (rows.Count == 0 || columns.Count == 0)
        {
            return null;
        }

        var headers = objects.Where(item => item.Class == ColumnHeader).Select(item => item.Box).ToList();
        var headerRows = rows.Select(row => headers.Any(header => Overlap(row.Y0, row.Y1, header.Y0, header.Y1) >= 0.5 * row.Height)).ToArray();

        // Header rows are the first rows; a header found further down is a mistake of the model.
        for (var r = 1; r < headerRows.Length; r++)
        {
            headerRows[r] &= headerRows[r - 1];
        }

        PixelBox Cell(int r, int c) => new(columns[c].X0, rows[r].Y0, columns[c].X1, rows[r].Y1);
        var owner = Enumerable.Range(0, rows.Count).Select(_ => new int[columns.Count]).ToArray();
        var cells = new List<GridCell>();
        var spans = objects.Where(item => item.Class == SpanningCell).OrderByDescending(item => item.Score).Select(item => item.Box)
            .Concat(objects.Where(item => item.Class == ProjectedRowHeader).OrderByDescending(item => item.Score).Select(item => new PixelBox(columns[0].X0, item.Box.Y0, columns[^1].X1, item.Box.Y1)));
        foreach (var span in spans)
        {
            var covered = new List<(int Row, int Column)>();
            for (var r = 0; r < rows.Count; r++)
            {
                for (var c = 0; c < columns.Count; c++)
                {
                    if (Cell(r, c).CoveredBy(span) >= 0.5)
                    {
                        covered.Add((r, c));
                    }
                }
            }

            if (covered.Count < 2)
            {
                continue;
            }

            int r0 = covered.Min(item => item.Row), r1 = covered.Max(item => item.Row), c0 = covered.Min(item => item.Column), c1 = covered.Max(item => item.Column);
            if (!Free(owner, r0, r1, c0, c1))
            {
                continue;
            }

            cells.Add(new GridCell(r0, c0, r1 - r0 + 1, c1 - c0 + 1, Cell(r0, c0).Union(Cell(r1, c1)), headerRows[r0]));
            for (var r = r0; r <= r1; r++)
            {
                for (var c = c0; c <= c1; c++)
                {
                    owner[r][c] = cells.Count;
                }
            }
        }

        for (var r = 0; r < rows.Count; r++)
        {
            for (var c = 0; c < columns.Count; c++)
            {
                if (owner[r][c] == 0)
                {
                    cells.Add(new GridCell(r, c, 1, 1, Cell(r, c), headerRows[r]));
                }
            }
        }

        return new TableGrid(rows.Count, columns.Count, [.. cells.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column)], CellBoxesAreGridAreas: true);
    }

    /// <summary>
    /// The grid of a sequence model's tokens: <c>&lt;tr&gt;</c> starts a row, <c>&lt;td&gt;</c> or <c>&lt;td&gt;&lt;/td&gt;</c> places
    /// a cell, <c>&lt;td</c> with <c>rowspan</c> or <c>colspan</c> and <c>&gt;</c> places a spanning one; a cell goes to the next
    /// free column of its row; rows inside <c>&lt;thead&gt;</c> are header rows. Null without a cell.
    /// </summary>
    public static TableGrid? FromSequence(IEnumerable<(string Token, PixelBox Box)> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var cells = new List<GridCell>();
        var occupied = new HashSet<(int Row, int Column)>();
        var row = -1;
        var column = 0;
        var inHeader = false;
        (int RowSpan, int ColumnSpan, PixelBox Box)? open = null;

        void Place(int rowSpan, int columnSpan, PixelBox box)
        {
            row = Math.Max(row, 0);
            while (occupied.Contains((row, column)))
            {
                column++;
            }

            cells.Add(new GridCell(row, column, rowSpan, columnSpan, box, inHeader));
            for (var r = 0; r < rowSpan; r++)
            {
                for (var c = 0; c < columnSpan; c++)
                {
                    occupied.Add((row + r, column + c));
                }
            }

            column += columnSpan;
        }

        foreach (var (token, box) in tokens)
        {
            switch (token)
            {
                case "<thead>":
                    inHeader = true;
                    break;
                case "</thead>":
                    inHeader = false;
                    break;
                case "<tr>":
                    row++;
                    column = 0;
                    break;
                case "<td></td>" or "<td>":
                    Place(1, 1, box);
                    break;
                case "<td":
                    open = (1, 1, box);
                    break;
                case ">":
                    if (open is { } pending)
                    {
                        Place(pending.RowSpan, pending.ColumnSpan, pending.Box);
                        open = null;
                    }

                    break;
                default:
                    if (open is { } current && token.Contains("span=", StringComparison.Ordinal) && SpanOf(token) is { } count)
                    {
                        open = token.Contains("rowspan", StringComparison.Ordinal) ? current with { RowSpan = count } : current with { ColumnSpan = count };
                    }

                    break;
            }
        }

        return cells.Count == 0
            ? null
            : new TableGrid(cells.Max(cell => cell.Row + cell.RowSpan), cells.Max(cell => cell.Column + cell.ColumnSpan), cells, CellBoxesAreGridAreas: false);
    }

    /// <summary>The tokens of a sequence model from the dictionary its file carries: start, the dictionary with empty cells merged, end.</summary>
    public static IReadOnlyList<string> SequenceTokens(string dictionary)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        var entries = dictionary.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();

        // The original decoder merges an empty cell into one token: "<td></td>" joins and "<td>" leaves.
        if (!entries.Contains("<td></td>"))
        {
            entries.Add("<td></td>");
            entries.Remove("<td>");
        }

        return ["sos", .. entries, "eos"];
    }

    private static int? SpanOf(string token)
    {
        var first = token.IndexOf('"', StringComparison.Ordinal);
        var last = token.LastIndexOf('"', StringComparison.Ordinal);
        return first >= 0 && last > first && int.TryParse(token.AsSpan(first + 1, last - first - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0 ? count : null;
    }

    private static bool Free(int[][] owner, int r0, int r1, int c0, int c1)
    {
        for (var r = r0; r <= r1; r++)
        {
            for (var c = c0; c <= c1; c++)
            {
                if (owner[r][c] != 0)
                {
                    return false;
                }
            }
        }

        return true;
    }

    // Keeps the best of overlapping bands, orders them, and moves the edge between two neighbours to the middle of the gap
    // or overlap between them, so that the bands tile the table.
    private static List<PixelBox> Separate(List<TableObject> candidates, bool vertical)
    {
        double Low(PixelBox box) => vertical ? box.Y0 : box.X0;
        double High(PixelBox box) => vertical ? box.Y1 : box.X1;
        var kept = new List<PixelBox>();
        foreach (var candidate in candidates.OrderByDescending(item => item.Score))
        {
            var size = High(candidate.Box) - Low(candidate.Box);
            if (kept.All(other => Overlap(Low(candidate.Box), High(candidate.Box), Low(other), High(other)) < 0.5 * Math.Min(size, High(other) - Low(other))))
            {
                kept.Add(candidate.Box);
            }
        }

        kept = [.. kept.OrderBy(box => Low(box) + High(box))];
        for (var i = 0; i + 1 < kept.Count; i++)
        {
            var middle = (High(kept[i]) + Low(kept[i + 1])) / 2;
            kept[i] = vertical ? kept[i] with { Y1 = middle } : kept[i] with { X1 = middle };
            kept[i + 1] = vertical ? kept[i + 1] with { Y0 = middle } : kept[i + 1] with { X0 = middle };
        }

        return kept;
    }

    private static double Overlap(double low0, double high0, double low1, double high1) => Math.Max(0, Math.Min(high0, high1) - Math.Max(low0, low1));
}
