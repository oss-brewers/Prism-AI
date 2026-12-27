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

    /// <summary>The kind of an entity record of a dataset's graph (C5.4), which a search leaves out unless it names it.</summary>
    public const string Entity = "entity";

    /// <summary>The kind of a community record of a dataset's graph (C5.6), which a search leaves out unless it names it.</summary>
    public const string Community = "community";

    /// <summary>The kind of a wiki page's record (C5.8), searchable by default, withheld whole from a caller who may not read every document it rests on.</summary>
    public const string Wiki = "wiki";

    /// <summary>The field of an entity artifact that lists the documents it rests on, separated by commas.</summary>
    public const string SourceDocuments = "source_documents";

    /// <summary>The field of an entity artifact that holds each document's description, as a JSON object by document.</summary>
    public const string Descriptions = "descriptions";

    /// <summary>The field of an entity artifact that holds each document's source chunks, as a JSON object by document.</summary>
    public const string SourcesByDocument = "sources_by_document";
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

/// <summary>A community of a dataset's graph: entities found together, with its report (L07, section 3.4; C5.6).</summary>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Key">Its key, <c>community/&lt;level&gt;/&lt;hash&gt;</c>.</param>
/// <param name="Level">Its level, 0 the finest.</param>
/// <param name="Title">Its report's title.</param>
/// <param name="Summary">Its report's summary.</param>
/// <param name="Rating">How much it matters to the whole collection, from 0 to 10.</param>
public sealed record GraphCommunity(DatasetId Dataset, string Key, int Level, string Title, string Summary, double Rating)
{
    /// <summary>Its report's findings, each with the keys of the entities it rests on.</summary>
    public IReadOnlyList<CommunityFinding> Findings { get; init; } = [];

    /// <summary>The keys of the entities it holds.</summary>
    public IReadOnlyList<string> Members { get; init; } = [];

    /// <summary>The keys of the communities of the level below that it joins.</summary>
    public IReadOnlyList<string> Children { get; init; } = [];

    /// <summary>The key of the community of the level above that joins it, if any.</summary>
    public string? Parent { get; init; }

    /// <summary>The documents it rests on.</summary>
    public IReadOnlyList<DocumentId> SourceDocuments { get; init; } = [];

    /// <summary>Whether its report is the fallback written without a model, which a later run replaces.</summary>
    public bool Fallback { get; init; }
}

/// <summary>A finding of a community's report.</summary>
/// <param name="Text">The statement.</param>
/// <param name="Entities">The keys of the entities it rests on.</param>
public sealed record CommunityFinding(string Text, IReadOnlyList<string> Entities);

/// <summary>An entity of a dataset's graph as the caller may see it (L07, section 6; C5.4).</summary>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Key">Its key.</param>
/// <param name="Name">Its canonical name.</param>
/// <param name="Type">Its type.</param>
/// <param name="Description">What the documents the caller may read say of it.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record GraphEntity(DatasetId Dataset, string Key, string Name, string Type, string Description)
{
    /// <summary>The other names it was found under.</summary>
    public IReadOnlyList<string> Aliases { get; init; } = [];

    /// <summary>The documents it rests on that the caller may read.</summary>
    public IReadOnlyList<DocumentId> SourceDocuments { get; init; } = [];

    /// <summary>Its source chunks in those documents.</summary>
    public IReadOnlyList<string> SourceChunkIds { get; init; } = [];
}

/// <summary>A relation of a dataset's graph between two entities the caller may see (C5.4).</summary>
/// <param name="From">The key of the entity it starts at.</param>
/// <param name="To">The key of the entity it ends at.</param>
/// <param name="Relation">Its type.</param>
/// <param name="Weight">How often the documents state it.</param>
/// <param name="Depth">How many steps from the entity asked for, 1 or 2.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record GraphRelation(string From, string To, string Relation, double Weight, int Depth)
{
    /// <summary>The name of the entity it starts at.</summary>
    public string FromName { get; init; } = string.Empty;

    /// <summary>The name of the entity it ends at.</summary>
    public string ToName { get; init; } = string.Empty;

    /// <summary>Its source chunks the caller may read.</summary>
    public IReadOnlyList<string> SourceChunkIds { get; init; } = [];
}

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

    /// <summary>
    /// The entities of the datasets' graphs, by key or by a query their names or descriptions match, as the caller may see
    /// them: rebuilt from the documents they may read, and none that rests only on others (C5.4).
    /// </summary>
    /// <param name="datasets">The datasets.</param>
    /// <param name="query">Words their names or descriptions hold; null for any.</param>
    /// <param name="keys">Their keys; null for any.</param>
    /// <param name="limit">The most to give.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<GraphEntity>> EntitiesAsync(IReadOnlyList<DatasetId> datasets, string? query, IReadOnlyList<string>? keys, int limit, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<GraphEntity>>([]);

    /// <summary>The relations from and to an entity, to a depth of 1 or 2, strongest first, between entities the caller may see (C5.4).</summary>
    /// <param name="dataset">The dataset.</param>
    /// <param name="key">The entity's key.</param>
    /// <param name="depth">1 or 2.</param>
    /// <param name="limit">The most to give.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<GraphRelation>> RelationsAsync(DatasetId dataset, string key, int depth, int limit, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<GraphRelation>>([]);

    /// <summary>The communities of the datasets' graphs at a level, the most highly rated first, that rest only on documents the caller may read (C5.6).</summary>
    /// <param name="datasets">The datasets.</param>
    /// <param name="level">The level, 0 the finest; null for every level.</param>
    /// <param name="limit">The most to give.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<GraphCommunity>> CommunitiesAsync(IReadOnlyList<DatasetId> datasets, int? level, int limit, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<GraphCommunity>>([]);

    /// <summary>A community of a dataset's graph by its key, with its parent and children; null when there is none the caller may see (C5.6).</summary>
    /// <param name="dataset">The dataset.</param>
    /// <param name="key">The community's key.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<GraphCommunity?> CommunityAsync(DatasetId dataset, string key, CancellationToken cancellationToken) =>
        Task.FromResult<GraphCommunity?>(null);
}
