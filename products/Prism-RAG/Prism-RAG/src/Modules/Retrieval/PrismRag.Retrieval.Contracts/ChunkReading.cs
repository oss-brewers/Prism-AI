using PrismRag.Abstractions.Retrieval;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Contracts;

/// <summary>The datasets, and optionally the documents among them, that a read of chunks is confined to.</summary>
/// <param name="Datasets">The datasets, at least one, all of one embedding model.</param>
[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ChunkScope(IReadOnlyList<DatasetId> Datasets)
{
    /// <summary>The documents to read; null for every document of the datasets. Each must be one of theirs.</summary>
    public IReadOnlyList<DocumentId>? Documents { get; init; }
}

/// <summary>The searches a chunk reader can run itself, as its search store declares them.</summary>
[Flags]
public enum ChunkSearchModes
{
    /// <summary>None.</summary>
    None = 0,

    /// <summary>Ranked by lexical relevance only.</summary>
    Keyword = 1 << 0,

    /// <summary>Ranked by vector similarity only.</summary>
    Semantic = 1 << 1,
}

/// <summary>A chunk a read found, with where it stands in its document and a snippet of what matched.</summary>
/// <param name="Chunk">The chunk, with its document, pages and the score of the search (or 0 for a listing).</param>
/// <param name="Ordinal">Its position in its document's reading order.</param>
/// <param name="Snippet">The text around what matched, or the start of the chunk.</param>
[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ChunkHit(RankedChunk Chunk, int Ordinal, string Snippet);

/// <summary>Chunks of one document in reading order, with how many chunks it has.</summary>
/// <param name="Document">The document.</param>
/// <param name="DocumentName">Its name.</param>
/// <param name="Total">How many chunks the document has.</param>
/// <param name="Chunks">The chunks asked for and their neighbours, in reading order, each once.</param>
[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ChunkListing(DocumentId Document, string DocumentName, int Total, IReadOnlyList<ChunkHit> Chunks);

/// <summary>A document whose metadata matched.</summary>
/// <param name="Document">The document.</param>
/// <param name="Name">Its name.</param>
/// <param name="Chunks">How many of its chunks matched.</param>
[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record DocumentMatch(DocumentId Document, string Name, int Chunks);

/// <summary>
/// Direct reads of the chunks of datasets for the agentic retrieval tools (design document 06, section 14.1): a
/// regular-expression search, a keyword-only and a vector-only search, a listing of chunks with their neighbours, and a
/// search of document metadata. Every read is confined to the current workspace and the datasets the current user may
/// read, and shows only the active generation of a document being indexed again.
/// </summary>
public interface IChunkReader
{
    /// <summary>The most chunks a regular-expression search returns.</summary>
    const int GrepLimit = 30;

    /// <summary>The searches the store runs itself; a regular-expression search is always offered.</summary>
    ChunkSearchModes Modes { get; }

    /// <summary>
    /// The chunks whose text matches a case-insensitive regular expression, in reading order (document, then position),
    /// at most <see cref="GrepLimit"/>. A pattern that is not a regular expression fails with
    /// <see cref="RetrievalErrors.InvalidPattern"/>.
    /// </summary>
    Task<Result<IReadOnlyList<ChunkHit>>> GrepAsync(ChunkScope scope, string pattern, CancellationToken cancellationToken);

    /// <summary>The chunks ranked by lexical relevance to the query only, best first.</summary>
    Task<Result<IReadOnlyList<ChunkHit>>> SearchKeywordsAsync(ChunkScope scope, string query, int limit, CancellationToken cancellationToken);

    /// <summary>The chunks ranked by vector similarity to the query only, best first.</summary>
    Task<Result<IReadOnlyList<ChunkHit>>> SearchSemanticAsync(ChunkScope scope, string query, int limit, CancellationToken cancellationToken);

    /// <summary>The chunks named of one document and up to <paramref name="neighbours"/> on each side of each, in reading order.</summary>
    Task<Result<ChunkListing>> ListAsync(ChunkScope scope, DocumentId document, IReadOnlyList<string> chunks, int neighbours, CancellationToken cancellationToken);

    /// <summary>The documents whose metadata meets the conditions (FR-RET-013); <paramref name="logic"/> is <c>and</c> or <c>or</c>.</summary>
    Task<Result<IReadOnlyList<DocumentMatch>>> SearchMetadataAsync(ChunkScope scope, IReadOnlyList<MetadataCondition> conditions, string logic, CancellationToken cancellationToken);
}
