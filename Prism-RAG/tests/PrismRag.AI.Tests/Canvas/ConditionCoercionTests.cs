using System.Text.Json;
using PrismRag.AI.Canvas;

namespace PrismRag.AI.Tests.Canvas;

/// <summary>
/// The coercion rules of a Condition's comparisons (FR-AGT-012): what is empty, when text reads as a number or a
/// boolean, how arrays and objects compare and contain, and that values of kinds that do not compare never match.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ConditionCoercionTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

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
        ConditionEvaluator.IsEmpty(Json(value)).Should().Be(empty);
        ConditionEvaluator.Evaluate(Json(value), ConditionOperator.NotEmpty).Should().Be(!empty);
        ConditionEvaluator.IsEmpty(default).Should().BeTrue("a missing value is empty");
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
        ConditionEvaluator.AreEqual(Json(left), Json(right)).Should().Be(equal);
        ConditionEvaluator.Evaluate(Json(left), ConditionOperator.NotEqual, Json(right)).Should().Be(!equal);
    }

    [Theory]
    [InlineData("\"b\"", ConditionOperator.GreaterThan, "\"a\"", true)]
    [InlineData("\"10\"", ConditionOperator.LessThan, "9", false)]
    [InlineData("1e400", ConditionOperator.GreaterThan, "1", false)]
    [InlineData("79228162514264337593543950336", ConditionOperator.GreaterThan, "1", true)]
    [InlineData("true", ConditionOperator.GreaterThanOrEqual, "true", false)]
    [InlineData("[1]", ConditionOperator.LessThanOrEqual, "[1]", false)]
    public void Order__is_of_numbers_or_of_texts_and_nothing_else(string left, ConditionOperator op, string right, bool result) =>
        ConditionEvaluator.Evaluate(Json(left), op, Json(right)).Should().Be(result);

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
        ConditionEvaluator.Evaluate(Json(left), ConditionOperator.Contains, Json(right)).Should().Be(result);
        ConditionEvaluator.Evaluate(Json(left), ConditionOperator.NotContains, Json(right)).Should().Be(!result);
    }

    [Theory]
    [InlineData("\"gold tier\"", ConditionOperator.StartsWith, "\"gold\"", true)]
    [InlineData("\"gold tier\"", ConditionOperator.EndsWith, "null", false)]
    [InlineData("[1,2,3]", ConditionOperator.StartsWith, "1", true)]
    [InlineData("[1,2,3]", ConditionOperator.EndsWith, "\"3\"", true)]
    [InlineData("[]", ConditionOperator.EndsWith, "3", false)]
    [InlineData("{\"a\":1}", ConditionOperator.StartsWith, "\"a\"", false)]
    public void Starts_and_ends_with__read_text_and_the_ends_of_an_array(string left, ConditionOperator op, string right, bool result) =>
        ConditionEvaluator.Evaluate(Json(left), op, Json(right)).Should().Be(result);
}
