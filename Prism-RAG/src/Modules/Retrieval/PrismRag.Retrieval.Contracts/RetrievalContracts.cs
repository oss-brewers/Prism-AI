using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Contracts;

/// <summary>The stable codes of the Retrieval module's errors.</summary>
public static class RetrievalErrors
{
    /// <summary>A dataset named does not exist or the caller cannot see it; which one is not said (design document 06, section 2).</summary>
    public const string DatasetNotFound = "dataset.not_found";

    /// <summary>A field of the request is out of its range; the message names it.</summary>
    public const string Invalid = "retrieval.invalid";

    /// <summary>The datasets named do not share one embedding model (FR-IDX-007); the message names the models.</summary>
    public const string EmbeddingModelsDiffer = "retrieval.embedding_models_differ";
}

/// <summary>
/// The settings of one retrieval (design document 06, section 1.1), each with the default the design gives. A setting
/// of a later step (rewriting, expansion, metadata filters, a rerank model) arrives with the work package of its step.
/// </summary>
public sealed record RetrievalSettings
{
    /// <summary>The settings that leave every default.</summary>
    public static RetrievalSettings Default { get; } = new();

    /// <summary>The relevance below which a result is dropped, from 0 to 1 (FR-RET-003).</summary>
    public double SimilarityThreshold { get; init; } = 0.2;

    /// <summary>The weight of keyword similarity in the relevance, from 0 to 1; the vector weight is the rest (FR-RET-002).</summary>
    public double KeywordWeight { get; init; } = 0.7;

    /// <summary>How many candidates the ranking step scores, from 1 to 1,024 (FR-RET-004).</summary>
    public int RerankCandidates { get; init; } = 64;

    /// <summary>How many results are returned, from 1 to <see cref="RerankCandidates"/> (FR-RET-004).</summary>
    public int TopN { get; init; } = 8;

    /// <summary>The fusion strategy of a store that does not fuse: <c>weighted-sum</c>, <c>rrf</c> or a plugin's id (FR-RET-009).</summary>
    public string Fusion { get; init; } = "weighted-sum";

    /// <summary>The kinds of chunk to search, as the index names them; null for every kind.</summary>
    public IReadOnlyList<string>? Kinds { get; init; }

    /// <summary>Whether results carry their text with the matched terms marked.</summary>
    public bool Highlight { get; init; } = true;

    /// <summary>The first setting out of its range, as <c>field: what is wrong</c>, or null; the fusion is checked by the service, which knows the strategies.</summary>
    public string? Problem() =>
        SimilarityThreshold is < 0 or > 1 || double.IsNaN(SimilarityThreshold) ? "similarityThreshold: from 0 to 1."
        : KeywordWeight is < 0 or > 1 || double.IsNaN(KeywordWeight) ? "keywordWeight: from 0 to 1."
        : RerankCandidates is < 1 or > MaximumCandidates ? $"rerankCandidates: from 1 to {MaximumCandidates}."
        : TopN < 1 || TopN > RerankCandidates ? "topN: from 1 to rerankCandidates."
        : string.IsNullOrWhiteSpace(Fusion) ? "fusion: a fusion strategy."
        : Kinds is { } kinds && (kinds.Count == 0 || kinds.Any(string.IsNullOrWhiteSpace)) ? "kinds: at least one kind, none blank; leave it out for every kind."
        : null;

    /// <summary>The most candidates a retrieval ranks.</summary>
    public const int MaximumCandidates = 1024;
}

/// <summary>A retrieval: a question over datasets of the current workspace.</summary>
/// <param name="Question">The question.</param>
/// <param name="Datasets">The datasets to search, at least one; all of one embedding model.</param>
public sealed record RetrievalRequest(string Question, IReadOnlyList<DatasetId> Datasets)
{
    /// <summary>The documents to restrict the search to; null for every document of the datasets (FR-RET-011).</summary>
    public IReadOnlyList<DocumentId>? Documents { get; init; }

    /// <summary>The settings.</summary>
    public RetrievalSettings Settings { get; init; } = RetrievalSettings.Default;

    /// <summary>How many ranked results to skip, for the pages after the first (FR-RET-017).</summary>
    public int Offset { get; init; }

    /// <summary>True to return what every step did (design document 06, section 1).</summary>
    public bool IncludeTrace { get; init; }
}

/// <summary>One result: a chunk with where it comes from and the parts of its relevance (FR-RET-016).</summary>
/// <param name="Id">The chunk's id.</param>
/// <param name="Kind">Its kind, as the index names it.</param>
/// <param name="Text">Its text.</param>
/// <param name="HighlightedText">Its text with the matched terms between <c>&lt;em&gt;</c> and <c>&lt;/em&gt;</c> and every other markup character escaped; null when highlighting is off.</param>
/// <param name="Document">Its document.</param>
/// <param name="DocumentName">The document's name.</param>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Pages">The pages it comes from.</param>
/// <param name="Positions">Where on those pages, as the parser gave them (JSON); null when the document has no layout.</param>
/// <param name="ImageRef">The blob key of its image, for a figure.</param>
/// <param name="HeadingPath">The headings above it.</param>
/// <param name="Metadata">The document's metadata (a JSON object); null when it has none.</param>
/// <param name="SourceUrl">Where the document came from, for one a connector or a crawl brought in.</param>
/// <param name="Relevance">Its final relevance.</param>
/// <param name="KeywordSimilarity">Its keyword similarity, from 0 to 1.</param>
/// <param name="SemanticSimilarity">Its vector similarity, from 0 to 1.</param>
/// <param name="FeatureBoost">What its rank features added.</param>
public sealed record RankedChunk(
    string Id,
    string Kind,
    string Text,
    string? HighlightedText,
    DocumentId Document,
    string DocumentName,
    DatasetId Dataset,
    IReadOnlyList<int> Pages,
    object? Positions,
    string? ImageRef,
    IReadOnlyList<string> HeadingPath,
    object? Metadata,
    Uri? SourceUrl,
    double Relevance,
    double KeywordSimilarity,
    double SemanticSimilarity,
    double FeatureBoost);

/// <summary>What the results of one document add up to.</summary>
/// <param name="Document">The document.</param>
/// <param name="Name">Its name.</param>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Hits">How many of the ranked results are its chunks.</param>
/// <param name="BestScore">The highest relevance among them.</param>
public sealed record DocumentAggregate(DocumentId Document, string Name, DatasetId Dataset, int Hits, double BestScore);

/// <summary>What one step of the pipeline did.</summary>
/// <param name="Id">The step's id.</param>
/// <param name="Order">Its slot.</param>
/// <param name="DurationMs">How long it took, without the steps after it.</param>
/// <param name="Candidates">How many candidates there were when it handed on.</param>
/// <param name="Notes">What it reported, such as a fallback it took.</param>
public sealed record RetrievalTraceStep(string Id, int Order, double DurationMs, int Candidates, IReadOnlyList<string> Notes);

/// <summary>What every step of one retrieval did, for retrieval testing and telemetry.</summary>
/// <param name="Query">The query as analysed.</param>
/// <param name="Steps">The steps, in the order they ran.</param>
public sealed record RetrievalTrace(string Query, IReadOnlyList<RetrievalTraceStep> Steps);

/// <summary>What a retrieval found.</summary>
/// <param name="Chunks">The page of results asked for, best first.</param>
/// <param name="Documents">The documents of every ranked result, by best score.</param>
/// <param name="Total">How many results passed the threshold within the candidate window, over every page.</param>
/// <param name="Trace">What every step did, when it was asked for.</param>
public sealed record RetrievalResponse(IReadOnlyList<RankedChunk> Chunks, IReadOnlyList<DocumentAggregate> Documents, int Total, RetrievalTrace? Trace)
{
    /// <summary>The embedding model of the datasets searched, <c>model@instance@provider</c>, which citations embed answers with; null when none was resolved.</summary>
    public string? EmbeddingModel { get; init; }
}

/// <summary>
/// Retrieval (design document 06, section 1): the only way to search the datasets. Chat, agent nodes, tools, the MCP
/// server, the retrieval API and retrieval testing all call it; no other module searches the index.
/// </summary>
public interface IRetrievalService
{
    /// <summary>
    /// Finds and ranks the chunks of the datasets for the question, in the current workspace and as the current user
    /// sees them: a dataset the user cannot see is not found.
    /// </summary>
    Task<Result<RetrievalResponse>> RetrieveAsync(RetrievalRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Checks ahead of any retrieval what an assistant saves for its retrievals: the settings in their ranges with a
    /// fusion the service knows, and the datasets, if any, there for the caller and of one embedding model. A dataset the
    /// caller cannot see is not found, as in a retrieval.
    /// </summary>
    Task<Result> CheckAsync(IReadOnlyList<DatasetId> datasets, RetrievalSettings settings, CancellationToken cancellationToken);
}

/// <summary>A passage supplied to a model for an answer, by the number it was shown under (design document 06, section 13).</summary>
/// <param name="Id">The number the model was told to cite it by, as <c>[ID:n]</c>; unique among the sources of one answer.</param>
/// <param name="Text">The passage's text, which an uncited sentence is compared with.</param>
public sealed record SuppliedSource(int Id, string Text)
{
    /// <summary>Where it comes from: <c>corpus</c> for a chunk of a dataset, or the kind of a tool's result.</summary>
    public string Kind { get; init; } = "corpus";

    /// <summary>The chunk, for a passage of a dataset.</summary>
    public string? ChunkId { get; init; }

    /// <summary>The chunk's document.</summary>
    public DocumentId? Document { get; init; }

    /// <summary>The document's name.</summary>
    public string? DocumentName { get; init; }

    /// <summary>The chunk's dataset.</summary>
    public DatasetId? Dataset { get; init; }

    /// <summary>The pages the passage comes from.</summary>
    public IReadOnlyList<int> Pages { get; init; } = [];

    /// <summary>Where on those pages, as the parser gave them (JSON).</summary>
    public object? Positions { get; init; }

    /// <summary>The passage's relevance when it was retrieved.</summary>
    public double? Score { get; init; }

    /// <summary>Where the passage came from, for a web result or a document a connector brought in.</summary>
    public Uri? SourceUrl { get; init; }

    /// <summary>The passage's vector, of the model the answer's sentences are embedded with; embedded when not given.</summary>
    public ReadOnlyMemory<float> Vector { get; init; }
}

/// <summary>How an answer is attributed to its sources.</summary>
public sealed record CitationOptions
{
    /// <summary>The options that cite, by markers and by similarity, with the default embedding model.</summary>
    public static CitationOptions Default { get; } = new();

    /// <summary>Whether the answer is cited at all; without, its markers are only removed.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Whether a sentence the model left uncited is attributed by similarity (stage B), which costs one embedding call.</summary>
    public bool Similarity { get; init; } = true;

    /// <summary>The embedding model of stage B, as <c>model@instance@provider</c>; the workspace's default when not given.</summary>
    public string? EmbeddingModel { get; init; }

    /// <summary>The language of the answer, for its sentences and terms; <c>en</c> when not given.</summary>
    public string? Language { get; init; }
}

/// <summary>A span of an answer's text and the sources that support it.</summary>
/// <param name="Start">The offset of its first character in the text without markers.</param>
/// <param name="End">The offset after its last character.</param>
/// <param name="Sources">The numbers of its sources, in ascending order.</param>
public sealed record CitationSpan(int Start, int End, IReadOnlyList<int> Sources);

/// <summary>A source an answer cites.</summary>
/// <param name="Id">Its number.</param>
/// <param name="Kind">Where it comes from: <c>corpus</c> or the kind of a tool's result.</param>
/// <param name="ChunkId">The chunk.</param>
/// <param name="Document">The chunk's document.</param>
/// <param name="DocumentName">The document's name.</param>
/// <param name="Dataset">The chunk's dataset.</param>
/// <param name="Pages">The pages.</param>
/// <param name="Positions">Where on the pages (JSON).</param>
/// <param name="Score">Its relevance when it was retrieved.</param>
/// <param name="SourceUrl">Where it came from.</param>
/// <param name="Text">The passage as the model was given it, which a reader sees beside the citation (FR-CHAT-007).</param>
public sealed record SourceRef(int Id, string Kind, string? ChunkId, DocumentId? Document, string? DocumentName, DatasetId? Dataset, IReadOnlyList<int> Pages, object? Positions, double? Score, Uri? SourceUrl, string? Text);

/// <summary>An answer with its citations as a structure beside its text, which carries no markers (design document 06, section 13).</summary>
/// <param name="Text">The answer without its markers.</param>
/// <param name="Citations">The cited spans, in the order of the text.</param>
/// <param name="Sources">The sources the spans cite, by number.</param>
public sealed record CitedAnswer(string Text, IReadOnlyList<CitationSpan> Citations, IReadOnlyList<SourceRef> Sources);

/// <summary>
/// Citations (design document 06, section 13, FR-CHAT-007, 008): the markers a model wrote are kept when they name a
/// source it was given and attached to their sentence; a factual sentence left uncited is attributed by its similarity to
/// the sources; and the text is returned without markers, with the citations beside it.
/// </summary>
public interface ICitationService
{
    /// <summary>Attributes an answer to the sources it was written from.</summary>
    /// <exception cref="ArgumentException">Two sources have the same number.</exception>
    Task<CitedAnswer> AttributeAsync(string answer, IReadOnlyList<SuppliedSource> sources, CitationOptions options, CancellationToken cancellationToken);

    /// <summary>The answer's text with <c>[n]</c> markers at the ends of its cited spans, for a client that shows citations inline.</summary>
    string RenderInline(CitedAnswer answer);
}
