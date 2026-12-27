using System.Globalization;
using System.Text.Json;

namespace Prism.Studio.Canvas.References;

/// <summary>
/// The comparisons of a rule's leaves (moved from <c>ConditionEvaluator</c>, whose semantics they keep; L03, section 2.5). For equality, a
/// number and text that reads as a number compare as numbers, and a boolean and the text <c>true</c> or <c>false</c> as booleans, while two
/// texts compare as text; for order, two values that read as numbers compare as numbers, two texts that read as dates as dates, two other
/// texts ordinally, and anything else is unordered, so that every ordering comparison of it is false. Null equals only null and is empty, as
/// are empty text, arrays and objects. Text compares ordinally, ignoring case when the leaf asks.
/// </summary>
internal static class RuleComparisons
{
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
    public static bool AreEqual(JsonElement left, JsonElement right, StringComparison comparison = StringComparison.Ordinal)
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
            return string.Equals(left.GetString(), right.GetString(), comparison);
        }

        return left.ValueKind == right.ValueKind && left.ValueKind is JsonValueKind.Array or JsonValueKind.Object && JsonElement.DeepEquals(left, right);
    }

    /// <summary>The order of two values, or null when they cannot be ordered.</summary>
    public static int? Compare(JsonElement left, JsonElement right, StringComparison comparison = StringComparison.Ordinal)
    {
        if (Number(left) is { } a && Number(right) is { } b)
        {
            return CompareNumbers(a, b);
        }

        if (left.ValueKind == JsonValueKind.String && right.ValueKind == JsonValueKind.String)
        {
            var l = left.GetString()!;
            var r = right.GetString()!;
            if (Date(l) is { } dl && Date(r) is { } dr)
            {
                return dl.CompareTo(dr);
            }

            return Math.Sign(string.Compare(l, r, comparison));
        }

        return null;
    }

    /// <summary>The left text holds the right text, the left array an element equal to the right value, or the left object a member of that
    /// name.</summary>
    public static bool Contains(JsonElement left, JsonElement right, StringComparison comparison = StringComparison.Ordinal) => left.ValueKind switch
    {
        JsonValueKind.String => Text(right) is { } part && left.GetString()!.Contains(part, comparison),
        JsonValueKind.Array => left.EnumerateArray().Any(item => AreEqual(item, right, comparison)),
        JsonValueKind.Object => Text(right) is { } key && left.EnumerateObject().Any(p => string.Equals(p.Name, key, comparison)),
        _ => false,
    };

    /// <summary>The left text starts or ends with the right, or the left array's first or last element equals it.</summary>
    public static bool Edge(JsonElement left, JsonElement right, bool first, StringComparison comparison = StringComparison.Ordinal)
    {
        if (left.ValueKind == JsonValueKind.String)
        {
            return Text(right) is { } part && (first ? left.GetString()!.StartsWith(part, comparison) : left.GetString()!.EndsWith(part, comparison));
        }

        if (left.ValueKind == JsonValueKind.Array && left.GetArrayLength() > 0)
        {
            return AreEqual(left[first ? 0 : left.GetArrayLength() - 1], right, comparison);
        }

        return false;
    }

    /// <summary>The left value equals an element of the right array.</summary>
    public static bool In(JsonElement left, JsonElement right, StringComparison comparison = StringComparison.Ordinal) =>
        right.ValueKind == JsonValueKind.Array && right.EnumerateArray().Any(item => AreEqual(left, item, comparison));

    /// <summary>The text of a value for a text comparison: text itself, or a number or boolean as JSON writes it.</summary>
    public static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        _ => null,
    };

    /// <summary>A date, when text is one in ISO 8601.</summary>
    public static DateTimeOffset? Date(string text) =>
        text.Length >= 10 && char.IsAsciiDigit(text[0]) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date)
            ? date
            : null;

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
}
