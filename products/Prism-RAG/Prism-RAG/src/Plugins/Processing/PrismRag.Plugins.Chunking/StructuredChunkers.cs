using System.Globalization;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Plugins.Chunking;

/// <summary>
/// The chunker of the Q&amp;A template (design document 05, section 8.3; FR-CHUNK-010): one chunk of each question and its
/// answer, its text <c>Question: … Answer: …</c> and the question also in the field <c>questions</c>. Records, or the rows
/// of the tables of a document without headings below their header row (two-column sheets and delimited files), give the
/// question in their first column and the answer in their second; a document with
/// headings (Markdown, Word) gives a heading as the question and what follows it as the answer; otherwise each line with
/// the delimiter (<c>qaDelimiter</c>, a tab by default) is a pair, and a line without it goes on the answer before it. A
/// pair without an answer is left out, and the chunk after it (or before, at the end) carries the warning
/// <see cref="EmptyAnswer"/>.
/// </summary>
public sealed class QaChunker : IChunker
{
    /// <summary>The code of the warning for a question left out for want of an answer.</summary>
    public const string EmptyAnswer = "chunk.qa-empty-answer";

    /// <summary>The schema of the settings.</summary>
    public static JsonSchemaDocument Schema { get; } = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "qaDelimiter":{"type":"string","minLength":1,"default":"\t","description":"Between the question and the answer on a line of delimited text"}
        }}
        """);

    /// <inheritdoc />
    public ChunkerDescriptor Descriptor { get; } = new() { Id = "qa", DisplayName = "Questions and answers", OptionsSchema = Schema };

    /// <inheritdoc />
    public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        return Chunks(document, options).ToAsyncEnumerable();
    }

    /// <summary>The pairs of a document, with the blocks each comes from and the headings above it; an empty answer kept as empty.</summary>
    public static IReadOnlyList<QaPair> Pairs(ParsedDocument document, string delimiter)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrEmpty(delimiter);
        var blocks = document.Blocks.OrderBy(block => block.Order).ToList();
        // Rows: records, or the rows of tables below their headers, as the parsers of sheets and delimited files give them.
        var headed = blocks.Any(block => block is HeadingBlock);
        if (blocks.Any(block => block is RecordBlock) || (!headed && blocks.Any(block => block is TableBlock)))
        {
            return [.. TableRowChunker.Rows(document)
                .Where(row => row.Values.Count >= 2)
                .Select(row => new QaPair(Clean(row.Values[0].Value), Clean(row.Values[1].Value), [row.Source], []))];
        }

        return headed ? HeadingPairs(blocks) : LinePairs(blocks, delimiter);
    }

    private static List<QaPair> HeadingPairs(List<Block> blocks)
    {
        var pairs = new List<QaPair>();
        var open = new List<HeadingBlock>();
        HeadingBlock? question = null;
        var answer = new List<Block>();
        IReadOnlyList<string> path = [];
        void Close()
        {
            if (question is not null)
            {
                var text = string.Join('\n', answer.Select(block => SegmentLinearizer.SegmentOf(block, [])?.Text.Trim()).Where(part => !string.IsNullOrEmpty(part)));
                pairs.Add(new QaPair(question.Text.Trim(), text, [question, .. answer], path));
            }

            answer.Clear();
        }

        foreach (var block in blocks)
        {
            if (block is HeadingBlock heading)
            {
                Close();
                open.RemoveAll(above => above.Level >= heading.Level);
                path = [.. open.Select(above => above.Text.Trim())];
                open.Add(heading);
                question = heading;
            }
            else if (question is not null)
            {
                answer.Add(block);
            }
        }

        Close();
        return pairs;
    }

    private static List<QaPair> LinePairs(List<Block> blocks, string delimiter)
    {
        var pairs = new List<QaPair>();
        foreach (var block in blocks)
        {
            var text = SegmentLinearizer.SegmentOf(block, [])?.Text ?? string.Empty;
            foreach (var line in text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0))
            {
                var at = line.IndexOf(delimiter, StringComparison.Ordinal);
                if (at > 0)
                {
                    pairs.Add(new QaPair(line[..at].Trim(), line[(at + delimiter.Length)..].Trim(), [block], []));
                }
                else if (pairs.Count > 0)
                {
                    var last = pairs[^1];
                    pairs[^1] = last with { Answer = (last.Answer + "\n" + line).Trim(), From = last.From.Contains(block) ? last.From : [.. last.From, block] };
                }
            }
        }

        return pairs;
    }

    private static string Clean(string? value) => value?.Trim() ?? string.Empty;

    private static List<Chunk> Chunks(ParsedDocument document, ChunkerOptions options)
    {
        var count = options.CountTokens ?? ChunkText.Estimate;
        var limit = options.EmbeddingInputLimit ?? ChunkText.DefaultEmbeddingInputLimit;
        var chunks = new List<Chunk>();
        var skipped = 0;
        foreach (var pair in Pairs(document, TemplateSettings.Text(options.Settings, "qaDelimiter", "\t")!))
        {
            if (pair.Question.Length == 0)
            {
                continue;
            }

            if (pair.Answer.Length == 0)
            {
                skipped++;
                continue;
            }

            var text = $"Question: {pair.Question}\nAnswer: {pair.Answer}";
            var tokens = count(text);
            var from = pair.From.Select(block => SegmentLinearizer.SegmentOf(block, pair.Path)).OfType<Segment>().ToList();
            var chunk = ChunkText.Create(options.Document, ChunkKind.QuestionAnswer, chunks.Count, text, from, pair.Path, tokens, tokens > limit ? ChunkText.Prefix(text, limit, count) : null);
            chunk.Fields[Abstractions.Search.IndexFields.Questions] = new List<string> { pair.Question };
            if (tokens > limit)
            {
                ChunkText.Warn(chunk, OneChunker.Truncated);
            }

            for (; skipped > 0; skipped--)
            {
                ChunkText.Warn(chunk, EmptyAnswer);
            }

            chunks.Add(chunk);
        }

        for (; skipped > 0 && chunks.Count > 0; skipped--)
        {
            ChunkText.Warn(chunks[^1], EmptyAnswer);
        }

        return chunks;
    }
}

/// <summary>A question, its answer, the blocks they come from and the headings above them.</summary>
/// <param name="Question">The question.</param>
/// <param name="Answer">The answer, empty when there is none.</param>
/// <param name="From">The blocks.</param>
/// <param name="Path">The headings above the question.</param>
public sealed record QaPair(string Question, string Answer, IReadOnlyList<Block> From, IReadOnlyList<string> Path);

/// <summary>What a column of the Table template is for (FR-CHUNK-010).</summary>
public enum ColumnRole
{
    /// <summary>Both, the default.</summary>
    Auto = 0,

    /// <summary>In the chunk's text, searched.</summary>
    Indexing = 1,

    /// <summary>A filter field only, absent from the text.</summary>
    Metadata = 2,

    /// <summary>In the text and a filter field.</summary>
    Both = 3,
}

/// <summary>The type of a column's values, inferred from them.</summary>
public enum ColumnType
{
    /// <summary>Text.</summary>
    Text = 0,

    /// <summary>Whole numbers.</summary>
    WholeNumber = 1,

    /// <summary>Numbers with a fraction.</summary>
    DecimalNumber = 2,

    /// <summary>Dates, with or without a time.</summary>
    Date = 3,

    /// <summary>True or false, yes or no.</summary>
    Boolean = 4,
}

/// <summary>The column roles of the settings: <c>columnRoles</c>, a column's name to <c>auto</c>, <c>indexing</c>, <c>metadata</c> or <c>both</c>.</summary>
public static class ColumnRoleSettings
{
    /// <summary>The names of the roles, as the settings write them.</summary>
    public static IReadOnlyList<string> Names { get; } = ["auto", "indexing", "metadata", "both"];

    /// <summary>The roles the settings give, by column name, the case ignored.</summary>
    /// <exception cref="PermanentPortException">A role is not one of <see cref="Names"/>.</exception>
    public static IReadOnlyDictionary<string, ColumnRole> From(JsonElement? settings)
    {
        var roles = new Dictionary<string, ColumnRole>(StringComparer.OrdinalIgnoreCase);
        if (settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty("columnRoles", out var value) && value.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in value.EnumerateObject())
            {
                roles[property.Name] = property.Value.GetString() switch
                {
                    "auto" => ColumnRole.Auto,
                    "indexing" => ColumnRole.Indexing,
                    "metadata" => ColumnRole.Metadata,
                    "both" => ColumnRole.Both,
                    var other => throw new PermanentPortException($"The column '{property.Name}' has the role '{other}'; the roles are: {string.Join(", ", Names)}."),
                };
            }
        }

        return roles;
    }

    /// <summary>True when a column of the role is in the chunk's text.</summary>
    public static bool InText(ColumnRole role) => role is ColumnRole.Auto or ColumnRole.Indexing or ColumnRole.Both;

    /// <summary>True when a column of the role is a filter field.</summary>
    public static bool InMetadata(ColumnRole role) => role is ColumnRole.Auto or ColumnRole.Metadata or ColumnRole.Both;
}

/// <summary>
/// The type of a column from its values (FR-CHUNK-010): the first of integer, decimal, date and boolean that every value
/// that is not empty reads as, in the invariant culture; text otherwise, and for a column with no values.
/// </summary>
public static class ColumnTypeInference
{
    private static readonly string[] _dateFormats = ["yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ssK", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "dd.MM.yyyy", "yyyy/MM/dd", "o"];

    /// <summary>The type of the values.</summary>
    public static ColumnType Infer(IEnumerable<string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var given = values.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!.Trim()).ToList();
        if (given.Count == 0)
        {
            return ColumnType.Text;
        }

        foreach (var type in new[] { ColumnType.WholeNumber, ColumnType.DecimalNumber, ColumnType.Date, ColumnType.Boolean })
        {
            if (given.All(value => Convert(value, type) is not null))
            {
                return type;
            }
        }

        return ColumnType.Text;
    }

    /// <summary>
    /// The value as its type: a <see cref="long"/>, a <see cref="double"/>, a date as ISO 8601 text, a <see cref="bool"/>,
    /// or the text; null when it is empty or does not read as the type.
    /// </summary>
    public static object? Convert(string? value, ColumnType type)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        return type switch
        {
            ColumnType.WholeNumber => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole) ? whole : null,
            ColumnType.DecimalNumber => double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null,
            ColumnType.Date => DateTime.TryParseExact(text, _dateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date)
                ? (date.TimeOfDay == TimeSpan.Zero ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : date.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture))
                : null,
            ColumnType.Boolean => text.ToUpperInvariant() switch
            {
                "TRUE" or "YES" => true,
                "FALSE" or "NO" => false,
                _ => null,
            },
            _ => text,
        };
    }

    /// <summary>The name of a type, as the records and the relational projection give it.</summary>
    public static string Name(ColumnType type) => type switch
    {
        ColumnType.WholeNumber => "integer",
        ColumnType.DecimalNumber => "decimal",
        ColumnType.Date => "date",
        ColumnType.Boolean => "boolean",
        _ => "text",
    };
}

/// <summary>
/// The chunker of the Table template (design document 05, section 8.3; FR-CHUNK-010): one <see cref="ChunkKind.Record"/>
/// chunk per row, of the document's records (sheets and delimited files) or, when it has none, of the rows of its tables
/// below their header row. The text is <c>column: value</c> lines for the columns in the text; the columns that are filters
/// go, typed, to <c>Fields.metadata</c>; every column goes, typed, to <c>Fields.record</c>, which the relational projection
/// of the dataset is written from; <c>Fields.rowIndex</c> is the row's place.
/// </summary>
public sealed class TableRowChunker : IChunker
{
    /// <summary>The schema of the settings.</summary>
    public static JsonSchemaDocument Schema { get; } = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "columnRoles":{"type":"object","additionalProperties":{"type":"string","enum":["auto","indexing","metadata","both"]},"description":"A column's name to its role; auto, both, for a column not named"}
        }}
        """);

    /// <inheritdoc />
    public ChunkerDescriptor Descriptor { get; } = new() { Id = "table", DisplayName = "One chunk per row", OptionsSchema = Schema };

    /// <inheritdoc />
    public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        var roles = ColumnRoleSettings.From(options.Settings);
        cancellationToken.ThrowIfCancellationRequested();
        return Chunks(document, options, roles).ToAsyncEnumerable();
    }

    /// <summary>The rows of a document: its records, or the rows of its tables below their headers.</summary>
    public static IReadOnlyList<TableRow> Rows(ParsedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var blocks = document.Blocks.OrderBy(block => block.Order).ToList();
        if (blocks.OfType<RecordBlock>().Any())
        {
            return [.. blocks.OfType<RecordBlock>().Select(record => new TableRow([.. record.Fields.Select(field => (field.Key, field.Value))], record.RowIndex, record))];
        }

        var rows = new List<TableRow>();
        foreach (var table in blocks.OfType<TableBlock>())
        {
            var cells = table.Cells.GroupBy(cell => cell.Row).OrderBy(row => row.Key).Select(row => row.OrderBy(cell => cell.Column).ToList()).ToList();
            var header = TableHeader.Detect(cells);
            var width = cells.Count == 0 ? 0 : cells.Max(row => row.Count);
            var names = header is null ? [.. Enumerable.Range(1, width).Select(column => string.Create(CultureInfo.InvariantCulture, $"Column {column}"))] : Names(header, width);
            foreach (var row in cells.Skip(header is null ? 0 : 1))
            {
                rows.Add(new TableRow([.. row.Select((cell, column) => (names[Math.Min(column, names.Count - 1)], (string?)cell.Text))], rows.Count, table));
            }
        }

        return rows;
    }

    private static List<string> Names(IReadOnlyList<TableCell> header, int width)
    {
        var names = new List<string>();
        for (var column = 0; column < width; column++)
        {
            var name = column < header.Count && !string.IsNullOrWhiteSpace(header[column].Text) ? header[column].Text.Trim() : string.Create(CultureInfo.InvariantCulture, $"Column {column + 1}");
            names.Add(names.Contains(name, StringComparer.Ordinal) ? string.Create(CultureInfo.InvariantCulture, $"{name} {column + 1}") : name);
        }

        return names;
    }

    private static List<Chunk> Chunks(ParsedDocument document, ChunkerOptions options, IReadOnlyDictionary<string, ColumnRole> roles)
    {
        var count = options.CountTokens ?? ChunkText.Estimate;
        var rows = Rows(document);
        var columns = rows.SelectMany(row => row.Values.Select(value => value.Column)).Distinct(StringComparer.Ordinal).ToList();
        var types = columns.ToDictionary(column => column, column => ColumnTypeInference.Infer(rows.Select(row => row.Value(column))), StringComparer.Ordinal);
        var chunks = new List<Chunk>();
        foreach (var row in rows)
        {
            var lines = new List<string>();
            var metadata = new Dictionary<string, object?>(StringComparer.Ordinal);
            var record = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (column, value) in row.Values)
            {
                var role = roles.GetValueOrDefault(column, ColumnRole.Auto);
                var typed = ColumnTypeInference.Convert(value, types[column]);
                record[column] = typed;
                if (typed is null)
                {
                    continue;
                }

                if (ColumnRoleSettings.InText(role))
                {
                    lines.Add($"{column}: {value!.Trim()}");
                }

                if (ColumnRoleSettings.InMetadata(role))
                {
                    metadata[column] = typed;
                }
            }

            if (record.Values.All(value => value is null))
            {
                continue;
            }

            var text = lines.Count > 0 ? string.Join('\n', lines) : string.Create(CultureInfo.InvariantCulture, $"Row {row.Index + 1}");
            var from = SegmentLinearizer.SegmentOf(row.Source, []) is { } segment ? new[] { segment } : [];
            var chunk = ChunkText.Create(options.Document, ChunkKind.Record, chunks.Count, text, from, [], count(text));
            chunk.Fields[Abstractions.Search.IndexFields.Metadata] = metadata;
            chunk.Fields["record"] = record;
            chunk.Fields["rowIndex"] = row.Index;
            chunks.Add(chunk);
        }

        return chunks;
    }
}

/// <summary>A row of the Table template: its values by column, in order, its place, and the block it comes from.</summary>
/// <param name="Values">The values, by column.</param>
/// <param name="Index">The row's place, counted from zero.</param>
/// <param name="Source">The record or the table.</param>
public sealed record TableRow(IReadOnlyList<(string Column, string? Value)> Values, int Index, Block Source)
{
    /// <summary>The value of a column, or null.</summary>
    public string? Value(string column) => Values.FirstOrDefault(value => string.Equals(value.Column, column, StringComparison.Ordinal)).Value;
}

/// <summary>
/// The header row of a table's cells: the first row when its cells are marked as header cells, or when there is another
/// row and its cells are text, none empty and no two alike; null otherwise.
/// </summary>
public static class TableHeader
{
    /// <summary>The header row, or null.</summary>
    public static IReadOnlyList<TableCell>? Detect(IReadOnlyList<IReadOnlyList<TableCell>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return null;
        }

        var first = rows[0];
        if (first.Any(cell => cell.IsHeader))
        {
            return first;
        }

        var texts = first.Select(cell => cell.Text.Trim()).ToList();
        var looksLikeOne = rows.Count > 1
            && texts.All(text => text.Length > 0 && ColumnTypeInference.Infer([text]) == ColumnType.Text)
            && texts.Distinct(StringComparer.OrdinalIgnoreCase).Count() == texts.Count;
        return looksLikeOne ? first : null;
    }
}
