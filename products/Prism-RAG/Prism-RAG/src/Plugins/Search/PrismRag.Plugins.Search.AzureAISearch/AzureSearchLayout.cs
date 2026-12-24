using System.Text.Json.Nodes;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.AzureAISearch;

/// <summary>
/// The fields of a collection and the index definition that holds them. Every field of the platform is a field of the
/// index of the same name; the scope fields and the record's key are fields of every index; a JSON field is kept as its
/// text, with three fields beside it that the filters test: its leaves (a path, a separator and a value), its paths, and
/// its numbers and instants by path. The fields are read back from the definition, so the index needs no other record of
/// them. A keyword field is searchable with the <c>keyword</c> analyser, so that the text tests of a filter can match it.
/// </summary>
internal sealed class AzureSearchLayout
{
    /// <summary>The field that holds a record's key: its workspace and id, encoded as the service allows a key.</summary>
    public const string KeyField = "prismrag_key";

    /// <summary>What separates a JSON leaf's path from its value.</summary>
    public const char PathSeparator = '\u001f';

    /// <summary>The scope fields every index has: the id and the workspace, dataset and document ids, all keywords.</summary>
    public static readonly IReadOnlyList<string> ScopeKeywords = [IndexFields.Id, IndexFields.WorkspaceId, IndexFields.DatasetId, IndexFields.DocumentId];

    private const string LeavesSuffix = "__leaves";
    private const string PathsSuffix = "__paths";
    private const string TypedSuffix = "__typed";
    private const string KeywordAnalyzer = "keyword";

    private static readonly string[] _languages = ["ar", "cs", "da", "de", "el", "en", "es", "fi", "fr", "hi", "hu", "it", "ja", "ko", "nl", "no", "pl", "pt-br", "ru", "sv", "th", "tr", "zh-hans"];

    private readonly Dictionary<string, FieldSpec> _fields;

    public AzureSearchLayout(CollectionName name, IEnumerable<FieldSpec> fields)
    {
        Name = name;
        _fields = fields.ToDictionary(field => field.Name, StringComparer.Ordinal);
    }

    /// <summary>The collection.</summary>
    public CollectionName Name { get; }

    /// <summary>The platform's fields, without the scope fields.</summary>
    public IEnumerable<FieldSpec> Fields => _fields.Values;

    /// <summary>The dense vector field, if the collection has one.</summary>
    public FieldSpec? Vector => _fields.Values.FirstOrDefault(spec => spec.Type == FieldType.DenseVector);

    /// <summary>The text fields, which a lexical query searches unless it names others.</summary>
    public IReadOnlyList<string> TextFields => [.. _fields.Values.Where(spec => spec.Type == FieldType.Text).Select(spec => spec.Name).Order(StringComparer.Ordinal)];

    /// <summary>The field of a name, or null; a scope field is a keyword (the generation a whole number).</summary>
    public FieldSpec? Find(string field) => field switch
    {
        IndexFields.Id or IndexFields.WorkspaceId or IndexFields.DatasetId or IndexFields.DocumentId => FieldSpec.Keyword(field),
        IndexFields.Generation => FieldSpec.Integer(field),
        _ => _fields.GetValueOrDefault(field),
    };

    /// <summary>The JSON field a dotted path starts with, and the path, or null when the path is not inside a JSON field.</summary>
    public (FieldSpec Field, string Path)? JsonPath(string field)
    {
        var dot = field.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 && _fields.GetValueOrDefault(field[..dot]) is { Type: FieldType.Json } json ? (json, field) : null;
    }

    /// <summary>The field of a JSON field's leaves.</summary>
    public static string Leaves(string field) => field + LeavesSuffix;

    /// <summary>The field of a JSON field's paths.</summary>
    public static string Paths(string field) => field + PathsSuffix;

    /// <summary>The field of a JSON field's numbers and instants by path.</summary>
    public static string Typed(string field) => field + TypedSuffix;

    /// <summary>True for a field the plugin adds, which a record never has.</summary>
    public static bool IsInternal(string field) => field == KeyField || field.Contains("__", StringComparison.Ordinal);

    /// <summary>The name of the vector profile of a metric.</summary>
    public static string Profile(VectorMetric metric) => $"prismrag-{Metric(metric)}";

    /// <summary>The same layout with the fields of a description it lacks.</summary>
    /// <exception cref="PermanentPortException">A field of the description has another type than the index's.</exception>
    public AzureSearchLayout Extend(CollectionSpec spec)
    {
        var fields = new Dictionary<string, FieldSpec>(_fields, StringComparer.Ordinal);
        foreach (var field in spec.Fields)
        {
            if (fields.TryGetValue(field.Name, out var existing))
            {
                if (existing.Type != field.Type || existing.IsArray != field.IsArray)
                {
                    throw new PermanentPortException($"The field '{field.Name}' of the collection '{Name}' is a {existing.Type} already; it cannot become a {field.Type}.");
                }
            }
            else
            {
                fields[field.Name] = field;
            }
        }

        return new AzureSearchLayout(Name, fields.Values);
    }

    /// <summary>The definition of a new index for these fields.</summary>
    public JsonObject Definition(string index, AzureAISearchOptions options)
    {
        var fields = new JsonArray
        {
            new JsonObject { ["name"] = KeyField, ["type"] = "Edm.String", ["key"] = true, ["filterable"] = true, ["sortable"] = true, ["retrievable"] = true, ["searchable"] = false },
        };
        foreach (var scope in ScopeKeywords)
        {
            fields.Add(Keyword(scope, isArray: false));
        }

        fields.Add(Number(IndexFields.Generation, "Edm.Int64", isArray: false));
        foreach (var field in _fields.Values.OrderBy(field => field.Name, StringComparer.Ordinal))
        {
            foreach (var definition in FieldDefinitions(field, options))
            {
                fields.Add(definition);
            }
        }

        return new JsonObject
        {
            ["name"] = index,
            ["fields"] = fields,
            ["vectorSearch"] = VectorSearch(options),
        };
    }

    /// <summary>The field definitions of a platform field: one, or four for a JSON field.</summary>
    /// <exception cref="CapabilityNotSupportedException">The field is a sparse vector.</exception>
    public static IEnumerable<JsonObject> FieldDefinitions(FieldSpec field, AzureAISearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(options);
        if (field.Name.Contains("__", StringComparison.Ordinal) || field.Name == KeyField || !char.IsAsciiLetter(field.Name[0]))
        {
            throw new PermanentPortException($"Azure AI Search cannot hold a field named '{field.Name}': a name starts with a letter and has no double underscore.");
        }

        switch (field.Type)
        {
            case FieldType.Keyword:
                yield return Keyword(field.Name, field.IsArray);
                break;
            case FieldType.Text:
                yield return new JsonObject
                {
                    ["name"] = field.Name,
                    ["type"] = field.IsArray ? "Collection(Edm.String)" : "Edm.String",
                    ["searchable"] = true,
                    ["filterable"] = true,
                    ["retrievable"] = true,
                    ["sortable"] = false,
                    ["facetable"] = false,
                    ["analyzer"] = Analyzer(field, options),
                };
                break;
            case FieldType.Integer:
                yield return Number(field.Name, "Edm.Int64", field.IsArray);
                break;
            case FieldType.Float:
                yield return Number(field.Name, "Edm.Double", field.IsArray);
                break;
            case FieldType.Boolean:
                yield return Number(field.Name, "Edm.Boolean", field.IsArray);
                break;
            case FieldType.DateTime:
                yield return Number(field.Name, "Edm.DateTimeOffset", field.IsArray);
                break;
            case FieldType.DenseVector:
                yield return new JsonObject
                {
                    ["name"] = field.Name,
                    ["type"] = "Collection(Edm.Single)",
                    ["searchable"] = true,
                    ["retrievable"] = true,
                    ["stored"] = true,
                    ["dimensions"] = field.Dimensions,
                    ["vectorSearchProfile"] = Profile(field.Metric ?? VectorMetric.Cosine),
                };
                break;
            case FieldType.Json:
                yield return new JsonObject
                {
                    ["name"] = field.Name,
                    ["type"] = "Edm.String",
                    ["searchable"] = false,
                    ["filterable"] = false,
                    ["retrievable"] = true,
                    ["sortable"] = false,
                    ["facetable"] = false,
                };
                yield return Hidden(Leaves(field.Name));
                yield return Hidden(Paths(field.Name));
                yield return new JsonObject
                {
                    ["name"] = Typed(field.Name),
                    ["type"] = "Collection(Edm.ComplexType)",
                    ["fields"] = new JsonArray
                    {
                        new JsonObject { ["name"] = "p", ["type"] = "Edm.String", ["filterable"] = true, ["retrievable"] = false, ["searchable"] = false },
                        new JsonObject { ["name"] = "n", ["type"] = "Edm.Double", ["filterable"] = true, ["retrievable"] = false },
                        new JsonObject { ["name"] = "d", ["type"] = "Edm.DateTimeOffset", ["filterable"] = true, ["retrievable"] = false },
                    },
                };
                break;
            default:
                throw new CapabilityNotSupportedException(SearchAzureAISearchPlugin.ProviderKey, nameof(SearchCapabilities.Sparse));
        }
    }

    /// <summary>The platform's fields of an index, read from its definition.</summary>
    /// <exception cref="PermanentPortException">The index was not made by this plugin.</exception>
    public static AzureSearchLayout Read(CollectionName name, JsonObject definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var fields = definition["fields"]?.AsArray().OfType<JsonObject>().ToList() ?? [];
        if (!fields.Any(field => field["name"]?.GetValue<string>() == KeyField))
        {
            throw new PermanentPortException($"The index of the collection '{name}' was not made by this plugin: it has no '{KeyField}' field.");
        }

        var names = fields.Select(field => field["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var specs = new List<FieldSpec>();
        foreach (var field in fields)
        {
            var fieldName = field["name"]!.GetValue<string>();
            if (IsInternal(fieldName) || ScopeKeywords.Contains(fieldName) || fieldName == IndexFields.Generation)
            {
                continue;
            }

            var type = field["type"]!.GetValue<string>();
            var isArray = type.StartsWith("Collection(", StringComparison.Ordinal);
            var analyzer = field["analyzer"]?.GetValue<string>();
            specs.Add(type switch
            {
                "Collection(Edm.Single)" => FieldSpec.DenseVector(fieldName, field["dimensions"]!.GetValue<int>(), MetricOf(field["vectorSearchProfile"]?.GetValue<string>())),
                "Edm.String" when names.Contains(Leaves(fieldName)) => FieldSpec.Json(fieldName),
                "Edm.String" or "Collection(Edm.String)" when analyzer == KeywordAnalyzer => FieldSpec.Keyword(fieldName, isArray),
                "Edm.String" or "Collection(Edm.String)" => FieldSpec.Text(fieldName, isArray: isArray),
                "Edm.Int64" or "Edm.Int32" or "Collection(Edm.Int64)" or "Collection(Edm.Int32)" => FieldSpec.Integer(fieldName, isArray),
                "Edm.Double" => FieldSpec.Float(fieldName),
                "Edm.Boolean" => FieldSpec.Boolean(fieldName),
                "Edm.DateTimeOffset" => FieldSpec.DateTime(fieldName),
                _ => throw new PermanentPortException($"The field '{fieldName}' of the collection '{name}' has the type {type}, which this plugin does not make."),
            });
        }

        return new AzureSearchLayout(name, specs);
    }

    private static JsonObject Keyword(string name, bool isArray) => new()
    {
        ["name"] = name,
        ["type"] = isArray ? "Collection(Edm.String)" : "Edm.String",
        ["searchable"] = true,
        ["filterable"] = true,
        ["retrievable"] = true,
        ["sortable"] = !isArray,
        ["facetable"] = true,
        ["analyzer"] = KeywordAnalyzer,
    };

    private static JsonObject Number(string name, string type, bool isArray) => new()
    {
        ["name"] = name,
        ["type"] = isArray ? $"Collection({type})" : type,
        ["filterable"] = true,
        ["retrievable"] = true,
        ["sortable"] = !isArray,
        ["facetable"] = true,
    };

    private static JsonObject Hidden(string name) => new()
    {
        ["name"] = name,
        ["type"] = "Collection(Edm.String)",
        ["searchable"] = false,
        ["filterable"] = true,
        ["retrievable"] = false,
        ["facetable"] = false,
    };

    private static string Analyzer(FieldSpec field, AzureAISearchOptions options) =>
        _languages.FirstOrDefault(language => string.Equals(language, field.Language, StringComparison.OrdinalIgnoreCase)) is { } known ? $"{known}.lucene" : options.Analyzer;

    private static JsonObject VectorSearch(AzureAISearchOptions options)
    {
        var algorithms = new JsonArray();
        var profiles = new JsonArray();
        foreach (var metric in Enum.GetValues<VectorMetric>())
        {
            var algorithm = $"prismrag-hnsw-{Metric(metric)}";
            algorithms.Add(new JsonObject
            {
                ["name"] = algorithm,
                ["kind"] = "hnsw",
                ["hnswParameters"] = new JsonObject { ["m"] = options.HnswM, ["efConstruction"] = options.HnswEfConstruction, ["efSearch"] = options.HnswEfSearch, ["metric"] = Metric(metric) },
            });
            profiles.Add(new JsonObject { ["name"] = Profile(metric), ["algorithm"] = algorithm });
        }

        return new JsonObject { ["algorithms"] = algorithms, ["profiles"] = profiles };
    }

    private static string Metric(VectorMetric metric) => metric switch
    {
        VectorMetric.DotProduct => "dotProduct",
        VectorMetric.Euclidean => "euclidean",
        _ => "cosine",
    };

    private static VectorMetric MetricOf(string? profile) => profile switch
    {
        "prismrag-dotProduct" => VectorMetric.DotProduct,
        "prismrag-euclidean" => VectorMetric.Euclidean,
        _ => VectorMetric.Cosine,
    };
}
