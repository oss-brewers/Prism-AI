using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Search;

/// <summary>
/// What a search store can do itself. The platform reads these and supplies a fallback for what is missing,
/// so application code never tests for a product.
/// </summary>
[Flags]
public enum SearchCapabilities
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>Ranked full-text search with field boosts.</summary>
    Lexical = 1 << 0,

    /// <summary>Approximate nearest-neighbour vector search.</summary>
    Dense = 1 << 1,

    /// <summary>Learned or BM25 sparse vectors.</summary>
    Sparse = 1 << 2,

    /// <summary>Weighted-sum or reciprocal-rank fusion computed by the store.</summary>
    ServerSideFusion = 1 << 3,

    /// <summary>Additive numeric boosts such as priority and tag features.</summary>
    RankFeatures = 1 << 4,

    /// <summary>Regular-expression match over text.</summary>
    Regex = 1 << 5,

    /// <summary>The whole filter tree is evaluated by the store.</summary>
    FilterPushdown = 1 << 6,

    /// <summary>Highlighted fragments.</summary>
    Highlight = 1 << 7,

    /// <summary>Counts of records by field value.</summary>
    Facets = 1 << 8,

    /// <summary>Stable ordered iteration by fields.</summary>
    OrderedScan = 1 << 9,

    /// <summary>Fields can be patched without sending the record again.</summary>
    PartialUpdate = 1 << 10,

    /// <summary>Language analysers run in the store.</summary>
    ServerSideAnalysis = 1 << 11,

    /// <summary>Several named vectors in one record.</summary>
    MultiVector = 1 << 12,

    /// <summary>
    /// Fields other than vectors can be added to an existing collection in place, records and all. A store without it has a
    /// collection of an older schema rebuilt under its name by <c>prism-rag admin search migrate --schema</c> (L03, section 3; C7.2).
    /// </summary>
    AddFields = 1 << 13,
}

/// <summary>The portable type of a field. Each plugin maps it to the native type of its store.</summary>
public enum FieldType
{
    /// <summary>Text matched exactly.</summary>
    Keyword = 0,

    /// <summary>Text analysed for full-text search.</summary>
    Text = 1,

    /// <summary>A whole number.</summary>
    Integer = 2,

    /// <summary>A number with a fraction.</summary>
    Float = 3,

    /// <summary>True or false.</summary>
    Boolean = 4,

    /// <summary>An instant in time.</summary>
    DateTime = 5,

    /// <summary>A dense vector of a fixed number of dimensions.</summary>
    DenseVector = 6,

    /// <summary>A sparse vector.</summary>
    SparseVector = 7,

    /// <summary>A JSON value whose flattened keys can be filtered on.</summary>
    Json = 8,
}

/// <summary>How the distance between two dense vectors is measured.</summary>
public enum VectorMetric
{
    /// <summary>Cosine similarity.</summary>
    Cosine = 0,

    /// <summary>Dot product.</summary>
    DotProduct = 1,

    /// <summary>Euclidean distance.</summary>
    Euclidean = 2,
}

/// <summary>The names of the fields every chunk record has. A plugin maps them to its native schema.</summary>
public static class IndexFields
{
    /// <summary>The deterministic record id.</summary>
    public const string Id = "id";

    /// <summary>The tenant the record belongs to.</summary>
    public const string TenantId = "tenant_id";

    /// <summary>The dataset the record belongs to.</summary>
    public const string DatasetId = "dataset_id";

    /// <summary>The document the record was made from.</summary>
    public const string DocumentId = "document_id";

    /// <summary>The index generation of the document.</summary>
    public const string Generation = "generation";

    /// <summary>The kind of record: chunk, child, table, figure, summary and so on.</summary>
    public const string Kind = "kind";

    /// <summary>The reading order within the document.</summary>
    public const string Ordinal = "ordinal";

    /// <summary>The parent chunk of a child record.</summary>
    public const string ParentId = "parent_id";

    /// <summary>The body.</summary>
    public const string Text = "text";

    /// <summary>The document title and heading path.</summary>
    public const string Title = "title";

    /// <summary>Keywords.</summary>
    public const string Keywords = "keywords";

    /// <summary>Questions the record answers.</summary>
    public const string Questions = "questions";

    /// <summary>The contextual summary.</summary>
    public const string Summary = "summary";

    /// <summary>Tags.</summary>
    public const string Tags = "tags";

    /// <summary>Tag weights used as a rank feature.</summary>
    public const string TagFeatures = "tag_features";

    /// <summary>The retrieval priority of the dataset.</summary>
    public const string Priority = "priority";

    /// <summary>True when both the chunk and its document are enabled.</summary>
    public const string Available = "available";

    /// <summary>Page numbers.</summary>
    public const string Pages = "pages";

    /// <summary>Bounding boxes per page.</summary>
    public const string Positions = "positions";

    /// <summary>The section path.</summary>
    public const string HeadingPath = "heading_path";

    /// <summary>The blob key of the chunk image.</summary>
    public const string ImageRef = "image_ref";

    /// <summary>The number of tokens in the body.</summary>
    public const string TokenCount = "token_count";

    /// <summary>The language of the content.</summary>
    public const string Language = "lang";

    /// <summary>Document and chunk metadata.</summary>
    public const string Metadata = "metadata";

    /// <summary>A record's share of its dataset's priority, under 1 for a record that ranks itself lower, such as a paper's references.</summary>
    public const string Share = "priority_share";

    /// <summary>The link back to the source.</summary>
    public const string SourceUrl = "source_url";

    /// <summary>True when the record was added or edited by hand.</summary>
    public const string IsManual = "is_manual";

    /// <summary>The id of the record's chunk, which the record's own id hashes with its generation; manual changes name it (design document 02, section 4.3).</summary>
    public const string ChunkId = "chunk_id";

    /// <summary>When the record last changed.</summary>
    public const string UpdatedAt = "updated_at";

    /// <summary>The embedding.</summary>
    public const string Vector = "vector";

    /// <summary>The end user a memory record is about, for a memory that keeps each end user's items apart.</summary>
    public const string EndUser = "end_user";

    /// <summary>The agent whose run wrote a memory record.</summary>
    public const string AgentId = "agent_id";

    /// <summary>The session in which a memory record was written.</summary>
    public const string SessionId = "session_id";

    /// <summary>When what a memory record says happened, or was said.</summary>
    public const string At = "at";

    /// <summary>From when what a memory record says holds.</summary>
    public const string ValidFrom = "valid_from";

    /// <summary>Until when what a memory record says holds.</summary>
    public const string ValidTo = "valid_to";

    /// <summary>Whether a memory record was forgotten, which keeps it out of every search.</summary>
    public const string Forgotten = "forgotten";

    /// <summary>
    /// The platform principals that may read a chunk record of a document with a source access list (FR-CON-011, design
    /// document 07, section 3.3): <c>user:&lt;id&gt;</c>, <c>group:&lt;id&gt;</c> and the marker <see cref="DocumentAccess.Restricted"/>. A record
    /// without it is open to every reader of its dataset.
    /// </summary>
    public const string AclPrincipals = "acl_principals";

    /// <summary>
    /// For a compiled record whose access is by documents, the documents a caller must be able to read (L03, section 2.1;
    /// C7.2). A record without it is open to every reader of its dataset, as far as this field goes.
    /// </summary>
    public const string AclDocuments = "acl_documents";

    /// <summary>An entity record's type (L03, section 2.1; C5.4).</summary>
    public const string EntityType = "entity_type";

    /// <summary>The documents a compiled record rests on, whose access decides who may read it (L07, section 4; C5.4).</summary>
    public const string SourceDocuments = "source_documents";

    /// <summary>A community record's level, 0 the finest (L07, section 3.4; C5.6).</summary>
    public const string Level = "level";
}

/// <summary>
/// The name of a collection. Collections are shared by all workspaces and grouped by vector dimension, so
/// the name says what is stored and how wide its vectors are, for example <c>chunks_d1024</c>.
/// </summary>
public readonly record struct CollectionName
{
    private const int MaximumLength = 63;

    /// <summary>Creates a collection name.</summary>
    /// <exception cref="ArgumentException">The name is not a lower-case identifier of at most 63 characters.</exception>
    public CollectionName(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var valid = value.Length is > 0 and <= MaximumLength && value[0] is >= 'a' and <= 'z';
        for (var index = 1; valid && index < value.Length; index++)
        {
            valid = value[index] is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_';
        }

        Value = valid
            ? value
            : throw new ArgumentException(
                "A collection name starts with a lower-case letter and holds only lower-case letters, digits and underscores, 63 at most.",
                nameof(value));
    }

    /// <summary>The name.</summary>
    public string Value { get; }

    /// <summary>Reads a name a store gives back, such as one of the collections it lists, without throwing for one that is not valid.</summary>
    public static bool TryCreate(string? value, out CollectionName name)
    {
        var valid = value is { Length: > 0 and <= MaximumLength } && value[0] is >= 'a' and <= 'z'
            && value.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');
        name = valid ? new CollectionName(value!) : default;
        return valid;
    }

    /// <summary>True for the default value, which names nothing.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(Value);

    /// <summary>The collection of chunk records whose vectors have the given number of dimensions.</summary>
    public static CollectionName Chunks(int dimensions) => ForDimensions("chunks", dimensions);

    /// <summary>The collection of memory records whose vectors have the given number of dimensions.</summary>
    public static CollectionName Memory(int dimensions) => ForDimensions("memory", dimensions);

    /// <inheritdoc />
    public override string ToString() => Value ?? string.Empty;

    private static CollectionName ForDimensions(string family, int dimensions)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dimensions);
        return new CollectionName(string.Create(CultureInfo.InvariantCulture, $"{family}_d{dimensions}"));
    }
}

/// <summary>One field of a collection, with a portable type.</summary>
public sealed record FieldSpec
{
    private FieldSpec(string name, FieldType type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        Type = type;
    }

    /// <summary>The field name.</summary>
    public string Name { get; }

    /// <summary>The portable type.</summary>
    public FieldType Type { get; }

    /// <summary>True when the field holds several values.</summary>
    public bool IsArray { get; private init; }

    /// <summary>The language a text field is analysed in, or null to analyse it by the language of each record.</summary>
    public string? Language { get; private init; }

    /// <summary>The number of dimensions of a dense vector field.</summary>
    public int? Dimensions { get; private init; }

    /// <summary>How distance is measured in a dense vector field.</summary>
    public VectorMetric? Metric { get; private init; }

    /// <summary>A field matched exactly.</summary>
    public static FieldSpec Keyword(string name, bool isArray = false) => new(name, FieldType.Keyword) { IsArray = isArray };

    /// <summary>A field analysed for full-text search.</summary>
    public static FieldSpec Text(string name, string? language = null, bool isArray = false) =>
        new(name, FieldType.Text) { Language = language, IsArray = isArray };

    /// <summary>A whole-number field.</summary>
    public static FieldSpec Integer(string name, bool isArray = false) => new(name, FieldType.Integer) { IsArray = isArray };

    /// <summary>A field for numbers with a fraction.</summary>
    public static FieldSpec Float(string name) => new(name, FieldType.Float);

    /// <summary>A true-or-false field.</summary>
    public static FieldSpec Boolean(string name) => new(name, FieldType.Boolean);

    /// <summary>A field for instants in time.</summary>
    public static FieldSpec DateTime(string name) => new(name, FieldType.DateTime);

    /// <summary>A dense vector field.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The number of dimensions is not positive.</exception>
    public static FieldSpec DenseVector(string name, int dimensions, VectorMetric metric = VectorMetric.Cosine)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dimensions);
        return new FieldSpec(name, FieldType.DenseVector) { Dimensions = dimensions, Metric = metric };
    }

    /// <summary>A sparse vector field.</summary>
    public static FieldSpec SparseVector(string name) => new(name, FieldType.SparseVector);

    /// <summary>A JSON field whose flattened keys can be filtered on.</summary>
    public static FieldSpec Json(string name) => new(name, FieldType.Json);
}

/// <summary>A collection and its fields. Ensuring a collection is idempotent, and a change to it may only add fields.</summary>
public sealed record CollectionSpec
{
    /// <summary>Creates the description of a collection.</summary>
    /// <exception cref="ArgumentException">The name is empty, there are no fields, or two fields share a name.</exception>
    public CollectionSpec(CollectionName name, IReadOnlyList<FieldSpec> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);

        if (name.IsEmpty)
        {
            throw new ArgumentException("A collection needs a name.", nameof(name));
        }

        if (fields.Count == 0)
        {
            throw new ArgumentException("A collection needs at least one field.", nameof(fields));
        }

        if (fields.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() != fields.Count)
        {
            throw new ArgumentException("Two fields of a collection cannot share a name.", nameof(fields));
        }

        Name = name;
        Fields = [.. fields];
    }

    /// <summary>The name of the collection.</summary>
    public CollectionName Name { get; }

    /// <summary>Its fields.</summary>
    public IReadOnlyList<FieldSpec> Fields { get; }

    /// <summary>The field with the given name, or null.</summary>
    public FieldSpec? FindField(string name) => Fields.FirstOrDefault(field => string.Equals(field.Name, name, StringComparison.Ordinal));
}

/// <summary>What a store reports about a collection.</summary>
/// <param name="RecordCount">The number of records.</param>
/// <param name="SizeInBytes">The space it takes, when the store can tell.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CollectionStats(long RecordCount, long? SizeInBytes = null);

/// <summary>How many records of one dataset of one tenant a collection holds (L03, section 3; C7.2).</summary>
/// <param name="Tenant">The tenant.</param>
/// <param name="Dataset">The dataset, or the memory that stands as one.</param>
/// <param name="Records">Its records, available or not.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ScopeRecordCount(TenantId Tenant, DatasetId Dataset, long Records);

/// <summary>
/// The workspace and datasets a read or write is confined to. It is a required argument of every request, so
/// a query without a workspace cannot be expressed. Two scopes are equal when they name the same workspace
/// and the same set of datasets.
/// </summary>
public sealed record IndexScope
{
    /// <summary>Creates a scope.</summary>
    /// <exception cref="ArgumentException">The workspace is empty, there are no datasets, or a dataset id is empty.</exception>
    public IndexScope(TenantId workspace, IReadOnlyList<DatasetId> datasets)
    {
        ArgumentNullException.ThrowIfNull(datasets);

        if (workspace.IsEmpty)
        {
            throw new ArgumentException("A scope needs a workspace.", nameof(workspace));
        }

        if (datasets.Count == 0)
        {
            throw new ArgumentException("A scope needs at least one dataset.", nameof(datasets));
        }

        if (datasets.Any(dataset => dataset.IsEmpty))
        {
            throw new ArgumentException("A scope cannot hold an empty dataset id.", nameof(datasets));
        }

        Workspace = workspace;
        Datasets = [.. datasets.Distinct().OrderBy(dataset => dataset.Value)];
    }

    /// <summary>Creates a scope of one or more datasets.</summary>
    public IndexScope(TenantId workspace, params DatasetId[] datasets)
        : this(workspace, (IReadOnlyList<DatasetId>)datasets)
    {
    }

    /// <summary>The workspace.</summary>
    public TenantId Workspace { get; }

    /// <summary>The datasets, without duplicates and in a stable order.</summary>
    public IReadOnlyList<DatasetId> Datasets { get; }

    /// <inheritdoc />
    public bool Equals(IndexScope? other) =>
        other is not null && Workspace == other.Workspace && Datasets.SequenceEqual(other.Datasets);

    /// <inheritdoc />
    public override int GetHashCode() => Datasets.Aggregate(Workspace.GetHashCode(), (hash, dataset) => HashCode.Combine(hash, dataset));
}

/// <summary>A sparse vector: the indices that are set and the weight of each.</summary>
public sealed record SparseVector
{
    /// <summary>Creates a sparse vector.</summary>
    /// <exception cref="ArgumentException">There is not exactly one weight for every index.</exception>
    public SparseVector(ReadOnlyMemory<int> indices, ReadOnlyMemory<float> values)
    {
        if (indices.Length != values.Length)
        {
            throw new ArgumentException("A sparse vector needs one weight for every index.", nameof(values));
        }

        Indices = indices;
        Values = values;
    }

    /// <summary>The indices that are set.</summary>
    public ReadOnlyMemory<int> Indices { get; }

    /// <summary>The weight at each of those indices.</summary>
    public ReadOnlyMemory<float> Values { get; }

    /// <summary>The number of indices that are set.</summary>
    public int Count => Indices.Length;
}

/// <summary>One record of the search index. The index is a projection: every record can be rebuilt from the relational store and the blob store.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record IndexRecord
{
    /// <summary>The deterministic record id.</summary>
    public required string Id { get; init; }

    /// <summary>The tenant the record belongs to.</summary>
    public required TenantId Workspace { get; init; }

    /// <summary>The dataset the record belongs to.</summary>
    public required DatasetId Dataset { get; init; }

    /// <summary>The document the record was made from, when it was made from one.</summary>
    public DocumentId? Document { get; init; }

    /// <summary>The index generation of the document.</summary>
    public int Generation { get; init; }

    /// <summary>The other fields, by the names in <see cref="IndexFields"/>.</summary>
    public IReadOnlyDictionary<string, object?> Fields { get; init; } = FrozenDictionary<string, object?>.Empty;

    /// <summary>The embedding. Empty when the record was read without vectors.</summary>
    public ReadOnlyMemory<float> Vector { get; init; }

    /// <summary>The sparse vector, where the store keeps one.</summary>
    public SparseVector? Sparse { get; init; }

    /// <summary>Further named vectors, for a store that keeps several in one record.</summary>
    public IReadOnlyDictionary<string, ReadOnlyMemory<float>> NamedVectors { get; init; } = FrozenDictionary<string, ReadOnlyMemory<float>>.Empty;
}

/// <summary>A change to some fields of the records a filter selects.</summary>
public sealed record RecordPatch
{
    /// <summary>Creates a patch.</summary>
    /// <exception cref="ArgumentException">The patch changes nothing, or sets and removes the same field.</exception>
    public RecordPatch(IReadOnlyDictionary<string, object?>? set = null, IReadOnlyList<string>? remove = null)
    {
        Set = set ?? FrozenDictionary<string, object?>.Empty;
        Remove = remove is null ? [] : [.. remove];

        if (Set.Count == 0 && Remove.Count == 0)
        {
            throw new ArgumentException("A patch must set or remove at least one field.", nameof(set));
        }

        if (Remove.Any(Set.ContainsKey))
        {
            throw new ArgumentException("A patch cannot set and remove the same field.", nameof(remove));
        }
    }

    /// <summary>The fields to set, with their new values.</summary>
    public IReadOnlyDictionary<string, object?> Set { get; }

    /// <summary>The fields to remove.</summary>
    public IReadOnlyList<string> Remove { get; }
}

/// <summary>Which fields a read returns.</summary>
public sealed record FieldSelection
{
    private FieldSelection(IReadOnlyList<string> fields, bool includeVectors)
    {
        Fields = fields;
        IncludeVectors = includeVectors;
    }

    /// <summary>Every stored field, without the vectors. This is what a search returns unless told otherwise.</summary>
    public static FieldSelection Default { get; } = new([], includeVectors: false);

    /// <summary>Every stored field and the vectors. A migration between stores reads this.</summary>
    public static FieldSelection All { get; } = new([], includeVectors: true);

    /// <summary>The fields to return. Empty means every stored field.</summary>
    public IReadOnlyList<string> Fields { get; }

    /// <summary>True when the vectors are returned as well.</summary>
    public bool IncludeVectors { get; }

    /// <summary>True when every stored field is returned.</summary>
    public bool IsEverything => Fields.Count == 0;

    /// <summary>Only the named fields. The id and the scope fields are always returned.</summary>
    public static FieldSelection Only(params string[] fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return fields.Length == 0
            ? throw new ArgumentException("Name at least one field, or use the default selection.", nameof(fields))
            : new FieldSelection([.. fields.Distinct(StringComparer.Ordinal)], includeVectors: false);
    }

    /// <summary>The same selection with the vectors.</summary>
    public FieldSelection WithVectors() => new(Fields, includeVectors: true);

    /// <inheritdoc />
    public bool Equals(FieldSelection? other) =>
        other is not null && IncludeVectors == other.IncludeVectors && Fields.SequenceEqual(other.Fields, StringComparer.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() =>
        Fields.Aggregate(IncludeVectors.GetHashCode(), (hash, field) => HashCode.Combine(hash, field.GetHashCode(StringComparison.Ordinal)));
}

/// <summary>
/// The collection of chunk records for one vector dimension, with every field of L03, section 2.1. The scope fields and
/// the id are properties of every record, so they are not listed. There is no sparse vector field: no pipeline writes or
/// reads one, and stores that cannot hold one (the vector-store bridge, Azure AI Search) or cannot add one in place
/// (Qdrant) would refuse the collection or need it rebuilt for nothing (C7.2).
/// </summary>
public static class ChunkCollection
{
    /// <summary>The description of <see cref="CollectionName.Chunks"/> for vectors of the given number of dimensions.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The number of dimensions is not positive.</exception>
    public static CollectionSpec Spec(int dimensions) => new(CollectionName.Chunks(dimensions),
    [
        FieldSpec.Keyword(IndexFields.Kind),
        FieldSpec.Integer(IndexFields.Ordinal),
        FieldSpec.Keyword(IndexFields.ParentId),
        FieldSpec.Text(IndexFields.Text),
        FieldSpec.Text(IndexFields.Title),
        FieldSpec.Text(IndexFields.Keywords, isArray: true),
        FieldSpec.Text(IndexFields.Questions, isArray: true),
        FieldSpec.Text(IndexFields.Summary),
        FieldSpec.Keyword(IndexFields.Tags, isArray: true),
        FieldSpec.Json(IndexFields.TagFeatures),
        FieldSpec.Float(IndexFields.Priority),
        FieldSpec.Float(IndexFields.Share),
        FieldSpec.Boolean(IndexFields.Available),
        FieldSpec.Integer(IndexFields.Pages, isArray: true),
        FieldSpec.Json(IndexFields.Positions),
        FieldSpec.Keyword(IndexFields.HeadingPath, isArray: true),
        FieldSpec.Keyword(IndexFields.ImageRef),
        FieldSpec.Integer(IndexFields.TokenCount),
        FieldSpec.Keyword(IndexFields.Language),
        FieldSpec.Json(IndexFields.Metadata),
        FieldSpec.Keyword(IndexFields.SourceUrl),
        FieldSpec.Boolean(IndexFields.IsManual),
        FieldSpec.Keyword(IndexFields.ChunkId),
        FieldSpec.DateTime(IndexFields.UpdatedAt),
        FieldSpec.Keyword(IndexFields.AclPrincipals, isArray: true),
        FieldSpec.Keyword(IndexFields.AclDocuments, isArray: true),
        FieldSpec.Keyword(IndexFields.EntityType),
        FieldSpec.Keyword(IndexFields.SourceDocuments, isArray: true),
        FieldSpec.Integer(IndexFields.Level),
        FieldSpec.DenseVector(IndexFields.Vector, dimensions),
    ]);
}

/// <summary>
/// The collection of memory records for one vector dimension (design document 06, section 17): a memory's raw messages and
/// the items extracted from them, each in the scope of its memory, whose id stands as the dataset. The kind is the type of
/// memory (raw, semantic, episodic or procedural).
/// </summary>
public static class MemoryCollection
{
    /// <summary>The description of <see cref="CollectionName.Memory"/> for vectors of the given number of dimensions.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The number of dimensions is not positive.</exception>
    public static CollectionSpec Spec(int dimensions) => new(CollectionName.Memory(dimensions),
    [
        FieldSpec.Keyword(IndexFields.Kind),
        FieldSpec.Text(IndexFields.Text),
        FieldSpec.Keyword(IndexFields.EndUser),
        FieldSpec.Keyword(IndexFields.AgentId),
        FieldSpec.Keyword(IndexFields.SessionId),
        FieldSpec.DateTime(IndexFields.At),
        FieldSpec.DateTime(IndexFields.ValidFrom),
        FieldSpec.DateTime(IndexFields.ValidTo),
        FieldSpec.Boolean(IndexFields.Forgotten),
        FieldSpec.Boolean(IndexFields.Available),
        FieldSpec.Keyword(IndexFields.Language),
        FieldSpec.DateTime(IndexFields.UpdatedAt),
        FieldSpec.DenseVector(IndexFields.Vector, dimensions),
    ]);
}
