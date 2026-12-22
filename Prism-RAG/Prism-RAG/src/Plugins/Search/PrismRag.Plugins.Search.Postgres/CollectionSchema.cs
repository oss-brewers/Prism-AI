using System.Buffers;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>
/// A collection as the register holds it: its table, its fields with their portable types, and the columns those
/// fields have. Text fields have a <c>tsv_&lt;name&gt;</c> column each and the vector the <c>embedding</c> column;
/// every other field lives in the row's JSON document.
/// </summary>
internal sealed class CollectionSchema
{
    private readonly Dictionary<string, FieldSpec> _fields;

    public CollectionSchema(CollectionName name, IReadOnlyList<FieldSpec> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        Name = name;
        Fields = fields;
        _fields = fields.ToDictionary(field => field.Name, StringComparer.Ordinal);
        Vector = fields.FirstOrDefault(field => field.Type == FieldType.DenseVector);
    }

    public CollectionName Name { get; }

    /// <summary>The table, quoted.</summary>
    public string Table => $"\"{Name.Value}\"";

    public IReadOnlyList<FieldSpec> Fields { get; }

    /// <summary>The vector field, or null for a collection without vectors.</summary>
    public FieldSpec? Vector { get; }

    /// <summary>The field with the name given, or null.</summary>
    public FieldSpec? Find(string name) => _fields.GetValueOrDefault(name);

    /// <summary>True when the field is text, and so has a column the lexical leg searches.</summary>
    public bool IsText(string name) => Find(name)?.Type == FieldType.Text;

    /// <summary>The column of a text field's analysed text.</summary>
    public static string TextColumn(string field) => $"\"tsv_{field}\"";

    /// <summary>The description of fields the ensure function takes, one object per field, written the same way every time.</summary>
    public static string Describe(IEnumerable<FieldSpec> fields)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var field in fields)
            {
                writer.WriteStartObject();
                writer.WriteString("name", field.Name);
                writer.WriteString("type", TypeName(field.Type));
                writer.WriteBoolean("array", field.IsArray);
                if (field.Language is { } language)
                {
                    writer.WriteString("language", language);
                }

                if (field.Dimensions is { } dimensions)
                {
                    writer.WriteNumber("dimensions", dimensions);
                }

                if (field.Metric is { } metric)
                {
                    writer.WriteString("metric", MetricName(metric));
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Reads the fields the register holds for a collection.</summary>
    public static CollectionSchema Read(CollectionName name, string json)
    {
        using var document = JsonDocument.Parse(json);
        var fields = new List<FieldSpec>();
        foreach (var field in document.RootElement.EnumerateArray())
        {
            var fieldName = field.GetProperty("name").GetString()!;
            var isArray = field.TryGetProperty("array", out var array) && array.GetBoolean();
            fields.Add(field.GetProperty("type").GetString() switch
            {
                "keyword" => FieldSpec.Keyword(fieldName, isArray),
                "text" => FieldSpec.Text(fieldName, field.TryGetProperty("language", out var language) ? language.GetString() : null, isArray),
                "integer" => FieldSpec.Integer(fieldName, isArray),
                "float" => FieldSpec.Float(fieldName),
                "boolean" => FieldSpec.Boolean(fieldName),
                "datetime" => FieldSpec.DateTime(fieldName),
                "dense_vector" => FieldSpec.DenseVector(fieldName, field.GetProperty("dimensions").GetInt32(), Metric(field.GetProperty("metric").GetString())),
                "sparse_vector" => FieldSpec.SparseVector(fieldName),
                _ => FieldSpec.Json(fieldName),
            });
        }

        return new CollectionSchema(name, fields);
    }

    private static string TypeName(FieldType type) => type switch
    {
        FieldType.Keyword => "keyword",
        FieldType.Text => "text",
        FieldType.Integer => "integer",
        FieldType.Float => "float",
        FieldType.Boolean => "boolean",
        FieldType.DateTime => "datetime",
        FieldType.DenseVector => "dense_vector",
        FieldType.SparseVector => "sparse_vector",
        FieldType.Json => "json",
        _ => throw new PermanentPortException($"The store does not know the field type {type}."),
    };

    private static string MetricName(VectorMetric metric) => metric switch
    {
        VectorMetric.Cosine => "cosine",
        VectorMetric.DotProduct => "dot_product",
        VectorMetric.Euclidean => "euclidean",
        _ => throw new PermanentPortException($"The store does not know the vector metric {metric}."),
    };

    private static VectorMetric Metric(string? name) => name switch
    {
        "dot_product" => VectorMetric.DotProduct,
        "euclidean" => VectorMetric.Euclidean,
        _ => VectorMetric.Cosine,
    };
}
