using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LayoutSpike.Golden;

/// <summary>What is known about a generated page because the generator put it there.</summary>
public sealed record PageTruth
{
    public required string Id { get; init; }

    public required string File { get; init; }

    /// <summary>single-column, two-column, table-bordered, table-borderless or figure.</summary>
    public required string Category { get; init; }

    /// <summary>en, de or zh.</summary>
    public required string Language { get; init; }

    public required bool Scanned { get; init; }

    public required double Width { get; init; }

    public required double Height { get; init; }

    /// <summary>Regions in reading order. Headers and footers come last and are not part of the order.</summary>
    public required List<RegionTruth> Regions { get; init; }
}

public sealed record RegionTruth
{
    /// <summary>title, text, list, table, figure, caption, header or footer.</summary>
    public required string Class { get; init; }

    public required Box Box { get; init; }

    /// <summary>The position in the reading order, or -1 for a header or footer.</summary>
    public required int Order { get; init; }

    public List<LineTruth> Lines { get; init; } = [];

    public TableTruth? Table { get; init; }
}

public sealed record LineTruth(Box Box, string Text);

public sealed record TableTruth
{
    public required int Rows { get; init; }

    public required int Columns { get; init; }

    public required int HeaderRows { get; init; }

    public required bool Bordered { get; init; }

    public required List<CellTruth> Cells { get; init; }
}

public sealed record CellTruth(int Row, int Column, int RowSpan, int ColumnSpan, Box Box, string Text);

public static class TruthJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static List<PageTruth> Load(string setDirectory) =>
        JsonSerializer.Deserialize<List<PageTruth>>(File.ReadAllText(Path.Combine(setDirectory, "truth.json")), Options)
        ?? throw new InvalidDataException("truth.json is empty.");

    public static void Save(string setDirectory, List<PageTruth> pages) =>
        File.WriteAllText(Path.Combine(setDirectory, "truth.json"), JsonSerializer.Serialize(pages, Options));
}
