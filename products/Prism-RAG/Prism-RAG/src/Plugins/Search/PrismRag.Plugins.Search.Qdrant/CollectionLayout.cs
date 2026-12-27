using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.Qdrant;

/// <summary>
/// How a collection is laid out in Qdrant: its fields, kept in the collection's metadata as the register of the
/// PostgreSQL store keeps them; the named vectors; the payload index each field type gets; and the id of each point.
/// </summary>
internal sealed class CollectionLayout
{
    /// <summary>The key of the collection metadata that holds the fields.</summary>
    public const string MetadataKey = "prismrag_fields";

    /// <summary>The name of the sparse vector of the lexical leg.</summary>
    public const string LexicalVector = "_prismrag_lexical";

    private readonly Dictionary<string, FieldSpec> _fields;

    public CollectionLayout(CollectionName name, IReadOnlyList<FieldSpec> fields)
    {
        Name = name;
        Fields = fields;
        _fields = fields.ToDictionary(field => field.Name, StringComparer.Ordinal);
        Vectors = [.. fields.Where(field => field.Type == FieldType.DenseVector)];
        TextFields = [.. fields.Where(field => field.Type == FieldType.Text).Select(field => field.Name)];
    }

    /// <summary>The collection.</summary>
    public CollectionName Name { get; }

    /// <summary>Its fields, in the order they were added.</summary>
    public IReadOnlyList<FieldSpec> Fields { get; }

    /// <summary>Its dense vector fields, each a named vector.</summary>
    public IReadOnlyList<FieldSpec> Vectors { get; }

    /// <summary>The fields analysed for the lexical leg.</summary>
    public IReadOnlyList<string> TextFields { get; }

    /// <summary>The vector a record's <see cref="IndexRecord.Vector"/> goes in, or null for a collection without one.</summary>
    public FieldSpec? Vector => Find(IndexFields.Vector) is { Type: FieldType.DenseVector } vector ? vector : (Vectors.Count > 0 ? Vectors[0] : null);

    /// <summary>The field with the given name, or null.</summary>
    public FieldSpec? Find(string name) => _fields.GetValueOrDefault(name);

    /// <summary>True for a text field of the collection.</summary>
    public bool IsText(string name) => _fields.TryGetValue(name, out var field) && field.Type == FieldType.Text;

    /// <summary>
    /// The id of a record's point: a hash of its tenant's UTF-8 bytes, a zero byte and its id's UTF-8 bytes, so that the
    /// same id in two tenants is two points. The zero byte cannot occur in a tenant, so no two pairs give the same bytes.
    /// </summary>
    public static Guid PointId(TenantId tenant, string recordId)
    {
        ArgumentNullException.ThrowIfNull(recordId);
        var tenantText = tenant.Value;
        var tenantLength = Encoding.UTF8.GetByteCount(tenantText);
        var bytes = new byte[tenantLength + 1 + Encoding.UTF8.GetMaxByteCount(recordId.Length)];
        Encoding.UTF8.GetBytes(tenantText, bytes);
        bytes[tenantLength] = 0;
        var length = tenantLength + 1 + Encoding.UTF8.GetBytes(recordId, bytes.AsSpan(tenantLength + 1));
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(bytes.AsSpan(0, length), hash);

        // A version 8 UUID (RFC 9562): the bits of the version and the variant are set, the rest are the hash's.
        hash[6] = (byte)((hash[6] & 0x0F) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash[..16], bigEndian: true);
    }

    /// <summary>The fields as the collection's metadata holds them.</summary>
    public string Serialise() => JsonSerializer.Serialize(Fields.Select(field => new StoredField(field.Name, field.Type, field.IsArray, field.Language, field.Dimensions, field.Metric)), JsonSerializerOptions.Web);

    /// <summary>The fields read back from the collection's metadata.</summary>
    public static CollectionLayout Read(CollectionName name, string json)
    {
        var stored = JsonSerializer.Deserialize<List<StoredField>>(json, JsonSerializerOptions.Web) ?? [];
        return new CollectionLayout(name, [.. stored.Select(field => field.ToSpec())]);
    }

    /// <summary>The layout with the fields of a spec it lacks added at the end. A field it has keeps its type.</summary>
    public CollectionLayout Extend(CollectionSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var added = spec.Fields.Where(field => !_fields.ContainsKey(field.Name)).ToList();
        return added.Count == 0 ? this : new CollectionLayout(Name, [.. Fields, .. added]);
    }

    private sealed record StoredField(string Name, FieldType Type, bool IsArray, string? Language, int? Dimensions, VectorMetric? Metric)
    {
        public FieldSpec ToSpec() => Type switch
        {
            FieldType.Keyword => FieldSpec.Keyword(Name, IsArray),
            FieldType.Text => FieldSpec.Text(Name, Language, IsArray),
            FieldType.Integer => FieldSpec.Integer(Name, IsArray),
            FieldType.Float => FieldSpec.Float(Name),
            FieldType.Boolean => FieldSpec.Boolean(Name),
            FieldType.DateTime => FieldSpec.DateTime(Name),
            FieldType.DenseVector => FieldSpec.DenseVector(Name, Dimensions ?? 1, Metric ?? VectorMetric.Cosine),
            FieldType.SparseVector => FieldSpec.SparseVector(Name),
            _ => FieldSpec.Json(Name),
        };
    }
}
