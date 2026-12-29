using System.Collections;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.VectorData;

/// <summary>
/// The portable filter evaluated against a record read back. The connector is asked only for the records of a scope,
/// which every connector can select; this decides the rest of the filter. A field with several values passes a test when
/// one of them does; a nested field is a path through the record's maps; text is compared ordinally.
/// </summary>
internal sealed class RecordMatcher(IndexRecord record) : IFilterVisitor<bool>
{
    /// <summary>True when the record passes the filter.</summary>
    public static bool Matches(Filter? filter, IndexRecord record) => filter is null || filter.Accept(new RecordMatcher(record));

    /// <inheritdoc />
    public bool VisitAnd(AndFilter filter) => filter.Operands.All(operand => operand.Accept(this));

    /// <inheritdoc />
    public bool VisitOr(OrFilter filter) => filter.Operands.Any(operand => operand.Accept(this));

    /// <inheritdoc />
    public bool VisitNot(NotFilter filter) => !filter.Operand.Accept(this);

    /// <inheritdoc />
    public bool VisitEquals(EqualsFilter filter) => filter.Value.Kind == FilterValueKind.Null
        ? !Values(record, filter.Field).Any()
        : Values(record, filter.Field).Any(value => Compare(value, Candidate(filter.Field, filter.Value.Value)) == 0);

    /// <inheritdoc />
    public bool VisitIn(InFilter filter) =>
        Values(record, filter.Field).Any(value => filter.Values.Any(candidate => Compare(value, Candidate(filter.Field, candidate.Value)) == 0));

    /// <inheritdoc />
    public bool VisitRange(RangeFilter filter) => Values(record, filter.Field).Any(value =>
        Within(value, filter.From, filter.IncludeFrom, lower: true) && Within(value, filter.To, filter.IncludeTo, lower: false));

    /// <inheritdoc />
    public bool VisitContains(ContainsFilter filter) => Values(record, filter.Field).OfType<string>().Any(text => text.Contains(filter.Text, StringComparison.Ordinal));

    /// <inheritdoc />
    public bool VisitStartsWith(StartsWithFilter filter) => Values(record, filter.Field).OfType<string>().Any(text => text.StartsWith(filter.Text, StringComparison.Ordinal));

    /// <inheritdoc />
    public bool VisitEndsWith(EndsWithFilter filter) => Values(record, filter.Field).OfType<string>().Any(text => text.EndsWith(filter.Text, StringComparison.Ordinal));

    /// <inheritdoc />
    public bool VisitExists(ExistsFilter filter) => Values(record, filter.Field).Any();

    /// <summary>The values of a field of a record, the scope fields included; none for a missing field or null.</summary>
    public static IEnumerable<object> Values(IndexRecord record, string field)
    {
        ArgumentNullException.ThrowIfNull(record);
        object? value = field switch
        {
            IndexFields.Id => record.Id,
            IndexFields.TenantId => record.Workspace.ToString(),
            IndexFields.DatasetId => record.Dataset.ToString(),
            IndexFields.DocumentId => record.Document?.ToString(),
            IndexFields.Generation => (long)record.Generation,
            _ => Path(record.Fields, field),
        };

        return value switch
        {
            null => [],
            string text => [text],
            IEnumerable sequence and not IReadOnlyDictionary<string, object?> => sequence.Cast<object?>().Where(item => item is not null).Select(item => item!),
            _ => [value],
        };
    }

    /// <summary>Compares two values of comparable kinds, or returns null when they cannot be compared.</summary>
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
            _ => null,
        };
    }

    /// <summary>A value as the filter value a facet bucket holds, or null for a value that cannot be one.</summary>
    public static FilterValue? ToFilterValue(object? value) => value switch
    {
        string text => text,
        bool flag => flag,
        long integer => integer,
        double number => number,
        DateTimeOffset instant => instant,
        _ => null,
    };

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

    // A dataset or document id equals the record's whether it is written as the platform writes it or as a plain uuid.
    // The tenant is an opaque string (C6.1), equal only as written, even when it is a uuid's text.
    private static object? Candidate(string field, object? value)
    {
        if (value is not string text || !Guid.TryParse(text, out var plain))
        {
            return value;
        }

        return field switch
        {
            IndexFields.DatasetId => new DatasetId(plain).ToString(),
            IndexFields.DocumentId => new DocumentId(plain).ToString(),
            _ => value,
        };
    }
}
