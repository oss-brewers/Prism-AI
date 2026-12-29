using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.AzureAISearch;

/// <summary>
/// A record as a document of the index, and back. The key is the workspace and the id, encoded in the characters a key
/// may hold; the scope ids are written as the platform writes them; an instant as UTC text; a JSON field as its text, with
/// its leaves, paths and typed leaves beside it. Reading gives each value back the type its field has.
/// </summary>
internal static class AzureSearchCodec
{
    private const string InstantFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

    /// <summary>
    /// The key of a record: its tenant and id in URL-safe base64, which uses only the characters a key may hold. A tenant
    /// has no slash, so the slash after it is where it ends.
    /// </summary>
    public static string Key(TenantId tenant, string id) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{tenant.Value}/{id}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The text an instant is written and compared as.</summary>
    public static string Instant(DateTimeOffset value) => value.ToUniversalTime().ToString(InstantFormat, CultureInfo.InvariantCulture);

    /// <summary>The document of a record, for an indexing action.</summary>
    /// <exception cref="PermanentPortException">The record has a field the collection does not, or a value its field cannot hold.</exception>
    public static JsonObject Document(IndexRecord record, AzureSearchLayout layout)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(layout);
        var document = new JsonObject
        {
            [AzureSearchLayout.KeyField] = Key(record.Workspace, record.Id),
            [IndexFields.Id] = record.Id,
            [IndexFields.TenantId] = record.Workspace.Value,
            [IndexFields.DatasetId] = record.Dataset.ToString(),
            [IndexFields.DocumentId] = record.Document?.ToString(),
            [IndexFields.Generation] = (long)record.Generation,
        };

        foreach (var (field, value) in record.Fields)
        {
            if (AzureSearchLayout.ScopeKeywords.Contains(field) || field == IndexFields.Generation)
            {
                continue;
            }

            var spec = layout.Find(field)
                ?? throw new PermanentPortException($"The record '{record.Id}' has the field '{field}', which the collection '{layout.Name}' does not have. Ensure the collection with it first.");
            if (spec.Type == FieldType.DenseVector)
            {
                continue;
            }

            if (spec.Type == FieldType.Json)
            {
                var json = Json(value);
                document[field] = json?.ToJsonString();
                var leaves = new JsonArray();
                var paths = new JsonArray();
                var typed = new JsonArray();
                if (json is not null)
                {
                    Leaves(field, json, leaves, paths, typed);
                }

                document[AzureSearchLayout.Leaves(field)] = leaves;
                document[AzureSearchLayout.Paths(field)] = paths;
                document[AzureSearchLayout.Typed(field)] = typed;
                continue;
            }

            document[field] = Value(value, spec, record.Id);
        }

        if (!record.Vector.IsEmpty && layout.Vector is { } vector)
        {
            var values = new JsonArray();
            foreach (var number in record.Vector.Span)
            {
                values.Add(number);
            }

            document[vector.Name] = values;
        }

        return document;
    }

    /// <summary>A record read back from a document the service returned, typed by the collection's fields.</summary>
    /// <exception cref="PermanentPortException">The document has no scope.</exception>
    public static IndexRecord Record(JsonObject document, AzureSearchLayout layout, bool withVector)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(layout);
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
        ReadOnlyMemory<float> vector = default;
        foreach (var (key, node) in document)
        {
            if (key.StartsWith('@', StringComparison.Ordinal) || AzureSearchLayout.IsInternal(key) || AzureSearchLayout.ScopeKeywords.Contains(key) || key == IndexFields.Generation || node is null)
            {
                continue;
            }

            var spec = layout.Find(key);
            if (spec?.Type == FieldType.DenseVector)
            {
                if (withVector && node is JsonArray values)
                {
                    vector = values.Select(item => item!.GetValue<float>()).ToArray();
                }

                continue;
            }

            fields[key] = Read(node, spec);
        }

        return new IndexRecord
        {
            Id = Text(document, IndexFields.Id) ?? throw new PermanentPortException("A document of the index has no id."),
            Workspace = TenantId.TryParse(Text(document, IndexFields.TenantId), out var workspace) ? workspace : throw new PermanentPortException("A document of the index has no tenant."),
            Dataset = DatasetId.TryParse(Text(document, IndexFields.DatasetId), out var dataset) ? dataset : throw new PermanentPortException("A document of the index has no dataset."),
            Document = DocumentId.TryParse(Text(document, IndexFields.DocumentId), out var source) ? source : null,
            Generation = document[IndexFields.Generation] is JsonValue generation ? (int)Integer(generation) : 0,
            Fields = fields,
            Vector = vector,
        };
    }

    /// <summary>A value of a field as it is read back, typed by the field.</summary>
    public static object? Read(JsonNode? node, FieldSpec? spec)
    {
        switch (node)
        {
            case null:
                return null;
            case JsonArray list when spec is { Type: FieldType.Keyword or FieldType.Text }:
                return list.Select(item => item?.GetValue<string>() ?? string.Empty).ToArray();
            case JsonArray list when spec is { Type: FieldType.Integer }:
                return list.Select(item => item is JsonValue value ? Integer(value) : 0L).ToArray();
            case JsonArray list:
                return list.Select(item => Read(item, null)).ToArray();
            case JsonObject structure:
                return structure.ToDictionary(pair => pair.Key, pair => Read(pair.Value, null), StringComparer.Ordinal);
        }

        var scalar = (JsonValue)node;
        switch (scalar.GetValueKind())
        {
            case JsonValueKind.String:
                var text = scalar.GetValue<string>();
                if (spec?.Type == FieldType.Json)
                {
                    return Read(JsonNode.Parse(text), null);
                }

                return spec?.Type == FieldType.DateTime && TryInstant(text, out var instant) ? instant : text;
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.Number:
                var raw = scalar.ToJsonString();
                if (spec?.Type == FieldType.Float)
                {
                    return double.Parse(raw, CultureInfo.InvariantCulture);
                }

                return raw.AsSpan().IndexOfAny('.', 'e', 'E') < 0 && long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer)
                    ? integer
                    : double.Parse(raw, CultureInfo.InvariantCulture);
            default:
                return null;
        }
    }

    /// <summary>Reads an instant the service wrote.</summary>
    public static bool TryInstant(string? text, out DateTimeOffset instant)
    {
        instant = default;
        return text is { Length: >= 10 } && char.IsAsciiDigit(text[0]) && text[4] == '-'
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out instant);
    }

    /// <summary>A scalar as the text of a JSON leaf.</summary>
    public static string LeafText(object? value) => value switch
    {
        bool flag => flag ? "true" : "false",
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        DateTimeOffset instant => Instant(instant),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        null => string.Empty,
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>A JSON leaf as the filters test it: its path, the separator, and its value as text.</summary>
    public static string Leaf(string path, string value) => $"{path}{AzureSearchLayout.PathSeparator}{value}";

    private static long Integer(JsonValue value) =>
        value.TryGetValue<long>(out var integer) ? integer : (long)double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture);

    private static JsonNode? Value(object? value, FieldSpec spec, string id)
    {
        if (value is null)
        {
            return null;
        }

        if (spec.IsArray)
        {
            var items = new JsonArray();
            foreach (var item in value is IEnumerable sequence and not string ? sequence.Cast<object?>() : [value])
            {
                items.Add(Scalar(item, spec, id));
            }

            return items;
        }

        return Scalar(value is IEnumerable sequence2 and not string ? sequence2.Cast<object?>().FirstOrDefault() : value, spec, id);
    }

    private static JsonNode? Scalar(object? value, FieldSpec spec, string id)
    {
        try
        {
            return value switch
            {
                null => null,
                _ when spec.Type is FieldType.Keyword or FieldType.Text => value is string text ? text : LeafText(value),
                _ when spec.Type == FieldType.Integer => Convert.ToInt64(value, CultureInfo.InvariantCulture),
                _ when spec.Type == FieldType.Float => Finite(Convert.ToDouble(value, CultureInfo.InvariantCulture)),
                _ when spec.Type == FieldType.Boolean => Convert.ToBoolean(value, CultureInfo.InvariantCulture),
                DateTimeOffset instant => Instant(instant),
                DateTime moment => Instant(new DateTimeOffset(moment.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(moment, DateTimeKind.Utc) : moment)),
                string text when TryInstant(text, out var parsed) => Instant(parsed),
                _ => throw new FormatException("not an instant"),
            };
        }
        catch (Exception exception) when (exception is FormatException or InvalidCastException or OverflowException)
        {
            throw new PermanentPortException($"The field '{spec.Name}' of the record '{id}' cannot hold the value '{value}': it is a {spec.Type} field.", exception);
        }
    }

    private static double Finite(double number) => double.IsFinite(number)
        ? number
        : throw new FormatException($"A field cannot hold {number.ToString(CultureInfo.InvariantCulture)}.");

    // A value of a JSON field as JSON: a map, a list, a scalar; an instant as its text.
    private static JsonNode? Json(object? value)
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
            case float or double or decimal or ulong:
                var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return double.IsFinite(number) ? number : throw new PermanentPortException("A JSON field cannot hold a number JSON has no form for.");
            case DateTimeOffset instant:
                return Instant(instant);
            case JsonElement element:
                return element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? null : JsonNode.Parse(element.GetRawText());
            case JsonNode node:
                return node.DeepClone();
            case IReadOnlyDictionary<string, object?> map:
                return Map(map);
            case IDictionary<string, object?> map:
                return Map(map.AsReadOnly());
            case IEnumerable sequence:
                var list = new JsonArray();
                foreach (var item in sequence)
                {
                    list.Add(Json(item));
                }

                return list;
            default:
                return Convert.ToString(value, CultureInfo.InvariantCulture);
        }
    }

    private static JsonObject Map(IReadOnlyDictionary<string, object?> map)
    {
        var structure = new JsonObject();
        foreach (var (key, item) in map)
        {
            structure[key] = Json(item);
        }

        return structure;
    }

    // Every leaf of a JSON value: an object's members under their paths, an array's items under its own.
    private static void Leaves(string path, JsonNode node, JsonArray leaves, JsonArray paths, JsonArray typed)
    {
        switch (node)
        {
            case JsonObject structure:
                foreach (var (key, member) in structure)
                {
                    if (member is not null)
                    {
                        Leaves($"{path}.{key}", member, leaves, paths, typed);
                    }
                }

                break;
            case JsonArray list:
                foreach (var item in list.OfType<JsonNode>())
                {
                    Leaves(path, item, leaves, paths, typed);
                }

                break;
            case JsonValue value:
                if (!paths.Any(existing => existing!.GetValue<string>() == path))
                {
                    paths.Add(path);
                }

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
                        var number = double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture);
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

    private static string? Text(JsonObject document, string field) =>
        document[field] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
}
