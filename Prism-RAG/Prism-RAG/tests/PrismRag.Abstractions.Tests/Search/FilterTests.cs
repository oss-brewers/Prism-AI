using System.Text.Json;
using PrismRag.Abstractions.Search;

namespace PrismRag.Abstractions.Tests.Search;

public sealed class FilterTests
{
    private static readonly DateTimeOffset _instant = new(2026, 11, 24, 9, 30, 0, TimeSpan.Zero);

    public static TheoryData<string> EveryNodeType => [.. EveryNode().Select(entry => entry.Name)];

    [Fact]
    public void Fluent_methods__compose_and_or_and_not__into_the_expected_tree()
    {
        var english = Filter.Eq("lang", "en");
        var recent = Filter.Range("updated_at", from: _instant);
        var tagged = Filter.Exists("tags");

        var filter = english.AndAlso(recent).OrElse(tagged).Negate();

        var not = filter.Should().BeOfType<NotFilter>().Subject;
        var or = not.Operand.Should().BeOfType<OrFilter>().Subject;
        or.Operands.Should().HaveCount(2);
        or.Operands[0].Should().BeOfType<AndFilter>().Which.Operands.Should().Equal(english, recent);
        or.Operands[1].Should().Be(tagged);
    }

    [Fact]
    public void Factory_methods__build_the_same_tree_as_the_fluent_methods()
    {
        var left = Filter.Eq("a", 1);
        var right = Filter.Eq("b", 2);

        Filter.And(left, right).Should().Be(left.AndAlso(right));
        Filter.Or(left, right).Should().Be(left.OrElse(right));
        Filter.Not(left).Should().Be(left.Negate());
    }

    [Fact]
    public void Equals__two_trees_with_the_same_nodes__are_equal_and_hash_alike()
    {
        var first = Filter.And(Filter.Eq("kind", "chunk"), Filter.In("tags", "a", "b"), Filter.Or(Filter.Exists("title")));
        var second = Filter.And(Filter.Eq("kind", "chunk"), Filter.In("tags", "a", "b"), Filter.Or(Filter.Exists("title")));

        first.Should().Be(second);
        first.GetHashCode().Should().Be(second.GetHashCode());
    }

    [Fact]
    public void Equals__trees_that_differ_in_a_value_an_order_or_a_node_type__are_not_equal()
    {
        var filter = Filter.And(Filter.Eq("kind", "chunk"), Filter.In("tags", "a", "b"));

        filter.Should().NotBe(Filter.And(Filter.Eq("kind", "table"), Filter.In("tags", "a", "b")));
        filter.Should().NotBe(Filter.And(Filter.In("tags", "a", "b"), Filter.Eq("kind", "chunk")));
        filter.Should().NotBe(Filter.Or(Filter.Eq("kind", "chunk"), Filter.In("tags", "a", "b")));
        Filter.In("tags", "a", "b").Should().NotBe(Filter.In("tags", "b", "a"));
        Filter.In("tags", "a").Should().NotBe(Filter.In("labels", "a"));
        Filter.Eq("n", 1).Should().NotBe(Filter.Eq("n", 1.0));
    }

    [Fact]
    public void Accept__a_tree_with_every_node_type__visits_each_of_them()
    {
        var tree = Filter.And([.. EveryNode().Select(entry => entry.Filter)]);

        var visited = tree.Accept(new NameCollector());

        visited.Should().Contain(["and", "or", "not", "eq", "in", "range", "contains", "startsWith", "endsWith", "exists"]);
    }

    [Fact]
    public void In__without_values__is_always_false()
    {
        var empty = Filter.In("tags").Should().BeOfType<InFilter>().Subject;
        var one = Filter.In("tags", "a").Should().BeOfType<InFilter>().Subject;

        empty.IsAlwaysFalse.Should().BeTrue();
        one.IsAlwaysFalse.Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(EveryNodeType))]
    public void Json__every_node_type__round_trips(string name)
    {
        var filter = EveryNode().Single(entry => entry.Name == name).Filter;

        var json = FilterSerializer.Serialize(filter);
        var back = FilterSerializer.Deserialize(json);

        json.Should().Contain($"\"op\":\"{name}\"");
        back.Should().Be(filter);
    }

    [Fact]
    public void Json__an_equality_test__has_the_documented_form()
    {
        FilterSerializer.Serialize(Filter.Eq("lang", "en")).Should().Be("""{"op":"eq","field":"lang","value":"en"}""");
    }

    [Fact]
    public void Json__values_of_every_kind__keep_their_kind()
    {
        var filter = Filter.In("f", "text", 42, 2.0, 0.25, true, false, _instant, FilterValue.Null);

        var back = (InFilter)FilterSerializer.Deserialize(FilterSerializer.Serialize(filter));

        back.Values.Select(value => value.Kind).Should().Equal(
            FilterValueKind.String,
            FilterValueKind.Integer,
            FilterValueKind.Number,
            FilterValueKind.Number,
            FilterValueKind.Boolean,
            FilterValueKind.Boolean,
            FilterValueKind.DateTime,
            FilterValueKind.Null);
        back.Should().Be(filter);
    }

    [Theory]
    [InlineData("""{"op":"near","field":"f"}""")]
    [InlineData("""{"field":"f","value":1}""")]
    [InlineData("""{"op":"eq","field":"","value":1}""")]
    [InlineData("""{"op":"eq","field":"f","value":[1]}""")]
    [InlineData("""{"op":"eq","field":"f","value":{}}""")]
    [InlineData("""{"op":"eq","field":"f","value":{"when":"2026-01-01T00:00:00Z"}}""")]
    [InlineData("""{"op":"eq","field":"f","value":{"date":"2026-01-01T00:00:00Z","more":1}}""")]
    [InlineData("null")]
    public void Deserialize__text_that_is_not_a_filter__fails_with_a_json_error(string json)
    {
        var act = () => FilterSerializer.Deserialize(json);

        act.Should().Throw<JsonException>();
    }

    [Fact]
    public void Serialize__a_number_json_cannot_hold__fails_with_a_json_error()
    {
        var act = () => FilterSerializer.Serialize(Filter.Eq("f", double.NaN));

        act.Should().Throw<JsonException>().WithMessage("*NaN*");
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Factory_methods__an_empty_field_name__is_refused(string field)
    {
        var acts = new Func<Filter>[]
        {
            () => Filter.Eq(field, 1),
            () => Filter.In(field, 1),
            () => Filter.Range(field, 1, 2),
            () => Filter.Contains(field, "x"),
            () => Filter.StartsWith(field, "x"),
            () => Filter.EndsWith(field, "x"),
            () => Filter.Exists(field),
        };

        foreach (var act in acts)
        {
            act.Should().Throw<ArgumentException>();
        }
    }

    [Fact]
    public void FilterValue__wraps_each_kind_and_prints_it_invariantly()
    {
        FilterValue text = "abc";
        FilterValue missing = (string?)null;
        FilterValue number = 1.5;
        FilterValue instant = new DateTimeOffset(2026, 11, 24, 10, 30, 0, TimeSpan.FromHours(1));

        text.Kind.Should().Be(FilterValueKind.String);
        text.Value.Should().Be("abc");
        text.ToString().Should().Be("abc");
        missing.Should().Be(FilterValue.Null);
        missing.ToString().Should().Be("null");
        number.ToString().Should().Be("1.5");
        instant.Value.Should().Be(_instant, "an instant is normalised to UTC");
        ((FilterValue)7).Should().Be((FilterValue)7L);
    }

    private static IEnumerable<(string Name, Filter Filter)> EveryNode() =>
    [
        ("and", Filter.And(Filter.Eq("a", 1), Filter.Eq("b", "two"))),
        ("or", Filter.Or(Filter.Exists("a"), Filter.Exists("b"))),
        ("not", Filter.Not(Filter.Exists("a"))),
        ("eq", Filter.Eq("available", true)),
        ("in", Filter.In("kind", "chunk", "table")),
        ("range", Filter.Range("updated_at", _instant, _instant.AddDays(1), includeFrom: true, includeTo: false)),
        ("contains", Filter.Contains("title", "report")),
        ("startsWith", Filter.StartsWith("source_url", "https://")),
        ("endsWith", Filter.EndsWith("title", ".pdf")),
        ("exists", Filter.Exists("image_ref")),
    ];

    private sealed class NameCollector : IFilterVisitor<IReadOnlyList<string>>
    {
        public IReadOnlyList<string> VisitAnd(AndFilter filter) => ["and", .. filter.Operands.SelectMany(operand => operand.Accept(this))];

        public IReadOnlyList<string> VisitOr(OrFilter filter) => ["or", .. filter.Operands.SelectMany(operand => operand.Accept(this))];

        public IReadOnlyList<string> VisitNot(NotFilter filter) => ["not", .. filter.Operand.Accept(this)];

        public IReadOnlyList<string> VisitEquals(EqualsFilter filter) => ["eq"];

        public IReadOnlyList<string> VisitIn(InFilter filter) => ["in"];

        public IReadOnlyList<string> VisitRange(RangeFilter filter) => ["range"];

        public IReadOnlyList<string> VisitContains(ContainsFilter filter) => ["contains"];

        public IReadOnlyList<string> VisitStartsWith(StartsWithFilter filter) => ["startsWith"];

        public IReadOnlyList<string> VisitEndsWith(EndsWithFilter filter) => ["endsWith"];

        public IReadOnlyList<string> VisitExists(ExistsFilter filter) => ["exists"];
    }
}
