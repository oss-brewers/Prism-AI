using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrismRag.AI.Canvas;

/// <summary>The operators of a condition (FR-AGT-015).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConditionOperator>))]
public enum ConditionOperator
{
    /// <summary>The values are equal.</summary>
    [JsonStringEnumMemberName("equals")]
    Equal = 0,

    /// <summary>The values are not equal.</summary>
    [JsonStringEnumMemberName("not_equals")]
    NotEqual = 1,

    /// <summary>The left value is greater.</summary>
    [JsonStringEnumMemberName("greater_than")]
    GreaterThan = 2,

    /// <summary>The left value is greater or equal.</summary>
    [JsonStringEnumMemberName("greater_than_or_equal")]
    GreaterThanOrEqual = 3,

    /// <summary>The left value is less.</summary>
    [JsonStringEnumMemberName("less_than")]
    LessThan = 4,

    /// <summary>The left value is less or equal.</summary>
    [JsonStringEnumMemberName("less_than_or_equal")]
    LessThanOrEqual = 5,

    /// <summary>The left text holds the right text, or the left array holds an element equal to the right value.</summary>
    [JsonStringEnumMemberName("contains")]
    Contains = 6,

    /// <summary>The opposite of <see cref="Contains"/>.</summary>
    [JsonStringEnumMemberName("not_contains")]
    NotContains = 7,

    /// <summary>The left text starts with the right text, or the left array's first element equals the right value.</summary>
    [JsonStringEnumMemberName("starts_with")]
    StartsWith = 8,

    /// <summary>The left text ends with the right text, or the left array's last element equals the right value.</summary>
    [JsonStringEnumMemberName("ends_with")]
    EndsWith = 9,

    /// <summary>The left value is null, empty text, an empty array or an empty object.</summary>
    [JsonStringEnumMemberName("is_empty")]
    IsEmpty = 10,

    /// <summary>The opposite of <see cref="IsEmpty"/>.</summary>
    [JsonStringEnumMemberName("not_empty")]
    NotEmpty = 11,
}

/// <summary>How the conditions of a group combine.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConditionLogic>))]
public enum ConditionLogic
{
    /// <summary>Every condition holds.</summary>
    [JsonStringEnumMemberName("and")]
    And = 0,

    /// <summary>At least one condition holds.</summary>
    [JsonStringEnumMemberName("or")]
    Or = 1,
}

/// <summary>A condition, or a group of them.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind", IgnoreUnrecognizedTypeDiscriminators = false, UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(Condition), "condition")]
[JsonDerivedType(typeof(ConditionGroup), "group")]
public abstract record ConditionNode;

/// <summary>One comparison: a value, usually a reference, against another.</summary>
/// <param name="Left">The value compared: a reference such as <c>{{sys.query}}</c>, or a literal.</param>
/// <param name="Operator">The comparison.</param>
/// <param name="Right">The value compared with; none for <see cref="ConditionOperator.IsEmpty"/> and <see cref="ConditionOperator.NotEmpty"/>. Text may hold references.</param>
public sealed record Condition(JsonElement Left, ConditionOperator Operator, JsonElement? Right = null) : ConditionNode;

/// <summary>Conditions combined with AND or OR; a group may hold groups.</summary>
/// <param name="Logic">How they combine.</param>
/// <param name="Conditions">The conditions.</param>
public sealed record ConditionGroup(ConditionLogic Logic, IReadOnlyList<ConditionNode> Conditions) : ConditionNode;

/// <summary>
/// Evaluates the conditions of Switch and of loop ends (FR-AGT-015) over typed values. The coercion rules: for equality,
/// a number and text that reads as a number compare as numbers, and a boolean and the text <c>true</c> or <c>false</c> as
/// booleans, while two texts compare as text; for order, two values that read as numbers compare as numbers, two texts
/// ordinally, and anything else is unordered, so that every ordering comparison of it is false. Null equals only null and
/// is empty, as are empty text, arrays and objects.
/// </summary>
public static class ConditionEvaluator
{
    /// <summary>Whether a comparison of two resolved values holds.</summary>
    public static bool Evaluate(JsonElement left, ConditionOperator op, JsonElement? right = null)
    {
        var other = right ?? default;
        return op switch
        {
            ConditionOperator.IsEmpty => IsEmpty(left),
            ConditionOperator.NotEmpty => !IsEmpty(left),
            ConditionOperator.Equal => AreEqual(left, other),
            ConditionOperator.NotEqual => !AreEqual(left, other),
            ConditionOperator.GreaterThan => Compare(left, other) is > 0,
            ConditionOperator.GreaterThanOrEqual => Compare(left, other) is >= 0,
            ConditionOperator.LessThan => Compare(left, other) is < 0,
            ConditionOperator.LessThanOrEqual => Compare(left, other) is <= 0,
            ConditionOperator.Contains => Contains(left, other),
            ConditionOperator.NotContains => !Contains(left, other),
            ConditionOperator.StartsWith => Edge(left, other, first: true),
            ConditionOperator.EndsWith => Edge(left, other, first: false),
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, "The operator is not known."),
        };
    }

    /// <summary>Whether a condition or group holds, its values resolved by the function given.</summary>
    /// <param name="node">The condition or group.</param>
    /// <param name="resolve">Resolves a value of a condition: a reference to its value, text with references to the rendered text, a literal to itself.</param>
    /// <param name="cancellationToken">Cancels the evaluation.</param>
    public static async ValueTask<bool> EvaluateAsync(ConditionNode node, Func<JsonElement, CancellationToken, ValueTask<JsonElement>> resolve, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(resolve);
        switch (node)
        {
            case Condition condition:
                var left = await resolve(condition.Left, cancellationToken).ConfigureAwait(false);
                JsonElement? right = condition.Right is { } value ? await resolve(value, cancellationToken).ConfigureAwait(false) : null;
                return Evaluate(left, condition.Operator, right);
            case ConditionGroup { Logic: ConditionLogic.And } group:
                foreach (var child in group.Conditions)
                {
                    if (!await EvaluateAsync(child, resolve, cancellationToken).ConfigureAwait(false))
                    {
                        return false;
                    }
                }

                return true;
            case ConditionGroup group:
                foreach (var child in group.Conditions)
                {
                    if (await EvaluateAsync(child, resolve, cancellationToken).ConfigureAwait(false))
                    {
                        return true;
                    }
                }

                return false;
            default:
                throw new ArgumentException($"The condition node {node.GetType().Name} is not known.", nameof(node));
        }
    }

    /// <summary>True for null, a missing value, empty text, an empty array and an empty object.</summary>
    public static bool IsEmpty(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => true,
        JsonValueKind.String => value.GetString()!.Length == 0,
        JsonValueKind.Array => value.GetArrayLength() == 0,
        JsonValueKind.Object => !value.EnumerateObject().Any(),
        _ => false,
    };

    /// <summary>Whether two values are equal under the coercion rules.</summary>
    public static bool AreEqual(JsonElement left, JsonElement right)
    {
        if (IsNull(left) || IsNull(right))
        {
            return IsNull(left) && IsNull(right);
        }

        // Text is read as a number or a boolean only against a value that is one: two texts compare as text.
        if ((left.ValueKind == JsonValueKind.Number || right.ValueKind == JsonValueKind.Number) && Number(left) is { } a && Number(right) is { } b)
        {
            return CompareNumbers(a, b) == 0;
        }

        if ((left.ValueKind is JsonValueKind.True or JsonValueKind.False || right.ValueKind is JsonValueKind.True or JsonValueKind.False) && Boolean(left) is { } x && Boolean(right) is { } y)
        {
            return x == y;
        }

        if (left.ValueKind == JsonValueKind.String && right.ValueKind == JsonValueKind.String)
        {
            return string.Equals(left.GetString(), right.GetString(), StringComparison.Ordinal);
        }

        return left.ValueKind == right.ValueKind && left.ValueKind is JsonValueKind.Array or JsonValueKind.Object && JsonElement.DeepEquals(left, right);
    }

    // The order of two values, or null when they cannot be ordered.
    private static int? Compare(JsonElement left, JsonElement right)
    {
        if (Number(left) is { } a && Number(right) is { } b)
        {
            return CompareNumbers(a, b);
        }

        if (left.ValueKind == JsonValueKind.String && right.ValueKind == JsonValueKind.String)
        {
            return Math.Sign(string.CompareOrdinal(left.GetString(), right.GetString()));
        }

        return null;
    }

    private static bool Contains(JsonElement left, JsonElement right) => left.ValueKind switch
    {
        JsonValueKind.String => Text(right) is { } part && left.GetString()!.Contains(part, StringComparison.Ordinal),
        JsonValueKind.Array => left.EnumerateArray().Any(item => AreEqual(item, right)),
        JsonValueKind.Object => Text(right) is { } key && left.TryGetProperty(key, out _),
        _ => false,
    };

    private static bool Edge(JsonElement left, JsonElement right, bool first)
    {
        if (left.ValueKind == JsonValueKind.String)
        {
            return Text(right) is { } part && (first ? left.GetString()!.StartsWith(part, StringComparison.Ordinal) : left.GetString()!.EndsWith(part, StringComparison.Ordinal));
        }

        if (left.ValueKind == JsonValueKind.Array && left.GetArrayLength() > 0)
        {
            return AreEqual(left[first ? 0 : left.GetArrayLength() - 1], right);
        }

        return false;
    }

    private static bool IsNull(JsonElement value) => value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;

    // A number, or text that reads as one: exactly as a decimal when it fits one, and as a double besides, for the
    // numbers a decimal cannot hold.
    private static (decimal? Exact, double Approximate)? Number(JsonElement value)
    {
        string? text = value.ValueKind switch
        {
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.String => value.GetString(),
            _ => null,
        };
        if (text is null || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var approximate) || !double.IsFinite(approximate))
        {
            return null;
        }

        return (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact) ? exact : null, approximate);
    }

    private static int CompareNumbers((decimal? Exact, double Approximate) left, (decimal? Exact, double Approximate) right) =>
        left.Exact is { } a && right.Exact is { } b ? a.CompareTo(b) : left.Approximate.CompareTo(right.Approximate);

    private static bool? Boolean(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String when string.Equals(value.GetString(), "true", StringComparison.OrdinalIgnoreCase) => true,
        JsonValueKind.String when string.Equals(value.GetString(), "false", StringComparison.OrdinalIgnoreCase) => false,
        _ => null,
    };

    // The text of a value for a text comparison: text itself, or a number or boolean as JSON writes it.
    private static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        _ => null,
    };
}
