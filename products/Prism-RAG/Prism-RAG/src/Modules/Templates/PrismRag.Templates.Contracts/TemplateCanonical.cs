using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PrismRag.Templates.Contracts;

/// <summary>
/// The canonical form of a JSON document and the identity of a template (L04, section 2): the JSON Canonicalization
/// Scheme of RFC 8785 (members sorted by their UTF-16 code units, numbers in the shortest form ECMAScript writes, minimal
/// string escaping, no whitespace), with null members removed, so that null and absent are equal. Lists keep their order.
/// </summary>
/// <remarks>
/// It is a contract, not an engine detail, because other modules key on it: the ingestion module's configuration hash
/// and the caches of extraction and compilation use the same bytes.
/// </remarks>
public static class TemplateCanonical
{
    /// <summary>The canonical UTF-8 bytes of a document.</summary>
    /// <param name="node">The document; null is the JSON null.</param>
    public static byte[] Bytes(JsonNode? node)
    {
        var builder = new StringBuilder();
        Write(builder, node);
        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    /// <summary>The canonical text of a document.</summary>
    /// <param name="node">The document.</param>
    public static string Text(JsonNode? node) => Encoding.UTF8.GetString(Bytes(node));

    /// <summary>The canonical text of an element.</summary>
    /// <param name="element">The element.</param>
    public static string Text(JsonElement element) => Text(JsonNode.Parse(element.GetRawText()));

    /// <summary>The SHA-256 of the canonical bytes, in lower-case hexadecimal.</summary>
    /// <param name="node">The document.</param>
    public static string Hash(JsonNode? node) => Convert.ToHexStringLower(SHA256.HashData(Bytes(node)));

    /// <summary>
    /// A template's identity: the SHA-256 of the canonical form of the resolved document without its descriptive members
    /// (<c>name</c>, <c>description</c>, <c>labels</c>). Two templates that behave alike have one identity.
    /// </summary>
    /// <param name="resolved">The resolved template.</param>
    public static string Identity(JsonObject resolved)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        var copy = (JsonObject)resolved.DeepClone();
        foreach (var member in TemplateDocument.DescriptiveMembers)
        {
            copy.Remove(member);
        }

        return Hash(copy);
    }

    private static void Write(StringBuilder builder, JsonNode? node)
    {
        switch (node)
        {
            case null:
                builder.Append("null");
                break;
            case JsonObject obj:
                builder.Append('{');
                var first = true;
                foreach (var pair in obj.Where(pair => pair.Value is not null).OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    if (!first)
                    {
                        builder.Append(',');
                    }

                    first = false;
                    WriteString(builder, pair.Key);
                    builder.Append(':');
                    Write(builder, pair.Value);
                }

                builder.Append('}');
                break;
            case JsonArray array:
                builder.Append('[');
                for (var i = 0; i < array.Count; i++)
                {
                    if (i > 0)
                    {
                        builder.Append(',');
                    }

                    Write(builder, array[i]);
                }

                builder.Append(']');
                break;
            case JsonValue value:
                WriteValue(builder, value);
                break;
            default:
                throw new ArgumentException("Not a JSON node.", nameof(node));
        }
    }

    private static void WriteValue(StringBuilder builder, JsonValue value)
    {
        var element = value.TryGetValue<JsonElement>(out var e) ? e : JsonSerializer.SerializeToElement(value);
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                WriteString(builder, element.GetString()!);
                break;
            case JsonValueKind.Number:
                builder.Append(Number(element.GetDouble()));
                break;
            case JsonValueKind.True:
                builder.Append("true");
                break;
            case JsonValueKind.False:
                builder.Append("false");
                break;
            case JsonValueKind.Null:
                builder.Append("null");
                break;
            default:
                Write(builder, JsonNode.Parse(element.GetRawText()));
                break;
        }
    }

    /// <summary>A string as RFC 8785 writes it: only the quote, the backslash and control characters are escaped.</summary>
    private static void WriteString(StringBuilder builder, string text)
    {
        builder.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (c < 0x20)
                    {
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        builder.Append('"');
    }

    /// <summary>A number as ECMAScript's Number.prototype.toString writes it (RFC 8785, section 3.2.2.3).</summary>
    internal static string Number(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            throw new ArgumentException("JSON has no non-finite numbers.", nameof(value));
        }

        if (value == 0)
        {
            return "0";
        }

        // .NET writes the shortest digits that round-trip; ECMAScript places the decimal point by its own rules.
        var shortest = value.ToString("R", CultureInfo.InvariantCulture);
        var negative = value < 0;
        var (digits, exponent) = Decompose(shortest.TrimStart('-'));
        var n = exponent + 1;                 // the position of the decimal point after the first digit, as ECMAScript's n
        var k = digits.Length;
        string text;
        if (k <= n && n <= 21)
        {
            text = digits + new string('0', n - k);
        }
        else if (0 < n && n <= 21)
        {
            text = digits[..n] + "." + digits[n..];
        }
        else if (-6 < n && n <= 0)
        {
            text = "0." + new string('0', -n) + digits;
        }
        else
        {
            var e = n - 1;
            var mantissa = k == 1 ? digits : digits[..1] + "." + digits[1..];
            text = mantissa + "e" + (e < 0 ? "-" : "+") + Math.Abs(e).ToString(CultureInfo.InvariantCulture);
        }

        return negative ? "-" + text : text;
    }

    /// <summary>The significant digits (without leading or trailing zeros) and the decimal exponent of the first digit.</summary>
    private static (string Digits, int Exponent) Decompose(string text)
    {
        var exponent = 0;
        var e = text.IndexOfAny(['E', 'e']);
        if (e >= 0)
        {
            exponent = int.Parse(text[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            text = text[..e];
        }

        var point = text.IndexOf('.', StringComparison.Ordinal);
        var integer = point < 0 ? text : text[..point];
        var fraction = point < 0 ? string.Empty : text[(point + 1)..];
        var all = integer + fraction;
        var leading = all.Length - all.TrimStart('0').Length;
        var digits = all.Trim('0');
        if (digits.Length == 0)
        {
            return ("0", 0);
        }

        // The first significant digit's place: integer.Length - 1 - leading zeros, then the written exponent.
        return (digits, integer.Length - 1 - leading + exponent);
    }
}
