using System.Globalization;
using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Plugins.Parsing.Text;

namespace PrismRag.Plugins.Parsing.Office;

/// <summary>
/// Excel workbooks (XLSX) through OpenXML (design document 05, section 7). Each sheet, in workbook order, is a heading
/// and then a table, or, with the setting <c>mode</c> set to <c>records</c>, one record per row named by the header
/// row. Cells are read with a streaming reader, never as a whole DOM; a formula gives its cached value; a merged range
/// repeats its value in every cell it covers, so a merged header names each of its columns.
/// </summary>
public sealed class XlsxParser : IDocumentParser
{
    /// <summary>The largest file the parser reads.</summary>
    public const long MaximumBytes = 512L * 1024 * 1024;

    /// <inheritdoc />
    public ParserDescriptor Descriptor { get; } = new()
    {
        Id = "office.xlsx",
        DisplayName = "Excel (XLSX)",
        Version = "1.0",
        Formats = ["xlsx", "xlsm"],
        OptionsSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"mode":{"type":"string","enum":["table","records"],"default":"table"}},"additionalProperties":false}"""),
    };

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options)
    {
        ArgumentNullException.ThrowIfNull(file);
        return Descriptor.Formats.Contains(file.Extension, StringComparer.OrdinalIgnoreCase) && file.Length <= MaximumBytes;
    }

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        cancellationToken.ThrowIfCancellationRequested();
        Stream content = request.Content;
        MemoryStream? copy = null;
        if (!content.CanSeek)
        {
            copy = new MemoryStream();
            await content.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
            copy.Position = 0;
            content = copy;
        }

        try
        {
            SpreadsheetDocument workbook;
            try
            {
                workbook = SpreadsheetDocument.Open(content, isEditable: false);
            }
            catch (Exception exception) when (exception is OpenXmlPackageException or FileFormatException or InvalidDataException or IOException)
            {
                throw new PermanentPortException($"The file is not an Excel workbook that can be read: {exception.Message}", exception);
            }

            using (workbook)
            {
                var records = request.Options.Settings is { ValueKind: JsonValueKind.Object } settings
                    && settings.TryGetProperty("mode", out var mode) && mode.GetString() == "records";
                var part = workbook.WorkbookPart ?? throw new PermanentPortException("The workbook has no workbook part.");
                var shared = SharedStrings(part);
                var sheets = part.Workbook?.Sheets?.Elements<Sheet>().ToList() ?? [];
                var builder = new DocumentBuilder();
                for (var index = 0; index < sheets.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (sheets[index].Id?.Value is not { } id || part.GetPartById(id) is not WorksheetPart worksheet)
                    {
                        continue;
                    }

                    builder.Heading(1, sheets[index].Name?.Value ?? string.Create(CultureInfo.InvariantCulture, $"Sheet {index + 1}"));
                    var rows = Rows(worksheet, shared, cancellationToken);
                    Emit(rows, records, builder);
                    progress.Report(new StageProgress("parse", (index + 1.0) / sheets.Count));
                }

                progress.Report(new StageProgress("parse", 1, "Parsed"));
                var properties = workbook.PackageProperties;
                return new ParsedDocument
                {
                    Info = new DocumentInfo
                    {
                        SourceFormat = request.File.Extension,
                        ParserId = Descriptor.Id,
                        ParserVersion = Descriptor.Version,
                        Title = string.IsNullOrWhiteSpace(properties.Title) ? null : properties.Title,
                        Author = string.IsNullOrWhiteSpace(properties.Creator) ? null : properties.Creator,
                    },
                    Blocks = builder.Blocks,
                };
            }
        }
        finally
        {
            if (copy is not null)
            {
                await copy.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>The column of a cell reference such as <c>C7</c>, counted from zero.</summary>
    public static int Column(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var column = 0;
        foreach (var character in reference.TakeWhile(char.IsAsciiLetter))
        {
            column = (column * 26) + (char.ToUpperInvariant(character) - 'A' + 1);
        }

        return column - 1;
    }

    internal static void Emit(List<List<string>> rows, bool records, DocumentBuilder builder)
    {
        if (rows.Count == 0)
        {
            return;
        }

        var width = rows.Max(row => row.Count);
        var square = rows.Select(row => (IReadOnlyList<string>)[.. row, .. Enumerable.Repeat(string.Empty, width - row.Count)]).ToList();
        var header = CsvParser.HasHeader(square);
        if (!records)
        {
            builder.Table(square, header);
            return;
        }

        var names = header
            ? square[0].Select((name, column) => name.Length > 0 ? name : string.Create(CultureInfo.InvariantCulture, $"column{column + 1}")).ToList()
            : [.. Enumerable.Range(1, width).Select(column => string.Create(CultureInfo.InvariantCulture, $"column{column}"))];
        foreach (var (row, index) in square.Skip(header ? 1 : 0).Select((row, index) => (row, index)))
        {
            var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
            for (var column = 0; column < width; column++)
            {
                fields.TryAdd(names[column], row[column].Length > 0 ? row[column] : null);
            }

            builder.Add(order => new RecordBlock(fields, index) { Order = order });
        }
    }

    /// <summary>The rows of a sheet as text, read by a streaming reader, with merged ranges filled.</summary>
    private static List<List<string>> Rows(WorksheetPart worksheet, IReadOnlyList<string> shared, CancellationToken cancellationToken)
    {
        var rows = new SortedDictionary<int, List<string>>();
        var merges = new List<(int Top, int Left, int Bottom, int Right)>();
        using (var reader = OpenXmlReader.Create(worksheet))
        {
            var rowIndex = -1;
            while (reader.Read())
            {
                if (reader.ElementType == typeof(Row) && reader.IsStartElement)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var number = reader.Attributes.FirstOrDefault(attribute => attribute.LocalName == "r").Value;
                    rowIndex = uint.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var declared) ? (int)declared - 1 : rowIndex + 1;
                    rows[rowIndex] = [];
                }
                else if (reader.ElementType == typeof(Cell) && reader.IsStartElement)
                {
                    var cell = (Cell)reader.LoadCurrentElement()!;
                    var row = rows[rowIndex];
                    var column = cell.CellReference?.Value is { } reference ? Column(reference) : row.Count;
                    while (row.Count <= column)
                    {
                        row.Add(string.Empty);
                    }

                    row[column] = Value(cell, shared);
                }
                else if (reader.ElementType == typeof(MergeCell) && reader.IsStartElement)
                {
                    var merge = (MergeCell)reader.LoadCurrentElement()!;
                    if (merge.Reference?.Value?.Split(':') is [var from, var to])
                    {
                        merges.Add((RowOf(from), Column(from), RowOf(to), Column(to)));
                    }
                }
            }
        }

        // Rows the file leaves out are empty rows between the ones it has.
        var all = new List<List<string>>();
        foreach (var (index, row) in rows)
        {
            while (all.Count < index)
            {
                all.Add([]);
            }

            all.Add(row);
        }

        foreach (var (top, left, bottom, right) in merges)
        {
            if (top >= all.Count || left >= all[top].Count)
            {
                continue;
            }

            var value = all[top][left];
            for (var row = top; row <= bottom && row < all.Count; row++)
            {
                for (var column = left; column <= right; column++)
                {
                    while (all[row].Count <= column)
                    {
                        all[row].Add(string.Empty);
                    }

                    all[row][column] = value;
                }
            }
        }

        // Trailing empty rows say nothing.
        while (all.Count > 0 && all[^1].All(string.IsNullOrEmpty))
        {
            all.RemoveAt(all.Count - 1);
        }

        return all;
    }

    private static int RowOf(string reference) =>
        int.TryParse(reference.AsSpan(reference.TakeWhile(char.IsAsciiLetter).Count()), NumberStyles.None, CultureInfo.InvariantCulture, out var row) ? row - 1 : 0;

    private static string Value(Cell cell, IReadOnlyList<string> shared)
    {
        var raw = cell.CellValue?.Text;
        if (cell.DataType?.Value == CellValues.SharedString)
        {
            return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < shared.Count ? shared[index] : string.Empty;
        }

        if (cell.DataType?.Value == CellValues.InlineString)
        {
            return cell.InlineString?.InnerText ?? string.Empty;
        }

        if (cell.DataType?.Value == CellValues.Boolean)
        {
            return raw == "1" ? "TRUE" : "FALSE";
        }

        return raw ?? string.Empty;
    }

    private static List<string> SharedStrings(WorkbookPart part)
    {
        var strings = new List<string>();
        if (part.SharedStringTablePart is not { } table)
        {
            return strings;
        }

        using var reader = OpenXmlReader.Create(table);
        while (reader.Read())
        {
            if (reader.ElementType == typeof(SharedStringItem) && reader.IsStartElement)
            {
                strings.Add(reader.LoadCurrentElement()!.InnerText);
            }
        }

        return strings;
    }
}
