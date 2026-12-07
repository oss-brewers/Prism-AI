using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.Qdrant;

/// <summary>
/// A filter evaluated against a record read back, for the tests Qdrant cannot run itself (a suffix, a range over
/// text): Qdrant is asked for a superset, and this keeps exactly the records the filter selects. A field with several
/// values passes a test when one of them does; a nested field is a path through the record's maps.
/// </summary>
internal sealed class RecordFilter(IndexRecord record) : IFilterVisitor<bool>
{
    /// <summary>True when the record passes the filter.</summary>
    public static bool Matches(Filter? filter, IndexRecord record) => filter is null || filter.Accept(new RecordFilter(record));

    public bool VisitAnd(AndFilter filter) => filter.Operands.All(operand => operand.Accept(this));

    public bool VisitOr(OrFilter filter) => filter.Operands.Any(operand => operand.Accept(this));

    public bool VisitNot(NotFilter filter) => !filter.Operand.Accept(this);

    public bool VisitEquals(EqualsFilter filter) => filter.Value.Kind == FilterValueKind.Null
        ? !Values(filter.Field).Any()
        : Values(filter.Field).Any(value => Compare(value, Candidate(filter.Field, filter.Value.Value)) == 0);

    public bool VisitIn(InFilter filter) => Values(filter.Field).Any(value => filter.Values.Any(candidate => Compare(value, Candidate(filter.Field, candidate.Value)) == 0));

    public bool VisitRange(RangeFilter filter) => Values(filter.Field).Any(value =>
        Within(value, filter.From, filter.IncludeFrom, lower: true) && Within(value, filter.To, filter.IncludeTo, lower: false));

    public bool VisitContains(ContainsFilter filter) => Values(filter.Field).OfType<string>().Any(text => text.Contains(filter.Text, StringComparison.Ordinal));

    public bool VisitStartsWith(StartsWithFilter filter) => Values(filter.Field).OfType<string>().Any(text => text.StartsWith(filter.Text, StringComparison.Ordinal));

    public bool VisitEndsWith(EndsWithFilter filter) => Values(filter.Field).OfType<string>().Any(text => text.EndsWith(filter.Text, StringComparison.Ordinal));

    public bool VisitExists(ExistsFilter filter) => Values(filter.Field).Any();

    /// <summary>The values of a field of a record, scope fields included; none for a missing field or null.</summary>
    public static IEnumerable<object> Values(IndexRecord record, string field)
    {
        ArgumentNullException.ThrowIfNull(record);
        object? value = field switch
        {
            IndexFields.Id => record.Id,
            IndexFields.WorkspaceId => record.Workspace.ToString(),
            IndexFields.DatasetId => record.Dataset.ToString(),
            IndexFields.DocumentId => record.Document?.ToString(),
            IndexFields.Generation => (long)record.Generation,
            _ => Path(record.Fields, field),
        };

        return Flatten(value);
    }

    /// <summary>Compares two values of the same kind, or returns null when they cannot be compared.</summary>
    public static int? Compare(object? left, object? right)
    {
        if (Number(left) is { } leftNumber && Number(right) is { } rightNumber)
        {
            return leftNumber.CompareTo(rightNumber);
        }

        return (left, right) switch
        {
            (string a, string b) => string.CompareOrdinal(a, b),
            (bool a, bool b) => a.CompareTo(b),
            (DateTimeOffset a, DateTimeOffset b) => a.CompareTo(b),
            (string a, DateTimeOffset b) when PayloadCodec.TryInstant(a, out var instant) => instant.CompareTo(b),
            _ => null,
        };
    }

    private static double? Number(object? value) => value switch
    {
        long integer => integer,
        int integer => integer,
        double number => number,
        float number => number,
        decimal number => (double)number,
        _ => null,
    };

    private static bool Within(object value, FilterValue? bound, bool inclusive, bool lower)
    {
        if (bound is not { } limit)
        {
            return true;
        }

        if (Compare(value, limit.Value) is not { } compared)
        {
            return false;
        }

        return lower ? (inclusive ? compared >= 0 : compared > 0) : (inclusive ? compared <= 0 : compared < 0);
    }

    private static object? Path(IReadOnlyDictionary<string, object?> fields, string field)
    {
        if (fields.TryGetValue(field, out var direct))
        {
            return direct;
        }

        var dot = field.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 && fields.TryGetValue(field[..dot], out var parent) && parent is IReadOnlyDictionary<string, object?> map
            ? Path(map, field[(dot + 1)..])
            : null;
    }

    private static IEnumerable<object> Flatten(object? value) => value switch
    {
        null => [],
        string text => [text],
        System.Collections.IEnumerable sequence and not IReadOnlyDictionary<string, object?> => sequence.Cast<object?>().Where(item => item is not null).Select(item => item!),
        _ => [value],
    };

    private IEnumerable<object> Values(string field) => Values(record, field);

    // A scope id is equal to the record's whether it is written as the platform writes it or as a plain uuid.
    private static object? Candidate(string field, object? value) =>
        PayloadCodec.IsScopeId(field) && value is string text && PayloadCodec.ScopeId(field, text) is { } id ? PayloadCodec.PlatformId(field, id) : value;
}
