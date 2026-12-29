using System.Text.Json;
using Prism.Studio.Canvas.References;

namespace Prism.Studio.Canvas.Tests.References;

/// <summary>
/// The coercion rules of a Condition's comparisons (FR-AGT-012): what is empty, when text reads as a number or a
/// boolean, how arrays and objects compare and contain, and that values of kinds that do not compare never match.
/// </summary>
public sealed class ConditionCoercionTests
{
    private static JsonElement Json(string text) => JsonElement.Parse(text).Clone();

    [Theory]
    [InlineData("null", true)]
    [InlineData("\"\"", true)]
    [InlineData("[]", true)]
    [InlineData("{}", true)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("\" \"", false)]
    [InlineData("[0]", false)]
    [InlineData("{\"a\":null}", false)]
    public void What_is_empty(string value, bool empty)
    {
        RuleComparisons.IsEmpty(Json(value)).Should().Be(empty);
        RuleEvaluator.Compare(Json(value), "is_not_empty", default).Should().Be(!empty);
        RuleComparisons.IsEmpty(default).Should().BeTrue("a missing value is empty");
    }

    [Theory]
    [InlineData("null", "null", true)]
    [InlineData("null", "0", false)]
    [InlineData("\"7\"", "7.0", true)]
    [InlineData("\"seven\"", "7", false)]
    [InlineData("\"TRUE\"", "true", true)]
    [InlineData("\"False\"", "false", true)]
    [InlineData("\"yes\"", "true", false)]
    [InlineData("\"7\"", "\"7.0\"", false)]
    [InlineData("[1,{\"a\":2}]", "[1,{\"a\":2}]", true)]
    [InlineData("{\"a\":1}", "{\"a\":2}", false)]
    [InlineData("[1]", "{\"0\":1}", false)]
    [InlineData("true", "1", false)]
    public void Equality__reads_text_as_a_number_or_boolean_only_against_one(string left, string right, bool equal)
    {
        RuleComparisons.AreEqual(Json(left), Json(right)).Should().Be(equal);
        RuleEvaluator.Compare(Json(left), "not_equals", Json(right)).Should().Be(!equal);
    }

    [Theory]
    [InlineData("\"b\"", "gt", "\"a\"", true)]
    [InlineData("\"10\"", "lt", "9", false)]
    [InlineData("1e400", "gt", "1", false)]
    [InlineData("79228162514264337593543950336", "gt", "1", true)]
    [InlineData("true", "gte", "true", false)]
    [InlineData("[1]", "lte", "[1]", false)]
    public void Order__is_of_numbers_or_of_texts_and_nothing_else(string left, string op, string right, bool result) =>
        RuleEvaluator.Compare(Json(left), op, Json(right)).Should().Be(result);

    [Theory]
    [InlineData("\"order 42\"", "42", true)]
    [InlineData("\"order 42\"", "{}", false)]
    [InlineData("[\"a\",2]", "\"2\"", true)]
    [InlineData("{\"vip\":true}", "\"vip\"", true)]
    [InlineData("{\"vip\":true}", "[\"vip\"]", false)]
    [InlineData("{\"true\":1}", "true", true)]
    [InlineData("42", "4", false)]
    public void Contains__reads_text_arrays_and_object_keys(string left, string right, bool result)
    {
        RuleEvaluator.Compare(Json(left), "contains", Json(right)).Should().Be(result);
        RuleEvaluator.Compare(Json(left), "not_contains", Json(right)).Should().Be(!result);
    }

    [Theory]
    [InlineData("\"gold tier\"", "starts_with", "\"gold\"", true)]
    [InlineData("\"gold tier\"", "ends_with", "null", false)]
    [InlineData("[1,2,3]", "starts_with", "1", true)]
    [InlineData("[1,2,3]", "ends_with", "\"3\"", true)]
    [InlineData("[]", "ends_with", "3", false)]
    [InlineData("{\"a\":1}", "starts_with", "\"a\"", false)]
    public void Starts_and_ends_with__read_text_and_the_ends_of_an_array(string left, string op, string right, bool result) =>
        RuleEvaluator.Compare(Json(left), op, Json(right)).Should().Be(result);
}
