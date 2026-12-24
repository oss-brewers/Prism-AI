using System.Buffers;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrismRag.Abstractions.Search;

/// <summary>The kind of value a filter compares a field with.</summary>
public enum FilterValueKind
{
    /// <summary>No value.</summary>
    Null = 0,

    /// <summary>Text.</summary>
    String = 1,

    /// <summary>A whole number.</summary>
    Integer = 2,

    /// <summary>A number with a fraction.</summary>
    Number = 3,

    /// <summary>True or false.</summary>
    Boolean = 4,

    /// <summary>An instant in time.</summary>
    DateTime = 5,
}

/// <summary>
/// A value in a filter: text, a number, a boolean, an instant or nothing. It exists so that a filter has one
/// exact meaning in every store and survives a round trip through JSON without changing type.
/// </summary>
[JsonConverter(typeof(FilterValueJsonConverter))]
public readonly record struct FilterValue
{
    private readonly object? _value;

    private FilterValue(FilterValueKind kind, object? value)
    {
        Kind = kind;
        _value = value;
    }

    /// <summary>The value that stands for "no value".</summary>
    public static FilterValue Null => default;

    /// <summary>What kind of value this is.</summary>
    public FilterValueKind Kind { get; }

    /// <summary>The value as an object: a string, a long, a double, a bool, a DateTimeOffset or null.</summary>
    public object? Value => _value;

    /// <summary>Wraps text.</summary>
    public static implicit operator FilterValue(string? value) => value is null ? Null : new(FilterValueKind.String, value);

    /// <summary>Wraps a whole number.</summary>
    public static implicit operator FilterValue(long value) => new(FilterValueKind.Integer, value);

    /// <summary>Wraps a whole number.</summary>
    public static implicit operator FilterValue(int value) => new(FilterValueKind.Integer, (long)value);

    /// <summary>Wraps a number with a fraction.</summary>
    public static implicit operator FilterValue(double value) => new(FilterValueKind.Number, value);

    /// <summary>Wraps a boolean.</summary>
    public static implicit operator FilterValue(bool value) => new(FilterValueKind.Boolean, value);

    /// <summary>Wraps an instant, normalised to UTC.</summary>
    public static implicit operator FilterValue(DateTimeOffset value) => new(FilterValueKind.DateTime, value.ToUniversalTime());

    /// <inheritdoc />
    public override string ToString() => _value switch
    {
        null => "null",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => _value.ToString() ?? string.Empty,
    };
}

/// <summary>Writes a <see cref="FilterValue"/> as plain JSON, and an instant as <c>{"date":"…"}</c> so that it is not mistaken for text.</summary>
public sealed class FilterValueJsonConverter : JsonConverter<FilterValue>
{
    private const string DateProperty = "date";

    private static readonly SearchValues<byte> _fractionMarkers = SearchValues.Create(".eE"u8);

    /// <inheritdoc />
    public override FilterValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return FilterValue.Null;
            case JsonTokenType.String:
                return reader.GetString();
            case JsonTokenType.True:
                return true;
            case JsonTokenType.False:
                return false;
            case JsonTokenType.Number:
                // "2" is a whole number and "2.0" is not: the spelling carries the type across the round trip.
                var digits = reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan;
                if (digits.IndexOfAny(_fractionMarkers) < 0 && reader.TryGetInt64(out var integer))
                {
                    return integer;
                }

                return reader.GetDouble();
            case JsonTokenType.StartObject:
                reader.Read();
                if (reader.TokenType != JsonTokenType.PropertyName || reader.GetString() != DateProperty)
                {
                    throw new JsonException("A filter value written as an object must be {\"date\":\"<ISO 8601 instant>\"}.");
                }

                reader.Read();
                var instant = reader.GetDateTimeOffset();
                reader.Read();
                return reader.TokenType == JsonTokenType.EndObject
                    ? instant
                    : throw new JsonException("A filter date must have exactly one property.");
            default:
                throw new JsonException($"A filter value cannot be read from a JSON {reader.TokenType}.");
        }
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, FilterValue value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);

        switch (value.Value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            case long integer:
                writer.WriteNumberValue(integer);
                break;
            case double number when double.IsFinite(number):
                var formatted = number.ToString("R", CultureInfo.InvariantCulture);
                writer.WriteRawValue(formatted.AsSpan().IndexOfAny('.', 'E') < 0 ? formatted + ".0" : formatted, skipInputValidation: false);
                break;
            case double number:
                throw new JsonException($"A filter value cannot be {number.ToString(CultureInfo.InvariantCulture)}: JSON has no such number.");
            case bool boolean:
                writer.WriteBooleanValue(boolean);
                break;
            case DateTimeOffset instant:
                writer.WriteStartObject();
                writer.WriteString(DateProperty, instant);
                writer.WriteEndObject();
                break;
        }
    }
}

/// <summary>Visits every kind of filter node. A search plugin implements it to translate a filter into its own query language.</summary>
/// <typeparam name="TResult">What visiting a node produces.</typeparam>
public interface IFilterVisitor<out TResult>
{
    /// <summary>Visits a conjunction.</summary>
    TResult VisitAnd(AndFilter filter);

    /// <summary>Visits a disjunction.</summary>
    TResult VisitOr(OrFilter filter);

    /// <summary>Visits a negation.</summary>
    TResult VisitNot(NotFilter filter);

    /// <summary>Visits an equality test.</summary>
    TResult VisitEquals(EqualsFilter filter);

    /// <summary>Visits a membership test.</summary>
    TResult VisitIn(InFilter filter);

    /// <summary>Visits a range test.</summary>
    TResult VisitRange(RangeFilter filter);

    /// <summary>Visits a substring test.</summary>
    TResult VisitContains(ContainsFilter filter);

    /// <summary>Visits a prefix test.</summary>
    TResult VisitStartsWith(StartsWithFilter filter);

    /// <summary>Visits a suffix test.</summary>
    TResult VisitEndsWith(EndsWithFilter filter);

    /// <summary>Visits a presence test.</summary>
    TResult VisitExists(ExistsFilter filter);
}

/// <summary>
/// A portable filter: a tree that means the same in every search store. Application code builds it with the
/// factory methods and the fluent methods; a plugin translates it with an <see cref="IFilterVisitor{TResult}"/>.
/// Two filters are equal when their trees are equal.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "op")]
[JsonDerivedType(typeof(AndFilter), "and")]
[JsonDerivedType(typeof(OrFilter), "or")]
[JsonDerivedType(typeof(NotFilter), "not")]
[JsonDerivedType(typeof(EqualsFilter), "eq")]
[JsonDerivedType(typeof(InFilter), "in")]
[JsonDerivedType(typeof(RangeFilter), "range")]
[JsonDerivedType(typeof(ContainsFilter), "contains")]
[JsonDerivedType(typeof(StartsWithFilter), "startsWith")]
[JsonDerivedType(typeof(EndsWithFilter), "endsWith")]
[JsonDerivedType(typeof(ExistsFilter), "exists")]
public abstract record Filter
{
    private protected Filter()
    {
    }

    /// <summary>All of the operands hold.</summary>
    public static Filter And(params Filter[] operands) => new AndFilter(operands);

    /// <summary>At least one of the operands holds.</summary>
    public static Filter Or(params Filter[] operands) => new OrFilter(operands);

    /// <summary>The operand does not hold.</summary>
    public static Filter Not(Filter operand) => new NotFilter(operand);

    /// <summary>The field equals the value.</summary>
    public static Filter Eq(string field, FilterValue value) => new EqualsFilter(field, value);

    /// <summary>The field equals one of the values. With no values it matches nothing.</summary>
    public static Filter In(string field, params FilterValue[] values) => new InFilter(field, values);

    /// <summary>The field lies between the bounds. A missing bound is open.</summary>
    public static Filter Range(string field, FilterValue? from = null, FilterValue? to = null, bool includeFrom = true, bool includeTo = true) =>
        new RangeFilter(field, from, to, includeFrom, includeTo);

    /// <summary>The field contains the text.</summary>
    public static Filter Contains(string field, string text) => new ContainsFilter(field, text);

    /// <summary>The field starts with the text.</summary>
    public static Filter StartsWith(string field, string text) => new StartsWithFilter(field, text);

    /// <summary>The field ends with the text.</summary>
    public static Filter EndsWith(string field, string text) => new EndsWithFilter(field, text);

    /// <summary>The field has a value.</summary>
    public static Filter Exists(string field) => new ExistsFilter(field);

    /// <summary>This filter and another both hold.</summary>
    public Filter AndAlso(Filter other) => new AndFilter([this, other]);

    /// <summary>This filter or another holds.</summary>
    public Filter OrElse(Filter other) => new OrFilter([this, other]);

    /// <summary>This filter does not hold.</summary>
    public Filter Negate() => new NotFilter(this);

    /// <summary>Hands this node to the matching method of a visitor.</summary>
    public abstract TResult Accept<TResult>(IFilterVisitor<TResult> visitor);

    private protected static string RequireField(string field)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        return field;
    }
}

/// <summary>All of the operands hold. With no operands it matches everything.</summary>
public sealed record AndFilter : Filter
{
    /// <summary>Creates a conjunction.</summary>
    public AndFilter(IReadOnlyList<Filter> operands)
    {
        ArgumentNullException.ThrowIfNull(operands);
        Operands = [.. operands];
    }

    /// <summary>The filters that must all hold.</summary>
    public IReadOnlyList<Filter> Operands { get; }

    /// <inheritdoc />
    public override TResult Accept<TResult>(IFilterVisitor<TResult> visitor) => visitor.VisitAnd(this);

    /// <inheritdoc />
    public bool Equals(AndFilter? other) => other is not null && Operands.SequenceEqual(other.Operands);

    /// <inheritdoc />
    public override int GetHashCode() => Operands.Aggregate(17, (hash, operand) => HashCode.Combine(hash, operand));
}

/// <summary>At least one of the operands holds. With no operands it matches nothing.</summary>
public sealed record OrFilter : Filter
{
    /// <summary>Creates a disjunction.</summary>
    public OrFilter(IReadOnlyList<Filter> operands)
    {
        ArgumentNullException.ThrowIfNull(operands);
        Operands = [.. operands];
    }

    /// <summary>The filters of which one must hold.</summary>
    public IReadOnlyList<Filter> Operands { get; }

    /// <inheritdoc />
    public override TResult Accept<TResult>(IFilterVisitor<TResult> visitor) => visitor.VisitOr(this);

    /// <inheritdoc />
    public bool Equals(OrFilter? other) => other is not null && Operands.SequenceEqual(other.Operands);

    /// <inheritdoc />
    public override int GetHashCode() => Operands.Aggregate(19, (hash, operand) => HashCode.Combine(hash, operand));
}

/// <summary>The operand does not hold.</summary>
public sealed record NotFilter : Filter
{
    /// <summary>Creates a negation.</summary>
    public NotFilter(Filter operand)
    {
        ArgumentNullException.ThrowIfNull(operand);
        Operand = operand;
    }

    /// <summary>The filter that must not hold.</summary>
    public Filter Operand { get; }

    /// <inheritdoc />
    public override TResult Accept<TResult>(IFilterVisitor<TResult> visitor) => visitor.VisitNot(this);
}

/// <summary>The field equals the value.</summary>
public sealed record EqualsFilter : Filter
{
    /// <summary>Creates an equality test.</summary>
    public EqualsFilter(string field, FilterValue value)
    {
        Field = RequireField(field);
        Value = value;
    }

    /// <summary>The field to test.</summary>
    public string Field { get; }

    /// <summary>The value it must equal.</summary>
    public FilterValue Value { get; }

    /// <inheritdoc />
    public override TResult Accept<TResult>(IFilterVisitor<TResult> visitor) => visitor.VisitEquals(this);
}

/// <summary>The field equals one of the values.</summary>
public sealed record InFilter : Filter
{
    /// <summary>Creates a membership test.</summary>
    public InFilter(string field, IReadOnlyList<FilterValue> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        Field = RequireField(field);
        Values = [.. values];
    }

    /// <summary>The field to test.</summary>
    public string Field { get; }

    /// <summary>The values of which it must equal one.</summary>
    public IReadOnlyList<FilterValue> Values { get; }

    /// <summary>True when there are no values: nothing can equal one of none, so the filter matches no record.</summary>
    [JsonIgnore]
    public bool IsAlwaysFalse => Values.Count == 0;

    /// <inheritdoc />
    public override TResult Accept<TResult>(IFilterVisitor<TResult> visitor) => visitor.VisitIn(this);

    /// <inheritdoc />
    public bool Equals(InFilter? other) =>
        other is not null && string.Equals(Field, other.Field, StringComparison.Ordinal) && Values.SequenceEqual(other.Values);

    /// <inheritdoc />
    public override int GetHashCode() => Values.Aggregate(Field.GetHashCode(StringComparison.Ordinal), (hash, value) => HashCode.Combine(hash, value));
}

/// <summary>The field lies between two bounds. A missing bound is open.</summary>
public sealed record RangeFilter : Filter
{
    /// <summary>Creates a range test.</summary>
    public RangeFilter(string field, FilterValue? from = null, FilterValue? to = null, bool includeFrom = true, bool includeTo = true)
    {
        Field = RequireField(field);
        From = from;
        To = to;
        IncludeFrom = includeFrom;
        IncludeTo = includeTo;
    }

    /// <summary>The field to test.</summary>
    public string Field { get; }

    /// <summary>The lower bound, or null for none.</summary>
    public FilterValue? From { get; }

    /// <summary>The upper bound, or null for none.</summary>
    public FilterValue? To { get; }

    /// <summary>Whether a value equal to the lower bound matches.</summary>
    public bool IncludeFrom { get; }

    /// <summary>Whether a value equal to the upper bound matches.</summary>
    public bool IncludeTo { get; }

    /// <inheritdoc />
    public override TResult Accept<TResult>(IFilterVisitor<TResult> visitor) => visitor.VisitRange(this);
}

/// <summary>The field contains the text.</summary>
public sealed record ContainsFilter : Filter
{
    /// <summary>Creates a substring test.</summary>
    public ContainsFilter(string field, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Field = RequireField(field);
        Text = text;
    }

    /// <summary>The field to test.</summary>
    public string Field { get; }

    /// <summary>The text it must contain.</summary>
    public string Text { get; }

    /// <inheritdoc />
    public override TResult Accept<TResult>(IFilterVisitor<TResult> visitor) => visitor.VisitContains(this);
}

/// <summary>The field starts with the text.</summary>
public sealed record StartsWithFilter : Filter
{
    /// <summary>Creates a prefix test.</summary>
    public StartsWithFilter(string field, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Field = RequireField(field);
        Text = text;
    }

    /// <summary>The field to test.</summary>
    public string Field { get; }

    /// <summary>The text it must start with.</summary>
    public string Text { get; }

    /// <inheritdoc />
    public override TResult Accept<TResult>(IFilterVisitor<TResult> visitor) => visitor.VisitStartsWith(this);
}

/// <summary>The field ends with the text.</summary>
public sealed record EndsWithFilter : Filter
{
    /// <summary>Creates a suffix test.</summary>
    public EndsWithFilter(string field, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Field = RequireField(field);
        Text = text;
    }

    /// <summary>The field to test.</summary>
    public string Field { get; }

    /// <summary>The text it must end with.</summary>
    public string Text { get; }

    /// <inheritdoc />
    public override TResult Accept<TResult>(IFilterVisitor<TResult> visitor) => visitor.VisitEndsWith(this);
}

/// <summary>The field has a value.</summary>
public sealed record ExistsFilter : Filter
{
    /// <summary>Creates a presence test.</summary>
    public ExistsFilter(string field) => Field = RequireField(field);

    /// <summary>The field to test.</summary>
    public string Field { get; }

    /// <inheritdoc />
    public override TResult Accept<TResult>(IFilterVisitor<TResult> visitor) => visitor.VisitExists(this);
}
