using NpgsqlTypes;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>
/// Translates the portable filter tree into a SQL condition on a collection's rows. The id and the scope fields are
/// columns; every other field is read from the row's JSON document, a dotted name reaching into a nested object, and
/// a field with several values passes a test when one of them does, as the port defines. Every value is a
/// parameter: the text of the condition holds only names this class writes.
/// </summary>
/// <param name="parameters">Where the values go.</param>
/// <param name="alias">The alias of the collection's table in the statement.</param>
internal sealed class SqlFilterTranslator(SqlParameters parameters, string alias = "t") : IFilterVisitor<string>
{
    private enum ColumnKind
    {
        Text,
        Uuid,
        Integer,
    }

    /// <summary>The condition of a filter; <c>TRUE</c> for none.</summary>
    public static string Translate(Filter? filter, SqlParameters parameters, string alias = "t")
    {
        ArgumentNullException.ThrowIfNull(parameters);
        return filter is null ? "TRUE" : filter.Accept(new SqlFilterTranslator(parameters, alias));
    }

    /// <inheritdoc />
    public string VisitAnd(AndFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return filter.Operands.Count == 0 ? "TRUE" : $"({string.Join(" AND ", filter.Operands.Select(operand => operand.Accept(this)))})";
    }

    /// <inheritdoc />
    public string VisitOr(OrFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return filter.Operands.Count == 0 ? "FALSE" : $"({string.Join(" OR ", filter.Operands.Select(operand => operand.Accept(this)))})";
    }

    /// <inheritdoc />
    public string VisitNot(NotFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return $"(NOT {filter.Operand.Accept(this)})";
    }

    /// <inheritdoc />
    public string VisitEquals(EqualsFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (Column(filter.Field) is { } column)
        {
            return filter.Value.Kind == FilterValueKind.Null ? $"({column.Sql} IS NULL)" : Guarded(ColumnCompare(column, "=", filter.Value));
        }

        return filter.Value.Kind == FilterValueKind.Null
            ? $"(jsonb_array_length({Values(filter.Field)}) = 0)"
            : Any(filter.Field, $"e = {parameters.Json(FieldCodec.EncodeValue(filter.Value))}");
    }

    /// <inheritdoc />
    public string VisitIn(InFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.IsAlwaysFalse)
        {
            return "FALSE";
        }

        var present = filter.Values.Where(value => value.Kind != FilterValueKind.Null).ToList();
        var nullable = present.Count < filter.Values.Count;
        if (Column(filter.Field) is { } column)
        {
            var tests = present.Select(value => ColumnCompare(column, "=", value)).Where(test => test != "FALSE").ToList();
            if (nullable)
            {
                tests.Add($"{column.Sql} IS NULL");
            }

            return tests.Count == 0 ? "FALSE" : Guarded(string.Join(" OR ", tests));
        }

        var match = present.Count == 0 ? "FALSE" : Any(filter.Field, $"e = ANY({parameters.JsonArray([.. present.Select(FieldCodec.EncodeValue)])})");
        return nullable ? $"({match} OR jsonb_array_length({Values(filter.Field)}) = 0)" : match;
    }

    /// <inheritdoc />
    public string VisitRange(RangeFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.From is { Kind: FilterValueKind.Null } || filter.To is { Kind: FilterValueKind.Null })
        {
            return "FALSE";
        }

        var lower = filter.IncludeFrom ? ">=" : ">";
        var upper = filter.IncludeTo ? "<=" : "<";
        if (Column(filter.Field) is { } column)
        {
            var bounds = new List<string> { $"{column.Sql} IS NOT NULL" };
            if (filter.From is { } from)
            {
                bounds.Add(ColumnCompare(column, lower, from));
            }

            if (filter.To is { } to)
            {
                bounds.Add(ColumnCompare(column, upper, to));
            }

            return Guarded(string.Join(" AND ", bounds));
        }

        var tests = new List<string> { "e <> 'null'::jsonb" };
        if (filter.From is { } start)
        {
            tests.Add(ElementCompare(lower, start));
        }

        if (filter.To is { } end)
        {
            tests.Add(ElementCompare(upper, end));
        }

        return Any(filter.Field, string.Join(" AND ", tests));
    }

    /// <inheritdoc />
    public string VisitContains(ContainsFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return TextTest(filter.Field, text => $"strpos({text}, {parameters.Text(filter.Text)}) > 0");
    }

    /// <inheritdoc />
    public string VisitStartsWith(StartsWithFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return TextTest(filter.Field, text => $"starts_with({text}, {parameters.Text(filter.Text)})");
    }

    /// <inheritdoc />
    public string VisitEndsWith(EndsWithFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return TextTest(filter.Field, text =>
        {
            var suffix = parameters.Text(filter.Text);
            return $"right({text}, char_length({suffix})) = {suffix}";
        });
    }

    /// <inheritdoc />
    public string VisitExists(ExistsFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (Column(filter.Field) is { } column)
        {
            return $"({column.Sql} IS NOT NULL)";
        }

        return $"(jsonb_array_length({Values(filter.Field)}) > 0)";
    }

    /// <summary>The values of a field of the document as a JSON array.</summary>
    private string Values(string field) => $"prismrag_search_values({alias}.fields #> {parameters.Path(field)})";

    /// <summary>True when one value of the field passes the test, written against the element <c>e</c>.</summary>
    private string Any(string field, string test) => $"EXISTS (SELECT 1 FROM jsonb_array_elements({Values(field)}) AS v(e) WHERE {test})";

    private static string Guarded(string test) => $"coalesce(({test}), false)";

    private string TextTest(string field, Func<string, string> test) => Column(field) is { } column
        ? Guarded(test(column.Kind == ColumnKind.Uuid ? UuidText(column.Sql) : $"{column.Sql}::text"))
        : Any(field, $"CASE WHEN jsonb_typeof(e) = 'string' THEN {test("(e #>> '{}')")} ELSE false END");

    private string ElementCompare(string comparison, FilterValue bound) => bound.Kind switch
    {
        FilterValueKind.Integer or FilterValueKind.Number =>
            $"(CASE WHEN jsonb_typeof(e) = 'number' THEN (e)::double precision END) {comparison} {parameters.Add(Convert.ToDouble(bound.Value, System.Globalization.CultureInfo.InvariantCulture), NpgsqlDbType.Double)}",
        FilterValueKind.Boolean =>
            $"(CASE WHEN jsonb_typeof(e) = 'boolean' THEN (e)::boolean END) {comparison} {parameters.Add(bound.Value, NpgsqlDbType.Boolean)}",
        FilterValueKind.DateTime =>
            $"(CASE WHEN jsonb_typeof(e) = 'string' THEN (e #>> '{{}}') END) COLLATE \"C\" {comparison} {parameters.Text(FieldCodec.Instant((DateTimeOffset)bound.Value!))}",
        _ => $"(CASE WHEN jsonb_typeof(e) = 'string' THEN (e #>> '{{}}') END) COLLATE \"C\" {comparison} {parameters.Text((string)bound.Value!)}",
    };

    private string ColumnCompare((string Sql, ColumnKind Kind) column, string comparison, FilterValue value) => (column.Kind, value.Kind) switch
    {
        (ColumnKind.Text, FilterValueKind.String) => $"{column.Sql} {comparison} {parameters.Text((string)value.Value!)}",
        (ColumnKind.Uuid, FilterValueKind.String) when comparison == "=" =>
            Uuid(column.Sql, (string)value.Value!) is { } id ? $"{column.Sql} = {parameters.Add(id, NpgsqlDbType.Uuid)}" : "FALSE",
        (ColumnKind.Uuid, FilterValueKind.String) => $"{UuidText(column.Sql)} COLLATE \"C\" {comparison} {parameters.Text((string)value.Value!)}",
        (ColumnKind.Integer, FilterValueKind.Integer or FilterValueKind.Number) =>
            $"{column.Sql}::double precision {comparison} {parameters.Add(Convert.ToDouble(value.Value, System.Globalization.CultureInfo.InvariantCulture), NpgsqlDbType.Double)}",
        _ => "FALSE",
    };

    /// <summary>
    /// The text of a uuid column as the platform writes the id, a prefix and 32 hexadecimal digits, so that a text
    /// test or a range on it means what it means in every other store.
    /// </summary>
    public static string UuidText(string column) => $"({Prefix(column)} || replace({column}::text, '-', ''))";

    private static string Prefix(string column) => column.EndsWith(".workspace_id", StringComparison.Ordinal)
        ? $"'{WorkspaceId.Prefix}_'"
        : column.EndsWith(".dataset_id", StringComparison.Ordinal) ? $"'{DatasetId.Prefix}_'" : $"'{DocumentId.Prefix}_'";

    /// <summary>The uuid an id names, written as the platform writes it or as a plain uuid; null for anything else.</summary>
    private static Guid? Uuid(string column, string text)
    {
        if (Guid.TryParse(text, out var plain))
        {
            return plain;
        }

        if (column.EndsWith(".workspace_id", StringComparison.Ordinal))
        {
            return WorkspaceId.TryParse(text, out var workspace) ? workspace.Value : null;
        }

        if (column.EndsWith(".dataset_id", StringComparison.Ordinal))
        {
            return DatasetId.TryParse(text, out var dataset) ? dataset.Value : null;
        }

        return DocumentId.TryParse(text, out var document) ? document.Value : null;
    }

    private (string Sql, ColumnKind Kind)? Column(string field) => field switch
    {
        IndexFields.Id => ($"{alias}.id", ColumnKind.Text),
        IndexFields.WorkspaceId => ($"{alias}.workspace_id", ColumnKind.Uuid),
        IndexFields.DatasetId => ($"{alias}.dataset_id", ColumnKind.Uuid),
        IndexFields.DocumentId => ($"{alias}.document_id", ColumnKind.Uuid),
        IndexFields.Generation => ($"{alias}.generation", ColumnKind.Integer),
        _ => null,
    };
}
