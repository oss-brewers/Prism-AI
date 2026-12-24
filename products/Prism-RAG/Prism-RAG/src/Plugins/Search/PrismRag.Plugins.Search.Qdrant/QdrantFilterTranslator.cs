using PrismRag.Abstractions.Search;
using Qdrant.Client.Grpc;
using static Qdrant.Client.Grpc.Conditions;
using PortFilter = PrismRag.Abstractions.Search.Filter;
using QdrantFilter = Qdrant.Client.Grpc.Filter;
using QdrantRange = Qdrant.Client.Grpc.Range;

namespace PrismRag.Plugins.Search.Qdrant;

/// <summary>What a filter became: Qdrant's conditions, and whether they select exactly what the filter does.</summary>
/// <param name="Conditions">The conditions, which select at least what the filter does.</param>
/// <param name="IsExact">False when a test Qdrant cannot run was widened, so the records read back must be tested again.</param>
internal sealed record TranslatedFilter(QdrantFilter Conditions, bool IsExact);

/// <summary>
/// The portable filter as Qdrant conditions. Equality is a keyword or boolean match, or a range of one value for a
/// number or an instant; membership is one condition per value; a range is a numeric or a date-time range; a
/// substring and a prefix are Qdrant's own matches; presence is the negation of <c>is_empty</c>. A test Qdrant
/// cannot run (a suffix, a range over text) is widened where it is asked for and narrowed where it is negated, so
/// that the conditions always select a superset, and the translation says it is not exact.
/// </summary>
internal sealed class QdrantFilterTranslator : IFilterVisitor<Condition>
{
    // True while translating under an odd number of negations, where a test must be narrowed instead of widened.
    private bool _negated;

    private QdrantFilterTranslator()
    {
    }

    /// <summary>True until a test had to be widened or narrowed.</summary>
    public bool IsExact { get; private set; } = true;

    /// <summary>The conditions of a filter, or of none.</summary>
    public static TranslatedFilter Translate(PortFilter? filter)
    {
        if (filter is null)
        {
            return new TranslatedFilter(new QdrantFilter(), IsExact: true);
        }

        var translator = new QdrantFilterTranslator();
        var condition = filter.Accept(translator);
        return new TranslatedFilter(new QdrantFilter { Must = { condition } }, translator.IsExact);
    }

    /// <summary>A condition no point meets.</summary>
    public static Condition Nothing() => HasId(Array.Empty<Guid>());

    /// <summary>A condition every point meets.</summary>
    public static Condition Everything() => Filter(new QdrantFilter());

    public Condition VisitAnd(AndFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var conjunction = new QdrantFilter();
        conjunction.Must.AddRange(filter.Operands.Select(operand => operand.Accept(this)));
        return Filter(conjunction);
    }

    public Condition VisitOr(OrFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.Operands.Count == 0)
        {
            return Nothing();
        }

        var disjunction = new QdrantFilter();
        disjunction.Should.AddRange(filter.Operands.Select(operand => operand.Accept(this)));
        return Filter(disjunction);
    }

    public Condition VisitNot(NotFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        _negated = !_negated;
        var operand = filter.Operand.Accept(this);
        _negated = !_negated;
        return Filter(new QdrantFilter { MustNot = { operand } });
    }

    public Condition VisitEquals(EqualsFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return Equal(Key(filter.Field), filter.Value) ?? Widened();
    }

    public Condition VisitIn(InFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.IsAlwaysFalse)
        {
            return Nothing();
        }

        var key = Key(filter.Field);
        var texts = filter.Values.Where(value => value.Kind == FilterValueKind.String).Select(value => Text(filter.Field, (string)value.Value!)).ToList();
        var disjunction = new QdrantFilter();
        if (texts.Count > 0)
        {
            disjunction.Should.Add(Match(key, texts));
        }

        foreach (var value in filter.Values.Where(value => value.Kind != FilterValueKind.String))
        {
            disjunction.Should.Add(Equal(key, value) ?? Widened());
        }

        return Filter(disjunction);
    }

    public Condition VisitRange(RangeFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var key = Key(filter.Field);
        var kinds = new[] { filter.From, filter.To }.Where(bound => bound is not null).Select(bound => bound!.Value.Kind).Distinct().ToList();
        if (kinds.Count == 0)
        {
            return Filter(new QdrantFilter { MustNot = { IsEmpty(key) } });
        }

        if (kinds.All(kind => kind is FilterValueKind.Integer or FilterValueKind.Number))
        {
            var range = new QdrantRange();
            if (filter.From is { } from)
            {
                if (filter.IncludeFrom)
                {
                    range.Gte = Number(from);
                }
                else
                {
                    range.Gt = Number(from);
                }
            }

            if (filter.To is { } to)
            {
                if (filter.IncludeTo)
                {
                    range.Lte = Number(to);
                }
                else
                {
                    range.Lt = Number(to);
                }
            }

            return Conditions.Range(key, range);
        }

        if (kinds.All(kind => kind == FilterValueKind.DateTime))
        {
            DateTime? Instant(FilterValue? bound) => bound is { } value ? ((DateTimeOffset)value.Value!).UtcDateTime : null;
            return DatetimeRange(
                key,
                lt: filter.IncludeTo ? null : Instant(filter.To),
                gt: filter.IncludeFrom ? null : Instant(filter.From),
                gte: filter.IncludeFrom ? Instant(filter.From) : null,
                lte: filter.IncludeTo ? Instant(filter.To) : null);
        }

        // A range over text, or over mixed kinds, is tested on the records read back.
        return Widened();
    }

    public Condition VisitContains(ContainsFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);

        // A scope id is stored in another spelling than the platform's, which a text test is written against.
        return PayloadCodec.IsScopeId(filter.Field) ? Widened() : MatchSubstring(Key(filter.Field), filter.Text);
    }

    public Condition VisitStartsWith(StartsWithFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return PayloadCodec.IsScopeId(filter.Field) ? Widened() : MatchPrefix(Key(filter.Field), filter.Text);
    }

    public Condition VisitEndsWith(EndsWithFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (PayloadCodec.IsScopeId(filter.Field))
        {
            return Widened();
        }

        // A text that ends with the suffix contains it: the substring selects a superset, and the records read back are tested again.
        IsExact = false;
        return _negated ? Nothing() : MatchSubstring(Key(filter.Field), filter.Text);
    }

    public Condition VisitExists(ExistsFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return Filter(new QdrantFilter { MustNot = { IsEmpty(Key(filter.Field)) } });
    }

    /// <summary>The payload key of a field: the same name, a nested field by its dotted path.</summary>
    public static string Key(string field) => field;

    private static Condition? Equal(string key, FilterValue value) => value.Kind switch
    {
        FilterValueKind.String => MatchKeyword(key, Text(key, (string)value.Value!)),
        FilterValueKind.Boolean => Match(key, (bool)value.Value!),
        FilterValueKind.Integer or FilterValueKind.Number => Conditions.Range(key, new QdrantRange { Gte = Number(value), Lte = Number(value) }),
        FilterValueKind.DateTime => DatetimeRange(key, gte: ((DateTimeOffset)value.Value!).UtcDateTime, lte: ((DateTimeOffset)value.Value!).UtcDateTime),
        FilterValueKind.Null => IsEmpty(key),
        _ => null,
    };

    // The scope ids are stored in one spelling; a filter on one, written as the platform writes the id (doc_ and 32
    // hexadecimal digits) or as a plain uuid, is compared in that spelling.
    private static string Text(string field, string text) =>
        PayloadCodec.IsScopeId(field) && PayloadCodec.ScopeId(field, text) is { } id ? PayloadCodec.Uuid(id) : text;

    private static double Number(FilterValue value) => Convert.ToDouble(value.Value, System.Globalization.CultureInfo.InvariantCulture);

    // A test Qdrant cannot run: everything where a superset is wanted, nothing under a negation.
    private Condition Widened()
    {
        IsExact = false;
        return _negated ? Nothing() : Everything();
    }
}
