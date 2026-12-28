using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using PrismRag.Abstractions.Common;

namespace PrismRag.Abstractions.Search;

/// <summary>A term of a lexical query and how much it counts.</summary>
/// <param name="Text">The analysed term.</param>
/// <param name="Weight">Its weight relative to the other terms.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record WeightedTerm(string Text, double Weight = 1.0);

/// <summary>A phrase of a lexical query: terms that must occur near one another.</summary>
/// <param name="Terms">The analysed terms, in order.</param>
/// <param name="Slop">How many positions the terms may be apart.</param>
/// <param name="Weight">Its weight relative to the single terms.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record PhraseTerm(IReadOnlyList<string> Terms, int Slop = 0, double Weight = 1.0);

/// <summary>A field a lexical query searches and how much a match in it counts.</summary>
/// <param name="Field">The field name.</param>
/// <param name="Boost">The multiplier of a match in this field.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record FieldBoost(string Field, double Boost = 1.0);

/// <summary>The full-text leg of a search.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record LexicalQuery
{
    /// <summary>The weighted terms.</summary>
    public IReadOnlyList<WeightedTerm> Terms { get; init; } = [];

    /// <summary>The phrases.</summary>
    public IReadOnlyList<PhraseTerm> Phrases { get; init; } = [];

    /// <summary>The fields to search, with their boosts. Empty means the default text fields of the store.</summary>
    public IReadOnlyList<FieldBoost> Fields { get; init; } = [];

    /// <summary>The share of the terms a record must match, from 0 to 1.</summary>
    public double MinimumShouldMatch { get; init; }

    /// <summary>The query as the user wrote it, for a store that analyses text itself.</summary>
    public string? RawText { get; init; }

    /// <summary>
    /// How many of its best matches the leg contributes. Like the K of the other legs it bounds the candidates
    /// that are fused and boosted, whatever page of them is asked for.
    /// </summary>
    public int K { get; init; } = SearchRequest.DefaultLimit;
}

/// <summary>The vector leg of a search.</summary>
/// <param name="Vector">The query vector.</param>
/// <param name="K">How many nearest neighbours to fetch.</param>
/// <param name="Field">The vector field to search.</param>
/// <param name="MinimumSimilarity">The similarity below which a neighbour is dropped.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record DenseQuery(ReadOnlyMemory<float> Vector, int K = SearchRequest.DefaultLimit, string Field = IndexFields.Vector, double? MinimumSimilarity = null);

/// <summary>
/// The sparse-vector leg of a search, for a collection that declares a sparse vector field. No collection of the platform
/// declares one (C7.2): the shipped pipeline neither writes nor reads a sparse vector.
/// </summary>
/// <param name="Vector">The query vector.</param>
/// <param name="K">How many records to fetch.</param>
/// <param name="Field">The sparse vector field to search.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SparseQuery(SparseVector Vector, int K = SearchRequest.DefaultLimit, string Field = SparseQuery.DefaultField)
{
    /// <summary>The field searched when none is named. It is not a field of the chunk or memory collections.</summary>
    public const string DefaultField = "sparse";
}

/// <summary>The regular-expression leg of a search.</summary>
/// <param name="Pattern">The pattern, in the portable subset every store accepts.</param>
/// <param name="Field">The field to match.</param>
/// <param name="IgnoreCase">Whether case is ignored.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record RegexQuery(string Pattern, string Field = IndexFields.Text, bool IgnoreCase = true);

/// <summary>How the scores of the lexical and the dense leg are combined into one ranking.</summary>
public sealed record FusionSpec
{
    /// <summary>The id of the weighted-sum strategy.</summary>
    public const string WeightedSumStrategy = "weighted-sum";

    /// <summary>The id of the reciprocal-rank strategy.</summary>
    public const string ReciprocalRankStrategy = "rrf";

    /// <summary>The rank constant reciprocal-rank fusion uses unless told otherwise.</summary>
    public const int DefaultRankConstant = 60;

    private FusionSpec(string strategy, double lexicalWeight, double denseWeight, int rankConstant)
    {
        Strategy = strategy;
        LexicalWeight = lexicalWeight;
        DenseWeight = denseWeight;
        RankConstant = rankConstant;
    }

    /// <summary>The id of the fusion strategy.</summary>
    public string Strategy { get; }

    /// <summary>The weight of the lexical leg.</summary>
    public double LexicalWeight { get; }

    /// <summary>The weight of the dense leg.</summary>
    public double DenseWeight { get; }

    /// <summary>The constant added to a rank before it is inverted. Only reciprocal-rank fusion reads it.</summary>
    public int RankConstant { get; }

    /// <summary>The normalised scores of the two legs, each multiplied by its weight and added.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A weight is negative or not a number, or both are zero.</exception>
    public static FusionSpec WeightedSum(double lexical, double dense)
    {
        RequireNotBothZero(lexical, dense);
        return new FusionSpec(WeightedSumStrategy, RequireWeight(lexical, nameof(lexical)), RequireWeight(dense, nameof(dense)), DefaultRankConstant);
    }

    /// <summary>Reciprocal-rank fusion: a record scores the sum of 1 / (k + rank) over the legs that found it.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The rank constant is not positive.</exception>
    public static FusionSpec ReciprocalRank(int k = DefaultRankConstant)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);
        return new FusionSpec(ReciprocalRankStrategy, 1.0, 1.0, k);
    }

    /// <summary>A strategy a plugin provides, by its id.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A weight or the rank constant is out of range.</exception>
    public static FusionSpec Custom(string strategy, double lexical = 1.0, double dense = 1.0, int k = DefaultRankConstant)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(strategy);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);
        RequireNotBothZero(lexical, dense);
        return new FusionSpec(strategy, RequireWeight(lexical, nameof(lexical)), RequireWeight(dense, nameof(dense)), k);
    }

    private static double RequireWeight(double weight, string name) =>
        double.IsFinite(weight) && weight >= 0
            ? weight
            : throw new ArgumentOutOfRangeException(name, weight, "A fusion weight must be zero or more.");

    private static void RequireNotBothZero(double lexical, double dense)
    {
        if (lexical == 0 && dense == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(lexical), lexical, "The fusion weights cannot both be zero.");
        }
    }
}

/// <summary>Additive boosts applied to the fused score.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record RankFeatures
{
    /// <summary>How much the retrieval priority of a dataset adds to the score.</summary>
    public double PriorityWeight { get; init; }

    /// <summary>The tags of the query and how much a record that carries each of them gains.</summary>
    public IReadOnlyDictionary<string, double> TagWeights { get; init; } = FrozenDictionary<string, double>.Empty;
}

/// <summary>Which fields to highlight and how.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record HighlightSpec
{
    /// <summary>The fields to highlight.</summary>
    public IReadOnlyList<string> Fields { get; init; } = [IndexFields.Text];

    /// <summary>What is written before a match.</summary>
    public string PreTag { get; init; } = "<em>";

    /// <summary>What is written after a match.</summary>
    public string PostTag { get; init; } = "</em>";

    /// <summary>The longest fragment, in characters.</summary>
    public int FragmentSize { get; init; } = 200;

    /// <summary>The most fragments returned for one field.</summary>
    public int MaximumFragments { get; init; } = 3;
}

/// <summary>A field to order a scan by.</summary>
/// <param name="Field">The field name.</param>
/// <param name="Descending">True for the largest value first.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SortField(string Field, bool Descending = false);

/// <summary>A search: one or more query legs, a way to fuse them, a filter, and what to return.</summary>
/// <param name="Scope">The workspace and datasets the search is confined to.</param>
public sealed record SearchRequest(IndexScope Scope)
{
    /// <summary>How many hits a search returns unless told otherwise.</summary>
    public const int DefaultLimit = 64;

    /// <summary>The most hits one search may ask for.</summary>
    public const int MaximumLimit = 1024;

    /// <summary>The workspace and datasets the search is confined to.</summary>
    public IndexScope Scope { get; init; } = Scope ?? throw new ArgumentNullException(nameof(Scope));

    /// <summary>The full-text leg.</summary>
    public LexicalQuery? Lexical { get; init; }

    /// <summary>The vector leg.</summary>
    public DenseQuery? Dense { get; init; }

    /// <summary>The sparse-vector leg.</summary>
    public SparseQuery? Sparse { get; init; }

    /// <summary>The regular-expression leg.</summary>
    public RegexQuery? Regex { get; init; }

    /// <summary>How the legs are combined.</summary>
    public FusionSpec Fusion { get; init; } = FusionSpec.WeightedSum(lexical: 0.7, dense: 0.3);

    /// <summary>The filter every hit must pass.</summary>
    public Filter? Filter { get; init; }

    /// <summary>Additive boosts.</summary>
    public RankFeatures? RankFeatures { get; init; }

    /// <summary>How many hits to skip.</summary>
    public int Offset { get; init; }

    /// <summary>How many hits to return.</summary>
    public int Limit { get; init; } = DefaultLimit;

    /// <summary>Which fields of a hit to return.</summary>
    public FieldSelection Fields { get; init; } = FieldSelection.Default;

    /// <summary>What to highlight, if anything.</summary>
    public HighlightSpec? Highlight { get; init; }

    /// <summary>
    /// False, the default, returns only records of the active generation whose chunk and document are
    /// enabled. True returns the others as well, which only maintenance needs.
    /// </summary>
    public bool IncludeUnavailable { get; init; }

    /// <summary>True when the request has at least one query leg.</summary>
    public bool HasQuery => Lexical is not null || Dense is not null || Sparse is not null || Regex is not null;

    /// <summary>Checks what can be checked without a store: that there is a query leg and that paging is in range.</summary>
    public ValidationOutcome Validate()
    {
        var issues = new List<ValidationIssue>();

        if (!HasQuery)
        {
            issues.Add(new ValidationIssue(string.Empty, "A search needs at least one of a lexical, dense, sparse or regular-expression query."));
        }

        if (Offset < 0)
        {
            issues.Add(new ValidationIssue(nameof(Offset), "The offset cannot be negative."));
        }

        if (Limit is < 1 or > MaximumLimit)
        {
            issues.Add(new ValidationIssue(nameof(Limit), $"The limit must be between 1 and {MaximumLimit}."));
        }

        if (Dense is { Vector.IsEmpty: true })
        {
            issues.Add(new ValidationIssue(nameof(Dense), "A dense query needs a vector."));
        }

        if (Dense is { K: < 1 })
        {
            issues.Add(new ValidationIssue(nameof(Dense), "A dense query must ask for at least one neighbour."));
        }

        if (Lexical is { Terms.Count: 0, Phrases.Count: 0 } && string.IsNullOrWhiteSpace(Lexical.RawText))
        {
            issues.Add(new ValidationIssue(nameof(Lexical), "A lexical query needs a term, a phrase or the raw text."));
        }

        if (Lexical is { K: < 1 })
        {
            issues.Add(new ValidationIssue(nameof(Lexical), "A lexical query must ask for at least one match."));
        }

        if (Regex is not null && string.IsNullOrEmpty(Regex.Pattern))
        {
            issues.Add(new ValidationIssue(nameof(Regex), "A regular-expression query needs a pattern."));
        }

        return issues.Count == 0 ? ValidationOutcome.Valid : ValidationOutcome.Invalid([.. issues]);
    }
}

/// <summary>One record a search found.</summary>
/// <param name="Record">The record, with the fields that were asked for.</param>
/// <param name="Score">The fused score.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SearchHit(IndexRecord Record, double Score)
{
    /// <summary>The score of the lexical leg, when the store reports it.</summary>
    public double? LexicalScore { get; init; }

    /// <summary>The score of the dense leg, when the store reports it.</summary>
    public double? DenseScore { get; init; }

    /// <summary>Highlighted fragments by field.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Highlights { get; init; } =
        FrozenDictionary<string, IReadOnlyList<string>>.Empty;
}

/// <summary>What a search returns.</summary>
/// <param name="Hits">The hits, best first.</param>
/// <param name="TotalCount">How many records matched in all, when the store can tell.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SearchResponse(IReadOnlyList<SearchHit> Hits, long? TotalCount = null)
{
    /// <summary>A response without hits.</summary>
    public static SearchResponse Empty { get; } = new([], 0);
}

/// <summary>An ordered walk over the records of a scope, as a rebuild or a migration between stores needs.</summary>
/// <param name="Scope">The workspace and datasets the scan is confined to.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ScanRequest(IndexScope Scope)
{
    /// <summary>The filter every record must pass.</summary>
    public Filter? Filter { get; init; }

    /// <summary>
    /// The order. Empty means an order of the store's choosing that stays the same while the records do not change: by
    /// record id in the PostgreSQL store, by point id in Qdrant.
    /// </summary>
    public IReadOnlyList<SortField> OrderBy { get; init; } = [];

    /// <summary>Which fields to return.</summary>
    public FieldSelection Fields { get; init; } = FieldSelection.Default;

    /// <summary>How many records the store fetches at a time.</summary>
    public int BatchSize { get; init; } = 500;

    /// <summary>The most records to return, or null for all.</summary>
    public long? Limit { get; init; }

    /// <summary>True to return records that are not available to search as well.</summary>
    public bool IncludeUnavailable { get; init; }
}

/// <summary>A count of records by the values of one field.</summary>
/// <param name="Scope">The workspace and datasets the count is confined to.</param>
/// <param name="Field">The field to count by.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record FacetRequest(IndexScope Scope, string Field)
{
    /// <summary>The filter every counted record must pass.</summary>
    public Filter? Filter { get; init; }

    /// <summary>The most buckets to return, largest first.</summary>
    public int MaximumBuckets { get; init; } = 100;

    /// <summary>True to count records that are not available to search as well.</summary>
    public bool IncludeUnavailable { get; init; }
}

/// <summary>One value of a faceted field and the number of records that have it.</summary>
/// <param name="Value">The value.</param>
/// <param name="Count">The number of records.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record FacetBucket(FilterValue Value, long Count);
