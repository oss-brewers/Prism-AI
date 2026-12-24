using System.Buffers;
using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.VectorData;

/// <summary>
/// A record's fields as the one JSON text the connector keeps, and back. The text says the type of every value, so that
/// a record reads back as it was written whatever the collection's fields: a whole number is written without a fraction
/// and a number with one always with one, an instant as an object of one member <c>$date</c>, a map as an object, a list
/// as an array. The scope is kept beside the fields, under members of its own.
/// </summary>
internal static class PayloadCodec
{
    private const string DateMember = "$date";
    private const string FieldsMember = "fields";
    private const string IdMember = "id";
    private const string WorkspaceMember = "workspace";
    private const string DatasetMember = "dataset";
    private const string DocumentMember = "document";
    private const string GenerationMember = "generation";
    private const string InstantFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

    /// <summary>The payload of a record: its id, scope, generation and fields, without its vector.</summary>
    /// <exception cref="PermanentPortException">A field holds a number JSON cannot hold.</exception>
    public static string Encode(IndexRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString(IdMember, record.Id);
            writer.WriteString(WorkspaceMember, record.Workspace.ToString());
            writer.WriteString(DatasetMember, record.Dataset.ToString());
            if (record.Document is { } document)
            {
                writer.WriteString(DocumentMember, document.ToString());
            }

            writer.WriteNumber(GenerationMember, record.Generation);
            writer.WritePropertyName(FieldsMember);
            writer.WriteStartObject();
            foreach (var (field, value) in record.Fields.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (!IsScopeField(field))
                {
                    writer.WritePropertyName(field);
                    Write(writer, value);
                }
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>The record a payload holds, with the vector given.</summary>
    /// <exception cref="PermanentPortException">The payload was not written by this plugin.</exception>
    public static IndexRecord Decode(string payload, ReadOnlyMemory<float> vector)
    {
        ArgumentNullException.ThrowIfNull(payload);
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var member in root.GetProperty(FieldsMember).EnumerateObject())
            {
                fields[member.Name] = Read(member.Value);
            }

            return new IndexRecord
            {
                Id = root.GetProperty(IdMember).GetString()!,
                Workspace = WorkspaceId.Parse(root.GetProperty(WorkspaceMember).GetString()!),
                Dataset = DatasetId.Parse(root.GetProperty(DatasetMember).GetString()!),
                Document = root.TryGetProperty(DocumentMember, out var source) ? DocumentId.Parse(source.GetString()!) : null,
                Generation = root.GetProperty(GenerationMember).GetInt32(),
                Fields = fields,
                Vector = vector,
            };
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            throw new PermanentPortException("A record of the vector store was not written by this plugin, or was changed outside it.", exception);
        }
    }

    /// <summary>True for the fields the record keeps as its own properties rather than among its fields.</summary>
    public static bool IsScopeField(string field) =>
        field is IndexFields.Id or IndexFields.WorkspaceId or IndexFields.DatasetId or IndexFields.DocumentId or IndexFields.Generation;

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
            case ulong large when large <= long.MaxValue:
                writer.WriteNumberValue((long)large);
                break;
            case ulong or float or double or decimal:
                WriteFraction(writer, Convert.ToDouble(value, CultureInfo.InvariantCulture));
                break;
            case DateTimeOffset instant:
                WriteInstant(writer, instant);
                break;
            case DateTime moment:
                WriteInstant(writer, new DateTimeOffset(moment.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(moment, DateTimeKind.Utc) : moment));
                break;
            case Guid guid:
                writer.WriteStringValue(guid.ToString("D", CultureInfo.InvariantCulture));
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
                writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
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

    private static void WriteInstant(Utf8JsonWriter writer, DateTimeOffset instant)
    {
        writer.WriteStartObject();
        writer.WriteString(DateMember, instant.ToUniversalTime().ToString(InstantFormat, CultureInfo.InvariantCulture));
        writer.WriteEndObject();
    }

    // A number with a fraction keeps one in its text, so that it reads back as a fraction: 2.0 is not the whole number 2.
    private static void WriteFraction(Utf8JsonWriter writer, double number)
    {
        if (!double.IsFinite(number))
        {
            throw new PermanentPortException($"A field cannot hold {number.ToString(CultureInfo.InvariantCulture)}: JSON has no such number.");
        }

        var text = number.ToString("R", CultureInfo.InvariantCulture);
        writer.WriteRawValue(text.AsSpan().IndexOfAny('.', 'E') < 0 ? text + ".0" : text, skipInputValidation: false);
    }

    private static object? Read(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                return element.GetString();
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.Number:
                var text = element.GetRawText();
                return text.AsSpan().IndexOfAny('.', 'e', 'E') < 0 && element.TryGetInt64(out var integer) ? integer : element.GetDouble();
            case JsonValueKind.Object:
                if (element.TryGetProperty(DateMember, out var date) && element.EnumerateObject().Count() == 1)
                {
                    return DateTimeOffset.ParseExact(date.GetString()!, InstantFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                }

                return element.EnumerateObject().ToDictionary(member => member.Name, member => Read(member.Value), StringComparer.Ordinal);
            case JsonValueKind.Array:
                var items = element.EnumerateArray().Select(Read).ToArray();
                if (items.Length > 0 && items.All(item => item is string))
                {
                    return items.Cast<string>().ToArray();
                }

                if (items.Length > 0 && items.All(item => item is long))
                {
                    return items.Cast<long>().ToArray();
                }

                return items.Length == 0 ? Array.Empty<string>() : items;
            default:
                return null;
        }
    }
}
