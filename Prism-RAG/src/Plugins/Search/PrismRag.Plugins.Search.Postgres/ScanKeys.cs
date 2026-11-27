using Npgsql;
using NpgsqlTypes;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>
/// The order of a scan and how to continue it: each sort field, a record without a value for it last whichever the
/// direction, then the id. A page ends on a record, and the next page starts after that record's keys, so a scan is
/// stable while records are written and never skips or repeats one that stays put.
/// </summary>
internal sealed class ScanKeys
{
    private readonly List<(string Expression, bool Descending, NpgsqlDbType Type)> _keys = [];

    private ScanKeys()
    {
    }

    /// <summary>The key columns to select, each after a comma.</summary>
    public string Columns => string.Concat(_keys.Select((key, index) => $", {key.Expression}{(key.Type == NpgsqlDbType.Jsonb ? "::text" : string.Empty)} AS k{index}"));

    /// <summary>The ORDER BY list.</summary>
    public string OrderBy => string.Join(", ", _keys.SelectMany(key => new[] { $"({key.Expression}) IS NULL", $"{key.Expression}{(key.Descending ? " DESC" : string.Empty)}" }).Append("t.id"));

    /// <summary>The keys of the given sort fields.</summary>
    public static ScanKeys For(IReadOnlyList<SortField> orderBy, SqlParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(orderBy);
        ArgumentNullException.ThrowIfNull(parameters);
        var keys = new ScanKeys();
        foreach (var field in orderBy)
        {
            keys._keys.Add(field.Field switch
            {
                IndexFields.Id => ("t.id", field.Descending, NpgsqlDbType.Text),
                IndexFields.WorkspaceId => ("t.workspace_id", field.Descending, NpgsqlDbType.Uuid),
                IndexFields.DatasetId => ("t.dataset_id", field.Descending, NpgsqlDbType.Uuid),
                IndexFields.DocumentId => ("t.document_id", field.Descending, NpgsqlDbType.Uuid),
                IndexFields.Generation => ("t.generation", field.Descending, NpgsqlDbType.Integer),
                _ => ($"nullif(t.fields #> {parameters.Path(field.Field)}, 'null'::jsonb)", field.Descending, NpgsqlDbType.Jsonb),
            });
        }

        return keys;
    }

    /// <summary>The column of a scope field, or null for a field of the document.</summary>
    public static string? Column(string field) => field switch
    {
        IndexFields.Id => "t.id",
        IndexFields.WorkspaceId => "t.workspace_id",
        IndexFields.DatasetId => "t.dataset_id",
        IndexFields.DocumentId => "t.document_id",
        IndexFields.Generation => "t.generation",
        _ => null,
    };

    /// <summary>The keys of the row the reader is on: the sort keys from the given column on, then the id.</summary>
    public IReadOnlyList<object?> Read(NpgsqlDataReader reader, int firstColumn)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var values = new List<object?>();
        for (var index = 0; index < _keys.Count; index++)
        {
            values.Add(reader.IsDBNull(firstColumn + index) ? null : reader.GetValue(firstColumn + index));
        }

        values.Add(reader.GetString(0));
        return values;
    }

    /// <summary>True for a row that comes after the row whose keys are given.</summary>
    public string After(IReadOnlyList<object?> last, SqlParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(last);
        ArgumentNullException.ThrowIfNull(parameters);
        var alternatives = new List<string>();
        var equal = new List<string>();
        for (var index = 0; index < _keys.Count; index++)
        {
            var (expression, descending, type) = _keys[index];
            var value = last[index];
            if (value is null)
            {
                // The last row had no value: only rows without one come after it on this key, and they are equal on it.
                equal.Add($"({expression}) IS NULL");
                continue;
            }

            var bound = Bound(value, type, parameters);
            alternatives.Add(Join([.. equal, $"(({expression}) IS NULL OR {expression} {(descending ? "<" : ">")} {bound})"]));
            equal.Add($"{expression} = {bound}");
        }

        alternatives.Add(Join([.. equal, $"t.id > {parameters.Text((string)last[^1]!)}"]));
        return $"({string.Join(" OR ", alternatives)})";
    }

    private static string Bound(object value, NpgsqlDbType type, SqlParameters parameters) =>
        type == NpgsqlDbType.Jsonb ? parameters.Json((string)value) : parameters.Add(value, type);

    private static string Join(IEnumerable<string> conditions) => $"({string.Join(" AND ", conditions)})";
}
