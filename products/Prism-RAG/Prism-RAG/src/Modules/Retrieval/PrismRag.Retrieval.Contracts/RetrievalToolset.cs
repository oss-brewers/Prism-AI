using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Retrieval;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Contracts;

/// <summary>
/// The operations of agentic retrieval (L08, section 7; work package C1.6): what an agent of any host, the MCP server and
/// the tool routes (C5.7) call to search, read and navigate a scope of datasets. Each returns data, not text for a model,
/// and applies the caller's access lists through the chunk reader.
/// </summary>
public interface IRetrievalToolset
{
    /// <summary><c>grep_chunks</c>: the chunks whose text matches a regular expression.</summary>
    /// <param name="scope">The datasets and documents searched.</param>
    /// <param name="pattern">The regular expression.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    Task<Result<IReadOnlyList<ChunkHit>>> GrepAsync(ChunkScope scope, string? pattern, CancellationToken cancellationToken);

    /// <summary><c>search_keyword_chunks</c>: up to five queries by keyword, merged by best relevance.</summary>
    /// <param name="scope">The datasets and documents searched.</param>
    /// <param name="queries">The queries.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    Task<Result<IReadOnlyList<ChunkHit>>> SearchKeywordAsync(ChunkScope scope, IReadOnlyList<string>? queries, CancellationToken cancellationToken);

    /// <summary><c>search_semantic_chunks</c>: up to five queries by meaning, merged by best relevance.</summary>
    /// <param name="scope">The datasets and documents searched.</param>
    /// <param name="queries">The queries.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    Task<Result<IReadOnlyList<ChunkHit>>> SearchSemanticAsync(ChunkScope scope, IReadOnlyList<string>? queries, CancellationToken cancellationToken);

    /// <summary><c>read_chunks</c>: named chunks of one document with their neighbours.</summary>
    /// <param name="scope">The datasets and documents read.</param>
    /// <param name="document">The document.</param>
    /// <param name="chunkIds">One to twenty chunk identifiers.</param>
    /// <param name="neighbours">How many neighbours on each side, from 0 to 5.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<Result<ChunkListing>> ReadChunksAsync(ChunkScope scope, DocumentId document, IReadOnlyList<string> chunkIds, int neighbours, CancellationToken cancellationToken);

    /// <summary><c>search_metadata</c>: the documents whose metadata meets conditions.</summary>
    /// <param name="scope">The datasets and documents searched.</param>
    /// <param name="conditions">At least one condition, each with a key and an operator.</param>
    /// <param name="logic"><c>and</c> or <c>or</c>.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    Task<Result<IReadOnlyList<DocumentMatch>>> SearchMetadataAsync(ChunkScope scope, IReadOnlyList<MetadataCondition> conditions, string? logic, CancellationToken cancellationToken);

    /// <summary><c>navigate_tree</c>: the documents whose compiled outline matches a query, that the caller may read.</summary>
    /// <param name="scope">The datasets and documents searched.</param>
    /// <param name="query">What to look for.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    Task<Result<IReadOnlyList<NavigatedDocument>>> NavigateTreeAsync(ChunkScope scope, string? query, CancellationToken cancellationToken);

    /// <summary><c>navigate_structure</c>: a document's outline and its claims that match a query.</summary>
    /// <param name="scope">The datasets and documents read.</param>
    /// <param name="document">The document.</param>
    /// <param name="query">What to look for; null for the whole outline.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<Result<DocumentStructure?>> NavigateStructureAsync(ChunkScope scope, DocumentId document, string? query, CancellationToken cancellationToken);

    /// <summary><c>graph_neighbours</c>: the entities of the datasets' graphs that a query names, as the caller may see them, with their relations and the source chunks of each (C5.5).</summary>
    /// <param name="scope">The datasets searched.</param>
    /// <param name="query">The entity's name, or words its description holds.</param>
    /// <param name="depth">1 or 2.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<Result<GraphContext>> GraphNeighboursAsync(ChunkScope scope, string? query, int depth, CancellationToken cancellationToken) =>
        Task.FromResult<Result<GraphContext>>(Error.Unprocessable(RetrievalToolErrors.NavigationUnavailable, "The datasets have no compiled graph to navigate."));
}

/// <summary>The limits of the toolset's operations.</summary>
public static class RetrievalToolLimits
{
    /// <summary>The queries of one search at most.</summary>
    public const int MaximumQueries = 5;

    /// <summary>The chunks one read names at most.</summary>
    public const int MaximumChunks = 20;

    /// <summary>The hits each query of a search contributes at most.</summary>
    public const int PerQuery = 8;

    /// <summary>The passages one search returns at most.</summary>
    public const int MaximumPassages = 20;

    /// <summary>The neighbours on each side of a read chunk at most.</summary>
    public const int MaximumNeighbours = 5;

    /// <summary>The documents a navigation returns at most.</summary>
    public const int RouteLimit = 5;

    /// <summary>The relations <c>graph_neighbours</c> gives for each entity at most.</summary>
    public const int NeighbourLimit = 10;
}

/// <summary>The codes of the toolset's refusals. Each refusal's message tells a model what to do instead.</summary>
public static class RetrievalToolErrors
{
    /// <summary>A search names no query or too many.</summary>
    public const string QueriesInvalid = "tool.queries_invalid";

    /// <summary>The datasets' store does not offer the kind of search asked for.</summary>
    public const string ModeUnavailable = "tool.mode_unavailable";

    /// <summary>No pattern was given.</summary>
    public const string PatternMissing = "tool.pattern_missing";

    /// <summary>No condition, or a condition without a key or an operator.</summary>
    public const string ConditionsInvalid = "tool.conditions_invalid";

    /// <summary>A read names no chunk or too many.</summary>
    public const string ChunksInvalid = "tool.chunks_invalid";

    /// <summary>No query was given to a navigation.</summary>
    public const string QueryMissing = "tool.query_missing";

    /// <summary>The datasets have no compiled knowledge to navigate.</summary>
    public const string NavigationUnavailable = "tool.navigation_unavailable";

    /// <summary>The document is not one the caller may read in the scope.</summary>
    public const string DocumentUnreadable = "tool.document_unreadable";
}
