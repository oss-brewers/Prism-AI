using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace LayoutSpike.Models;

/// <summary>A cell of a recognised table. The box is in pixels of the table image.</summary>
public sealed record StructureCell(int Row, int Column, int RowSpan, int ColumnSpan, Box Box, bool Header);

public sealed record TableStructure(int Rows, int Columns, List<StructureCell> Cells);

public interface ITableModel : IDisposable
{
    /// <summary>How far around the table region the image is cut, in points.</summary>
    double Padding { get; }

    /// <summary>
    /// True when a cell box is the area of the grid cell; false when it is the area of the text in the cell.
    /// It decides how words are put into cells.
    /// </summary>
    bool CellBoxesAreGridAreas { get; }

    TableStructure? Recognise(SKBitmap table);
}

/// <summary>
/// A detection transformer that finds rows, columns, header and spanning cells as objects. The cells are the
/// crossings of rows and columns.
/// </summary>
public sealed class ObjectTableModel(string path, int threads, double threshold, double padding) : ITableModel
{
    private const int Table = 0, Column = 1, Row = 2, ColumnHeader = 3, ProjectedRowHeader = 4, SpanningCell = 5, NoObject = 6;
    private readonly InferenceSession _session = Sessions.Open(path, threads);

    public double Padding => padding;

    public bool CellBoxesAreGridAreas => true;

    public TableStructure? Recognise(SKBitmap table)
    {
        var scale = Math.Min(800.0 / Math.Min(table.Width, table.Height), 1000.0 / Math.Max(table.Width, table.Height));
        var width = Math.Max(16, (int)Math.Round(table.Width * scale));
        var height = Math.Max(16, (int)Math.Round(table.Height * scale));
        using var resized = Imaging.Resize(table, width, height);
        var input = new DenseTensor<float>([1, 3, height, width]);
        Imaging.Fill(input, 0, resized, Imaging.ImageNetMean, Imaging.ImageNetStd, bgr: false);
        using var results = _session.Run([NamedOnnxValue.CreateFromTensor("pixel_values", input)]);
        var logits = Sessions.Floats(results.First(result => result.Name == "logits"));
        var boxes = Sessions.Floats(results.First(result => result.Name == "pred_boxes"));
        var queries = logits.Length / 7;

        var found = new List<(int Class, double Score, Box Box)>();
        for (var query = 0; query < queries; query++)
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

            var cx = boxes[query * 4] * table.Width;
            var cy = boxes[(query * 4) + 1] * table.Height;
            var w = boxes[(query * 4) + 2] * table.Width;
            var h = boxes[(query * 4) + 3] * table.Height;
            found.Add((best, score, new Box(cx - (w / 2), cy - (h / 2), cx + (w / 2), cy + (h / 2))));
        }

        var rows = Separate(found.Where(item => item.Class == Row).ToList(), vertical: true);
        var columns = Separate(found.Where(item => item.Class == Column).ToList(), vertical: false);
        if (rows.Count == 0 || columns.Count == 0)
        {
            return null;
        }

        var headers = found.Where(item => item.Class == ColumnHeader).Select(item => item.Box).ToList();
        var headerRows = rows.Select(row => headers.Any(header => Overlap(row.Y0, row.Y1, header.Y0, header.Y1) >= 0.5 * row.Height)).ToArray();
        // Header rows are the first rows; a "header" found further down is a mistake of the model.
        for (var r = 1; r < headerRows.Length; r++)
        {
            headerRows[r] &= headerRows[r - 1];
        }

        Box Cell(int r, int c) => new(columns[c].X0, rows[r].Y0, columns[c].X1, rows[r].Y1);
        var owner = new int[rows.Count, columns.Count];
        var cells = new List<StructureCell>();
        var spans = found.Where(item => item.Class == SpanningCell).OrderByDescending(item => item.Score).Select(item => item.Box)
            .Concat(found.Where(item => item.Class == ProjectedRowHeader).OrderByDescending(item => item.Score).Select(item => new Box(columns[0].X0, item.Box.Y0, columns[^1].X1, item.Box.Y1)));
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
            var free = true;
            for (var r = r0; r <= r1 && free; r++)
            {
                for (var c = c0; c <= c1 && free; c++)
                {
                    free = owner[r, c] == 0;
                }
            }

            if (!free)
            {
                continue;
            }

            cells.Add(new StructureCell(r0, c0, r1 - r0 + 1, c1 - c0 + 1, Cell(r0, c0).Union(Cell(r1, c1)), headerRows[r0]));
            for (var r = r0; r <= r1; r++)
            {
                for (var c = c0; c <= c1; c++)
                {
                    owner[r, c] = cells.Count;
                }
            }
        }

        for (var r = 0; r < rows.Count; r++)
        {
            for (var c = 0; c < columns.Count; c++)
            {
                if (owner[r, c] == 0)
                {
                    cells.Add(new StructureCell(r, c, 1, 1, Cell(r, c), headerRows[r]));
                }
            }
        }

        return new TableStructure(rows.Count, columns.Count, cells);
    }

    /// <summary>
    /// Keeps the best of overlapping bands, orders them, and moves the edge between two neighbours to the
    /// middle of the gap or overlap between them, so that the bands tile the table.
    /// </summary>
    private static List<Box> Separate(List<(int Class, double Score, Box Box)> candidates, bool vertical)
    {
        double Low(Box box) => vertical ? box.Y0 : box.X0;
        double High(Box box) => vertical ? box.Y1 : box.X1;
        var kept = new List<Box>();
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

    public void Dispose() => _session.Dispose();
}

/// <summary>
/// A sequence model that writes the table as HTML tokens and gives a box for the text of every cell.
/// </summary>
public sealed class SequenceTableModel : ITableModel
{
    private const int Size = 488;
    private readonly InferenceSession _session;
    private readonly string[] _tokens;

    public SequenceTableModel(string path, int threads, double padding)
    {
        _session = Sessions.Open(path, threads);
        Padding = padding;
        var dictionary = _session.ModelMetadata.CustomMetadataMap["character"].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.None).ToList();
        dictionary.RemoveAll(token => token.Length == 0);
        // The decoder of the original merges an empty cell into one token: "<td></td>" joins, "<td>" leaves.
        if (!dictionary.Contains("<td></td>"))
        {
            dictionary.Add("<td></td>");
            dictionary.Remove("<td>");
        }

        _tokens = ["sos", .. dictionary, "eos"];
        var classes = _session.OutputMetadata.Values.First(meta => meta.Dimensions[^1] != 4).Dimensions[^1];
        if (_tokens.Length != classes)
        {
            throw new InvalidDataException($"The table model has {classes} token classes, but its dictionary gives {_tokens.Length}.");
        }
    }

    public double Padding { get; }

    public bool CellBoxesAreGridAreas => false;

    public TableStructure? Recognise(SKBitmap table)
    {
        var ratio = Size / (double)Math.Max(table.Width, table.Height);
        var width = Math.Max(1, (int)Math.Round(table.Width * ratio));
        var height = Math.Max(1, (int)Math.Round(table.Height * ratio));
        using var resized = Imaging.Resize(table, width, height);
        var input = new DenseTensor<float>([1, 3, Size, Size]);
        Imaging.Fill(input, 0, resized, Imaging.ImageNetMean, Imaging.ImageNetStd, bgr: true);
        using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_session.InputMetadata.Keys.First(), input)]);
        var locations = Sessions.Floats(results.First(result => result.AsTensor<float>().Dimensions[^1] == 4));
        var probabilities = Sessions.Floats(results.First(result => result.AsTensor<float>().Dimensions[^1] == _tokens.Length));
        var steps = probabilities.Length / _tokens.Length;
        var end = _tokens.Length - 1;

        var cells = new List<StructureCell>();
        var occupied = new HashSet<(int Row, int Column)>();
        var row = -1;
        var column = 0;
        var inHeader = false;
        var headerRows = new HashSet<int>();
        (int RowSpan, int ColumnSpan, Box Box)? open = null;

        void Place(int rowSpan, int columnSpan, Box box)
        {
            if (row < 0)
            {
                row = 0;
            }

            while (occupied.Contains((row, column)))
            {
                column++;
            }

            cells.Add(new StructureCell(row, column, rowSpan, columnSpan, box, inHeader));
            for (var r = 0; r < rowSpan; r++)
            {
                for (var c = 0; c < columnSpan; c++)
                {
                    occupied.Add((row + r, column + c));
                }
            }

            column += columnSpan;
        }

        for (var step = 0; step < steps; step++)
        {
            var distribution = probabilities.Slice(step * _tokens.Length, _tokens.Length);
            var best = 0;
            for (var c = 1; c < distribution.Length; c++)
            {
                if (distribution[c] > distribution[best])
                {
                    best = c;
                }
            }

            if (step > 0 && best == end)
            {
                break;
            }

            if (best == 0 || best == end)
            {
                continue;
            }

            var token = _tokens[best];
            // The boxes are given as shares of the width and of the height of the table image, not of the padded square.
            var box = new Box(
                locations[step * 4] * table.Width,
                locations[(step * 4) + 1] * table.Height,
                locations[(step * 4) + 2] * table.Width,
                locations[(step * 4) + 3] * table.Height);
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
                    if (inHeader)
                    {
                        headerRows.Add(row);
                    }

                    break;
                case "<td></td>":
                case "<td>":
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
                    if (open is { } current && token.Contains("span=", StringComparison.Ordinal))
                    {
                        var count = int.Parse(token[(token.IndexOf('"', StringComparison.Ordinal) + 1)..token.LastIndexOf('"')], System.Globalization.CultureInfo.InvariantCulture);
                        open = token.Contains("rowspan", StringComparison.Ordinal) ? current with { RowSpan = count } : current with { ColumnSpan = count };
                    }

                    break;
            }
        }

        if (cells.Count == 0)
        {
            return null;
        }

        return new TableStructure(cells.Max(cell => cell.Row + cell.RowSpan), cells.Max(cell => cell.Column + cell.ColumnSpan), cells);
    }

    public void Dispose() => _session.Dispose();
}
