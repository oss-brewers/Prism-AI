using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Retrieval;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Contracts;

/// <summary>A request of <c>tools/grep-chunks</c> (L10, section 5; C5.7).</summary>
/// <param name="Datasets">The datasets searched.</param>
/// <param name="Pattern">The regular expression.</param>
public sealed record GrepToolRequest(IReadOnlyList<DatasetId> Datasets, string? Pattern)
{
    /// <summary>Only these documents of the datasets.</summary>
    public IReadOnlyList<DocumentId>? Documents { get; init; }
}

/// <summary>A request of <c>tools/search-keyword-chunks</c> and <c>tools/search-semantic-chunks</c>.</summary>
/// <param name="Datasets">The datasets searched.</param>
/// <param name="Queries">One to five queries.</param>
public sealed record SearchToolRequest(IReadOnlyList<DatasetId> Datasets, IReadOnlyList<string>? Queries)
{
    /// <summary>Only these documents of the datasets.</summary>
    public IReadOnlyList<DocumentId>? Documents { get; init; }
}

/// <summary>A request of <c>tools/read-chunks</c>.</summary>
/// <param name="Datasets">The datasets the document is in.</param>
/// <param name="Document">The document.</param>
/// <param name="Chunks">One to twenty chunk identifiers.</param>
/// <param name="Neighbours">How many neighbours on each side, from 0 to 5.</param>
public sealed record ReadChunksToolRequest(IReadOnlyList<DatasetId> Datasets, DocumentId Document, IReadOnlyList<string> Chunks, int Neighbours = 0);

/// <summary>A request of <c>tools/search-metadata</c>.</summary>
/// <param name="Datasets">The datasets searched.</param>
/// <param name="Conditions">At least one condition.</param>
/// <param name="Logic"><c>and</c> or <c>or</c>.</param>
public sealed record MetadataToolRequest(IReadOnlyList<DatasetId> Datasets, IReadOnlyList<MetadataCondition> Conditions, string? Logic = "and")
{
    /// <summary>Only these documents of the datasets.</summary>
    public IReadOnlyList<DocumentId>? Documents { get; init; }
}

/// <summary>A request of <c>tools/navigate-tree</c>.</summary>
/// <param name="Datasets">The datasets searched.</param>
/// <param name="Query">What to look for.</param>
public sealed record NavigateToolRequest(IReadOnlyList<DatasetId> Datasets, string? Query)
{
    /// <summary>Only these documents of the datasets.</summary>
    public IReadOnlyList<DocumentId>? Documents { get; init; }
}

/// <summary>A request of <c>tools/navigate-structure</c>.</summary>
/// <param name="Datasets">The datasets the document is in.</param>
/// <param name="Document">The document.</param>
/// <param name="Query">What to look for; null for the whole outline.</param>
public sealed record StructureToolRequest(IReadOnlyList<DatasetId> Datasets, DocumentId Document, string? Query = null);

/// <summary>A request of <c>tools/graph-neighbours</c>.</summary>
/// <param name="Datasets">The datasets searched.</param>
/// <param name="Entity">The entity's name, or words its description holds.</param>
/// <param name="Depth">1 or 2.</param>
public sealed record GraphToolRequest(IReadOnlyList<DatasetId> Datasets, string? Entity, int Depth = 1);

/// <summary>A passage a tool gives, with its handle to cite or read it again.</summary>
/// <param name="Ref">The passage's signed handle.</param>
/// <param name="ChunkId">The chunk.</param>
/// <param name="Document">Its document.</param>
/// <param name="DocumentName">Its document's name.</param>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Pages">The pages it is on.</param>
public sealed record ToolPassage(string? Ref, string ChunkId, DocumentId Document, string DocumentName, DatasetId Dataset, IReadOnlyList<int> Pages)
{
    /// <summary>Its place in its document's reading order.</summary>
    public int? Ordinal { get; init; }

    /// <summary>A snippet around what matched, for a search.</summary>
    public string? Snippet { get; init; }

    /// <summary>Its whole text, for a read.</summary>
    public string? Text { get; init; }

    /// <summary>Its relevance to the queries, for a ranked search.</summary>
    public double? Score { get; init; }
}

/// <summary>The passages a tool found.</summary>
/// <param name="Items">The passages.</param>
public sealed record ToolPassages(IReadOnlyList<ToolPassage> Items)
{
    /// <summary>For <c>read-chunks</c>, the chunks of the document in all.</summary>
    public int? DocumentChunksTotal { get; init; }
}

/// <summary>The documents a tool found.</summary>
/// <param name="Items">The documents.</param>
public sealed record ToolDocuments(IReadOnlyList<DocumentMatch> Items);

/// <summary>The documents a navigation found.</summary>
/// <param name="Items">The documents with their outlines.</param>
public sealed record ToolNavigation(IReadOnlyList<NavigatedDocument> Items);

/// <summary>A document's outline and the claims that match, each claim with its passage's handle.</summary>
/// <param name="Outline">The outline.</param>
/// <param name="Claims">The claims.</param>
public sealed record ToolStructure(IReadOnlyList<StructureSection> Outline, IReadOnlyList<ToolClaim> Claims);

/// <summary>A claim of a document's structure.</summary>
/// <param name="Statement">The statement.</param>
/// <param name="Quote">The verbatim quote it rests on.</param>
/// <param name="ChunkId">Its chunk.</param>
/// <param name="Ref">Its chunk's handle.</param>
public sealed record ToolClaim(string Statement, string Quote, string ChunkId, string? Ref);

/// <summary>The codes of the tool routes' refusals (L10, section 7).</summary>
public static class ToolErrors
{
    /// <summary>The store, or the compiled knowledge, cannot serve the tool (409).</summary>
    public const string Unavailable = "tool.unavailable";
}
