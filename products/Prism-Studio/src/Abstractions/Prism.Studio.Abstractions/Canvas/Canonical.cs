using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Studio.Canvas;

/// <summary>Which canonical form to make (L03, section 1).</summary>
public enum CanonicalForm
{
    /// <summary>RFC 8785 alone: for a plan, a catalogue registration, any JSON.</summary>
    Plain,

    /// <summary>A canvas document: RFC 8785, after sorting the arrays whose order never decides behaviour (<c>nodes</c> by <c>id</c>;
    /// <c>edges</c> by <c>from</c>, then the port with null as <c>default</c>, then <c>to</c>; <c>variables.conversation</c> and
    /// <c>variables.environment</c> by <c>key</c>; the same in every <c>body</c>) and leaving out <c>layout</c> and the extension data whose
    /// name starts with <c>x-ui</c>.</summary>
    CanvasDocument,
}

/// <summary>The one function that gives the bytes and the hash that drafts, plans and registrations are identified by (L03, section 1). The
/// JSON Canonicalization Scheme of RFC 8785: members in ascending order of their names by UTF-16 code unit, numbers in the shortest form that
/// reads back to the same IEEE 754 double, minimal escaping of strings, no whitespace. A member whose value is null is left out, so that a
/// missing property and a null one are equal.</summary>
public static class Canonical
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The canonical form as UTF-8, without a byte-order mark.</summary>
    /// <exception cref="ArgumentException">The value holds a number that is not finite.</exception>
    public static byte[] Bytes(JsonNode? value, CanonicalForm form = CanonicalForm.Plain)
    {
        var builder = new StringBuilder();
        Write(builder, form == CanonicalForm.CanvasDocument ? PrepareDocument(value) : value);
        return Utf8.GetBytes(builder.ToString());
    }

    /// <summary>The canonical form as text.</summary>
    public static string Text(JsonNode? value, CanonicalForm form = CanonicalForm.Plain) => Utf8.GetString(Bytes(value, form));

    /// <summary>The SHA-256 of the canonical bytes, lower-case hexadecimal, 64 characters.</summary>
    public static string Hash(JsonNode? value, CanonicalForm form = CanonicalForm.Plain) => Convert.ToHexStringLower(SHA256.HashData(Bytes(value, form)));

    /// <summary>The SHA-256 of the workspace's slug, a zero byte and the canonical bytes: an agent artefact's version, which cannot meet
    /// another workspace's (design 04, section 2; STU-DEP-5).</summary>
    public static string HashFor(WorkspaceId workspace, JsonNode? value, CanonicalForm form = CanonicalForm.Plain)
    {
        if (workspace.IsEmpty)
        {
            throw new ArgumentException("A workspace is required.", nameof(workspace));
        }

        var prefix = Utf8.GetBytes(workspace.Value);
        var body = Bytes(value, form);
        var all = new byte[prefix.Length + 1 + body.Length];
        prefix.CopyTo(all, 0);
        body.CopyTo(all, prefix.Length + 1);
        return Convert.ToHexStringLower(SHA256.HashData(all));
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
                foreach (var (name, member) in obj.Where(p => p.Value is not null && !IsNullValue(p.Value)).OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (!first)
                    {
                        builder.Append(',');
                    }

                    first = false;
                    WriteString(builder, name);
                    builder.Append(':');
                    Write(builder, member);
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
                throw new ArgumentException($"Unsupported JSON node {node.GetType().Name}.", nameof(node));
        }
    }

    private static bool IsNullValue(JsonNode node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.Null;

    private static void WriteValue(StringBuilder builder, JsonValue value)
    {
        switch (value.GetValueKind())
        {
            case JsonValueKind.String:
                WriteString(builder, value.GetValue<string>());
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
            case JsonValueKind.Number:
                builder.Append(Number(ReadDouble(value)));
                break;
            default:
                throw new ArgumentException($"Unsupported JSON value of kind {value.GetValueKind()}.", nameof(value));
        }
    }

    private static double ReadDouble(JsonValue value)
    {
        if (value.TryGetValue<JsonElement>(out var element))
        {
            return element.GetDouble();
        }

        if (value.TryGetValue<double>(out var d))
        {
            return d;
        }

        if (value.TryGetValue<decimal>(out var m))
        {
            return (double)m;
        }

        if (value.TryGetValue<long>(out var l))
        {
            return l;
        }

        if (value.TryGetValue<float>(out var f))
        {
            return double.Parse(f.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }

        return double.Parse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    /// <summary>A number as ECMAScript's Number.prototype.toString writes it, which is what RFC 8785 requires (its section 3.2.2.3).</summary>
    internal static string Number(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentException("A number in canonical JSON must be finite.", nameof(value));
        }

        if (value == 0)
        {
            return "0"; // and -0
        }

        // The shortest round-trip digits, as .NET gives them, split into a digit string and a decimal exponent.
        var r = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
        string mantissa;
        var exponent = 0;
        var e = r.IndexOfAny(['E', 'e']);
        if (e >= 0)
        {
            mantissa = r[..e];
            exponent = int.Parse(r[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        }
        else
        {
            mantissa = r;
        }

        var point = mantissa.IndexOf('.', StringComparison.Ordinal);
        var digits = point >= 0 ? mantissa.Remove(point, 1) : mantissa;
        var integerDigits = point >= 0 ? point : mantissa.Length;
        var leadingZeros = digits.Length - digits.TrimStart('0').Length;
        digits = digits.Trim('0'); // not empty: the value is not zero
        var n = integerDigits - leadingZeros + exponent; // the value is 0.d1d2…dk × 10^n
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
            var power = n - 1;
            text = digits[..1] + (k > 1 ? "." + digits[1..] : string.Empty) + "e" + (power >= 0 ? "+" : "-") + Math.Abs(power).ToString(CultureInfo.InvariantCulture);
        }

        return value < 0 ? "-" + text : text;
    }

    private static void WriteString(StringBuilder builder, string text)
    {
        builder.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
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

    // A copy of a canvas document with the sorted arrays sorted and the layout left out; the original is not changed.
    private static JsonNode? PrepareDocument(JsonNode? value)
    {
        if (value is not JsonObject document)
        {
            return value;
        }

        var copy = (JsonObject)document.DeepClone();
        copy.Remove("layout");
        foreach (var name in copy.Select(p => p.Key).Where(k => k.StartsWith("x-ui", StringComparison.Ordinal)).ToList())
        {
            copy.Remove(name);
        }

        if (copy["variables"] is JsonObject variables)
        {
            SortBy(variables, "conversation", n => Key(n, "key"));
            SortBy(variables, "environment", n => Key(n, "key"));
        }

        SortGraph(copy);
        return copy;
    }

    private static void SortGraph(JsonObject graph)
    {
        SortBy(graph, "nodes", n => Key(n, "id"));
        SortBy(graph, "edges", n => string.Join('\u0000', Key(n, "from"), Key(n, "port") is { Length: > 0 } p ? p : CanvasEdge.DefaultPort, Key(n, "to")));
        if (graph["nodes"] is JsonArray nodes)
        {
            foreach (var node in nodes.OfType<JsonObject>())
            {
                if (node["body"] is JsonObject body)
                {
                    SortGraph(body);
                }
            }
        }
    }

    private static string Key(JsonNode? node, string member) =>
        node is JsonObject obj && obj[member] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : string.Empty;

    private static void SortBy(JsonObject parent, string member, Func<JsonNode?, string> key)
    {
        if (parent[member] is not JsonArray array)
        {
            return;
        }

        var items = array.Select(n => n?.DeepClone()).OrderBy(key, StringComparer.Ordinal).ToList();
        var sorted = new JsonArray();
        foreach (var item in items)
        {
            sorted.Add(item);
        }

        parent[member] = sorted;
    }
}
