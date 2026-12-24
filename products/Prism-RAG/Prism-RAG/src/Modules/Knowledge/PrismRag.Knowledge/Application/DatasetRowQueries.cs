using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// The relational projection of a Table-template dataset (design document 06, section 15) as SQL answering reads it: the
/// columns of its active rows typed by their values, and a checked statement run over the relation <c>rows</c>, which a
/// common table expression makes of the active rows with a typed column each, besides <c>_document</c> and <c>_row</c>.
/// The statement runs in a read-only transaction that stops after its timeout, on the module's connection, so under the
/// workspace's row-level security; the hosts create no view at run time, as they may not change the schema.
/// </summary>
internal sealed class DatasetRowQueries(KnowledgeDbContext context) : IDatasetRowQueries
{
    /// <summary>The most rows a result holds; the statement's own limit is injected below it.</summary>
    public const int MaximumRows = 200;

    /// <summary>The most rows whose values type the columns.</summary>
    public const int TypingRows = 500;

    private const string Rows = """
        SELECT r.document_id, r.row_index, r.fields::text
        FROM dataset_rows r JOIN documents d ON d.id = r.document_id AND d.active_generation = r.generation
        WHERE r.dataset_id = @dataset
        ORDER BY r.document_id, r.row_index
        LIMIT @limit
        """;

    public async Task<IReadOnlyList<RowColumn>> ColumnsAsync(DatasetId dataset, CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, List<JsonElement>>(StringComparer.Ordinal);
        var order = new List<string>();
        var connection = context.Database.GetDbConnection();
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = Rows;
            Add(command, "dataset", dataset.Value);
            Add(command, "limit", TypingRows);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                using var fields = JsonDocument.Parse(reader.GetString(2));
                foreach (var field in fields.RootElement.EnumerateObject())
                {
                    if (!values.TryGetValue(field.Name, out var list))
                    {
                        values[field.Name] = list = [];
                        order.Add(field.Name);
                    }

                    list.Add(field.Value.Clone());
                }
            }
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }

        return [.. order.Select(name => new RowColumn(name, TypeOf(values[name]), [.. values[name].Where(value => value.ValueKind is not JsonValueKind.Null).Select(Text).Distinct(StringComparer.Ordinal).Take(3)]))];
    }

    public async Task<Result<RowQueryResult>> QueryAsync(DatasetId dataset, string statement, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(statement);
        var columns = await ColumnsAsync(dataset, cancellationToken).ConfigureAwait(false);
        var sql = $"{Relation(columns)}\n{statement}";
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var connection = context.Database.GetDbConnection();
        var dbTransaction = transaction.GetDbTransaction();
#pragma warning disable CA2100 // The statement was checked by the SQL validator of the Retrieval module; the relation around it is this class's, its column names quoted, and the dataset a parameter.
        try
        {
            await using (var guard = connection.CreateCommand())
            {
                guard.Transaction = dbTransaction;
                guard.CommandText = string.Create(CultureInfo.InvariantCulture, $"SET TRANSACTION READ ONLY; SET LOCAL statement_timeout = {(int)Math.Max(1, timeout.TotalMilliseconds)}");
                await guard.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var command = connection.CreateCommand();
            command.Transaction = dbTransaction;
            command.CommandText = sql;
            Add(command, "dataset", dataset.Value);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var names = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
            var document = names.FindIndex(name => name == "_document");
            var row = names.FindIndex(name => name == "_row");
            var shown = Enumerable.Range(0, names.Count).Where(index => index != document && index != row).ToList();
            var rows = new List<IReadOnlyList<string?>>();
            var sources = new List<RowSource?>();
            while (rows.Count < MaximumRows && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var values = new List<string?>(shown.Count);
                foreach (var index in shown)
                {
                    values.Add(await reader.IsDBNullAsync(index, cancellationToken).ConfigureAwait(false) ? null : Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture));
                }

                rows.Add(values);
                var cited = document >= 0 && row >= 0
                    && !await reader.IsDBNullAsync(document, cancellationToken).ConfigureAwait(false) && !await reader.IsDBNullAsync(row, cancellationToken).ConfigureAwait(false);
                sources.Add(cited ? new RowSource(new DocumentId(reader.GetGuid(document)), Convert.ToInt32(reader.GetValue(row), CultureInfo.InvariantCulture)) : null);
            }

            await reader.CloseAsync().ConfigureAwait(false);
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new RowQueryResult([.. shown.Select(index => names[index])], rows, sources);
        }
        catch (DbException failure)
        {
            return Error.Unprocessable("rows.query_failed", $"The statement over the rows failed: {failure.Message}");
        }
#pragma warning restore CA2100
    }

    /// <summary>The type of a column by its values: numeric, boolean or a time when every value that is not null is one; text otherwise.</summary>
    public static string TypeOf(IReadOnlyList<JsonElement> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var given = values.Where(value => value.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined).ToList();
        if (given.Count == 0)
        {
            return "text";
        }

        if (given.All(value => value.ValueKind == JsonValueKind.Number))
        {
            return "numeric";
        }

        if (given.All(value => value.ValueKind is JsonValueKind.True or JsonValueKind.False))
        {
            return "boolean";
        }

        return given.All(value => value.ValueKind == JsonValueKind.String && IsTime(value.GetString()!)) ? "timestamptz" : "text";
    }

    /// <summary>The relation <c>rows</c> over the dataset's active rows, each column typed and named as it is written.</summary>
    public static string Relation(IReadOnlyList<RowColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var select = new StringBuilder("WITH rows AS (SELECT r.document_id AS \"_document\", r.row_index AS \"_row\"");
        foreach (var column in columns)
        {
            var path = $"r.fields->>'{column.Name.Replace("'", "''", StringComparison.Ordinal)}'";
            var json = $"r.fields->'{column.Name.Replace("'", "''", StringComparison.Ordinal)}'";
            var typed = column.Type switch
            {
                "numeric" => $"CASE WHEN jsonb_typeof({json}) = 'number' THEN ({path})::numeric END",
                "boolean" => $"CASE WHEN jsonb_typeof({json}) = 'boolean' THEN ({path})::boolean END",
                "timestamptz" => $"CASE WHEN ({path}) ~ '^[0-9]{{4}}-[0-9]{{2}}-[0-9]{{2}}' THEN ({path})::timestamptz END",
                _ => path,
            };
            select.Append(CultureInfo.InvariantCulture, $", {typed} AS \"{column.Name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"");
        }

        select.Append(" FROM dataset_rows r JOIN documents d ON d.id = r.document_id AND d.active_generation = r.generation WHERE r.dataset_id = @dataset)");
        return select.ToString();
    }

    private static bool IsTime(string text) =>
        text.Length >= 10 && char.IsAsciiDigit(text[0]) && char.IsAsciiDigit(text[1]) && char.IsAsciiDigit(text[2]) && char.IsAsciiDigit(text[3]) && text[4] == '-' && text[7] == '-'
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _);

    private static string Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
