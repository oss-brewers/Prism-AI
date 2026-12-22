using System.Collections;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.Engines;

/// <summary>
/// A record as a document of the index, and back. The scope ids are written as the platform writes them
/// (<c>doc_</c> and 32 hexadecimal digits), so that a filter, a facet or a prefix test reads them that way; an instant
/// is written as UTC text; reading gives each value back the type its field has.
/// </summary>
internal static class EngineCodec
{
    private const string InstantFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

    /// <summary>The text an instant is stored and compared as.</summary>
    public static string Instant(DateTimeOffset value) => value.ToUniversalTime().ToString(InstantFormat, CultureInfo.InvariantCulture);

    /// <summary>True for the fields that hold a scope id: the workspace, the dataset and the document.</summary>
    public static bool IsScopeId(string field) => field is IndexFields.WorkspaceId or IndexFields.DatasetId or IndexFields.DocumentId;

    /// <summary>A scope id in the platform's spelling, whether it was given that way or as a plain uuid; other text as it is.</summary>
    public static string PlatformId(string field, string text)
    {
        if (!Guid.TryParse(text, out var plain))
        {
            return text;
        }

        return field switch
        {
            IndexFields.WorkspaceId => new WorkspaceId(plain).ToString(),
            IndexFields.DatasetId => new DatasetId(plain).ToString(),
            _ => new DocumentId(plain).ToString(),
        };
    }

    /// <summary>The document of a record: its fields, its scope, the analysed copies of its text, its JSON leaves and its vector.</summary>
    /// <exception cref="PermanentPortException">A field holds a number JSON cannot hold.</exception>
    public static JsonObject Document(IndexRecord record, EngineLayout layout, EngineLanguages languages)
    {
        var document = new JsonObject();
        foreach (var (field, value) in record.Fields)
        {
            if (!EngineLayout.ScopeFields.Contains(field) && !field.StartsWith(EngineLayout.InternalPrefix, StringComparison.Ordinal) && field != layout.Vector?.Name)
            {
                document[field] = Node(value);
            }
        }

        document[IndexFields.Id] = record.Id;
        document[IndexFields.WorkspaceId] = record.Workspace.ToString();
        document[IndexFields.DatasetId] = record.Dataset.ToString();
        if (record.Document is { } source)
        {
            document[IndexFields.DocumentId] = source.ToString();
        }

        document[IndexFields.Generation] = record.Generation;

        var language = languages.KeyOf(record.Fields.GetValueOrDefault(IndexFields.Language));
        foreach (var field in layout.TextFields)
        {
            if (document[field] is { } text)
            {
                document[EngineLayout.TextCopy(field, language)] = text.DeepClone();
            }
        }

        var leaves = new JsonArray();
        var typed = new JsonArray();
        foreach (var field in layout.JsonFields)
        {
            if (document[field] is { } json)
            {
                Leaves(field, json, leaves, typed);
            }
        }

        if (leaves.Count > 0)
        {
            document[EngineLayout.JsonLeaves] = leaves;
            document[EngineLayout.TypedLeaves] = typed;
        }

        if (!record.Vector.IsEmpty && layout.Vector is { } vector)
        {
            var values = new JsonArray();
            foreach (var value in record.Vector.Span)
            {
                values.Add(value);
            }

            document[vector.Name] = values;
        }

        return document;
    }

    /// <summary>A record read back from a document's source, typed by the collection's fields.</summary>
    public static IndexRecord Record(JsonObject source, EngineLayout layout, bool withVector)
    {
        ArgumentNullException.ThrowIfNull(source);
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
        ReadOnlyMemory<float> vector = default;
        foreach (var (key, value) in source)
        {
            if (key == layout.Vector?.Name)
            {
                if (withVector && value is JsonArray values)
                {
                    vector = values.Select(item => item!.GetValue<float>()).ToArray();
                }
            }
            else if (!EngineLayout.ScopeFields.Contains(key) && !key.StartsWith(EngineLayout.InternalPrefix, StringComparison.Ordinal))
            {
                fields[key] = Value(value, layout.Find(key));
            }
        }

        return new IndexRecord
        {
            Id = source[IndexFields.Id]?.GetValue<string>() ?? string.Empty,
            Workspace = WorkspaceId.TryParse(Text(source, IndexFields.WorkspaceId), out var workspace) ? workspace : new WorkspaceId(Guid.Parse(Text(source, IndexFields.WorkspaceId)!)),
            Dataset = DatasetId.TryParse(Text(source, IndexFields.DatasetId), out var dataset) ? dataset : new DatasetId(Guid.Parse(Text(source, IndexFields.DatasetId)!)),
            Document = DocumentId.TryParse(Text(source, IndexFields.DocumentId), out var document) ? document : null,
            Generation = source[IndexFields.Generation] is JsonValue generation ? (int)generation.GetValue<long>() : 0,
            Fields = fields,
            Vector = vector,
        };
    }

    /// <summary>A value as JSON.</summary>
    /// <exception cref="PermanentPortException">The value is a number JSON cannot hold.</exception>
    public static JsonNode? Node(object? value)
    {
        switch (value)
        {
            case null:
                return null;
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
                return guid.ToString("D", CultureInfo.InvariantCulture);
            case JsonElement element:
                return element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? null : JsonNode.Parse(element.GetRawText());
            case JsonNode node:
                return node.DeepClone();
            case IReadOnlyDictionary<string, object?> map:
                return Object(map);
            case IDictionary<string, object?> map:
                return Object(map.AsReadOnly());
            case IDictionary map:
                var structure = new JsonObject();
                foreach (DictionaryEntry entry in map)
                {
                    structure[Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty] = Node(entry.Value);
                }

                return structure;
            case IEnumerable sequence:
                var list = new JsonArray();
                foreach (var item in sequence)
                {
                    list.Add(Node(item));
                }

                return list;
            default:
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }
    }

    /// <summary>A stored value read back, typed by its field when the collection knows it.</summary>
    public static object? Value(JsonNode? node, FieldSpec? spec)
    {
        switch (node)
        {
            case null:
                return null;
            case JsonObject structure:
                return structure.ToDictionary(pair => pair.Key, pair => Value(pair.Value, spec: null), StringComparer.Ordinal);
            case JsonArray list when spec is { Type: FieldType.Keyword or FieldType.Text }:
                return list.Select(item => item is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : item?.ToJsonString() ?? string.Empty).ToArray();
            case JsonArray list when spec is { Type: FieldType.Integer }:
                return list.Select(item => item is JsonValue value ? (long)value.GetValue<double>() : 0L).ToArray();
            case JsonArray list:
                return list.Select(item => Value(item, spec is { Type: not FieldType.Json } ? spec : null)).ToArray();
        }

        var scalar = (JsonValue)node;
        switch (scalar.GetValueKind())
        {
            case JsonValueKind.String:
                var text = scalar.GetValue<string>();
                return spec?.Type == FieldType.DateTime && TryInstant(text, out var instant) ? instant : text;
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.Number:
                using (var parsed = JsonDocument.Parse(scalar.ToJsonString()))
                {
                    return Number(parsed.RootElement, spec);
                }

            default:
                return null;
        }
    }

    // A stored number, typed by its field: a fraction for a float field, a whole number when it has no fraction.
    private static object Number(JsonElement element, FieldSpec? spec)
    {
        if (spec?.Type == FieldType.Float)
        {
            return element.GetDouble();
        }

        if (element.TryGetInt64(out var integer))
        {
            return integer;
        }

        var fraction = element.GetDouble();
        return spec?.Type == FieldType.Integer && fraction == Math.Floor(fraction) ? (long)fraction : fraction;
    }

    // A number of a JSON value, whether it was parsed or built in memory from a long or a double.
    private static double Number(JsonValue value) =>
        value.TryGetValue<double>(out var number) ? number : double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture);

    /// <summary>A value as the filter value a facet bucket holds, or null for a value that cannot be one.</summary>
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
    public static bool TryInstant(string? text, out DateTimeOffset instant)
    {
        instant = default;
        return text is { Length: >= 10 } && char.IsAsciiDigit(text[0]) && text[4] == '-'
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out instant);
    }

    /// <summary>A JSON leaf as the keyword the filters test: its path, the separator, and its value as text.</summary>
    public static string Leaf(string path, string value) => $"{path}{EngineLayout.PathSeparator}{value}";

    /// <summary>A scalar as the text of its leaf.</summary>
    public static string LeafText(object? value) => value switch
    {
        bool flag => flag ? "true" : "false",
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        DateTimeOffset instant => Instant(instant),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        null => string.Empty,
        _ => value.ToString() ?? string.Empty,
    };

    // Every leaf of a JSON value: an object's members under their paths, an array's items under its own.
    private static void Leaves(string path, JsonNode node, JsonArray leaves, JsonArray typed)
    {
        switch (node)
        {
            case JsonObject structure:
                foreach (var (key, member) in structure)
                {
                    if (member is not null)
                    {
                        Leaves($"{path}.{key}", member, leaves, typed);
                    }
                }

                break;
            case JsonArray list:
                foreach (var item in list.OfType<JsonNode>())
                {
                    Leaves(path, item, leaves, typed);
                }

                break;
            case JsonValue value:
                switch (value.GetValueKind())
                {
                    case JsonValueKind.String:
                        var text = value.GetValue<string>();
                        leaves.Add(Leaf(path, text));
                        if (TryInstant(text, out var instant))
                        {
                            typed.Add(new JsonObject { ["p"] = path, ["d"] = Instant(instant) });
                        }

                        break;
                    case JsonValueKind.Number:
                        var number = Number(value);
                        leaves.Add(Leaf(path, LeafText(number)));
                        typed.Add(new JsonObject { ["p"] = path, ["n"] = number });
                        break;
                    case JsonValueKind.True or JsonValueKind.False:
                        leaves.Add(Leaf(path, LeafText(value.GetValue<bool>())));
                        break;
                }

                break;
        }
    }

    private static JsonObject Object(IReadOnlyDictionary<string, object?> map)
    {
        var structure = new JsonObject();
        foreach (var (key, item) in map)
        {
            structure[key] = Node(item);
        }

        return structure;
    }

    private static string? Text(JsonObject source, string field) => source[field] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
}
