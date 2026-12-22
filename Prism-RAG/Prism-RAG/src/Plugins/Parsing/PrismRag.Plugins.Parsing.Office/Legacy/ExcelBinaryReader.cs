using System.Globalization;
using System.Text;
using ExcelDataReader;
using ExcelDataReader.Exceptions;
using PrismRag.Plugins.Parsing.Text;

namespace PrismRag.Plugins.Parsing.Office.Legacy;

/// <summary>A legacy Office file the readers cannot read: not of Office 97 or later, damaged, or protected by a password.</summary>
public sealed class LegacyFormatException : Exception
{
    /// <summary>Creates the exception.</summary>
    public LegacyFormatException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public LegacyFormatException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public LegacyFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception with a message, saying whether the file is protected by a password.</summary>
    public LegacyFormatException(string message, bool isEncrypted)
        : base(message)
    {
        IsEncrypted = isEncrypted;
    }

    /// <summary>True when the file is protected by a password, which no converter can help with.</summary>
    public bool IsEncrypted { get; }
}

/// <summary>
/// Excel 97–2003 workbooks (.xls) through ExcelDataReader: each sheet, in workbook order, is a heading and then a table or
/// records, as the XLSX parser makes them. A formula gives its cached value, a date its ISO form, a number its invariant
/// form; a merged range repeats its value in every cell it covers.
/// </summary>
internal static class ExcelBinaryReader
{
    static ExcelBinaryReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Reads a workbook into the builder.</summary>
    /// <exception cref="LegacyFormatException">The file is not an Excel 97 or later workbook that can be read.</exception>
    public static void Read(Stream content, bool records, DocumentBuilder builder, CancellationToken cancellationToken)
    {
        IExcelDataReader reader;
        try
        {
            reader = ExcelReaderFactory.CreateBinaryReader(content);
        }
        catch (InvalidPasswordException exception)
        {
            throw new LegacyFormatException($"The workbook is protected by a password, so its cells cannot be read. Remove the password and upload it again. ({exception.Message})", isEncrypted: true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new LegacyFormatException($"The file is not an Excel 97–2003 workbook that can be read: {exception.Message}", exception);
        }

        using (reader)
        {
            try
            {
                var index = 0;
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    builder.Heading(1, reader.Name is { Length: > 0 } name ? name : string.Create(CultureInfo.InvariantCulture, $"Sheet {index + 1}"));
                    XlsxParser.Emit(Rows(reader, cancellationToken), records, builder);
                    index++;
                }
                while (reader.NextResult());
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new LegacyFormatException($"The workbook is damaged: {exception.Message}", exception);
            }
        }
    }

    /// <summary>The text of a cell's value.</summary>
    internal static string Value(object? value) => value switch
    {
        null => string.Empty,
        string text => text.Trim(),
        bool flag => flag ? "TRUE" : "FALSE",
        DateTime date => date.TimeOfDay == TimeSpan.Zero ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : date.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
        double number => number.ToString(CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static List<List<string>> Rows(IExcelDataReader reader, CancellationToken cancellationToken)
    {
        var all = new List<List<string>>();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cells = new List<string>();
            for (var column = 0; column < reader.FieldCount; column++)
            {
                cells.Add(reader.GetCellError(column) is null ? Value(reader.GetValue(column)) : "#ERROR");
            }

            all.Add(cells);
        }

        foreach (var range in reader.MergeCells ?? [])
        {
            if (range.FromRow >= all.Count || range.FromColumn >= all[range.FromRow].Count)
            {
                continue;
            }

            var value = all[range.FromRow][range.FromColumn];
            for (var row = range.FromRow; row <= range.ToRow && row < all.Count; row++)
            {
                for (var column = range.FromColumn; column <= range.ToColumn; column++)
                {
                    while (all[row].Count <= column)
                    {
                        all[row].Add(string.Empty);
                    }

                    all[row][column] = value;
                }
            }
        }

        foreach (var row in all)
        {
            while (row.Count > 0 && row[^1].Length == 0)
            {
                row.RemoveAt(row.Count - 1);
            }
        }

        while (all.Count > 0 && all[^1].Count == 0)
        {
            all.RemoveAt(all.Count - 1);
        }

        return all;
    }
}
