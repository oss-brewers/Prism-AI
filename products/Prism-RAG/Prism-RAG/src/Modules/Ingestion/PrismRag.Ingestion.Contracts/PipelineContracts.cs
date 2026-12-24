using System.Text.Json;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Contracts;

/// <summary>The stable codes of the errors of custom pipelines (FR-ING-030…033).</summary>
public static class PipelineErrors
{
    /// <summary>No such pipeline in the workspace, or one the caller cannot see.</summary>
    public const string NotFound = "pipeline.not_found";

    /// <summary>A name, description or other field is not right.</summary>
    public const string Invalid = "pipeline.invalid";

    /// <summary>The canvas cannot be read, or is not a pipeline's.</summary>
    public const string DraftInvalid = "pipeline.draft_invalid";

    /// <summary>The draft's checklist has errors, so it cannot be published.</summary>
    public const string ChecklistErrors = "pipeline.checklist_errors";

    /// <summary>The pipeline has no version of this number, or no version of this id is one the caller may select.</summary>
    public const string VersionNotFound = "pipeline.version_not_found";

    /// <summary>The document to import is not a pipeline export.</summary>
    public const string ImportInvalid = "pipeline.import_invalid";

    /// <summary>The sample file of a test run is missing, empty or too large.</summary>
    public const string SampleInvalid = "pipeline.sample_invalid";
}

/// <summary>The kinds of pipeline a list shows.</summary>
public static class PipelineKinds
{
    /// <summary>A pipeline of the workspace, built on the canvas.</summary>
    public const string Custom = "custom";

    /// <summary>A built-in pipeline of a template, read-only.</summary>
    public const string BuiltIn = "builtin";
}

/// <summary>A pipeline (FR-ING-030, 033): a custom one of the workspace, or a template's built-in one.</summary>
/// <param name="Id">A custom pipeline's id, or <c>builtin:{template}</c>.</param>
/// <param name="Kind"><c>custom</c> or <c>builtin</c>.</param>
/// <param name="Name">Its name; a built-in one's is its template.</param>
/// <param name="Description">What it is for.</param>
/// <param name="SharingScope"><c>private</c> or <c>workspace</c>; a built-in one is the workspace's.</param>
/// <param name="OwnerUserId">Who made a custom one.</param>
/// <param name="LatestVersion">The number of its latest published version, if any.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record PipelineDto(string Id, string Kind, string Name, string? Description, string SharingScope, UserId? OwnerUserId, int? LatestVersion, DateTimeOffset? CreatedAt, DateTimeOffset? UpdatedAt);

/// <summary>A request to create a pipeline, with a canvas or the blank one.</summary>
/// <param name="Name">Its name.</param>
public sealed record CreatePipelineRequest(string Name)
{
    /// <summary>What it is for.</summary>
    public string? Description { get; init; }

    /// <summary><c>private</c> (the default) or <c>workspace</c>.</summary>
    public string? SharingScope { get; init; }

    /// <summary>Its first draft; a blank pipeline when not given.</summary>
    public JsonElement? Canvas { get; init; }
}

/// <summary>A change of a pipeline's name, description or sharing scope; what is null stays.</summary>
public sealed record UpdatePipelineRequest
{
    /// <summary>A new name.</summary>
    public string? Name { get; init; }

    /// <summary>A new description; empty text removes it.</summary>
    public string? Description { get; init; }

    /// <summary><c>private</c> or <c>workspace</c>.</summary>
    public string? SharingScope { get; init; }
}

/// <summary>One item of a pipeline's checklist.</summary>
/// <param name="NodeId">The node it is about, if one.</param>
/// <param name="Severity"><c>error</c> or <c>warning</c>.</param>
/// <param name="Code">The stable code of the rule.</param>
/// <param name="Message">What is wrong.</param>
public sealed record PipelineChecklistItemDto(string? NodeId, string Severity, string Code, string Message);

/// <summary>A pipeline's checklist: an error keeps it from being published.</summary>
/// <param name="Items">The items.</param>
/// <param name="HasErrors">Whether any item is an error.</param>
public sealed record PipelineChecklistDto(IReadOnlyList<PipelineChecklistItemDto> Items, bool HasErrors);

/// <summary>A pipeline's draft with its checklist.</summary>
/// <param name="Canvas">The canvas.</param>
/// <param name="Hash">The hash of its definition.</param>
/// <param name="Checklist">What keeps it from being published.</param>
public sealed record PipelineDraftDto(JsonElement Canvas, string Hash, PipelineChecklistDto Checklist);

/// <summary>A request to save a pipeline's draft.</summary>
/// <param name="Canvas">The canvas.</param>
public sealed record SavePipelineDraftRequest(JsonElement Canvas);

/// <summary>A request to publish a pipeline's draft as its next version.</summary>
public sealed record PublishPipelineRequest
{
    /// <summary>What changed.</summary>
    public string? Notes { get; init; }
}

/// <summary>A published version of a pipeline: immutable, and selectable by datasets (FR-DS-006).</summary>
/// <param name="Id">The version's id, which a dataset's parsing mode pins.</param>
/// <param name="PipelineId">Its pipeline.</param>
/// <param name="Number">Its number.</param>
/// <param name="Notes">What changed.</param>
/// <param name="DefinitionHash">The hash of its canvas.</param>
/// <param name="PublishedBy">Who published it.</param>
/// <param name="PublishedAt">When.</param>
public sealed record PipelineVersionDto(Guid Id, Guid PipelineId, int Number, string? Notes, string DefinitionHash, UserId PublishedBy, DateTimeOffset PublishedAt);

/// <summary>A version with its canvas.</summary>
/// <param name="Version">The version.</param>
/// <param name="Canvas">Its canvas.</param>
public sealed record PipelineVersionDetailDto(PipelineVersionDto Version, JsonElement Canvas);

/// <summary>A pipeline as a versioned JSON document to move between workspaces (FR-ING-032).</summary>
/// <param name="Format">The format and its version, <c>prismrag.pipeline/1</c>.</param>
/// <param name="Name">The pipeline's name.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Canvas">The canvas: the draft, or the version exported.</param>
/// <param name="Models">The models its nodes name.</param>
public sealed record PipelineExport(string Format, string Name, string? Description, JsonElement Canvas, IReadOnlyList<string> Models)
{
    /// <summary>The format this version writes and reads.</summary>
    public const string CurrentFormat = "prismrag.pipeline/1";
}

/// <summary>Something an imported pipeline names that the workspace does not have.</summary>
/// <param name="Kind"><c>model</c>, or <c>node</c> for a node type (a template's chunker, say) no plugin provides.</param>
/// <param name="Name">What it names.</param>
public sealed record PipelineMissingResource(string Kind, string Name);

/// <summary>An imported pipeline, with what it names that is missing.</summary>
/// <param name="Pipeline">The new pipeline, its canvas the draft.</param>
/// <param name="Missing">What it names that the workspace does not have.</param>
public sealed record ImportPipelineResponse(PipelineDto Pipeline, IReadOnlyList<PipelineMissingResource> Missing);

/// <summary>What one stage of a test run made (FR-ING-031).</summary>
/// <param name="NodeId">The stage's node.</param>
/// <param name="Stage">The stage: <c>parser</c>, <c>chunker</c>, <c>transformer</c>, <c>indexer</c>.</param>
/// <param name="Output">What it made: the parsed blocks, the chunks with their enrichments, or what would be indexed.</param>
public sealed record PipelineTestStageDto(string NodeId, string Stage, JsonElement Output);

/// <summary>The result of a test run: each stage's output, or why the run failed. Nothing is written to a dataset.</summary>
/// <param name="Status"><c>succeeded</c> or <c>failed</c>.</param>
/// <param name="Stages">What each stage made, in order.</param>
/// <param name="Error">Why it failed.</param>
public sealed record PipelineTestResultDto(string Status, IReadOnlyList<PipelineTestStageDto> Stages, string? Error);
