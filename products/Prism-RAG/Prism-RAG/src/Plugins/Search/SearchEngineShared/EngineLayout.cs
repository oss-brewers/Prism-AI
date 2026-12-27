using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.Engines;

/// <summary>
/// How a collection is laid out in an index of Elasticsearch or OpenSearch (one source, linked into both plugins): its
/// fields, kept in the mapping's <c>_meta</c> as the register of the PostgreSQL store keeps them; the native type of each
/// field; the analysed copies of each text field, one per language; and the leaves of the JSON fields, which filters
/// test. Fields the plugin adds start with <see cref="InternalPrefix"/> and are never returned.
/// </summary>
internal sealed class EngineLayout
{
    /// <summary>The key of the mapping's <c>_meta</c> that holds the fields.</summary>
    public const string MetaKey = "prismrag_fields";

    /// <summary>What every field the plugin adds to a document starts with.</summary>
    public const string InternalPrefix = "prismrag__";

    /// <summary>The keyword field of a record's JSON leaves, each the path and the value apart by <see cref="PathSeparator"/>.</summary>
    public const string JsonLeaves = InternalPrefix + "json";

    /// <summary>The nested field of a record's numeric and instant JSON leaves: the path <c>p</c>, the number <c>n</c>, the instant <c>d</c>.</summary>
    public const string TypedLeaves = InternalPrefix + "typed";

    /// <summary>What separates a JSON leaf's path from its value.</summary>
    public const char PathSeparator = '\u001f';

    /// <summary>
    /// The longest text an exact test (equality, prefix, substring, order) reads, in characters: Lucene keeps a term of at
    /// most 32,766 bytes, which 8,191 characters of four bytes fill. A longer value is searched as text but not tested exactly.
    /// </summary>
    public const int ExactTextLength = 8191;

    /// <summary>The fields every record has as properties of its own.</summary>
    public static readonly IReadOnlySet<string> ScopeFields = new HashSet<string>(StringComparer.Ordinal)
    {
        IndexFields.Id, IndexFields.TenantId, IndexFields.DatasetId, IndexFields.DocumentId, IndexFields.Generation,
    };

    private readonly Dictionary<string, FieldSpec> _fields;

    public EngineLayout(CollectionName name, IReadOnlyList<FieldSpec> fields)
    {
        Name = name;
        Fields = fields;
        _fields = fields.ToDictionary(field => field.Name, StringComparer.Ordinal);
        TextFields = [.. fields.Where(field => field.Type == FieldType.Text).Select(field => field.Name)];
        JsonFields = [.. fields.Where(field => field.Type == FieldType.Json).Select(field => field.Name)];
    }

    /// <summary>The collection.</summary>
    public CollectionName Name { get; }

    /// <summary>Its fields, in the order they were added.</summary>
    public IReadOnlyList<FieldSpec> Fields { get; }

    /// <summary>The fields analysed for the lexical leg.</summary>
    public IReadOnlyList<string> TextFields { get; }

    /// <summary>The JSON fields, whose leaves filters test.</summary>
    public IReadOnlyList<string> JsonFields { get; }

    /// <summary>The vector a record's <see cref="IndexRecord.Vector"/> goes in, or null for a collection without one.</summary>
    public FieldSpec? Vector => Find(IndexFields.Vector) is { Type: FieldType.DenseVector } vector
        ? vector
        : Fields.FirstOrDefault(spec => spec.Type == FieldType.DenseVector);

    /// <summary>The field with the given name, or null.</summary>
    public FieldSpec? Find(string name) => _fields.GetValueOrDefault(name);

    /// <summary>True for a text field of the collection.</summary>
    public bool IsText(string name) => _fields.TryGetValue(name, out var field) && field.Type == FieldType.Text;

    /// <summary>The JSON field a dotted path lies in, such as <c>metadata</c> for <c>metadata.author</c>, or null.</summary>
    public string? JsonFieldOf(string path)
    {
        if (_fields.TryGetValue(path, out var whole))
        {
            return whole.Type == FieldType.Json ? path : null;
        }

        var dot = path.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 && _fields.TryGetValue(path[..dot], out var field) && field.Type == FieldType.Json ? path[..dot] : null;
    }

    /// <summary>The analysed copy of a text field for the records of one language.</summary>
    public static string TextCopy(string field, string language) => $"{InternalPrefix}{field}__{language}";

    /// <summary>The text field an analysed copy belongs to, or null for any other field.</summary>
    public static string? TextFieldOf(string copy)
    {
        if (!copy.StartsWith(InternalPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var rest = copy[InternalPrefix.Length..];
        var separator = rest.LastIndexOf("__", StringComparison.Ordinal);
        return separator > 0 ? rest[..separator] : null;
    }

    /// <summary>
    /// The id of a record's document in the index: its tenant and its id, so that the same id in two tenants is two
    /// documents. A tenant has no colon, so the colon after it is where it ends.
    /// </summary>
    public static string DocumentId(PrismRag.SharedKernel.Ids.TenantId tenant, string recordId)
    {
        ArgumentNullException.ThrowIfNull(recordId);
        var id = $"{tenant.Value}:{recordId}";
        if (System.Text.Encoding.UTF8.GetByteCount(id) <= 512)
        {
            return id;
        }

        // The index keeps ids of at most 512 bytes: a longer record id is replaced by its hash.
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(recordId));
        return $"{tenant.Value}:#{Convert.ToHexStringLower(hash)}";
    }

    /// <summary>The fields as the mapping's <c>_meta</c> holds them.</summary>
    public string Serialise() =>
        JsonSerializer.Serialize(Fields.Select(field => new StoredField(field.Name, field.Type, field.IsArray, field.Language, field.Dimensions, field.Metric)), JsonSerializerOptions.Web);

    /// <summary>The fields read back from the mapping's <c>_meta</c>.</summary>
    public static EngineLayout Read(CollectionName name, string json)
    {
        var stored = JsonSerializer.Deserialize<List<StoredField>>(json, JsonSerializerOptions.Web) ?? [];
        return new EngineLayout(name, [.. stored.Select(field => field.ToSpec())]);
    }

    /// <summary>The layout with the fields of a spec it lacks added at the end. A field it has keeps its type.</summary>
    public EngineLayout Extend(CollectionSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var added = spec.Fields.Where(field => !_fields.ContainsKey(field.Name)).ToList();
        return added.Count == 0 ? this : new EngineLayout(Name, [.. Fields, .. added]);
    }

    /// <summary>
    /// The mapping's properties and <c>_meta</c>: the scope fields as keywords, each field in its native type, a text
    /// field as a keyword (for exact tests) and an analysed copy for each language, and the JSON leaves.
    /// </summary>
    public JsonObject Mapping(EngineDialect dialect, EngineLanguages languages)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(languages);
        var properties = new JsonObject
        {
            [IndexFields.Id] = Keyword(),
            [IndexFields.TenantId] = Keyword(),
            [IndexFields.DatasetId] = Keyword(),
            [IndexFields.DocumentId] = Keyword(),
            [IndexFields.Generation] = Type("long"),
            [JsonLeaves] = Keyword(ExactTextLength),
            [TypedLeaves] = new JsonObject
            {
                ["type"] = "nested",
                ["properties"] = new JsonObject { ["p"] = Keyword(), ["n"] = Type("double"), ["d"] = Type("date") },
            },
        };

        foreach (var field in Fields.Where(field => !ScopeFields.Contains(field.Name)))
        {
            switch (field.Type)
            {
                case FieldType.Text:
                    properties[field.Name] = Keyword(ExactTextLength);
                    foreach (var language in languages.Keys)
                    {
                        properties[TextCopy(field.Name, language)] = new JsonObject { ["type"] = "text", ["analyzer"] = EngineLanguages.AnalyzerOf(language) };
                    }

                    break;
                case FieldType.DenseVector:
                    properties[field.Name] = dialect.VectorMapping(field);
                    break;
                case FieldType.SparseVector or FieldType.Json:
                    // Kept as it is and not indexed: a JSON field is tested through its leaves.
                    properties[field.Name] = new JsonObject { ["type"] = "object", ["enabled"] = false };
                    break;
                default:
                    properties[field.Name] = Type(field.Type switch
                    {
                        FieldType.Integer => "long",
                        FieldType.Float => "double",
                        FieldType.Boolean => "boolean",
                        FieldType.DateTime => "date",
                        _ => "keyword",
                    });
                    break;
            }
        }

        return new JsonObject
        {
            ["dynamic"] = false,
            ["_routing"] = new JsonObject { ["required"] = true },
            ["_meta"] = new JsonObject { [MetaKey] = Serialise() },
            ["properties"] = properties,
        };
    }

    private static JsonObject Type(string type) => new() { ["type"] = type };

    private static JsonObject Keyword(int? ignoreAbove = null)
    {
        var keyword = Type("keyword");
        if (ignoreAbove is { } length)
        {
            keyword["ignore_above"] = length;
        }

        return keyword;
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

/// <summary>
/// The languages whose text the engine analyses apart, each with the engine's built-in analyser for it, and the
/// undetermined language, analysed by the standard analyser. A record is analysed in the language of its <c>lang</c>
/// field when that is one of them, and otherwise as undetermined; a query is analysed in each.
/// </summary>
internal sealed class EngineLanguages
{
    /// <summary>The key of the records in no language kept apart.</summary>
    public const string Undetermined = "und";

    private static readonly Dictionary<string, string> _analyzers = new(StringComparer.Ordinal)
    {
        ["ar"] = "arabic",
        ["bg"] = "bulgarian",
        ["ca"] = "catalan",
        ["cs"] = "czech",
        ["da"] = "danish",
        ["de"] = "german",
        ["el"] = "greek",
        ["en"] = "english",
        ["es"] = "spanish",
        ["eu"] = "basque",
        ["fa"] = "persian",
        ["fi"] = "finnish",
        ["fr"] = "french",
        ["ga"] = "irish",
        ["gl"] = "galician",
        ["hi"] = "hindi",
        ["hu"] = "hungarian",
        ["hy"] = "armenian",
        ["id"] = "indonesian",
        ["it"] = "italian",
        ["ja"] = "cjk",
        ["ko"] = "cjk",
        ["lt"] = "lithuanian",
        ["lv"] = "latvian",
        ["nl"] = "dutch",
        ["no"] = "norwegian",
        ["pt"] = "portuguese",
        ["ro"] = "romanian",
        ["ru"] = "russian",
        ["sv"] = "swedish",
        ["th"] = "thai",
        ["tr"] = "turkish",
        ["zh"] = "cjk",
    };

    private readonly string[] _keys;

    public EngineLanguages(IEnumerable<string> languages)
    {
        ArgumentNullException.ThrowIfNull(languages);
        _keys = [.. languages.Select(Primary).Where(key => key.Length > 0).Distinct(StringComparer.Ordinal), Undetermined];
    }

    /// <summary>The languages a record can be analysed in, the undetermined one last.</summary>
    public IReadOnlyList<string> Keys => _keys;

    /// <summary>True for a language the engine has a built-in analyser for.</summary>
    public static bool IsSupported(string language) => Primary(language ?? string.Empty).Length > 0;

    /// <summary>The key a record's language is analysed under.</summary>
    public string KeyOf(object? language) =>
        language is string text && Primary(text) is { Length: > 0 } primary && Array.IndexOf(_keys, primary) >= 0 ? primary : Undetermined;

    /// <summary>The engine's analyser of a language key.</summary>
    public static string AnalyzerOf(string key) => _analyzers.GetValueOrDefault(key, "standard");

    // The primary subtag of a language tag, in the form the analysers are keyed by, or empty for one without an analyser.
    private static string Primary(string language)
    {
        var dash = language.IndexOfAny(['-', '_']);
        var primary = (dash > 0 ? language[..dash] : language).Trim();
        return _analyzers.Keys.FirstOrDefault(key => key.Equals(primary, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
    }
}
