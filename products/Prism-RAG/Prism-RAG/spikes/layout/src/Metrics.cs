using System.Text;
using LayoutSpike.Golden;

namespace LayoutSpike;

/// <summary>A count of right, wrong and missed items, and what follows from it.</summary>
public sealed record Tally(int Right = 0, int Wrong = 0, int Missed = 0)
{
    public double Precision => Right + Wrong == 0 ? 1 : Right / (double)(Right + Wrong);

    public double Recall => Right + Missed == 0 ? 1 : Right / (double)(Right + Missed);

    public double F1 => (2 * Right) + Wrong + Missed == 0 ? 1 : 2.0 * Right / ((2 * Right) + Wrong + Missed);

    public static Tally operator +(Tally a, Tally b) => new(a.Right + b.Right, a.Wrong + b.Wrong, a.Missed + b.Missed);
}

/// <summary>The scores of one page against its truth.</summary>
public sealed class PageScore
{
    public required string Id { get; init; }

    public required string Category { get; init; }

    public required string Language { get; init; }

    public required bool Scanned { get; init; }

    public required bool ClassifiedScanned { get; init; }

    /// <summary>Per class: a region is right when a truth region of the same class overlaps it with IoU of at least 0.5.</summary>
    public Dictionary<string, Tally> Regions { get; init; } = new(StringComparer.Ordinal);

    /// <summary>The same without regard to the class.</summary>
    public Tally RegionsAnyClass { get; set; } = new();

    /// <summary>Pairs of regions that follow each other in the truth.</summary>
    public int SuccessorPairs { get; set; }

    /// <summary>Of those, the pairs that also follow each other in the output.</summary>
    public int SuccessorPairsKept { get; set; }

    public long OrderedPairs { get; set; }

    public long OrderedPairsKept { get; set; }

    public long TruthCharacters { get; set; }

    public long CharacterErrors { get; set; }

    /// <summary>Cells by position and span.</summary>
    public Tally CellStructure { get; set; } = new();

    /// <summary>Cells by position, span and text.</summary>
    public Tally CellContent { get; set; } = new();

    public int TruthTables { get; set; }

    public int TablesFound { get; set; }

    public Dictionary<string, double> Milliseconds { get; init; } = new(StringComparer.Ordinal);

    public double TotalMilliseconds { get; set; }
}

public static class Metrics
{
    public static PageScore Score(PageTruth truth, PageResult result)
    {
        var score = new PageScore { Id = truth.Id, Category = truth.Category, Language = truth.Language, Scanned = truth.Scanned, ClassifiedScanned = result.Scanned };
        ScoreRegions(truth, result, score);
        ScoreTextAndOrder(truth, result, score);
        ScoreTables(truth, result, score);
        return score;
    }

    private static void ScoreRegions(PageTruth truth, PageResult result, PageScore score)
    {
        var classes = truth.Regions.Select(region => region.Class).Concat(result.Regions.Select(region => region.Class)).Distinct(StringComparer.Ordinal);
        foreach (var @class in classes)
        {
            score.Regions[@class] = Match(
                truth.Regions.Where(region => region.Class == @class).Select(region => region.Box).ToList(),
                result.Regions.Where(region => region.Class == @class).Select(region => region.Box).ToList());
        }

        score.RegionsAnyClass = Match(truth.Regions.Select(region => region.Box).ToList(), result.Regions.Select(region => region.Box).ToList());
    }

    /// <summary>One-to-one matching, best overlap first, at IoU of at least 0.5.</summary>
    private static Tally Match(List<Box> truth, List<Box> found)
    {
        var pairs = new List<(double IoU, int Truth, int Found)>();
        for (var t = 0; t < truth.Count; t++)
        {
            for (var f = 0; f < found.Count; f++)
            {
                var iou = truth[t].IoU(found[f]);
                if (iou >= 0.5)
                {
                    pairs.Add((iou, t, f));
                }
            }
        }

        var usedTruth = new HashSet<int>();
        var usedFound = new HashSet<int>();
        foreach (var (_, t, f) in pairs.OrderByDescending(pair => pair.IoU))
        {
            if (!usedTruth.Contains(t) && !usedFound.Contains(f))
            {
                usedTruth.Add(t);
                usedFound.Add(f);
            }
        }

        return new Tally(usedTruth.Count, found.Count - usedFound.Count, truth.Count - usedTruth.Count);
    }

    /// <summary>Prints the lines whose text differs from the truth, for looking into a low score.</summary>
    public static void PrintDifferences(PageTruth truth, PageResult result)
    {
        var outputLines = result.Regions.SelectMany(region => region.Lines).ToList();
        foreach (var line in truth.Regions.SelectMany(region => region.Lines))
        {
            var actual = Normalise(string.Join(" ", outputLines
                .Where(candidate => candidate.Box.IntersectionArea(line.Box) / Math.Max(1e-9, Math.Min(candidate.Box.Area, line.Box.Area)) >= 0.4)
                .OrderBy(candidate => candidate.Box.X0).Select(candidate => candidate.Text)));
            var expected = Normalise(line.Text);
            if (actual != expected)
            {
                Console.WriteLine($"    - {expected}\n    + {actual}");
            }
        }
    }

    private static void ScoreTextAndOrder(PageTruth truth, PageResult result, PageScore score)
    {
        // Every truth line knows its region; every output line is given to the truth line it overlaps most.
        var truthLines = truth.Regions.SelectMany((region, index) => region.Lines.Select(line => (Line: line, Region: index, Order: region.Order))).ToList();
        var outputLines = result.Regions.SelectMany(region => region.Lines).ToList();
        var mapped = new List<OutLine>[truthLines.Count];
        for (var i = 0; i < mapped.Length; i++)
        {
            mapped[i] = [];
        }

        long strayCharacters = 0;
        var sequence = new List<int>();
        foreach (var line in outputLines)
        {
            var best = -1;
            double bestShare = 0;
            for (var i = 0; i < truthLines.Count; i++)
            {
                var intersection = line.Box.IntersectionArea(truthLines[i].Line.Box);
                if (intersection <= 0)
                {
                    continue;
                }

                // The share of the smaller of the two that lies in the other: a line cut in two still finds its home.
                var share = intersection / Math.Min(line.Box.Area, truthLines[i].Line.Box.Area);
                if (share > bestShare)
                {
                    bestShare = share;
                    best = i;
                }
            }

            if (best < 0 || bestShare < 0.4)
            {
                strayCharacters += Normalise(line.Text).Length;
                continue;
            }

            mapped[best].Add(line);
            if (truthLines[best].Order >= 0 && (sequence.Count == 0 || sequence[^1] != truthLines[best].Order))
            {
                sequence.Add(truthLines[best].Order);
            }
        }

        // Characters.
        long errors = strayCharacters;
        long characters = 0;
        for (var i = 0; i < truthLines.Count; i++)
        {
            var expected = Normalise(truthLines[i].Line.Text);
            var actual = Normalise(string.Join(" ", mapped[i].OrderBy(line => line.Box.X0).Select(line => line.Text)));
            characters += expected.Length;
            errors += EditDistance(expected, actual);
        }

        score.TruthCharacters = characters;
        score.CharacterErrors = errors;

        // Order. Only regions that carry text can be placed by their text.
        var expectedOrder = truth.Regions.Where(region => region.Order >= 0 && region.Lines.Count > 0).Select(region => region.Order).OrderBy(order => order).ToList();
        for (var i = 0; i + 1 < expectedOrder.Count; i++)
        {
            score.SuccessorPairs++;
            for (var j = 0; j + 1 < sequence.Count; j++)
            {
                if (sequence[j] == expectedOrder[i] && sequence[j + 1] == expectedOrder[i + 1])
                {
                    // Right only if the first of the two is not visited again later, split in two.
                    if (sequence.IndexOf(expectedOrder[i]) == j && sequence.LastIndexOf(expectedOrder[i]) == j)
                    {
                        score.SuccessorPairsKept++;
                    }

                    break;
                }
            }
        }

        var first = expectedOrder.ToDictionary(order => order, order => sequence.IndexOf(order));
        for (var i = 0; i < expectedOrder.Count; i++)
        {
            for (var j = i + 1; j < expectedOrder.Count; j++)
            {
                score.OrderedPairs++;
                var a = first[expectedOrder[i]];
                var b = first[expectedOrder[j]];
                if (a >= 0 && b >= 0 && a < b)
                {
                    score.OrderedPairsKept++;
                }
            }
        }
    }

    private static void ScoreTables(PageTruth truth, PageResult result, PageScore score)
    {
        var found = result.Regions.Where(region => region.Class == "table").ToList();
        foreach (var table in truth.Regions.Where(region => region.Table is not null))
        {
            score.TruthTables++;
            var expected = table.Table!.Cells;
            var match = found.Select(region => (region, IoU: region.Box.IoU(table.Box))).Where(item => item.IoU >= 0.5).OrderByDescending(item => item.IoU).FirstOrDefault().region;
            if (match?.Table is null)
            {
                // Not found, or found without a structure: every cell is missed.
                score.CellStructure += new Tally(0, 0, expected.Count);
                score.CellContent += new Tally(0, 0, expected.Count);
                continue;
            }

            score.TablesFound++;
            found.Remove(match);
            var actual = match.Table.Cells;
            var structure = 0;
            var content = 0;
            foreach (var cell in expected)
            {
                var twin = actual.FirstOrDefault(candidate => candidate.Row == cell.Row && candidate.Column == cell.Column && candidate.RowSpan == cell.RowSpan && candidate.ColumnSpan == cell.ColumnSpan);
                if (twin is null)
                {
                    continue;
                }

                structure++;
                if (Squeeze(twin.Text) == Squeeze(cell.Text))
                {
                    content++;
                }
            }

            score.CellStructure += new Tally(structure, actual.Count - structure, expected.Count - structure);
            score.CellContent += new Tally(content, actual.Count - content, expected.Count - content);
        }

        // A table that is in no truth: all its cells are wrong.
        foreach (var extra in found.Where(region => region.Table is not null))
        {
            score.CellStructure += new Tally(0, extra.Table!.Cells.Count, 0);
            score.CellContent += new Tally(0, extra.Table!.Cells.Count, 0);
        }
    }

    /// <summary>Compatibility form, one space between words, none beside characters of scripts written without spaces.</summary>
    public static string Normalise(string text)
    {
        var compact = string.Join(' ', text.Normalize(NormalizationForm.FormKC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var builder = new StringBuilder(compact.Length);
        for (var i = 0; i < compact.Length; i++)
        {
            if (compact[i] == ' ' && ((i > 0 && compact[i - 1] >= 0x2E80) || (i + 1 < compact.Length && compact[i + 1] >= 0x2E80)))
            {
                continue;
            }

            builder.Append(compact[i]);
        }

        return builder.ToString();
    }

    private static string Squeeze(string text) => string.Concat(text.Normalize(NormalizationForm.FormKC).Where(character => !char.IsWhiteSpace(character)));

    public static int EditDistance(string a, string b)
    {
        if (a.Length == 0)
        {
            return b.Length;
        }

        if (b.Length == 0)
        {
            return a.Length;
        }

        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
