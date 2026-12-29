using System.Globalization;
using System.Text;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.AzureAISearch;

/// <summary>
/// The portable filter as an OData filter of the service. A test of a field with several values holds when one of them
/// passes (<c>any</c>); a test of a path inside a JSON field tests its leaves, paths or typed leaves; the text tests
/// (contains, starts with, ends with) are regular expressions matched against a keyword field, which is indexed as one
/// token. A field the collection does not have holds no value, so a test of it is false and its negation true.
/// </summary>
internal sealed class AzureFilterTranslator(AzureSearchLayout layout) : IFilterVisitor<string>
{
    private const string True = "true";
    private const string False = "false";

    private static readonly char[] _delimiters = ['|', ',', ';', '~', '^', '\u001e'];

    /// <summary>The filter of a scope: the workspace, its datasets, available unless asked otherwise, and the filter given.</summary>
    public static string Scope(IndexScope scope, bool includeUnavailable, Filter? filter, AzureSearchLayout layout)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(layout);
        var parts = new List<string>
        {
            $"{IndexFields.TenantId} eq {Quote(scope.Workspace.ToString())}",
            In(IndexFields.DatasetId, [.. scope.Datasets.Select(dataset => dataset.ToString())]),
        };
        if (!includeUnavailable && layout.Find(IndexFields.Available)?.Type == FieldType.Boolean)
        {
            parts.Add($"{IndexFields.Available} ne false");
        }

        if (filter is not null)
        {
            parts.Add($"({filter.Accept(new AzureFilterTranslator(layout))})");
        }

        return string.Join(" and ", parts);
    }

    /// <summary>The OData filter of a portable filter.</summary>
    public static string Translate(Filter filter, AzureSearchLayout layout) => filter.Accept(new AzureFilterTranslator(layout));

    /// <summary>A string as an OData literal.</summary>
    public static string Quote(string text) => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";

    /// <inheritdoc />
    public string VisitAnd(AndFilter filter) =>
        filter.Operands.Count == 0 ? True : string.Join(" and ", filter.Operands.Select(operand => $"({operand.Accept(this)})"));

    /// <inheritdoc />
    public string VisitOr(OrFilter filter) =>
        filter.Operands.Count == 0 ? False : string.Join(" or ", filter.Operands.Select(operand => $"({operand.Accept(this)})"));

    /// <inheritdoc />
    public string VisitNot(NotFilter filter) => $"not ({filter.Operand.Accept(this)})";

    /// <inheritdoc />
    public string VisitEquals(EqualsFilter filter)
    {
        if (layout.JsonPath(filter.Field) is { } json)
        {
            return filter.Value.Kind == FilterValueKind.Null
                ? $"not {AzureSearchLayout.Paths(json.Field.Name)}/any(p: p eq {Quote(json.Path)})"
                : $"{AzureSearchLayout.Leaves(json.Field.Name)}/any(l: l eq {Quote(AzureSearchCodec.Leaf(json.Path, AzureSearchCodec.LeafText(filter.Value.Value)))})";
        }

        if (layout.Find(filter.Field) is not { } spec || spec.Type is FieldType.Json or FieldType.DenseVector or FieldType.SparseVector)
        {
            return filter.Value.Kind == FilterValueKind.Null ? True : False;
        }

        if (filter.Value.Kind == FilterValueKind.Null)
        {
            return spec.IsArray ? $"not {spec.Name}/any()" : $"{spec.Name} eq null";
        }

        return Literal(spec, filter.Value) is { } literal ? Test(spec, value => $"{value} eq {literal}") : False;
    }

    /// <inheritdoc />
    public string VisitIn(InFilter filter)
    {
        if (filter.IsAlwaysFalse)
        {
            return False;
        }

        if (layout.JsonPath(filter.Field) is not null)
        {
            return string.Join(" or ", filter.Values.Select(value => $"({VisitEquals(new EqualsFilter(filter.Field, value))})"));
        }

        if (layout.Find(filter.Field) is not { } spec || spec.Type is FieldType.Json or FieldType.DenseVector or FieldType.SparseVector)
        {
            return False;
        }

        if (spec.Type is FieldType.Keyword or FieldType.Text && filter.Values.All(value => value.Kind != FilterValueKind.Null))
        {
            var texts = filter.Values.Select(value => Text(spec.Name, value)).Distinct(StringComparer.Ordinal).ToList();
            return spec.IsArray ? $"{spec.Name}/any(v: {SearchIn("v", texts)})" : SearchIn(spec.Name, texts);
        }

        var tests = filter.Values.Select(value => VisitEquals(new EqualsFilter(filter.Field, value))).Where(test => test != False).ToList();
        return tests.Count == 0 ? False : string.Join(" or ", tests.Select(test => $"({test})"));
    }

    /// <inheritdoc />
    public string VisitRange(RangeFilter filter)
    {
        if (filter.From is null && filter.To is null)
        {
            return VisitExists(new ExistsFilter(filter.Field));
        }

        if (layout.JsonPath(filter.Field) is { } json)
        {
            var bound = (filter.From ?? filter.To)!.Value;
            var member = bound.Kind switch
            {
                FilterValueKind.Integer or FilterValueKind.Number => "n",
                FilterValueKind.DateTime => "d",
                _ => throw new PermanentPortException($"A range over '{filter.Field}' in a JSON field must be of numbers or instants."),
            };
            var typed = FieldSpec.Float("t");
            var conditions = new List<string> { $"t/p eq {Quote(json.Path)}" };
            conditions.AddRange(Bounds($"t/{member}", member == "d" ? FieldSpec.DateTime("t") : typed, filter)
                ?? throw new PermanentPortException($"The bounds of a range over '{filter.Field}' must be both numbers or both instants."));
            return $"{AzureSearchLayout.Typed(json.Field.Name)}/any(t: {string.Join(" and ", conditions)})";
        }

        if (layout.Find(filter.Field) is not { } spec || spec.Type is FieldType.Json or FieldType.DenseVector or FieldType.SparseVector)
        {
            return False;
        }

        if (Bounds(spec.Name, spec, filter) is null)
        {
            return False;
        }

        return Test(spec, value => string.Join(" and ", Bounds(value, spec, filter)!));
    }

    /// <inheritdoc />
    public string VisitContains(ContainsFilter filter) => Match(filter.Field, $".*{Escape(filter.Text)}.*");

    /// <inheritdoc />
    public string VisitStartsWith(StartsWithFilter filter) => Match(filter.Field, $"{Escape(filter.Text)}.*");

    /// <inheritdoc />
    public string VisitEndsWith(EndsWithFilter filter) => Match(filter.Field, $".*{Escape(filter.Text)}");

    /// <inheritdoc />
    public string VisitExists(ExistsFilter filter)
    {
        if (layout.JsonPath(filter.Field) is { } json)
        {
            return $"{AzureSearchLayout.Paths(json.Field.Name)}/any(p: p eq {Quote(json.Path)})";
        }

        if (layout.Find(filter.Field) is not { } spec || spec.Type is FieldType.DenseVector or FieldType.SparseVector)
        {
            return False;
        }

        return spec.Type == FieldType.Json
            ? $"{AzureSearchLayout.Paths(spec.Name)}/any()"
            : spec.IsArray ? $"{spec.Name}/any()" : $"{spec.Name} ne null";
    }

    /// <summary>A text as a regular expression of the service's Lucene syntax that matches it literally.</summary>
    public static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (".?+*|{}[]()\"\\#@&<>~/".Contains(character, StringComparison.Ordinal))
            {
                escaped.Append('\\');
            }

            escaped.Append(character);
        }

        return escaped.ToString();
    }

    private static string In(string field, IReadOnlyList<string> values) => SearchIn(field, values);

    private static string SearchIn(string variable, IReadOnlyList<string> values)
    {
        if (values.Count == 1)
        {
            return $"{variable} eq {Quote(values[0])}";
        }

        var delimiter = _delimiters.FirstOrDefault(candidate => !values.Any(value => value.Contains(candidate, StringComparison.Ordinal)));
        return delimiter == default
            ? string.Join(" or ", values.Select(value => $"{variable} eq {Quote(value)}"))
            : $"search.in({variable}, {Quote(string.Join(delimiter, values))}, {Quote(delimiter.ToString())})";
    }

    private static string Test(FieldSpec spec, Func<string, string> test) => spec.IsArray ? $"{spec.Name}/any(v: {test("v")})" : test(spec.Name);

    // The bounds of a range over the tested value, or null when a bound cannot be compared with the field.
    private static List<string>? Bounds(string value, FieldSpec spec, RangeFilter filter)
    {
        var bounds = new List<string>();
        if (filter.From is { } from)
        {
            if (Literal(spec, from) is not { } literal)
            {
                return null;
            }

            bounds.Add($"{value} {(filter.IncludeFrom ? "ge" : "gt")} {literal}");
        }

        if (filter.To is { } to)
        {
            if (Literal(spec, to) is not { } literal)
            {
                return null;
            }

            bounds.Add($"{value} {(filter.IncludeTo ? "le" : "lt")} {literal}");
        }

        return bounds;
    }

    // A value as a literal of the field's type, or null when the field cannot hold it.
    private static string? Literal(FieldSpec spec, FilterValue value) => spec.Type switch
    {
        FieldType.Keyword or FieldType.Text => Quote(Text(spec.Name, value)),
        FieldType.Integer => value.Value switch
        {
            long integer => integer.ToString(CultureInfo.InvariantCulture),
            double number when number == Math.Floor(number) && Math.Abs(number) < 9e18 => ((long)number).ToString(CultureInfo.InvariantCulture),
            double number => number.ToString("R", CultureInfo.InvariantCulture),
            _ => null,
        },
        FieldType.Float => value.Value switch
        {
            long integer => integer.ToString(CultureInfo.InvariantCulture),
            double number => number.ToString("R", CultureInfo.InvariantCulture),
            _ => null,
        },
        FieldType.Boolean => value.Value is bool flag ? (flag ? True : False) : null,
        FieldType.DateTime => value.Value switch
        {
            DateTimeOffset instant => AzureSearchCodec.Instant(instant),
            string text when AzureSearchCodec.TryInstant(text, out var parsed) => AzureSearchCodec.Instant(parsed),
            _ => null,
        },
        _ => null,
    };

    // The text of a value compared with a keyword: a dataset or document id in the platform's spelling, whether given that
    // way or as a plain uuid. The tenant is an opaque string (C6.1), compared as written even when it is a uuid's text.
    private static string Text(string field, FilterValue value)
    {
        var text = value.Value is string plain ? plain : AzureSearchCodec.LeafText(value.Value);
        if (!Guid.TryParse(text, out var id))
        {
            return text;
        }

        return field switch
        {
            IndexFields.DatasetId => new DatasetId(id).ToString(),
            IndexFields.DocumentId => new DocumentId(id).ToString(),
            _ => text,
        };
    }

    private string Match(string field, string pattern)
    {
        var spec = layout.JsonPath(field) is null ? layout.Find(field) : null;
        if (spec is null)
        {
            if (layout.JsonPath(field) is not null)
            {
                throw new PermanentPortException($"A text test of '{field}', a path inside a JSON field, cannot be run by Azure AI Search; test its value for equality instead.");
            }

            return False;
        }

        if (spec.Type != FieldType.Keyword)
        {
            throw new PermanentPortException($"A text test of '{field}' needs a keyword field: Azure AI Search matches it against the field's single token.");
        }

        return $"search.ismatch({Quote($"/{pattern}/")}, {Quote(field)}, 'full', 'any')";
    }
}
