using PrismRag.Abstractions.Retrieval;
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

    /// <summary>A pattern given to a regular-expression search is not a regular expression; the message says why.</summary>
    public const string InvalidPattern = "retrieval.invalid_pattern";

    /// <summary>A document named is not one of the datasets read, or the caller cannot see it.</summary>
    public const string DocumentNotFound = "document.not_found";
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
public sealed record SourceRef(int Id, string Kind, string? ChunkId, DocumentId? Document, string? DocumentName, DatasetId? Dataset, IReadOnlyList<int> Pages, object? Positions, double? Score, Uri? SourceUrl, string? Text)
{
    /// <summary>The passage's signed handle, for a passage retrieval gave.</summary>
    public string? Ref { get; init; }
}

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
