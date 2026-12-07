using System.Globalization;
using System.Text;

namespace PrismRag.Migration.Export;

/// <summary>
/// One table of an export: the tab-separated text the source database's command-line client writes in batch mode
/// (MAPPING.md, section 3). The first line names the columns; each further line is a row. Within a value a backslash
/// escapes a tab (<c>\t</c>), a line break (<c>\n</c>), a carriage return (<c>\r</c>), a NUL (<c>\0</c>) and itself
/// (<c>\\</c>); the unescaped word <c>NULL</c>, or <c>\N</c>, is a value that is not there.
/// </summary>
internal sealed class TabularFile
{
    private readonly Dictionary<string, int> _columns;

    private TabularFile(string name, IReadOnlyList<string> columns, IReadOnlyList<string?[]> rows)
    {
        Name = name;
        Columns = columns;
        Rows = rows;
        _columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < columns.Count; index++)
        {
            _columns.TryAdd(columns[index], index);
        }
    }

    /// <summary>The table's name, as the file names it.</summary>
    public string Name { get; }

    /// <summary>The columns, in the order of the file.</summary>
    public IReadOnlyList<string> Columns { get; }

    /// <summary>The rows; a value that is not there is null.</summary>
    public IReadOnlyList<string?[]> Rows { get; }

    /// <summary>Whether the table has a column.</summary>
    public bool Has(string column) => _columns.ContainsKey(column);

    /// <summary>The value of a column in a row; null when the column is missing or the value is not there.</summary>
    public string? Value(string?[] row, string column) =>
        _columns.TryGetValue(column, out var index) && index < row.Length ? row[index] : null;

    /// <summary>Reads a table from its text.</summary>
    /// <param name="name">The table's name, for messages.</param>
    /// <param name="text">The file's text.</param>
    /// <returns>The table.</returns>
    /// <exception cref="ExportFormatException">The text is not a table: no header, or a row with more values than columns.</exception>
    public static TabularFile Parse(string name, string text)
    {
        var lines = text.Split('\n');
        var count = lines.Length;
        while (count > 0 && lines[count - 1].TrimEnd('\r').Length == 0)
        {
            count--;
        }

        if (count == 0)
        {
            throw new ExportFormatException($"The table {name} is empty: its first line must name the columns.");
        }

        var columns = Split(lines[0].TrimEnd('\r')).Select(column => column ?? string.Empty).ToList();
        if (columns.Any(column => column.Length == 0))
        {
            throw new ExportFormatException($"The first line of the table {name} names a column without a name.");
        }

        var rows = new List<string?[]>(count - 1);
        for (var index = 1; index < count; index++)
        {
            var values = Split(lines[index].TrimEnd('\r'));
            if (values.Length > columns.Count)
            {
                throw new ExportFormatException(string.Create(CultureInfo.InvariantCulture, $"Line {index + 1} of the table {name} has {values.Length} values for {columns.Count} columns."));
            }

            rows.Add(values);
        }

        return new TabularFile(name, columns, rows);
    }

    // A tab or a line break inside a value is escaped, so the raw line splits at its tabs.
    private static string?[] Split(string line) => [.. line.Split(Tab).Select(Unescape)];

    private const char Tab = '\t';

    private const char Backslash = '\\';

    private static string? Unescape(string raw)
    {
        if (raw is "NULL" or @"\N")
        {
            return null;
        }

        if (!raw.Contains(Backslash, StringComparison.Ordinal))
        {
            return raw;
        }

        var value = new StringBuilder(raw.Length);
        for (var index = 0; index < raw.Length; index++)
        {
            var character = raw[index];
            if (character != Backslash || index + 1 == raw.Length)
            {
                value.Append(character);
                continue;
            }

            var next = raw[++index];
            value.Append(next switch
            {
                't' => Tab,
                'n' => '\n',
                'r' => '\r',
                '0' => '\0',
                _ => next,
            });
        }

        return value.ToString();
    }
}

/// <summary>An export that cannot be read: a missing file, an unknown mapping version, a malformed table.</summary>
internal sealed class ExportFormatException : Exception
{
    public ExportFormatException()
    {
    }

    public ExportFormatException(string message)
        : base(message)
    {
    }

    public ExportFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
