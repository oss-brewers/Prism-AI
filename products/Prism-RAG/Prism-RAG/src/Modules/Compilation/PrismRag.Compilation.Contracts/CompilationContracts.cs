using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Contracts;

/// <summary>The stable codes of the Compilation module's errors.</summary>
public static class CompilationErrors
{
    /// <summary>A template group does not exist or the caller cannot see it.</summary>
    public const string TemplateGroupNotFound = "compilation.template_group_not_found";

    /// <summary>A field of a request is out of its range; the message names it.</summary>
    public const string Invalid = "compilation.invalid";

    /// <summary>A dataset does not exist or the caller cannot see it.</summary>
    public const string DatasetNotFound = "dataset.not_found";
}

/// <summary>The kinds of resource of the Compilation module, as permissions name them.</summary>
public static class CompilationResources
{
    /// <summary>A template group.</summary>
    public const string TemplateGroup = "compilation_template_group";

    /// <summary>The route value that names a template group.</summary>
    public const string TemplateGroupRouteValue = "groupId";
}

/// <summary>The kinds of artifact the built-in compilers make (FR-KC-002).</summary>
public static class ArtifactKinds
{
    /// <summary>A tree of summaries over clusters of chunks.</summary>
    public const string Tree = "tree";

    /// <summary>A document's sections with their summaries and pages.</summary>
    public const string PageIndex = "page_index";

    /// <summary>A hierarchy of topics.</summary>
    public const string MindMap = "mind_map";

    /// <summary>Entities and the relations between them.</summary>
    public const string Graph = "graph";

    /// <summary>Events in date order.</summary>
    public const string Timeline = "timeline";

    /// <summary>Pages that explain concepts, with citations and links.</summary>
    public const string Wiki = "wiki";

    /// <summary>A tree of directories over the documents, each with a summary.</summary>
    public const string Skills = "skills";

    /// <summary>Every kind, in the order the design lists them.</summary>
    public static IReadOnlyList<string> All { get; } = [Tree, PageIndex, MindMap, Graph, Timeline, Wiki, Skills];
}

/// <summary>One template of a group: an artifact kind, the rules every extraction call is given, and the compiler's settings.</summary>
/// <param name="Kind">The kind of artifact, one of <see cref="ArtifactKinds"/>.</param>
public sealed record TemplateRequest(string Kind)
{
    /// <summary>Free-text instructions given to every extraction call (FR-KC-003), at most 4,000 characters.</summary>
    public string? GlobalRules { get; init; }

    /// <summary>The compiler's settings, as its schema describes them.</summary>
    public JsonElement? Settings { get; init; }
}

/// <summary>A template group to create, or its settings to replace (FR-KC-001).</summary>
/// <param name="Name">Its name, at most 128 characters.</param>
public sealed record TemplateGroupRequest(string Name)
{
    /// <summary>What it is for, at most 2,000 characters.</summary>
    public string? Description { get; init; }

    /// <summary><c>private</c>, the default, or <c>workspace</c>.</summary>
    public string? SharingScope { get; init; }

    /// <summary>Its templates, at most one of each kind.</summary>
    public IReadOnlyList<TemplateRequest>? Templates { get; init; }
}

/// <summary>A template as a group holds it.</summary>
/// <param name="Kind">The kind of artifact.</param>
/// <param name="GlobalRules">The rules of every extraction call.</param>
/// <param name="Settings">The compiler's settings.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record TemplateDto(string Kind, string? GlobalRules, JsonElement? Settings);

/// <summary>A template group (FR-KC-001), which a pipeline's Compiler stage names.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it is for.</param>
/// <param name="SharingScope"><c>private</c> or <c>workspace</c>.</param>
/// <param name="Templates">Its templates.</param>
/// <param name="OwnerSubject">Its creator.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="UpdatedAt">When it last changed.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record TemplateGroupDto(Guid Id, string Name, string? Description, string SharingScope, IReadOnlyList<TemplateDto> Templates, string OwnerSubject, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>A compiler the platform has, as the template editor offers it.</summary>
/// <param name="Kind">The kind of artifact it makes.</param>
/// <param name="Compiler">Its id.</param>
/// <param name="DisplayName">Its name.</param>
/// <param name="Scope"><c>document</c> or <c>dataset</c>.</param>
/// <param name="OptionsSchema">The JSON schema of its settings.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record BuiltinTemplateDto(string Kind, string Compiler, string DisplayName, string Scope, JsonElement OptionsSchema);

/// <summary>Where the compilation of one kind of artifact of a dataset stands (FR-KC-021).</summary>
/// <param name="Kind">The kind of artifact.</param>
/// <param name="State"><c>idle</c>, <c>pending</c> (changes wait), <c>running</c> or <c>failed</c> (the last run failed and nothing waits).</param>
/// <param name="Backlog">How many changes wait to be compiled.</param>
/// <param name="LastSuccessAt">When a run last succeeded.</param>
/// <param name="LastError">Why the last run failed, when it did.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CompilationKindStatus(string Kind, string State, int Backlog, DateTimeOffset? LastSuccessAt, string? LastError);

/// <summary>The compilation status of a dataset.</summary>
/// <param name="Dataset">The dataset.</param>
/// <param name="Kinds">Each kind of artifact compiled or waiting, by kind.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CompilationStatusDto(DatasetId Dataset, IReadOnlyList<CompilationKindStatus> Kinds);

/// <summary>What to regenerate (FR-KC-023): every artifact of the dataset, those of a kind, or those of a document.</summary>
public sealed record RegenerateArtifactsRequest
{
    /// <summary>The kind of artifact; every kind when not given.</summary>
    public string? Kind { get; init; }

    /// <summary>The document; every document when not given.</summary>
    public DocumentId? Document { get; init; }
}

/// <summary>What a regeneration asked for.</summary>
/// <param name="Enqueued">How many compilations were queued.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record RegenerateArtifactsResponse(int Enqueued);

/// <summary>An artifact of a dataset as a list shows it (FR-KC-022).</summary>
/// <param name="Id">Its id.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="Key">Its key within the kind, which compiling again keeps.</param>
/// <param name="Title">Its title.</param>
/// <param name="Document">The document of a document-scope artifact.</param>
/// <param name="Summary">Its summary, when it has one.</param>
/// <param name="Manual">True when a person edited it; compiling again keeps the edit until a regeneration.</param>
/// <param name="UpdatedAt">When it last changed.</param>
/// <param name="UpdatedReason">Why: <c>changed</c>, <c>manual</c> for a regeneration, or <c>edited</c>.</param>
/// <param name="Parent">The key of its parent in a tree, a page index, a wiki or the skills directory; null at the top.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ArtifactDto(Guid Id, string Kind, string Key, string Title, DocumentId? Document, string? Summary, bool Manual, DateTimeOffset UpdatedAt, string? UpdatedReason, string? Parent);

/// <summary>An artifact with its content.</summary>
/// <param name="Artifact">What a list shows of it.</param>
/// <param name="Body">Its body: text, or JSON for a mind map or a blueprint.</param>
/// <param name="Fields">Its further fields, such as a section's pages or an entity's type.</param>
/// <param name="Sources">The chunks it was made from.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ArtifactDetailDto(ArtifactDto Artifact, string Body, IReadOnlyDictionary<string, string> Fields, IReadOnlyList<string> Sources);

/// <summary>A person's edit of an artifact (FR-KC-023): a field left out is kept.</summary>
/// <param name="Title">A new title.</param>
/// <param name="Body">A new body.</param>
public sealed record UpdateArtifactRequest(string? Title = null, string? Body = null);

/// <summary>An entity of a dataset's graph.</summary>
/// <param name="Id">The artifact's id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Type">Its type.</param>
/// <param name="Description">What the documents say of it.</param>
/// <param name="Sources">How many chunks mention it.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record GraphNodeDto(Guid Id, string Name, string Type, string Description, int Sources);

/// <summary>A relation between two entities of a dataset's graph.</summary>
/// <param name="From">The entity it goes from.</param>
/// <param name="To">The entity it goes to.</param>
/// <param name="Relation">What it is.</param>
/// <param name="Weight">How often it was found.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record GraphEdgeDto(Guid From, Guid To, string Relation, double Weight);

/// <summary>A dataset's compiled graph (FR-KC-013).</summary>
/// <param name="Nodes">Its entities.</param>
/// <param name="Edges">Its relations.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ArtifactGraphDto(IReadOnlyList<GraphNodeDto> Nodes, IReadOnlyList<GraphEdgeDto> Edges);

/// <summary>A directory or a document of a dataset's skills directory (FR-KC-016).</summary>
/// <param name="Id">The artifact's id, by which its children are asked for.</param>
/// <param name="Title">Its title.</param>
/// <param name="Summary">What it holds.</param>
/// <param name="Document">The document of a leaf.</param>
/// <param name="Children">How many it holds; none for a leaf.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record NavigationNodeDto(Guid Id, string Title, string Summary, DocumentId? Document, int Children);

/// <summary>A section of a document's compiled outline.</summary>
/// <param name="Title">Its title.</param>
/// <param name="Level">Its depth, 0 for the document.</param>
/// <param name="Pages">Its page range.</param>
/// <param name="Chunks">How many chunks it holds.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record StructureSectionDto(string Title, int Level, string? Pages, int Chunks);

/// <summary>A claim of a document, with its quote and chunk.</summary>
/// <param name="Statement">The claim.</param>
/// <param name="Quote">The words it rests on.</param>
/// <param name="ChunkId">The chunk.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ClaimDto(string Statement, string Quote, string ChunkId);

/// <summary>A document's compiled outline (FR-KC-011).</summary>
/// <param name="Document">The document.</param>
/// <param name="Sections">Its sections, in reading order.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record DocumentStructureDto(DocumentId Document, IReadOnlyList<StructureSectionDto> Sections);
