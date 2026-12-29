using System.Diagnostics;
using System.Text.Json;
using Prism.Studio.Canvas.References;

namespace Prism.Studio.Canvas.Tests.References;

/// <summary>The rule checker (T5.4): the operator table, nesting of 4, 50 leaves, a pattern that compiles, operands of the types their
/// operator takes.</summary>
public sealed class RuleCheckerTests
{
    private static IReadOnlyList<RuleProblem> Check(string rule, Func<VariableReference, string>? typeOf = null) => RuleChecker.Check(JsonElement.Parse(rule), typeOf);

    [Theory]
    [InlineData("""{"left":"{{a.queue}}","operator":"equals","right":"billing"}""")]
    [InlineData("""{"all":[{"left":"{{a.queue}}","operator":"equals","right":"billing"},{"any":[{"left":"{{sys.files}}","operator":"is_not_empty"},{"left":"{{conv.priority}}","operator":"gte","right":3}]}]}""")]
    [InlineData("""{"left":"{{a.when}}","operator":"lt","right":"2026-12-27"}""")]
    [InlineData("""{"left":"{{a.tags}}","operator":"contains","right":"vip"}""")]
    [InlineData("""{"left":"{{a.name}}","operator":"matches","right":"^[A-Z][a-z]+$","ignoreCase":true}""")]
    [InlineData("""{"left":"{{a.tier}}","operator":"in","right":["gold","silver"]}""")]
    [InlineData("""{"left":"text with {{a.x}}","operator":"starts_with","right":"text"}""")]
    [InlineData("""{"left":3,"operator":"equals","right":"3"}""")]
    public void A_well_formed_rule_has_no_fault(string rule)
    {
        Check(rule).Should().BeEmpty();
    }

    public static TheoryData<string, string, string> Faults => new()
    {
        { "[]", "", "is an object" },
        { """{"all":[]}""", "/all", "at least one" },
        { """{"all":{}}""", "/all", "at least one" },
        { """{"all":[{"left":1,"operator":"is_empty"}],"any":[]}""", "", "not both" },
        { """{"operator":"is_empty"}""", "", "left value" },
        { """{"left":1}""", "/operator", "operator is one of" },
        { """{"left":1,"operator":"about","right":2}""", "/operator", "operator is one of" },
        { """{"left":1,"operator":"equals"}""", "/right", "compares with a right value" },
        { """{"left":1,"operator":"is_empty","right":2}""", "/right", "takes no right value" },
        { """{"left":"x","operator":"equals","right":"x","ignoreCase":"yes"}""", "/ignoreCase", "true or false" },
        { """{"left":"x","operator":"matches","right":"(unclosed"}""", "/right", "does not compile" },
        { """{"left":true,"operator":"gt","right":1}""", "/left", "compares number or string" },
        { """{"left":[1],"operator":"starts_with","right":"a"}""", "/left", "compares string" },
        { """{"left":"a","operator":"in","right":"abc"}""", "/right", "looks in an array" },
        { """{"left":"a","operator":"ends_with","right":3}""", "/right", "takes text on the right" },
        { """{"left":3,"operator":"equals","right":[3]}""", "/right", "values of one type" },
        { """{"any":[{"all":[{"any":[{"all":[{"any":[{"left":1,"operator":"is_empty"}]}]}]}]}]}""", "/any/0/all/0/any/0/all/0", "nest at most 4" },
    };

    [Theory]
    [MemberData(nameof(Faults))]
    public void A_fault_is_reported_at_its_place(string rule, string pointer, string message)
    {
        Check(rule).Should().Contain(p => p.Pointer == pointer && p.Message.Contains(message));
        RuleChecker.Read(JsonElement.Parse(rule)).Should().BeNull();
    }

    [Fact]
    public void A_rule_has_at_most_fifty_leaves()
    {
        string Leaves(int n) => "{\"all\":[" + string.Join(",", Enumerable.Repeat("""{"left":1,"operator":"is_empty"}""", n)) + "]}";

        Check(Leaves(50)).Should().BeEmpty();
        Check(Leaves(51)).Should().ContainSingle().Which.Message.Should().Contain("at most 50");
    }

    [Fact]
    public void A_references_type_decides_whether_its_operator_fits()
    {
        string TypeOf(VariableReference r) => r.Root switch { "n" => "number", "t" => "string", "b" => "boolean", _ => "any" };

        Check("""{"left":"{{b.x}}","operator":"gt","right":1}""", TypeOf).Should().ContainSingle(p => p.Pointer == "/left");
        Check("""{"left":"{{n.x}}","operator":"gt","right":1}""", TypeOf).Should().BeEmpty();
        Check("""{"left":"{{n.x}}","operator":"contains","right":"1"}""", TypeOf).Should().ContainSingle(p => p.Pointer == "/left");
        Check("""{"left":"{{t.x}}","operator":"in","right":"{{n.list}}"}""", TypeOf).Should().ContainSingle(p => p.Pointer == "/right");
        Check("""{"left":"{{u.x}}","operator":"starts_with","right":"{{u.y}}"}""", TypeOf).Should().BeEmpty("what cannot be checked is accepted");
        Check("""{"left":"{{n.x}}","operator":"equals","right":"7"}""", TypeOf).Should().BeEmpty("text a number is read from compares with a number");
        Check("""{"left":"{{t.x}}","operator":"matches","right":"{{t.pattern}}"}""", TypeOf).Should().BeEmpty("a pattern that is a reference is compiled when it is known");
    }
}

/// <summary>The rule evaluator (T5.4): each operator with each operand type, ignoring case, and a pattern that runs too long.</summary>
public sealed class RuleEvaluatorTests
{
    private static bool Compare(string left, string op, string? right = null, bool ignoreCase = false) =>
        RuleEvaluator.Compare(JsonElement.Parse(left), op, right is null ? default : JsonElement.Parse(right), ignoreCase);

    [Theory]
    [InlineData("\"gold\"", "equals", "\"gold\"", true)]
    [InlineData("3", "equals", "\"3.0\"", true)]
    [InlineData("true", "equals", "\"TRUE\"", true)]
    [InlineData("[1,2]", "equals", "[1,2]", true)]
    [InlineData("{\"a\":1}", "not_equals", "{\"a\":2}", true)]
    [InlineData("null", "equals", "null", true)]
    [InlineData("10", "gt", "9", true)]
    [InlineData("\"10\"", "gt", "9", true)]
    [InlineData("\"b\"", "gt", "\"a\"", true)]
    [InlineData("\"2026-12-27\"", "gt", "\"2026-01-31T23:00:00Z\"", true)]
    [InlineData("\"2026-02-01\"", "lt", "\"2026-10-01\"", true)]
    [InlineData("\"2026-12-27\"", "gte", "\"2026-12-27T00:00:00Z\"", true)]
    [InlineData("5", "lte", "5", true)]
    [InlineData("true", "gt", "false", false)]
    [InlineData("\"refund please\"", "contains", "\"refund\"", true)]
    [InlineData("[\"a\",3]", "contains", "\"3\"", true)]
    [InlineData("{\"vip\":true}", "contains", "\"vip\"", true)]
    [InlineData("\"abc\"", "not_contains", "\"z\"", true)]
    [InlineData("\"invoice 42\"", "starts_with", "\"invoice\"", true)]
    [InlineData("[1,2,3]", "ends_with", "3", true)]
    [InlineData("\"gold\"", "in", "[\"gold\",\"silver\"]", true)]
    [InlineData("2", "in", "[1,\"2\"]", true)]
    [InlineData("\"bronze\"", "not_in", "[\"gold\"]", true)]
    [InlineData("\"x\"", "in", "\"x\"", false)]
    [InlineData("\"Order 17\"", "matches", "\"^Order \\\\d+$\"", true)]
    [InlineData("17", "matches", "\"^\\\\d+$\"", true)]
    [InlineData("[1]", "matches", "\".*\"", false)]
    [InlineData("\"\"", "is_empty", null, true)]
    [InlineData("[]", "is_not_empty", null, false)]
    [InlineData("0", "is_not_empty", null, true)]
    public void Each_operator_compares_as_l03_has_it(string left, string op, string? right, bool expected)
    {
        Compare(left, op, right).Should().Be(expected);
    }

    [Theory]
    [InlineData("equals", "\"GOLD\"", "\"gold\"")]
    [InlineData("contains", "\"A Refund\"", "\"refund\"")]
    [InlineData("starts_with", "\"INVOICE 4\"", "\"invoice\"")]
    [InlineData("ends_with", "\"report.PDF\"", "\".pdf\"")]
    [InlineData("in", "\"Gold\"", "[\"gold\"]")]
    [InlineData("matches", "\"ABC\"", "\"^abc$\"")]
    public void Ignoring_case_compares_text_without_regard_to_it(string op, string left, string right)
    {
        Compare(left, op, right).Should().BeFalse("comparison is case-sensitive by default");
        Compare(left, op, right, ignoreCase: true).Should().BeTrue();
    }

    [Fact]
    public void A_catastrophic_pattern_ends_at_its_time_limit_and_does_not_match()
    {
        var watch = Stopwatch.StartNew();

        var matched = Compare("\"" + new string('a', 40) + "!\"", "matches", "\"^(a+)+$\"");

        matched.Should().BeFalse();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5), "the pattern stops at its limit of 100 ms");
        RuleChecker.PatternTimeLimit.Should().Be(TimeSpan.FromMilliseconds(100));
        Compare("\"x\"", "matches", "\"(bad\"").Should().BeFalse("a pattern that does not compile never matches");
    }

    [Fact]
    public void A_rule_read_from_json_evaluates_with_resolved_references()
    {
        var rule = RuleChecker.Read(JsonElement.Parse("""{"all":[{"left":"{{triage.queue}}","operator":"equals","right":"billing"},{"any":[{"left":"{{sys.files}}","operator":"is_not_empty"},{"left":"{{conv.priority}}","operator":"gte","right":3}]}]}"""))!;
        var values = new Dictionary<string, JsonElement>
        {
            ["{{triage.queue}}"] = JsonElement.Parse("\"billing\""),
            ["{{sys.files}}"] = JsonElement.Parse("[]"),
            ["{{conv.priority}}"] = JsonElement.Parse("4"),
        };

        JsonElement Resolve(JsonElement v) => v.ValueKind == JsonValueKind.String && values.TryGetValue(v.GetString()!, out var found) ? found : v;

        RuleEvaluator.Evaluate(rule, Resolve).Should().BeTrue();
        values["{{conv.priority}}"] = JsonElement.Parse("2");
        RuleEvaluator.Evaluate(rule, Resolve).Should().BeFalse();
    }
}
