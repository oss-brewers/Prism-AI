using System.Diagnostics.CodeAnalysis;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Documents;

/// <summary>The compilation of one document that the ingestion pipeline's Compiler stage asks for (design document 05, section 13.1).</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Dataset">The dataset.</param>
/// <param name="Document">The document.</param>
/// <param name="DocumentName">Its name.</param>
/// <param name="Generation">The index generation the stage writes, which the extra records join.</param>
/// <param name="TemplateGroup">The template group the stage names (design document 05, section 13).</param>
/// <param name="Chunks">The document's chunks, in reading order.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record DocumentCompilationRequest(WorkspaceId Workspace, DatasetId Dataset, DocumentId Document, string DocumentName, int Generation, Guid TemplateGroup, IReadOnlyList<Chunk> Chunks)
{
    /// <summary>The chat model the compilers call, <c>model@instance@provider</c>; the workspace's default when not given.</summary>
    public string? ChatModel { get; init; }
}

/// <summary>What the compilation of a document gave.</summary>
/// <param name="Records">Records to index with the document's chunks in the same generation: summaries, tree nodes, claims.</param>
/// <param name="ArtifactsWritten">How many artifacts were created or replaced.</param>
/// <param name="Warnings">What could not be done fully.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record DocumentCompilationOutcome(IReadOnlyList<Chunk> Records, int ArtifactsWritten, IReadOnlyList<StageWarning> Warnings);

/// <summary>
/// The document scope of compilation (FR-KC-020), which the Compilation module provides and the ingestion pipeline calls
/// without depending on it: the Compiler stage of an ingestion run hands it a document's chunks; the
/// document-scope templates of the group are compiled at once, their artifacts stored and their records handed back, and
/// the dataset-scope templates are queued for the background scheduler, so that the document never waits for them.
/// </summary>
public interface IDocumentCompilation
{
    /// <summary>Compiles a document's chunks with a template group.</summary>
    Task<Result<DocumentCompilationOutcome>> CompileAsync(DocumentCompilationRequest request, CancellationToken cancellationToken);
}

/// <summary>The records a compiled artifact adds to the index, named in its <see cref="CompiledArtifact.Fields"/> under <see cref="Field"/>.</summary>
public static class CompiledRecords
{
    /// <summary>The field of an artifact that names the kind of record it adds: <c>summary</c>, <c>tree_node</c> or <c>claim</c>.</summary>
    public const string Field = "record";
}

/// <summary>A document whose compiled structure matches a query, with a short outline (design document 06, section 14.1, <c>navigate_tree</c>).</summary>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Document">The document.</param>
/// <param name="Title">The title of its compiled structure, or of its first section.</param>
/// <param name="Outline">Its top sections or tree nodes, in order, at most a few.</param>
/// <param name="Score">How well it matches: the share of the query's words its structure holds.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record NavigatedDocument(DatasetId Dataset, DocumentId Document, string Title, IReadOnlyList<string> Outline, double Score);

/// <summary>A section of a document's compiled outline.</summary>
/// <param name="Title">Its title.</param>
/// <param name="Level">Its depth, 0 for the document.</param>
/// <param name="Pages">Its page range, such as <c>3-7</c>; null when unknown.</param>
/// <param name="ChunkIds">The chunks beneath it, in reading order.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record StructureSection(string Title, int Level, string? Pages, IReadOnlyList<string> ChunkIds);

/// <summary>A claim compiled from a document, with the verbatim quote it rests on and its chunk.</summary>
/// <param name="Statement">The claim.</param>
/// <param name="Quote">The words of the chunk it rests on.</param>
/// <param name="ChunkId">The chunk.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ClaimLine(string Statement, string Quote, string ChunkId);

/// <summary>A document's compiled outline and the claims that match a query (design document 06, section 14.1, <c>navigate_structure</c>).</summary>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Document">The document.</param>
/// <param name="Outline">Its sections, in reading order.</param>
/// <param name="Claims">Its claims that match the query; all of them, up to a limit, without one.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record DocumentStructure(DatasetId Dataset, DocumentId Document, IReadOnlyList<StructureSection> Outline, IReadOnlyList<ClaimLine> Claims);

/// <summary>An entity of a dataset's compiled graph that a query names, with its neighbours' source chunks.</summary>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Entity">Its name.</param>
/// <param name="NeighbourChunkIds">The source chunks of the entities it is related to, strongest relation first.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record GraphNeighbourhood(DatasetId Dataset, string Entity, IReadOnlyList<string> NeighbourChunkIds);

/// <summary>
/// The reads of compiled artifacts that retrieval and the agentic tools make (design document 05, section 13.3; design
/// document 06, sections 10 and 14.1), which the Compilation module provides: the documents whose structure matches a
/// question, a document's outline and claims, the section around a chunk, and the graph's neighbours of what a question
/// names. Every read is of the datasets given, as the caller may read them.
/// </summary>
public interface INavigationService
{
    /// <summary>Whether any of the datasets has compiled structure: a page index, a tree or a graph.</summary>
    Task<bool> HasArtifactsAsync(IReadOnlyList<DatasetId> datasets, CancellationToken cancellationToken);

    /// <summary>The documents whose compiled structure best matches the query, best first.</summary>
    Task<IReadOnlyList<NavigatedDocument>> RouteAsync(IReadOnlyList<DatasetId> datasets, string query, int limit, CancellationToken cancellationToken);

    /// <summary>A document's outline and its claims that match the query; null when it has no compiled structure.</summary>
    Task<DocumentStructure?> StructureAsync(IReadOnlyList<DatasetId> datasets, DocumentId document, string? query, CancellationToken cancellationToken);

    /// <summary>The chunks of the smallest compiled section that holds a chunk, in reading order; empty when none does.</summary>
    Task<IReadOnlyList<string>> SectionOfAsync(DatasetId dataset, DocumentId document, string chunkId, CancellationToken cancellationToken);

    /// <summary>The entities of the datasets' graphs that the query names, each with its neighbours' source chunks.</summary>
    Task<IReadOnlyList<GraphNeighbourhood>> NeighboursAsync(IReadOnlyList<DatasetId> datasets, string query, CancellationToken cancellationToken);
}
