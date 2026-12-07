using System.Collections;
using System.Globalization;
using System.Text.Json;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;
using QdrantValue = Qdrant.Client.Grpc.Value;

namespace PrismRag.Plugins.Search.Qdrant;

/// <summary>
/// The fields of a record as a Qdrant payload, and back. An instant is written as UTC text of a fixed width, which
/// Qdrant's date-time conditions read; reading uses the collection's field types to give each value back the type it
/// went in with.
/// </summary>
internal static class PayloadCodec
{
    /// <summary>The payload key of the record's id.</summary>
    public const string IdKey = IndexFields.Id;

    /// <summary>The payload key of the analysed terms of the record, which the lexical leg's term conditions test.</summary>
    public const string TermsKey = "_prismrag_terms";

    /// <summary>The fields a record carries as properties of its own.</summary>
    public static readonly IReadOnlySet<string> ScopeFields = new HashSet<string>(StringComparer.Ordinal)
    {
        IndexFields.Id, IndexFields.WorkspaceId, IndexFields.DatasetId, IndexFields.DocumentId, IndexFields.Generation,
    };

    private const string InstantFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

    /// <summary>The text an instant is stored as.</summary>
    public static string Instant(DateTimeOffset value) => value.ToUniversalTime().ToString(InstantFormat, CultureInfo.InvariantCulture);

    /// <summary>The text a scope id is stored and compared as.</summary>
    public static string Uuid(Guid value) => value.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>True for the fields that hold a scope id: the workspace, the dataset and the document.</summary>
    public static bool IsScopeId(string field) => field is IndexFields.WorkspaceId or IndexFields.DatasetId or IndexFields.DocumentId;

    /// <summary>
    /// The uuid a scope id names, written as the platform writes it (<c>doc_</c> and 32 hexadecimal digits, as
    /// <see cref="DocumentId.ToString"/> gives it) or as a plain uuid; null for anything else.
    /// </summary>
    public static Guid? ScopeId(string field, string text)
    {
        if (Guid.TryParse(text, out var plain))
        {
            return plain;
        }

        return field switch
        {
            IndexFields.WorkspaceId => WorkspaceId.TryParse(text, out var workspace) ? workspace.Value : null,
            IndexFields.DatasetId => DatasetId.TryParse(text, out var dataset) ? dataset.Value : null,
            IndexFields.DocumentId => DocumentId.TryParse(text, out var document) ? document.Value : null,
            _ => null,
        };
    }

    /// <summary>
    /// A scope id as the store shows it outside its payload: in facets, in sorting and in the tests run on the records
    /// read back, the platform's spelling, as every other store shows it.
    /// </summary>
    public static string PlatformId(string field, Guid value) => field switch
    {
        IndexFields.WorkspaceId => new WorkspaceId(value).ToString(),
        IndexFields.DatasetId => new DatasetId(value).ToString(),
        _ => new DocumentId(value).ToString(),
    };

    /// <summary>One value as a payload value.</summary>
    /// <exception cref="PermanentPortException">The value is a number JSON cannot hold.</exception>
    public static QdrantValue Encode(object? value)
    {
        switch (value)
        {
            case null:
                return new QdrantValue { NullValue = global::Qdrant.Client.Grpc.NullValue.NullValue };
            case string text:
                return text;
            case bool flag:
                return flag;
            case byte or sbyte or short or ushort or int or uint or long:
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            case ulong large:
                return large <= long.MaxValue ? (long)large : (double)large;
            case float or double or decimal:
                var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return double.IsFinite(number)
                    ? number
                    : throw new PermanentPortException($"A field cannot hold {number.ToString(CultureInfo.InvariantCulture)}: JSON has no such number.");
            case DateTimeOffset instant:
                return Instant(instant);
            case DateTime moment:
                return Instant(new DateTimeOffset(moment.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(moment, DateTimeKind.Utc) : moment));
            case Guid guid:
                return Uuid(guid);
            case JsonElement element:
                return Encode(element);
            case IReadOnlyDictionary<string, object?> map:
                return Struct(map);
            case IDictionary<string, object?> map:
                return Struct(map.AsReadOnly());
            case IDictionary map:
                var structure = new global::Qdrant.Client.Grpc.Struct();
                foreach (DictionaryEntry entry in map)
                {
                    structure.Fields[Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty] = Encode(entry.Value);
                }

                return new QdrantValue { StructValue = structure };
            case IEnumerable sequence:
                var list = new global::Qdrant.Client.Grpc.ListValue();
                foreach (var item in sequence)
                {
                    list.Values.Add(Encode(item));
                }

                return new QdrantValue { ListValue = list };
            default:
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }
    }

    /// <summary>A stored value read back, typed by the field it belongs to when the collection knows it.</summary>
    public static object? Decode(QdrantValue value, FieldSpec? spec)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.KindCase switch
        {
            QdrantValue.KindOneofCase.StringValue when spec?.Type == FieldType.DateTime && TryInstant(value.StringValue, out var instant) => instant,
            QdrantValue.KindOneofCase.StringValue => value.StringValue,
            QdrantValue.KindOneofCase.BoolValue => value.BoolValue,
            QdrantValue.KindOneofCase.IntegerValue when spec?.Type == FieldType.Float => (double)value.IntegerValue,
            QdrantValue.KindOneofCase.IntegerValue => value.IntegerValue,
            QdrantValue.KindOneofCase.DoubleValue when spec?.Type == FieldType.Integer && value.DoubleValue == Math.Floor(value.DoubleValue) => (long)value.DoubleValue,
            QdrantValue.KindOneofCase.DoubleValue => value.DoubleValue,
            QdrantValue.KindOneofCase.StructValue => value.StructValue.Fields.ToDictionary(field => field.Key, field => Decode(field.Value, spec: null), StringComparer.Ordinal),
            QdrantValue.KindOneofCase.ListValue => List(value.ListValue, spec),
            _ => null,
        };
    }

    /// <summary>A stored value as the filter value a facet bucket holds, or null for a value that cannot be one.</summary>
    public static FilterValue? ToFilterValue(object? value) => value switch
    {
        string text => text,
        bool flag => flag,
        long integer => integer,
        double number => number,
        DateTimeOffset instant => instant,
        _ => null,
    };

    /// <summary>Reads a stored instant.</summary>
    public static bool TryInstant(string? text, out DateTimeOffset instant) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out instant);

    private static object? List(global::Qdrant.Client.Grpc.ListValue list, FieldSpec? spec)
    {
        if (spec is not null && spec.Type != FieldType.Json)
        {
            return spec.Type switch
            {
                FieldType.Keyword or FieldType.Text => list.Values.Select(item => item.KindCase == QdrantValue.KindOneofCase.StringValue ? item.StringValue : Convert.ToString(Decode(item, null), CultureInfo.InvariantCulture)).ToArray(),
                FieldType.Integer => list.Values.Select(item => item.KindCase == QdrantValue.KindOneofCase.IntegerValue ? item.IntegerValue : (long)item.DoubleValue).ToArray(),
                _ => list.Values.Select(item => Decode(item, spec)).ToArray(),
            };
        }

        return list.Values.Select(item => Decode(item, spec: null)).ToArray();
    }

    private static QdrantValue Struct(IReadOnlyDictionary<string, object?> map)
    {
        var structure = new global::Qdrant.Client.Grpc.Struct();
        foreach (var (key, item) in map)
        {
            structure.Fields[key] = Encode(item);
        }

        return new QdrantValue { StructValue = structure };
    }

    private static QdrantValue Encode(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString() ?? string.Empty,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number when element.TryGetInt64(out var integer) => integer,
        JsonValueKind.Number => element.GetDouble(),
        JsonValueKind.Object => Struct(element.EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value, StringComparer.Ordinal)),
        JsonValueKind.Array => Encode(element.EnumerateArray().Select(item => (object?)item).ToList()),
        _ => Encode((object?)null),
    };
}
