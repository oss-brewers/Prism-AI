using PrismRag.Abstractions.Messaging;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Contracts;

/// <summary>The stable codes of the Knowledge module's errors.</summary>
public static class KnowledgeErrors
{
    /// <summary>No such dataset, or the caller cannot see it.</summary>
    public const string DatasetNotFound = "dataset.not_found";

    /// <summary>The owner has a dataset of that name already (FR-DS-001).</summary>
    public const string DatasetNameTaken = "dataset.name_taken";

    /// <summary>A field of a dataset is wrong; <c>errors</c> names it.</summary>
    public const string DatasetInvalid = "dataset.invalid";

    /// <summary>No built-in template has the id given (FR-CHUNK-010).</summary>
    public const string TemplateUnknown = "dataset.template_unknown";

    /// <summary>The embedding model cannot change once the dataset has chunks (FR-DS-003; the compatibility check arrives in Phase 5).</summary>
    public const string EmbeddingModelLocked = "dataset.embedding_model_locked";
}

/// <summary>How a parser reads the documents of a dataset.</summary>
/// <param name="PageRanges">The pages to read, such as <c>1-10,15</c>; every page when not given.</param>
public sealed record ParserSettings(string? PageRanges = null);

/// <summary>How the token chunker splits a document (FR-CHUNK-001…003).</summary>
/// <param name="ChunkSize">The recommended chunk size in tokens, 64 to 8,192.</param>
/// <param name="OverlapPercent">The share of a chunk that starts the next, 0 to 50.</param>
/// <param name="Delimiters">Where a text may be split, in order of preference.</param>
public sealed record ChunkerSettings(int ChunkSize, int OverlapPercent, IReadOnlyList<string> Delimiters);

/// <summary>How the chunks are embedded and indexed (FR-IDX-002, design document 05, section 11).</summary>
/// <param name="FilenameWeight">The weight of the document's name in the blended vector, 0 to 1.</param>
/// <param name="EmbeddedFields">What is embedded: <c>text</c> (the processed text), <c>questions</c>, <c>summary</c>.</param>
public sealed record IndexerSettings(double FilenameWeight, IReadOnlyList<string> EmbeddedFields);

/// <summary>
/// How a dataset turns its documents into chunks (FR-DS-006): a built-in template with its settings, or a published
/// version of a custom ingestion pipeline.
/// </summary>
/// <param name="Template">The built-in template, such as <c>general</c> or <c>one</c>.</param>
/// <param name="PipelineVersionId">The pinned version of a custom pipeline, instead of a template's built-in one.</param>
/// <param name="Parser">The parser's settings.</param>
/// <param name="Chunker">The chunker's settings.</param>
/// <param name="Indexer">The indexer's settings.</param>
public sealed record ParsingMode(string Template, Guid? PipelineVersionId, ParserSettings Parser, ChunkerSettings Chunker, IndexerSettings Indexer);

/// <summary>A dataset's counts (FR-DS-008).</summary>
/// <param name="Documents">The documents in it.</param>
/// <param name="Chunks">The chunks of their active generations.</param>
/// <param name="Tokens">The tokens of those chunks.</param>
/// <param name="Bytes">The size of the documents' files.</param>
public sealed record DatasetStats(long Documents, long Chunks, long Tokens, long Bytes)
{
    /// <summary>The counts of a dataset with nothing in it.</summary>
    public static DatasetStats Empty { get; } = new(0, 0, 0, 0);
}

/// <summary>A dataset as the API shows it.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name, unique among its owner's datasets.</param>
/// <param name="Description">What it holds.</param>
/// <param name="Language">The primary language of its documents, such as <c>en</c>.</param>
/// <param name="SharingScope">Who in the workspace sees it: <c>private</c> or <c>workspace</c>.</param>
/// <param name="OwnerUserId">The user who created it.</param>
/// <param name="EmbeddingModel">Its embedding model, <c>model@instance@provider</c>.</param>
/// <param name="EmbeddingDimensions">The dimensions of its vectors, captured when the model was chosen.</param>
/// <param name="Priority">Its retrieval priority, 0 to 100 (FR-DS-005).</param>
/// <param name="ParsingMode">How its documents are parsed and chunked.</param>
/// <param name="Stats">Its counts.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record DatasetDto(
    DatasetId Id,
    string Name,
    string? Description,
    string Language,
    string SharingScope,
    UserId OwnerUserId,
    string EmbeddingModel,
    int EmbeddingDimensions,
    int Priority,
    ParsingMode ParsingMode,
    DatasetStats Stats,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>A new dataset; a field left out takes its default.</summary>
/// <param name="Name">Its name, at most 128 characters.</param>
/// <param name="Description">What it holds.</param>
/// <param name="Language">The primary language of its documents; <c>en</c> by default.</param>
/// <param name="SharingScope"><c>private</c> (the default) or <c>workspace</c>.</param>
/// <param name="EmbeddingModel">Its embedding model; the workspace's default embedding model when not given.</param>
/// <param name="Priority">Its retrieval priority, 0 to 100; 0 by default.</param>
/// <param name="Template">Its built-in template; <c>general</c> by default.</param>
/// <param name="Parser">Settings of the template's parser to change.</param>
/// <param name="Chunker">Settings of the template's chunker to change.</param>
/// <param name="Indexer">Settings of the template's indexer to change.</param>
public sealed record CreateDatasetRequest(
    string Name,
    string? Description = null,
    string? Language = null,
    string? SharingScope = null,
    string? EmbeddingModel = null,
    int? Priority = null,
    string? Template = null,
    ParserSettings? Parser = null,
    ChunkerSettings? Chunker = null,
    IndexerSettings? Indexer = null);

/// <summary>A change to a dataset; a field left out is kept.</summary>
/// <param name="Name">A new name.</param>
/// <param name="Description">A new description.</param>
/// <param name="Language">A new primary language.</param>
/// <param name="SharingScope">A new sharing scope, which only its owner, or the workspace's owners and admins, may set.</param>
/// <param name="EmbeddingModel">A new embedding model, which only a dataset without chunks may take.</param>
/// <param name="Priority">A new retrieval priority.</param>
/// <param name="Template">A new built-in template; its defaults replace the settings not given with it.</param>
/// <param name="Parser">New parser settings.</param>
/// <param name="Chunker">New chunker settings.</param>
/// <param name="Indexer">New indexer settings.</param>
public sealed record UpdateDatasetRequest(
    string? Name = null,
    string? Description = null,
    string? Language = null,
    string? SharingScope = null,
    string? EmbeddingModel = null,
    int? Priority = null,
    string? Template = null,
    ParserSettings? Parser = null,
    ChunkerSettings? Chunker = null,
    IndexerSettings? Indexer = null);

/// <summary>A dataset was created.</summary>
/// <param name="DatasetId">The dataset.</param>
/// <param name="WorkspaceId">Its workspace.</param>
/// <param name="OwnerUserId">Its owner.</param>
/// <param name="EmbeddingModel">Its embedding model.</param>
/// <param name="EmbeddingDimensions">The dimensions of its vectors.</param>
public sealed record DatasetCreated(DatasetId DatasetId, WorkspaceId WorkspaceId, UserId OwnerUserId, string EmbeddingModel, int EmbeddingDimensions) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "knowledge.dataset_created";
}

/// <summary>A dataset's settings changed.</summary>
/// <param name="DatasetId">The dataset.</param>
/// <param name="WorkspaceId">Its workspace.</param>
/// <param name="SharingScope">Its sharing scope after the change.</param>
/// <param name="SharingChanged">True when the change was to its sharing scope.</param>
/// <param name="ParsingChanged">True when its parsing mode changed, which applies to documents parsed from now on (FR-DS-007).</param>
public sealed record DatasetUpdated(DatasetId DatasetId, WorkspaceId WorkspaceId, SharingScope SharingScope, bool SharingChanged, bool ParsingChanged) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "knowledge.dataset_updated";
}

/// <summary>A dataset was deleted: it is gone from every list at once, and its contents are purged in the background.</summary>
/// <param name="DatasetId">The dataset.</param>
/// <param name="WorkspaceId">Its workspace.</param>
public sealed record DatasetDeleted(DatasetId DatasetId, WorkspaceId WorkspaceId) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "knowledge.dataset_deleted";
}
