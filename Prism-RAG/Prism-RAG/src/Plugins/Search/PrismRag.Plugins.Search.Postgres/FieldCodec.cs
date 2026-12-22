using System.Buffers;
using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>
/// The fields of a record as the JSON document of its row, and back. An instant is written as UTC text of a fixed
/// width, so that comparing the text compares the instants; reading uses the collection's field types to give each
/// value back the type it went in with.
/// </summary>
internal static class FieldCodec
{
    /// <summary>The fields a record carries as properties of its own, which are columns of the row.</summary>
    public static readonly IReadOnlySet<string> ScopeFields = new HashSet<string>(StringComparer.Ordinal)
    {
        IndexFields.Id, IndexFields.WorkspaceId, IndexFields.DatasetId, IndexFields.DocumentId, IndexFields.Generation,
    };

    private const string InstantFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

    /// <summary>The text an instant is stored and compared as.</summary>
    public static string Instant(DateTimeOffset value) => value.ToUniversalTime().ToString(InstantFormat, CultureInfo.InvariantCulture);

    /// <summary>The JSON document of a record's fields, without the scope fields, which are columns.</summary>
    public static string Encode(IReadOnlyDictionary<string, object?> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in fields.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (ScopeFields.Contains(name))
                {
                    continue;
                }

                writer.WritePropertyName(name);
                Write(writer, value);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>One value as JSON text.</summary>
    public static string EncodeValue(object? value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, value);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>A filter value as JSON text, an instant as its stored text.</summary>
    public static string EncodeValue(FilterValue value) => EncodeValue(value.Value);

    /// <summary>Reads the fields of a row, typed by the collection's fields, keeping only those the selection asks for.</summary>
    public static Dictionary<string, object?> Decode(string json, CollectionSchema schema, FieldSelection selection)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(selection);
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(json);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Name != SearchPostgresSchema.TokensKey && (selection.IsEverything || selection.Fields.Contains(property.Name, StringComparer.Ordinal)))
            {
                fields[property.Name] = Read(property.Value, schema.Find(property.Name));
            }
        }

        return fields;
    }

    /// <summary>A stored value as the filter value a facet bucket holds, or null for a value that cannot be one.</summary>
    public static FilterValue? ToFilterValue(JsonElement element, FieldSpec? spec) => element.ValueKind switch
    {
        JsonValueKind.String when spec?.Type == FieldType.DateTime && TryInstant(element.GetString(), out var instant) => instant,
        JsonValueKind.String => element.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when spec?.Type != FieldType.Float && element.TryGetInt64(out var integer) => integer,
        JsonValueKind.Number => element.GetDouble(),
        _ => null,
    };

    private static void Write(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case byte or sbyte or short or ushort or int or uint or long:
                writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case ulong large:
                writer.WriteNumberValue(large);
                break;
            case float or double or decimal:
                var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (!double.IsFinite(number))
                {
                    throw new PermanentPortException($"A field cannot hold {number.ToString(CultureInfo.InvariantCulture)}: JSON has no such number.");
                }

                writer.WriteNumberValue(number);
                break;
            case DateTimeOffset instant:
                writer.WriteStringValue(Instant(instant));
                break;
            case DateTime moment:
                writer.WriteStringValue(Instant(new DateTimeOffset(moment.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(moment, DateTimeKind.Utc) : moment)));
                break;
            case JsonElement element:
                element.WriteTo(writer);
                break;
            case IReadOnlyDictionary<string, object?> map:
                WriteMap(writer, map);
                break;
            case IDictionary<string, object?> map:
                WriteMap(writer, map.AsReadOnly());
                break;
            case IDictionary map:
                writer.WriteStartObject();
                foreach (DictionaryEntry entry in map)
                {
                    writer.WritePropertyName(Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty);
                    Write(writer, entry.Value);
                }

                writer.WriteEndObject();
                break;
            case IEnumerable sequence:
                writer.WriteStartArray();
                foreach (var item in sequence)
                {
                    Write(writer, item);
                }

                writer.WriteEndArray();
                break;
            default:
                writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }

    private static void WriteMap(Utf8JsonWriter writer, IReadOnlyDictionary<string, object?> map)
    {
        writer.WriteStartObject();
        foreach (var (key, item) in map)
        {
            writer.WritePropertyName(key);
            Write(writer, item);
        }

        writer.WriteEndObject();
    }

    private static object? Read(JsonElement element, FieldSpec? spec)
    {
        if (element.ValueKind == JsonValueKind.Array && spec is not null && spec.Type != FieldType.Json)
        {
            return spec.Type switch
            {
                FieldType.Keyword or FieldType.Text => element.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString()).ToArray(),
                FieldType.Integer => element.EnumerateArray().Select(item => item.TryGetInt64(out var integer) ? integer : (long)item.GetDouble()).ToArray(),
                _ => element.EnumerateArray().Select(item => Read(item, spec)).ToArray(),
            };
        }

        return element.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String when spec?.Type == FieldType.DateTime && TryInstant(element.GetString(), out var instant) => instant,
            JsonValueKind.String => element.GetString(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when spec?.Type == FieldType.Float => element.GetDouble(),
            JsonValueKind.Number => element.TryGetInt64(out var integer) ? integer : element.GetDouble(),
            JsonValueKind.Object => element.EnumerateObject().ToDictionary(property => property.Name, property => Read(property.Value, spec: null), StringComparer.Ordinal),
            JsonValueKind.Array => element.EnumerateArray().Select(item => Read(item, spec: null)).ToArray(),
            _ => element.ToString(),
        };
    }

    private static bool TryInstant(string? text, out DateTimeOffset instant) =>
        DateTimeOffset.TryParseExact(text, InstantFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out instant);
}
