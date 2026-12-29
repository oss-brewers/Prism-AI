using System.Text.Json;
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

    /// <summary>A template pinned on the dataset embeds with vectors of another dimension than the dataset's (L10, section 7).</summary>
    public const string TemplateDimensionMismatch = "dataset.template_dimension_mismatch";

    /// <summary>A field of a dataset is wrong; <c>errors</c> names it.</summary>
    public const string DatasetInvalid = "dataset.invalid";

    /// <summary>No built-in template has the id given (FR-CHUNK-010).</summary>
    public const string TemplateUnknown = "dataset.template_unknown";

    /// <summary>The embedding model cannot change to the one asked for: the dataset has chunks, and the model fails the compatibility check (FR-DS-003).</summary>
    public const string EmbeddingModelLocked = "dataset.embedding_model_locked";

    /// <summary>A metadata field of the dataset is wrong, or named twice; <c>errors</c> names it.</summary>
    public const string MetadataInvalid = "metadata.invalid";

    /// <summary>The dataset has no metadata field of that name.</summary>
    public const string MetadataFieldNotFound = "metadata.field_not_found";
}

/// <summary>How a parser reads the documents of a dataset.</summary>
/// <param name="PageRanges">The pages to read, such as <c>1-10,15</c>; every page when not given.</param>
/// <param name="Ocr">Whether the text of images is recognised (FR-PARSE-026); on when not given.</param>
/// <param name="Vision">Whether, and how, a vision model describes figures and tables (FR-PARSE-030); off when not given.</param>
/// <param name="SpeechModel">The speech-to-text model of audio (<c>model@instance@provider</c>, FR-PARSE-027); the workspace's default when not given.</param>
/// <param name="ParserId">A parser of the catalogue to read every file with, such as <c>vision.pdf</c> (FR-PARSE-013); the one each format selects when not given, or when it cannot read the file.</param>
public sealed record ParserSettings(string? PageRanges = null, bool? Ocr = null, VisionSettings? Vision = null, string? SpeechModel = null, string? ParserId = null);

/// <summary>A parser as the catalogue lists it (FR-PARSE-014): what it is, and whether it can be used in the workspace now.</summary>
/// <param name="Id">Its id, as a dataset or document names it.</param>
/// <param name="DisplayName">Its name for people.</param>
/// <param name="Version">Its version.</param>
/// <param name="Formats">The formats it reads.</param>
/// <param name="Isolation">Where it runs: <c>inProcess</c>, <c>parserHost</c> or <c>remote</c>.</param>
/// <param name="ProducesPositions">Whether its blocks carry positions.</param>
/// <param name="RequiredModels">The kinds of model it calls, such as <c>vision</c>; none for most.</param>
/// <param name="Available">Whether it can be used now: its plugin is loaded, its configuration valid, and the models it calls have a default.</param>
/// <param name="Reason">Why it cannot, when it cannot.</param>
/// <param name="OptionsSchema">The JSON Schema of its settings.</param>
public sealed record ParserCatalogItem(string Id, string DisplayName, string Version, IReadOnlyList<string> Formats, string Isolation, bool ProducesPositions, IReadOnlyList<string> RequiredModels, bool Available, string? Reason, System.Text.Json.JsonElement OptionsSchema);

/// <summary>Vision enhancement (FR-PARSE-030): a vision model describes each figure, and each table when asked, and the description joins the chunk's text.</summary>
/// <param name="Enabled">Whether it runs.</param>
/// <param name="Model">The vision model (<c>model@instance@provider</c>); the workspace's default vision model when not given.</param>
/// <param name="Prompt">What the model is asked; the platform's prompt when not given.</param>
/// <param name="Tables">Whether tables are described too.</param>
public sealed record VisionSettings(bool Enabled, string? Model = null, string? Prompt = null, bool Tables = false);

/// <summary>How the chunker of the dataset's template splits a document (FR-CHUNK-001…005, FR-CHUNK-010).</summary>
/// <param name="ChunkSize">The recommended chunk size in tokens, 64 to 8,192.</param>
/// <param name="OverlapPercent">The share of a chunk that starts the next, 0 to 50.</param>
/// <param name="Delimiters">Where a text may be split, in order of preference.</param>
/// <param name="ChildDelimiters">Where each chunk is split again into child chunks for search (FR-CHUNK-005); none when not given.</param>
/// <param name="ColumnRoles">The Table template's role of each column by name: <c>auto</c>, <c>indexing</c>, <c>metadata</c> or <c>both</c>.</param>
public sealed record ChunkerSettings(int ChunkSize, int OverlapPercent, IReadOnlyList<string> Delimiters, string? ChildDelimiters = null, IReadOnlyDictionary<string, string>? ColumnRoles = null);

/// <summary>How the chunks are embedded and indexed (FR-IDX-002, design document 05, section 11).</summary>
/// <param name="FilenameWeight">The weight of the document's name in the blended vector, 0 to 1.</param>
/// <param name="EmbeddedFields">What is embedded: <c>text</c> (the processed text), <c>questions</c>, <c>summary</c>.</param>
public sealed record IndexerSettings(double FilenameWeight, IReadOnlyList<string> EmbeddedFields);

/// <summary>
/// The stage settings a document ingests with, as its ingestion template resolves them (L05, section 1), with its dataset's
/// settings and its own parser settings applied. A dataset holds no such settings itself: its template pins decide them.
/// </summary>
/// <param name="Template">The chunking method of the template, such as <c>general</c> or <c>one</c>.</param>
/// <param name="Parser">The parser's settings.</param>
/// <param name="Chunker">The chunker's settings.</param>
/// <param name="Indexer">The indexer's settings.</param>
/// <param name="Enrichment">The enrichment of the chunks; none when not given.</param>
public sealed record IngestionConfiguration(string Template, ParserSettings Parser, ChunkerSettings Chunker, IndexerSettings Indexer, EnrichmentSettings? Enrichment = null);

/// <summary>
/// How a dataset's chunks are enriched by a model before they are indexed (FR-ENR-001, 002, 004…007, FR-DS-012; design
/// document 05, section 9). Every enrichment is off until it is set.
/// </summary>
/// <param name="Keywords">The keywords of each chunk, 0 to 30; none when 0.</param>
/// <param name="Questions">The questions each chunk answers, 0 to 10; none when 0.</param>
/// <param name="Summary">Whether each chunk is given a contextual summary.</param>
/// <param name="MetadataFields">The document metadata the model fills in; none when not given.</param>
/// <param name="BuiltInMetadata">The built-in metadata filled without a model: <c>file_name</c>, <c>update_time</c>.</param>
/// <param name="Prompts">The dataset's own prompts, by enricher: <c>keywords</c>, <c>questions</c>, <c>summary</c>, <c>documentSummary</c>, <c>metadata</c>, <c>tags</c>.</param>
/// <param name="Model">The chat model (<c>model@instance@provider</c>); the workspace's default chat model when not given.</param>
/// <param name="Required">Whether a failed enrichment fails the document's run, instead of a warning.</param>
/// <param name="AutoTags">The tags each chunk is given from a tag set (FR-ENR-003); none when not given.</param>
public sealed record EnrichmentSettings(
    int Keywords = 0,
    int Questions = 0,
    bool Summary = false,
    IReadOnlyList<MetadataFieldDefinition>? MetadataFields = null,
    IReadOnlyList<string>? BuiltInMetadata = null,
    IReadOnlyDictionary<string, string>? Prompts = null,
    string? Model = null,
    bool Required = false,
    AutoTagSettings? AutoTags = null);

/// <summary>Auto-tags (FR-ENR-003): up to <paramref name="Count"/> tags of the tag set of a tag-source dataset for each chunk.</summary>
/// <param name="TagSource">The tag-source dataset whose tagged chunks are the examples (FR-DS-010).</param>
/// <param name="Count">The most tags a chunk is given, 1 to 10.</param>
public sealed record AutoTagSettings(DatasetId TagSource, int Count = 3);

/// <summary>
/// What a dataset keeps beside its template pins (L02, section 3): its metadata fields, the built-in metadata and its tag
/// source. They apply to every document of the dataset, whichever template ingests it.
/// </summary>
/// <param name="MetadataFields">The document metadata a model fills in; none when not given (FR-DS-012).</param>
/// <param name="BuiltInMetadata">The built-in metadata filled without a model: <c>file_name</c>, <c>update_time</c>.</param>
/// <param name="AutoTags">The tags each chunk is given from a tag set (FR-ENR-003); none when not given.</param>
/// <param name="Profile">The RAG profile last applied to it, as applied (design 04, section 12); none when no profile was applied.</param>
/// <param name="RetrievalTemplate">
/// Its retrieval template: the one a retrieval or an answer over it takes when the request names neither a template nor a
/// strategy (design 07, section 4.6), set by applying a profile or by an update; none for the request's own settings.
/// </param>
public sealed record DatasetSettings(
    IReadOnlyList<MetadataFieldDefinition>? MetadataFields = null,
    IReadOnlyList<string>? BuiltInMetadata = null,
    AutoTagSettings? AutoTags = null,
    string? Profile = null,
    string? RetrievalTemplate = null)
{
    /// <summary>A dataset with none of them.</summary>
    public static DatasetSettings None { get; } = new();
}

/// <summary>A tag of a tag set with the number of chunks that carry it.</summary>
/// <param name="Tag">The tag.</param>
/// <param name="Count">How many chunks of the tag source and of the datasets that use it carry it.</param>
public sealed record TagCountDto(string Tag, long Count);

/// <summary>Whether a dataset is a tag source (FR-DS-010).</summary>
/// <param name="Enabled">True to designate it.</param>
public sealed record TagSourceRequest(bool Enabled);

/// <summary>A tag renamed in every chunk that carries it.</summary>
/// <param name="From">The tag's name now.</param>
/// <param name="To">Its new name.</param>
public sealed record RenameTagRequest(string From, string To);

/// <summary>Tags merged into one, in every chunk that carries any of them.</summary>
/// <param name="Tags">The tags merged.</param>
/// <param name="Into">The tag they become.</param>
public sealed record MergeTagsRequest(IReadOnlyList<string> Tags, string Into);

/// <summary>How many chunks a change of a tag set touched.</summary>
/// <param name="Chunks">The chunks changed.</param>
public sealed record TagChangeResponse(long Chunks);

/// <summary>A column of a dataset's rows (design document 06, section 15), as a statement over them names it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Type"><c>numeric</c>, <c>boolean</c>, <c>timestamptz</c> or <c>text</c>, as its values are.</param>
/// <param name="Samples">A few of its values.</param>
public sealed record RowColumn(string Name, string Type, IReadOnlyList<string> Samples);

/// <summary>What a statement over a dataset's rows found.</summary>
/// <param name="Columns">The columns of the result.</param>
/// <param name="Rows">Its rows, each value as text; null for SQL null.</param>
/// <param name="Sources">The document and row index each row came from, when the statement kept them (<c>_document</c>, <c>_row</c>).</param>
public sealed record RowQueryResult(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string?>> Rows, IReadOnlyList<RowSource?> Sources);

/// <summary>The record a row of a result came from.</summary>
/// <param name="Document">The document.</param>
/// <param name="RowIndex">The row's index in it.</param>
public sealed record RowSource(DocumentId Document, int RowIndex);

/// <summary>
/// The relational projection of Table-template datasets (design document 06, section 15): the columns of a dataset's rows,
/// and a checked statement run over the relation <c>rows</c> of its active rows, read-only, under a time limit and the
/// caller's workspace.
/// </summary>
public interface IDatasetRowQueries
{
    /// <summary>The columns of a dataset's active rows, with their types and samples; none when it has no rows.</summary>
    Task<IReadOnlyList<RowColumn>> ColumnsAsync(DatasetId dataset, CancellationToken cancellationToken);

    /// <summary>Runs a statement over the relation <c>rows</c>, in a read-only transaction that stops after the timeout.</summary>
    Task<Result<RowQueryResult>> QueryAsync(DatasetId dataset, string statement, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>A generated metadata field of a dataset (FR-DS-012).</summary>
/// <param name="Name">The field's name, as filters name it: a letter or an underscore, then letters, digits or underscores.</param>
/// <param name="Type"><c>text</c>, <c>number</c>, <c>date</c>, <c>boolean</c> or <c>list</c>.</param>
/// <param name="Description">What it means, which the model is told.</param>
/// <param name="Values">The values it may take; any when none.</param>
public sealed record MetadataFieldDefinition(string Name, string Type, string? Description = null, IReadOnlyList<string>? Values = null);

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
/// <param name="OwnerSubject">The user who created it.</param>
/// <param name="EmbeddingModel">Its embedding model, <c>model@instance@provider</c>.</param>
/// <param name="EmbeddingDimensions">The dimensions of its vectors, captured when the model was chosen.</param>
/// <param name="Priority">Its retrieval priority, 0 to 100 (FR-DS-005).</param>
/// <param name="Templates">Its ingestion template pins, in order, as pinned (<c>name@sha256:…</c>); the last takes every document.</param>
/// <param name="Settings">What it keeps beside its pins: metadata fields, built-in metadata, tag source.</param>
/// <param name="Stats">Its counts.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record DatasetDto(
    DatasetId Id,
    string Name,
    string? Description,
    string Language,
    string SharingScope,
    string OwnerSubject,
    string EmbeddingModel,
    int EmbeddingDimensions,
    int Priority,
    IReadOnlyList<string> Templates,
    DatasetSettings Settings,
    DatasetStats Stats,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    /// <summary>Whether it is a tag source, whose tagged chunks other datasets are tagged from (FR-DS-010).</summary>
    public bool IsTagSource { get; init; }
}

/// <summary>A new dataset; a field left out takes its default.</summary>
/// <param name="Name">Its name, at most 128 characters.</param>
/// <param name="Description">What it holds.</param>
/// <param name="Language">The primary language of its documents; <c>en</c> by default.</param>
/// <param name="SharingScope"><c>private</c> (the default) or <c>workspace</c>.</param>
/// <param name="EmbeddingModel">Its embedding model; the workspace's default embedding model when not given.</param>
/// <param name="Priority">Its retrieval priority, 0 to 100; 0 by default.</param>
/// <param name="Templates">Its ingestion templates, in order, each <c>name</c>, <c>name@version</c> or <c>name@sha256:…</c>; the last takes every document. <c>builtin/general@1</c> when not given.</param>
/// <param name="Settings">Its metadata fields, built-in metadata and tag source; none when not given.</param>
public sealed record CreateDatasetRequest(
    string Name,
    string? Description = null,
    string? Language = null,
    string? SharingScope = null,
    string? EmbeddingModel = null,
    int? Priority = null,
    IReadOnlyList<string>? Templates = null,
    DatasetSettings? Settings = null);

/// <summary>A change to a dataset; a field left out is kept. Its templates change with <c>PUT /datasets/{id}/templates</c>.</summary>
/// <param name="Name">A new name.</param>
/// <param name="Description">A new description.</param>
/// <param name="Language">A new primary language.</param>
/// <param name="SharingScope">A new sharing scope, which only its owner, or the workspace's owners and admins, may set.</param>
/// <param name="EmbeddingModel">A new embedding model, which only a dataset without chunks may take.</param>
/// <param name="Priority">A new retrieval priority.</param>
/// <param name="Settings">New metadata fields, built-in metadata and tag source, in place of the old.</param>
public sealed record UpdateDatasetRequest(
    string? Name = null,
    string? Description = null,
    string? Language = null,
    string? SharingScope = null,
    string? EmbeddingModel = null,
    int? Priority = null,
    DatasetSettings? Settings = null);

/// <summary>A dataset was created.</summary>
/// <param name="DatasetId">The dataset.</param>
/// <param name="TenantId">Its workspace.</param>
/// <param name="OwnerSubject">Its owner.</param>
/// <param name="EmbeddingModel">Its embedding model.</param>
/// <param name="EmbeddingDimensions">The dimensions of its vectors.</param>
public sealed record DatasetCreated(DatasetId DatasetId, TenantId TenantId, string OwnerSubject, string EmbeddingModel, int EmbeddingDimensions) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "knowledge.dataset_created";
}

/// <summary>A dataset's settings changed.</summary>
/// <param name="DatasetId">The dataset.</param>
/// <param name="TenantId">Its workspace.</param>
/// <param name="SharingScope">Its sharing scope after the change.</param>
/// <param name="SharingChanged">True when the change was to its sharing scope.</param>
/// <param name="SettingsChanged">True when its settings changed, which apply to documents ingested from now on (FR-DS-007).</param>
public sealed record DatasetUpdated(DatasetId DatasetId, TenantId TenantId, SharingScope SharingScope, bool SharingChanged, bool SettingsChanged) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "knowledge.dataset_updated";
}

/// <summary>A dataset was deleted: it is gone from every list at once, and its contents are purged in the background.</summary>
/// <param name="DatasetId">The dataset.</param>
/// <param name="TenantId">Its workspace.</param>
public sealed record DatasetDeleted(DatasetId DatasetId, TenantId TenantId) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "knowledge.dataset_deleted";
}

/// <summary>The stable codes of the errors of documents and uploads.</summary>
public static class DocumentErrorCodes
{
    /// <summary>No such document in the dataset.</summary>
    public const string NotFound = "document.not_found";

    /// <summary>A field of a document is wrong; <c>errors</c> names it.</summary>
    public const string Invalid = "document.invalid";

    /// <summary>The document's state does not allow the change (FR-ING-002).</summary>
    public const string StateInvalid = "document.state_invalid";

    /// <summary>A file is larger than the deployment accepts (413, FR-FILE-002).</summary>
    public const string TooLarge = "upload.too_large";

    /// <summary>A request holds more files than the deployment accepts (FR-FILE-002).</summary>
    public const string TooManyFiles = "upload.too_many_files";

    /// <summary>A file's type is not one the deployment accepts, or its content is not what its name says and is not allowed.</summary>
    public const string TypeNotAllowed = "upload.type_not_allowed";

    /// <summary>The request is not a multipart upload with at least one file.</summary>
    public const string NoFiles = "upload.no_files";
}

/// <summary>A document's counts.</summary>
/// <param name="Pages">Its pages, where it has pages.</param>
/// <param name="Chunks">The chunks of its active generation.</param>
/// <param name="Tokens">Their tokens.</param>
public sealed record DocumentStats(int Pages, int Chunks, long Tokens)
{
    /// <summary>The counts of a document not parsed yet.</summary>
    public static DocumentStats Empty { get; } = new(0, 0, 0);
}

/// <summary>The stable codes of the errors of chunks.</summary>
public static class ChunkErrorCodes
{
    /// <summary>No such chunk in the document's active generation.</summary>
    public const string NotFound = "chunk.not_found";

    /// <summary>A field of a chunk is wrong; <c>errors</c> names it.</summary>
    public const string Invalid = "chunk.invalid";

    /// <summary>The document has no active generation to change, or has a chunk of the same text already.</summary>
    public const string Conflict = "chunk.conflict";
}

/// <summary>A document as the API shows it.</summary>
/// <param name="Id">Its id.</param>
/// <param name="DatasetId">Its dataset.</param>
/// <param name="Name">Its name.</param>
/// <param name="MediaType">Its media type, as its content shows it.</param>
/// <param name="SizeBytes">Its size.</param>
/// <param name="Status"><c>pending</c>, <c>queued</c>, <c>running</c>, <c>succeeded</c>, <c>failed</c> or <c>cancelled</c>.</param>
/// <param name="Enabled">Whether retrieval uses it.</param>
/// <param name="ActiveGeneration">The generation of its index records that retrieval reads; 0 before the first ingestion.</param>
/// <param name="Stats">Its counts.</param>
/// <param name="UploadedBy">The user who uploaded it.</param>
/// <param name="CreatedAt">When it was uploaded.</param>
/// <param name="UpdatedAt">When it last changed.</param>
/// <param name="Overrides">The parser settings it reads with in place of its dataset's, and its page ranges (FR-ING-008); none when it has none.</param>
/// <param name="Metadata">Its metadata by field (FR-DS-011), which every chunk of its active generation carries; none when it has none.</param>
/// <param name="Access">Who may read it at its source (FR-CON-011); none when every reader of the dataset may.</param>
public sealed record DocumentDto(
    DocumentId Id,
    DatasetId DatasetId,
    string Name,
    string MediaType,
    long SizeBytes,
    string Status,
    bool Enabled,
    int ActiveGeneration,
    DocumentStats Stats,
    string UploadedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    ParserSettings? Overrides = null,
    IReadOnlyDictionary<string, JsonElement>? Metadata = null,
    DocumentAccessDto? Access = null);

/// <summary>The access list of a document from its source's permission metadata (FR-CON-011), as the API shows it.</summary>
/// <param name="Source">The source's principals, such as <c>user:ada@example.org</c> or <c>group:engineering</c>.</param>
/// <param name="Principals">How many users and groups of the platform they map to.</param>
/// <param name="Unmapped">How many of them map to no one of the platform.</param>
public sealed record DocumentAccessDto(IReadOnlyList<string> Source, int Principals, int Unmapped);

/// <summary>A change to a document; a field left out is kept.</summary>
/// <param name="Name">A new name.</param>
/// <param name="Enabled">Whether retrieval uses it (FR-ING-007).</param>
/// <param name="Overrides">
/// The parser settings, and the page ranges, it reads with in place of its dataset's from its next parse on (FR-ING-008):
/// each one given replaces its dataset's, and settings with none given clear the overrides.
/// </param>
public sealed record UpdateDocumentRequest(string? Name = null, bool? Enabled = null, ParserSettings? Overrides = null);

/// <summary>One action on several documents of a dataset.</summary>
/// <param name="Action"><c>enable</c>, <c>disable</c> or <c>delete</c>.</param>
/// <param name="DocumentIds">The documents, at most 500.</param>
public sealed record DocumentBatchRequest(string Action, IReadOnlyList<DocumentId> DocumentIds);

/// <summary>What a batch did.</summary>
/// <param name="Affected">The documents it changed.</param>
/// <param name="NotFound">The ids it was given that name no document of the dataset.</param>
public sealed record DocumentBatchResponse(int Affected, IReadOnlyList<DocumentId> NotFound);

/// <summary>Documents were uploaded to a dataset.</summary>
/// <param name="TenantId">The workspace.</param>
/// <param name="DatasetId">The dataset.</param>
/// <param name="DocumentIds">The new documents, each <c>pending</c>.</param>
/// <param name="AutoParse">True when the upload asked for them to be parsed at once (FR-ING-003), which ingestion does.</param>
public sealed record DocumentsUploaded(TenantId TenantId, DatasetId DatasetId, IReadOnlyList<DocumentId> DocumentIds, bool AutoParse) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "knowledge.documents_uploaded";
}

/// <summary>
/// A dataset is to ingest again the documents whose configuration changed (an ontology's roll-out pinned it again), which
/// ingestion does as <c>POST /datasets/{id}/documents:reapply</c> does.
/// </summary>
/// <param name="TenantId">The dataset's tenant.</param>
/// <param name="DatasetId">The dataset.</param>
public sealed record DatasetReapplyRequested(TenantId TenantId, DatasetId DatasetId) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "knowledge.dataset_reapply_requested";
}

/// <summary>Documents were deleted, with their index records; an ingestion run of one is cancelled by ingestion.</summary>
/// <param name="TenantId">The workspace.</param>
/// <param name="DatasetId">The dataset.</param>
/// <param name="DocumentIds">The documents.</param>
public sealed record DocumentsDeleted(TenantId TenantId, DatasetId DatasetId, IReadOnlyList<DocumentId> DocumentIds) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "knowledge.documents_deleted";
}

/// <summary>The stable codes of the errors of resumable uploads.</summary>
public static class UploadErrorCodes
{
    /// <summary>No such upload session in the dataset, or it expired.</summary>
    public const string NotFound = "upload.not_found";

    /// <summary>A part's number or size is wrong, or the parts do not run from 1 without a gap.</summary>
    public const string PartInvalid = "upload.part_invalid";

    /// <summary>The content the parts compose has another SHA-256 than the one given.</summary>
    public const string HashMismatch = "upload.hash_mismatch";

    /// <summary>A container (a Word, Excel or PowerPoint document, an e-book) expands beyond the deployment's limits, nests too deeply, or cannot be read (WP-9.10).</summary>
    public const string ArchiveRejected = "upload.archive_rejected";

    /// <summary>An image declares more pixels than the deployment decodes (WP-9.10).</summary>
    public const string ImageTooLarge = "upload.image_too_large";

    /// <summary>A content scanner flagged the upload: it was quarantined, not kept (FR-FILE-008).</summary>
    public const string Quarantined = "upload.quarantined";

    /// <summary>The content scanner could not be reached and the deployment refuses uploads it cannot scan (FR-FILE-008).</summary>
    public const string ScanUnavailable = "upload.scan_unavailable";
}

/// <summary>
/// An upload a content scanner flagged (FR-FILE-008): kept apart, never parsed or served, and listed for the workspace's
/// owners and admins until the retention removes it.
/// </summary>
/// <param name="Id">Its id, which the refused upload's problem names as <c>quarantineId</c>.</param>
/// <param name="FileName">The name it was uploaded under.</param>
/// <param name="MediaType">The media type the platform detected.</param>
/// <param name="Sha256">The SHA-256 of its content.</param>
/// <param name="SizeBytes">Its size.</param>
/// <param name="Threat">What the scanner found.</param>
/// <param name="Scanner">The scanner that found it.</param>
/// <param name="Source">How it arrived: <c>upload</c>, <c>file</c>, <c>import</c> or <c>connector</c>.</param>
/// <param name="UploadedBy">Who uploaded it, when a person did.</param>
/// <param name="QuarantinedAt">When it was quarantined.</param>
public sealed record QuarantinedUploadDto(Guid Id, string FileName, string MediaType, string Sha256, long SizeBytes, string Threat, string? Scanner, string Source, string? UploadedBy, DateTimeOffset QuarantinedAt);

/// <summary>A resumable upload of one file to a dataset (design document 07, section 1.5).</summary>
/// <param name="FileName">The file's name, which decides whether its type is allowed.</param>
/// <param name="Size">The file's size, when known, checked against the largest file the deployment accepts.</param>
public sealed record CreateUploadRequest(string FileName, long? Size = null);

/// <summary>A part that was received.</summary>
/// <param name="Number">Its number, from 1.</param>
/// <param name="Size">Its size in bytes.</param>
public sealed record UploadPart(int Number, long Size);

/// <summary>An upload session: its parts so far and when it expires.</summary>
/// <param name="Id">Its id.</param>
/// <param name="DatasetId">The dataset the file goes to.</param>
/// <param name="FileName">The file's name.</param>
/// <param name="MaxPartBytes">The largest part the deployment accepts.</param>
/// <param name="Parts">The parts received, by number.</param>
/// <param name="ExpiresAt">When the session and its parts are removed unless it is completed.</param>
public sealed record UploadSessionDto(Guid Id, DatasetId DatasetId, string FileName, long MaxPartBytes, IReadOnlyList<UploadPart> Parts, DateTimeOffset ExpiresAt);

/// <summary>Completes an upload: its parts, in order, become the file.</summary>
/// <param name="Sha256">The SHA-256 of the whole file, in hexadecimal, which the composed content must have.</param>
/// <param name="AutoParse">True to have the new document parsed at once (FR-ING-003).</param>
public sealed record CompleteUploadRequest(string Sha256, bool AutoParse = false);

/// <summary>An item a connector brought in, as a document is made of it (FR-CON-009).</summary>
/// <param name="Name">The document's name: the item's name, with the extension its type needs.</param>
/// <param name="Content">The item's body, read once, in order.</param>
/// <param name="SourceUrl">The link back to the item at its source.</param>
/// <param name="Metadata">The item's source metadata (path, author, timestamps and the connector's own fields), which becomes the document's.</param>
public sealed record SourceDocument(string Name, Stream Content, Uri? SourceUrl, IReadOnlyDictionary<string, string> Metadata)
{
    /// <summary>
    /// Who may read the item at its source, for a connector that reports permissions (FR-CON-011), which the document's
    /// access list becomes; none leaves the document open to every reader of its dataset; null leaves its list as it is.
    /// </summary>
    public IReadOnlyCollection<string>? Principals { get; init; }
}

/// <summary>
/// Where a connector's sync puts what it brings in (design document 05, section 14.1): a new item becomes a document of
/// the link's dataset, a changed one gives its document the new content, and a pruned one removes its document. The
/// caller keeps which document an item became; the sink is called in the workspace of the dataset.
/// </summary>
public interface IDocumentSink
{
    /// <summary>
    /// Gives the document of the id given the item's content when the dataset holds it, or makes it under that id; with
    /// auto-parse, ingestion parses it. The caller chooses the id of a new document and keeps it first, so that an attempt
    /// made again after a stop finds the document rather than making another. Returns the document.
    /// </summary>
    Task<Result<DocumentId>> UpsertAsync(DatasetId dataset, DocumentId document, SourceDocument item, bool autoParse, CancellationToken cancellationToken);

    /// <summary>Removes the documents named that are still the dataset's, with their chunks; returns how many it removed.</summary>
    Task<Result<int>> RemoveAsync(DatasetId dataset, IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken);

    /// <summary>
    /// Gives a document the access list of its item's source principals (FR-CON-011; design document 07, section 3.3): maps
    /// them through the tenant's principal directory to subjects and groups, keeps them on the document and, when who may
    /// read it changed, writes the new principals onto every index record of the document at once, without ingesting it
    /// again. No principals opens the document to every reader of its dataset. Returns whether who may read it changed,
    /// and how many of the source's principals map to no one.
    /// </summary>
    Task<Result<DocumentAccessUpdate>> SetAccessAsync(DatasetId dataset, DocumentId document, IReadOnlyCollection<string> principals, CancellationToken cancellationToken);
}

/// <summary>What giving a document its source's access list did (C6.3).</summary>
/// <param name="Changed">Whether who may read the document changed.</param>
/// <param name="Unmapped">How many of the source's principals map to no one, and so grant nobody.</param>
public sealed record DocumentAccessUpdate(bool Changed, int Unmapped);

/// <summary>The kinds of resource of the Knowledge module, by which another module's routes ask for their permission.</summary>
public static class KnowledgeResources
{
    /// <summary>A dataset, named by the route value <see cref="DatasetRouteValue"/>.</summary>
    public const string Dataset = "dataset";

    /// <summary>The route value that names a dataset.</summary>
    public const string DatasetRouteValue = "datasetId";
}

/// <summary>The states of a document's ingestion another module may move it to; the document mirrors its latest run.</summary>
public enum DocumentIngestionStatus
{
    /// <summary>A run of it waits for a worker.</summary>
    Queued = 0,

    /// <summary>A run of it is under way.</summary>
    Running = 1,

    /// <summary>Its latest run succeeded.</summary>
    Succeeded = 2,

    /// <summary>Its latest run failed.</summary>
    Failed = 3,

    /// <summary>Its latest run was cancelled.</summary>
    Cancelled = 4,
}

/// <summary>What ingestion needs to know of a document of the current workspace.</summary>
/// <param name="Id">The document.</param>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Name">Its name.</param>
/// <param name="MediaType">Its sniffed media type.</param>
/// <param name="SizeBytes">Its size.</param>
/// <param name="Sha256">The SHA-256 of its content, in lower-case hexadecimal.</param>
/// <param name="Status">Its ingestion state, as the API names it.</param>
/// <param name="ActiveGeneration">The generation of its index records that search uses; zero before the first.</param>
/// <param name="Configuration">The stage settings it ingests with: its template's, with its dataset's settings and its own parser settings in place of the template's (FR-ING-008).</param>
/// <param name="EmbeddingModel">Its dataset's embedding model.</param>
/// <param name="StorageKey">The blob key of its content in the blob store.</param>
public sealed record IngestibleDocument(DocumentId Id, DatasetId Dataset, string Name, string MediaType, long SizeBytes, string Sha256, string Status, int ActiveGeneration, IngestionConfiguration Configuration, string EmbeddingModel, string StorageKey)
{
    /// <summary>The extraction templates its ingestion template names, pinned (C4.7); empty when it names none.</summary>
    public IReadOnlyList<string> Extractions { get; init; } = [];

    /// <summary>The compilation template its ingestion template names, pinned (C7.1); null when it names none.</summary>
    public string? Compilation { get; init; }
}

/// <summary>
/// The documents as ingestion sees them (WP-3.10): it reads them, mirrors the state of their latest run on them, and
/// asks which datasets the caller may read. Everything is the current workspace's.
/// </summary>
public interface IDocumentLifecycle
{
    /// <summary>The documents of a dataset that exist among those named; a deleted dataset has none.</summary>
    Task<IReadOnlyList<IngestibleDocument>> FindAsync(DatasetId dataset, IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken);

    /// <summary>The document, or null when it does not exist.</summary>
    Task<IngestibleDocument?> FindAsync(DocumentId document, CancellationToken cancellationToken);

    /// <summary>Records the thumbnail of a document (FR-PARSE-032); false when the document does not exist.</summary>
    Task<bool> SetThumbnailAsync(DocumentId document, string blobKey, CancellationToken cancellationToken);

    /// <summary>Moves the document to the state; true when it is in it afterwards, false when the change is not one the document may make.</summary>
    Task<bool> SetIngestionStatusAsync(DocumentId document, DocumentIngestionStatus status, CancellationToken cancellationToken);

    /// <summary>
    /// Starts building a generation of the document's index records (design document 02, section 5.3): its row is made
    /// <c>building</c>, with the hashes of the configuration and the content, and the document names it as the one being
    /// indexed. Starting one that exists changes nothing. False when the document does not exist.
    /// </summary>
    Task<bool> BeginGenerationAsync(DocumentId document, int generation, string configHash, CancellationToken cancellationToken);

    /// <summary>The datasets among those named that the caller may read.</summary>
    Task<IReadOnlyList<DatasetId>> ReadableDatasetsAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken);

    /// <summary>What the indexer needs to know of the document and its dataset, or null when the document does not exist.</summary>
    Task<DocumentIndexContext?> IndexContextAsync(DocumentId document, CancellationToken cancellationToken);

    /// <summary>
    /// Makes a generation the one search reads (design document 02, section 5.3, step 4), in one transaction: the document's
    /// active generation becomes it and the one it replaces is kept as being indexed until the switch completes; the
    /// generation becomes <c>active</c> with its counts and stage results and the one before it <c>retiring</c>; and the document's
    /// and the dataset's counts change. Activating the active generation again changes nothing. False when the document or the generation does not exist.
    /// </summary>
    Task<bool> ActivateGenerationAsync(DocumentId document, int generation, DocumentStats stats, IReadOnlyList<string> stageResults, CancellationToken cancellationToken);

    /// <summary>
    /// Completes the switch to the active generation: the others become <c>removed</c> and the document leaves the transition
    /// set. Answers the stage results that only the removed generations referred to, which the caller deletes.
    /// </summary>
    Task<IReadOnlyList<string>> CompleteGenerationAsync(DocumentId document, CancellationToken cancellationToken);

    /// <summary>
    /// Gives up a generation that was never activated, after a failure or a cancel: it becomes <c>removed</c> and the
    /// document leaves the transition set, still reading its active generation. Abandoning the active generation changes nothing.
    /// </summary>
    Task AbandonGenerationAsync(DocumentId document, int generation, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the rows of a generation of a document to its dataset's relational projection (design document 06, section
    /// 9.2), in place of the rows that generation had. The rows of the other generations go when the switch to the active one
    /// completes, and those of a generation that is given up go with it. False when the document does not exist.
    /// </summary>
    Task<bool> WriteRowsAsync(DocumentId document, int generation, IReadOnlyList<DatasetRow> rows, CancellationToken cancellationToken);

    /// <summary>The manual changes to the chunks of the document's active generation (design document 02, section 4.3), which an index rebuild applies again.</summary>
    Task<IReadOnlyList<ChunkOverrideDto>> OverridesAsync(DocumentId document, CancellationToken cancellationToken);

    /// <summary>
    /// Settles the manual changes of a document once a generation is active: kept, as changes to that generation, when it
    /// was rebuilt from the chunks they were made to; dropped when the document was parsed again (FR-CHK-006).
    /// </summary>
    Task SettleOverridesAsync(DocumentId document, int generation, bool keep, CancellationToken cancellationToken);

    /// <summary>
    /// Merges the metadata a parse generated into the document's (FR-DS-012): a value generated for a field replaces the
    /// document's, and the other fields keep theirs. Answers the document's metadata afterwards; null when the document does not exist.
    /// </summary>
    Task<IReadOnlyDictionary<string, JsonElement>?> MergeMetadataAsync(DocumentId document, IReadOnlyDictionary<string, JsonElement> generated, CancellationToken cancellationToken);

    /// <summary>
    /// The documents of a dataset of the current workspace that have an active generation, with it and its stage results:
    /// what an index rebuild or a re-embedding builds again (design document 03, section 13).
    /// </summary>
    Task<IReadOnlyList<IndexedDocument>> IndexedAsync(DatasetId dataset, CancellationToken cancellationToken);

    /// <summary>
    /// Switches a dataset to another embedding model with the generations its documents were embedded into with it, in one
    /// transaction (FR-DS-004): each generation becomes its document's active one, as <see cref="ActivateGenerationAsync"/>
    /// makes it, and the dataset's model and the width of its vectors become the new ones, so that no query is embedded with
    /// one model and compared with vectors of another. False, and nothing changed, when the dataset, a document or a
    /// generation is gone.
    /// </summary>
    Task<bool> SwitchEmbeddingModelAsync(DatasetId dataset, string model, int dimensions, IReadOnlyList<GenerationSwitch> generations, CancellationToken cancellationToken);
}

/// <summary>A document with the generation search reads.</summary>
/// <param name="Id">The document.</param>
/// <param name="ActiveGeneration">The generation search reads.</param>
/// <param name="StageResults">The stage results that generation was built from, in the order the stages ran: the parsed document first, the chunks last.</param>
/// <param name="Stats">Its counts.</param>
public sealed record IndexedDocument(DocumentId Id, int ActiveGeneration, IReadOnlyList<string> StageResults, DocumentStats Stats);

/// <summary>A generation a document switches to, with what <see cref="IDocumentLifecycle.ActivateGenerationAsync"/> records.</summary>
/// <param name="Document">The document.</param>
/// <param name="Generation">The generation.</param>
/// <param name="Stats">Its counts.</param>
/// <param name="StageResults">The stage results it was built from.</param>
public sealed record GenerationSwitch(DocumentId Document, int Generation, DocumentStats Stats, IReadOnlyList<string> StageResults);

/// <summary>The kinds of manual change to a chunk (design document 02, section 4.3).</summary>
public static class ChunkOverrideKinds
{
    /// <summary>The chunk's text, keywords, questions or tags were changed.</summary>
    public const string Edit = "edit";

    /// <summary>The chunk was added by hand.</summary>
    public const string Add = "add";

    /// <summary>The chunk was taken out of retrieval.</summary>
    public const string Disable = "disable";

    /// <summary>The chunk was deleted.</summary>
    public const string Delete = "delete";
}

/// <summary>What a manual change gives a chunk; a field left out is the chunk's own.</summary>
/// <param name="Text">Its text.</param>
/// <param name="Keywords">Its keywords.</param>
/// <param name="Questions">Its questions.</param>
/// <param name="Tags">Its tags.</param>
/// <param name="Ordinal">Its place in the document, for a chunk added by hand.</param>
public sealed record ChunkPatch(string? Text = null, IReadOnlyList<string>? Keywords = null, IReadOnlyList<string>? Questions = null, IReadOnlyList<string>? Tags = null, int? Ordinal = null);

/// <summary>A manual change to a chunk of a document.</summary>
/// <param name="ChunkId">The chunk's own id, which its records in every generation made from the same chunks share.</param>
/// <param name="Kind">One of <see cref="ChunkOverrideKinds"/>.</param>
/// <param name="Patch">What an edit or an addition gives the chunk.</param>
public sealed record ChunkOverrideDto(string ChunkId, string Kind, ChunkPatch Patch);

/// <summary>A row of a Table-template document, as its chunk's <c>record</c> field gives it: every column, typed.</summary>
/// <param name="RowIndex">The row's place in the document, counted from zero.</param>
/// <param name="Fields">The values by column: a number, a date as ISO 8601 text, a Boolean, text, or null.</param>
public sealed record DatasetRow(int RowIndex, IReadOnlyDictionary<string, System.Text.Json.JsonElement> Fields);

/// <summary>What the indexer needs to know of a document and its dataset.</summary>
/// <param name="Document">The document.</param>
/// <param name="Workspace">Its workspace.</param>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Name">Its name, which a title vector is made from.</param>
/// <param name="Enabled">Whether retrieval uses it.</param>
/// <param name="Priority">Its dataset's priority, a rank feature of its records.</param>
/// <param name="Language">Its dataset's language.</param>
/// <param name="EmbeddingModel">Its dataset's embedding model, as <c>model@instance@provider</c>.</param>
/// <param name="EmbeddingDimensions">The width of the model's vectors, which names the collection.</param>
/// <param name="ActiveGeneration">The generation search reads; zero before the first.</param>
public sealed record DocumentIndexContext(DocumentId Document, TenantId Workspace, DatasetId Dataset, string Name, bool Enabled, int Priority, string Language, string EmbeddingModel, int EmbeddingDimensions, int ActiveGeneration)
{
    /// <summary>How its dataset embeds its chunks; the text alone, with the name at 0.1, when not given.</summary>
    public IndexerSettings Indexer { get; init; } = new(0.1, ["text"]);

    /// <summary>The document's metadata, which its records carry (FR-DS-011).</summary>
    public IReadOnlyDictionary<string, JsonElement> Metadata { get; init; } = new Dictionary<string, JsonElement>();

    /// <summary>Where the document came from, for one a connector brought in (FR-CON-009); its records carry it.</summary>
    public Uri? SourceUrl { get; init; }

    /// <summary>
    /// The platform principals that may read the document, with the restricted marker, which its records carry in
    /// <c>acl_principals</c> (FR-CON-011); null for a document open to every reader of its dataset.
    /// </summary>
    public IReadOnlyList<string>? AclPrincipals { get; init; }
}

/// <summary>
/// The transition set of some datasets (design document 02, section 5.3): the documents a new generation is being built
/// for, each with the generation search reads. A hit of such a document from another generation is not shown.
/// </summary>
/// <param name="Active">The active generation of each document in transition.</param>
public sealed record TransitionSet(IReadOnlyDictionary<DocumentId, int> Active)
{
    /// <summary>A set with no document in transition.</summary>
    public static TransitionSet Empty { get; } = new(new Dictionary<DocumentId, int>());

    /// <summary>Whether a record of a document's generation may be shown: always, unless the document is in transition and the generation is not its active one.</summary>
    public bool IsVisible(DocumentId? document, int generation) =>
        document is not { } id || !Active.TryGetValue(id, out var active) || active == generation;
}

/// <summary>The transition set of datasets of the current workspace, kept for a short while (two seconds by default).</summary>
public interface ITransitionSetProvider
{
    /// <summary>The documents of the datasets that are in transition.</summary>
    Task<TransitionSet> GetAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken);
}

/// <summary>A dataset as retrieval needs to know it.</summary>
/// <param name="Id">The dataset.</param>
/// <param name="Workspace">Its workspace.</param>
/// <param name="Name">Its name.</param>
/// <param name="Language">The primary language of its documents, which its queries are analysed in.</param>
/// <param name="EmbeddingModel">Its embedding model, as <c>model@instance@provider</c>, which its queries are embedded with.</param>
/// <param name="EmbeddingDimensions">The width of the model's vectors, which names the collection.</param>
/// <param name="Priority">Its retrieval priority, a rank feature of its records.</param>
public sealed record SearchableDataset(DatasetId Id, TenantId Workspace, string Name, string Language, string EmbeddingModel, int EmbeddingDimensions, int Priority)
{
    /// <summary>The dataset's template, such as <c>table</c>.</summary>
    public string Template { get; init; } = "general";

    /// <summary>The tag-source dataset whose tag set its chunks and queries are tagged from; none when it uses none.</summary>
    public DatasetId? TagSource { get; init; }

    /// <summary>The dataset's metadata fields, generated and built in, which metadata filters name (FR-RET-013).</summary>
    public IReadOnlyList<MetadataFieldDefinition> MetadataFields { get; init; } = [];

    /// <summary>The dataset's owner, who reads every document of it whatever the documents' access lists say (FR-CON-011).</summary>
    public string? Owner { get; init; }

    /// <summary>Who in the workspace sees it besides its owner, which a decision on it reads with its owner (C7.4).</summary>
    public SharingScope Sharing { get; init; } = SharingScope.Private;

    /// <summary>Its retrieval template (<see cref="DatasetSettings.RetrievalTemplate"/>); none when it has none.</summary>
    public string? RetrievalTemplate { get; init; }
}

/// <summary>
/// The datasets and documents of the current workspace as retrieval needs them (WP-4.3): the datasets the caller may
/// read, by the rule the dataset routes use, and the names of documents.
/// </summary>
public interface IDatasetCatalog
{
    /// <summary>The datasets among those named that exist and that the caller may read; one the caller cannot see is left out like one that does not exist.</summary>
    Task<IReadOnlyList<SearchableDataset>> ReadableAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken);

    /// <summary>The datasets the caller may read whose names are among those given, ignoring case: theirs first, then those shared with the workspace.</summary>
    Task<IReadOnlyList<SearchableDataset>> ReadableByNameAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken);

    /// <summary>The names of the documents among those named that exist.</summary>
    Task<IReadOnlyDictionary<DocumentId, string>> DocumentNamesAsync(IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken);

    /// <summary>
    /// Every dataset of every workspace that is not deleted, for the maintenance of the search store (design document 03,
    /// section 13.1). It is called inside a system scope, which lets it read past row-level security.
    /// </summary>
    Task<IReadOnlyList<SearchableDataset>> AllAsync(CancellationToken cancellationToken);
}

/// <summary>A chunk of a document's active generation, as its index record holds it.</summary>
/// <param name="Id">The chunk's id.</param>
/// <param name="Ordinal">Its place in the document's reading order.</param>
/// <param name="Kind">Its kind, as the index names it.</param>
/// <param name="Text">Its text.</param>
/// <param name="TokenCount">Its tokens.</param>
/// <param name="Pages">The pages it comes from.</param>
/// <param name="HeadingPath">The headings above it.</param>
/// <param name="Available">Whether retrieval uses it.</param>
/// <param name="ImageId">The image of a figure chunk, served at <c>…/documents/{document}/images/{imageId}</c> (FR-PARSE-031); null for other chunks.</param>
/// <param name="Keywords">Its keywords, generated or given.</param>
/// <param name="Questions">Its questions, generated or given.</param>
/// <param name="Tags">Its tags.</param>
/// <param name="Manual">Whether it was added or changed by hand (FR-CHK-006).</param>
/// <param name="Positions">Where it is on its pages, which the chunk viewer highlights (FR-CHK-002); none for a format without positions.</param>
public sealed record ChunkView(
    string Id,
    int Ordinal,
    string Kind,
    string Text,
    int TokenCount,
    IReadOnlyList<int> Pages,
    IReadOnlyList<string> HeadingPath,
    bool Available,
    string? ImageId = null,
    IReadOnlyList<string>? Keywords = null,
    IReadOnlyList<string>? Questions = null,
    IReadOnlyList<string>? Tags = null,
    bool Manual = false,
    IReadOnlyList<ChunkPosition>? Positions = null);

/// <summary>Where a chunk is on a page (FR-CHK-002).</summary>
/// <param name="Page">The page, counted from zero.</param>
/// <param name="Box">Its bounding box in page points from the top left corner: left, top, right and bottom.</param>
public sealed record ChunkPosition(int Page, IReadOnlyList<double> Box);

/// <summary>
/// Reads the chunks of documents through the search index (WP-3.12), of their active generation only, so that a document
/// being re-parsed shows its chunks of before until the new ones are active.
/// </summary>
public interface IChunkStore
{
    /// <summary>
    /// A page of a document's chunks in reading order, of those whose text holds the search when one is given (case
    /// ignored), and of those retrieval uses or does not when <paramref name="available"/> is given (FR-CHK-001); empty
    /// when it has none yet, and null when the dataset has no such document.
    /// </summary>
    Task<IReadOnlyList<ChunkView>?> ListAsync(DatasetId dataset, DocumentId document, string? search, bool? available, int offset, int limit, CancellationToken cancellationToken);

    /// <summary>One chunk of a document's active generation, or null.</summary>
    Task<ChunkView?> GetAsync(DatasetId dataset, DocumentId document, string chunkId, CancellationToken cancellationToken);
}

/// <summary>A change to a chunk (FR-CHK-003, 005); a field left out is kept.</summary>
/// <param name="Text">Its new text.</param>
/// <param name="Keywords">Its keywords, in place of those it has.</param>
/// <param name="Questions">Its questions, in place of those it has.</param>
/// <param name="Tags">Its tags, in place of those it has.</param>
/// <param name="Available">Whether retrieval uses it.</param>
public sealed record UpdateChunkRequest(string? Text = null, IReadOnlyList<string>? Keywords = null, IReadOnlyList<string>? Questions = null, IReadOnlyList<string>? Tags = null, bool? Available = null);

/// <summary>A chunk added to a document by hand (FR-CHK-004).</summary>
/// <param name="Text">Its text.</param>
/// <param name="Keywords">Its keywords.</param>
/// <param name="Questions">Its questions.</param>
/// <param name="Tags">Its tags.</param>
/// <param name="Ordinal">Its place in the document's reading order; after the last chunk when not given.</param>
public sealed record AddChunkRequest(string Text, IReadOnlyList<string>? Keywords = null, IReadOnlyList<string>? Questions = null, IReadOnlyList<string>? Tags = null, int? Ordinal = null);

/// <summary>One action on several chunks of a document (FR-CHK-004, 005).</summary>
/// <param name="Action"><c>enable</c>, <c>disable</c> or <c>delete</c>.</param>
/// <param name="ChunkIds">The chunks, at most 500.</param>
public sealed record ChunkBatchRequest(string Action, IReadOnlyList<string> ChunkIds);

/// <summary>A chunk a batch could not change.</summary>
/// <param name="Id">The chunk id given.</param>
/// <param name="Code">The error's code.</param>
/// <param name="Message">What went wrong.</param>
public sealed record ChunkBatchFailure(string Id, string Code, string Message);

/// <summary>What a batch of chunks did.</summary>
/// <param name="Affected">The chunks it changed.</param>
/// <param name="Failures">The chunks it could not change, each with why.</param>
public sealed record ChunkBatchResponse(int Affected, IReadOnlyList<ChunkBatchFailure> Failures);

/// <summary>The manual changes to a document's chunks, which a re-parse drops (FR-CHK-006).</summary>
/// <param name="Edited">The chunks changed by hand.</param>
/// <param name="Added">The chunks added by hand.</param>
/// <param name="Disabled">The chunks taken out of retrieval.</param>
/// <param name="Deleted">The chunks deleted.</param>
/// <param name="Total">The chunks with any manual change, each once.</param>
/// <param name="Documents">The documents with manual changes.</param>
public sealed record ManualEditSummary(int Edited, int Added, int Disabled, int Deleted, int Total, int Documents = 0);

/// <summary>A block of a document's parsed output (FR-CHK-007).</summary>
/// <param name="Order">Its place in reading order.</param>
/// <param name="Kind"><c>heading</c>, <c>paragraph</c>, <c>listItem</c>, <c>table</c>, <c>figure</c>, <c>formula</c>, <c>code</c>, <c>headerFooter</c>, <c>mediaSegment</c> or <c>record</c>.</param>
/// <param name="Text">Its text.</param>
/// <param name="Page">The page it is on, counted from zero, where it has one.</param>
/// <param name="Box">Its bounding box on the page, as left, top, right and bottom, where it has one.</param>
/// <param name="Level">The level of a heading, or the depth of a list item.</param>
public sealed record ParsedBlockView(int Order, string Kind, string Text, int? Page, IReadOnlyList<double>? Box, int? Level);

/// <summary>The parsed output of a document's active generation, before chunking (FR-CHK-007).</summary>
/// <param name="Generation">The generation it was parsed for.</param>
/// <param name="ParserId">The parser that read it.</param>
/// <param name="PageCount">Its pages, where it has pages.</param>
/// <param name="Blocks">Its blocks in reading order.</param>
public sealed record ParsedDocumentView(int Generation, string ParserId, int? PageCount, IReadOnlyList<ParsedBlockView> Blocks);

/// <summary>A value of a metadata field, and the documents that have it.</summary>
/// <param name="Value">The value, as text.</param>
/// <param name="Count">The documents.</param>
public sealed record MetadataValueCount(string Value, int Count);

/// <summary>A metadata field of a dataset (FR-DS-011): configured, or held by its documents, or both.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Type"><c>text</c>, <c>number</c>, <c>date</c>, <c>boolean</c> or <c>list</c>; that of its values where it is not configured.</param>
/// <param name="Description">Its description, where it is configured.</param>
/// <param name="Configured">Whether the dataset's enrichment generates it.</param>
/// <param name="Documents">The documents that have a value of it.</param>
/// <param name="Values">Its most frequent values, at most 50, with their counts.</param>
public sealed record MetadataFieldSummary(string Name, string Type, string? Description, bool Configured, int Documents, IReadOnlyList<MetadataValueCount> Values);

/// <summary>The metadata of a dataset's documents (FR-DS-011).</summary>
/// <param name="Documents">The documents of the dataset.</param>
/// <param name="Fields">The union of the fields, configured and held, by name.</param>
public sealed record MetadataSummary(int Documents, IReadOnlyList<MetadataFieldSummary> Fields);

/// <summary>A change to the metadata of documents of a dataset (FR-DS-011).</summary>
/// <param name="DocumentIds">The documents, at most 500.</param>
/// <param name="Set">The values to give them, by field.</param>
/// <param name="Remove">The fields to take from them.</param>
public sealed record MetadataUpdateRequest(IReadOnlyList<DocumentId> DocumentIds, IReadOnlyDictionary<string, JsonElement>? Set = null, IReadOnlyList<string>? Remove = null);

/// <summary>What a change to documents' metadata did.</summary>
/// <param name="Affected">The documents it changed.</param>
/// <param name="NotFound">The ids it was given that name no document of the dataset.</param>
public sealed record MetadataUpdateResponse(int Affected, IReadOnlyList<DocumentId> NotFound);

/// <summary>A change to a metadata field of a dataset; a part left out is kept.</summary>
/// <param name="Name">Its new name, which every document's value moves to.</param>
/// <param name="Type">Its new type.</param>
/// <param name="Description">Its new description.</param>
/// <param name="Values">The values it may take; none for any.</param>
public sealed record MetadataFieldUpdate(string? Name = null, string? Type = null, string? Description = null, IReadOnlyList<string>? Values = null);

/// <summary>A model to check against the dataset's vectors (FR-DS-003).</summary>
/// <param name="Model">The embedding model, as <c>model@instance@provider</c>.</param>
public sealed record EmbeddingModelCheckRequest(string Model);

/// <summary>
/// Whether a dataset may change to an embedding model (FR-DS-003): free while it has no chunks; otherwise the model must
/// give vectors of the same width, whose mean cosine similarity with the stored vectors of a sample of chunks is at least 0.90.
/// </summary>
/// <param name="Compatible">Whether the change is allowed.</param>
/// <param name="Model">The model checked.</param>
/// <param name="Sampled">The chunks embedded again.</param>
/// <param name="Dimensions">The width of the dataset's vectors.</param>
/// <param name="CandidateDimensions">The width of the model's vectors.</param>
/// <param name="MeanSimilarity">The mean cosine similarity of the sample; none when nothing was embedded.</param>
/// <param name="Reason">Why the change is refused, or why it is free.</param>
public sealed record EmbeddingCompatibility(bool Compatible, string Model, int Sampled, int Dimensions, int CandidateDimensions, double? MeanSimilarity, string Reason);

/// <summary>
/// The indexing of single chunks outside a run (WP-5.11), which the Knowledge module defines for its manual changes and the Ingestion module implements: their records
/// are embedded as their document's chunks are, with the dataset's embedded fields and filename weight, and written to
/// the document's active generation at once.
/// </summary>
public interface IChunkIndexer
{
    /// <summary>The id of a chunk's record in a generation of its document.</summary>
    string RecordId(string chunkId, int generation);

    /// <summary>
    /// The vectors of records of a document of the current workspace, in their order, as the indexer would make them: with
    /// its dataset's model, or with the model named (FR-DS-003).
    /// </summary>
    /// <exception cref="PrismRag.Abstractions.Errors.PermanentPortException">The document does not exist, or the model cannot be used.</exception>
    Task<IReadOnlyList<float[]>> EmbedAsync(DocumentId document, IReadOnlyList<PrismRag.Abstractions.Search.IndexRecord> records, string? model, CancellationToken cancellationToken);

    /// <summary>
    /// Embeds records of a document again and writes them to its active generation, in place of those of the same ids.
    /// False when the document does not exist or has no active generation.
    /// </summary>
    Task<bool> WriteAsync(DocumentId document, IReadOnlyList<PrismRag.Abstractions.Search.IndexRecord> records, CancellationToken cancellationToken);

    /// <summary>The parsed output a parse stage stored, by its stage result's key (FR-CHK-007); null when it is not there.</summary>
    Task<PrismRag.Abstractions.Documents.ParsedDocument?> ReadParsedAsync(string stageResult, CancellationToken cancellationToken);
}

/// <summary>The stable codes of the errors of the file manager (FR-FILE-001…007, FR-ING-001).</summary>
public static class FileErrorCodes
{
    /// <summary>No such file in the workspace.</summary>
    public const string NotFound = "file.not_found";

    /// <summary>No such folder in the workspace.</summary>
    public const string FolderNotFound = "folder.not_found";

    /// <summary>A field of a file or folder is wrong; <c>errors</c> names it.</summary>
    public const string Invalid = "file.invalid";

    /// <summary>The folder has an item of that name already.</summary>
    public const string NameTaken = "file.name_taken";

    /// <summary>A folder cannot move into itself or one of its descendants.</summary>
    public const string MoveIntoDescendant = "folder.move_into_descendant";

    /// <summary>A URL was refused: not http or https, a private or metadata address, too large, or of a type not accepted.</summary>
    public const string ImportRefused = "file.import_refused";

    /// <summary>A URL could not be fetched: the server failed or did not answer in time.</summary>
    public const string ImportFailed = "file.import_failed";

    /// <summary>The file has no preview of its type (FR-FILE-007).</summary>
    public const string NoPreview = "file.no_preview";
}

/// <summary>A folder of the workspace's file manager (FR-FILE-001).</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="ParentId">The folder it is in; none at the root.</param>
/// <param name="CreatedAt">When it was made.</param>
public sealed record FolderDto(Guid Id, string Name, Guid? ParentId, DateTimeOffset CreatedAt);

/// <summary>A document a file is linked to (FR-FILE-003).</summary>
/// <param name="DatasetId">Its dataset.</param>
/// <param name="DocumentId">The document.</param>
public sealed record FileLink(DatasetId DatasetId, DocumentId DocumentId);

/// <summary>A file of the workspace's file manager (FR-FILE-001).</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="FolderId">The folder it is in; none at the root.</param>
/// <param name="SizeBytes">Its size.</param>
/// <param name="MediaType">Its media type, as its content shows it.</param>
/// <param name="Source"><c>upload</c> or <c>url</c>.</param>
/// <param name="SourceUrl">The URL it was imported from.</param>
/// <param name="Links">The documents it is linked to.</param>
/// <param name="CreatedAt">When it was stored.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record FileDto(Guid Id, string Name, Guid? FolderId, long SizeBytes, string MediaType, string Source, Uri? SourceUrl, IReadOnlyList<FileLink> Links, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>A folder's contents, or the items whose names hold a search (FR-FILE-005).</summary>
/// <param name="Folder">The folder; none at the root and for a search.</param>
/// <param name="Breadcrumbs">The folders from the root down to it.</param>
/// <param name="Folders">The folders in it, by name.</param>
/// <param name="Files">The files in it, by name.</param>
public sealed record FolderContents(FolderDto? Folder, IReadOnlyList<FolderDto> Breadcrumbs, IReadOnlyList<FolderDto> Folders, IReadOnlyList<FileDto> Files);

/// <summary>A new folder.</summary>
/// <param name="Name">Its name.</param>
/// <param name="ParentId">The folder to make it in; the root when not given.</param>
public sealed record CreateFolderRequest(string Name, Guid? ParentId = null);

/// <summary>A new name for a file or folder.</summary>
/// <param name="Name">The name.</param>
public sealed record RenameRequest(string Name);

/// <summary>Files and folders to move into a folder (FR-FILE-005).</summary>
/// <param name="FileIds">The files.</param>
/// <param name="FolderIds">The folders, with everything in them.</param>
/// <param name="TargetFolderId">The folder to move them into; the root when not given.</param>
public sealed record MoveItemsRequest(IReadOnlyList<Guid>? FileIds = null, IReadOnlyList<Guid>? FolderIds = null, Guid? TargetFolderId = null);

/// <summary>Files and folders to delete (FR-FILE-005, 006): a folder with everything in it, a file with its documents.</summary>
/// <param name="FileIds">The files.</param>
/// <param name="FolderIds">The folders.</param>
public sealed record DeleteItemsRequest(IReadOnlyList<Guid>? FileIds = null, IReadOnlyList<Guid>? FolderIds = null);

/// <summary>An item a batch could not change.</summary>
/// <param name="Id">The id given.</param>
/// <param name="Code">The error's code.</param>
/// <param name="Message">What went wrong.</param>
public sealed record ItemFailure(Guid Id, string Code, string Message);

/// <summary>What a batch of files and folders did.</summary>
/// <param name="Affected">The items it changed.</param>
/// <param name="Failures">The items it could not change, each with why.</param>
public sealed record ItemBatchResponse(int Affected, IReadOnlyList<ItemFailure> Failures);

/// <summary>Files to link to datasets (FR-FILE-003): each link makes a document of the file in the dataset.</summary>
/// <param name="FileIds">The files.</param>
/// <param name="DatasetIds">The datasets.</param>
/// <param name="AutoParse">Whether the documents are parsed at once.</param>
public sealed record LinkFilesRequest(IReadOnlyList<Guid> FileIds, IReadOnlyList<DatasetId> DatasetIds, bool AutoParse = false);

/// <summary>What linking made.</summary>
/// <param name="Documents">The documents made.</param>
/// <param name="Failures">The files or datasets it could not link, each with why.</param>
public sealed record LinkFilesResponse(IReadOnlyList<DocumentDto> Documents, IReadOnlyList<ItemFailure> Failures);

/// <summary>A URL to import as a file (FR-ING-001), and the datasets to link it to.</summary>
/// <param name="Url">The http or https URL.</param>
/// <param name="FolderId">The folder to keep the file in; the root when not given.</param>
/// <param name="DatasetIds">The datasets to make a document of it in.</param>
/// <param name="AutoParse">Whether those documents are parsed at once.</param>
public sealed record ImportUrlRequest(Uri Url, Guid? FolderId = null, IReadOnlyList<DatasetId>? DatasetIds = null, bool AutoParse = false);

/// <summary>What an import made.</summary>
/// <param name="File">The file.</param>
/// <param name="Documents">The documents linked to it.</param>
public sealed record ImportUrlResponse(FileDto File, IReadOnlyList<DocumentDto> Documents);

/// <summary>A page of a listing, and the cursor of the next one; none on the last page.</summary>
/// <param name="Items">The items.</param>
/// <param name="NextCursor">The cursor of the next page.</param>
[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record KnowledgePage<T>(IReadOnlyList<T> Items, string? NextCursor);

/// <summary>
/// The datasets and documents the caller may read, a page at a time, for those outside the module that list them: the
/// MCP server's tools (WP-8.8). Every listing is confined to the current workspace and to what the caller may read; a
/// dataset or document the caller may not read is answered as one that does not exist.
/// </summary>
public interface IKnowledgeBrowser
{
    /// <summary>The datasets the caller may read whose names contain <paramref name="search"/>, newest first.</summary>
    Task<KnowledgePage<DatasetDto>> DatasetsAsync(string? search, string? cursor, int limit, CancellationToken cancellationToken);

    /// <summary>The documents of a dataset the caller may read, newest first, with their status; not found for one the caller may not read.</summary>
    Task<Result<KnowledgePage<DocumentDto>>> DocumentsAsync(DatasetId dataset, string? search, string? status, string? cursor, int limit, CancellationToken cancellationToken);

    /// <summary>The dataset of a document the caller may read, or null.</summary>
    Task<DatasetId?> DatasetOfAsync(DocumentId document, CancellationToken cancellationToken);
}

/// <summary>A file of a folder's tree in the file manager, named by its path under the folder (FR-TOOL-030).</summary>
/// <param name="FileId">The file.</param>
/// <param name="Path">Its path under the folder, the names of the folders between and its own, joined by <c>/</c>.</param>
/// <param name="SizeBytes">Its size.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="UpdatedAt">When it last changed.</param>
[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record FileTreeEntry(Guid FileId, string Path, long SizeBytes, string MediaType, DateTimeOffset UpdatedAt);

/// <summary>
/// The file manager's folders as other modules read them (WP-10.6): a folder, every file below it with its path, and a
/// file's content; the skill spaces of the Agents module read their folders through it. Every read is confined to the
/// current workspace; a folder or file of another is answered as one that does not exist.
/// </summary>
public interface IFileTree
{
    /// <summary>The folder, or <c>file.folder_not_found</c>.</summary>
    Task<Result<FolderDto>> FolderAsync(Guid folder, CancellationToken cancellationToken);

    /// <summary>The files below the folder, at any depth, ordered by path, or <c>file.folder_not_found</c>.</summary>
    Task<Result<IReadOnlyList<FileTreeEntry>>> FilesAsync(Guid folder, CancellationToken cancellationToken);

    /// <summary>The content of a file, which the caller disposes of, or <c>file.not_found</c>.</summary>
    Task<Result<Stream>> OpenAsync(Guid file, CancellationToken cancellationToken);
}

/// <summary>A dataset's ordered ingestion template pins to set (L10, section 2).</summary>
/// <param name="Templates">Template references, in the order they are tried; the last must have no <c>match</c>.</param>
public sealed record SetDatasetTemplatesRequest(IReadOnlyList<string> Templates);

/// <summary>A pin of a dataset.</summary>
/// <param name="Position">Its place, from 0.</param>
/// <param name="Name">The template's name.</param>
/// <param name="Version">The version's number.</param>
/// <param name="Identity">The version's identity, <c>sha256:…</c>.</param>
/// <param name="Match">The template's <c>match</c>, or null for the pin that takes every document.</param>
public sealed record DatasetTemplatePinDto(int Position, string Name, int Version, string Identity, System.Text.Json.JsonElement? Match);

/// <summary>A dataset's pins, and how many of its documents' configuration a change of them changes.</summary>
/// <param name="Pins">The pins, in order; the last takes every document.</param>
/// <param name="AffectedDocuments">How many documents' effective configuration the change made differs; 0 when only read.</param>
public sealed record DatasetTemplatesResponse(IReadOnlyList<DatasetTemplatePinDto> Pins, int AffectedDocuments);

/// <summary>
/// The parsing mode and the extraction templates of a resolved ingestion template (C4.9), for a test of the template that
/// runs the stages without a dataset.
/// </summary>
public interface IIngestionTemplateModes
{
    /// <summary>The mode and the extractions of the resolved template's document.</summary>
    /// <param name="resolved">The resolved document of an ingestion template.</param>
    (IngestionConfiguration Mode, IReadOnlyList<string> Extractions) Of(JsonElement resolved);
}

/// <summary>
/// Which documents the current caller may not read (L07, section 4; C5.4): compiled knowledge that rests on several
/// documents, such as an entity, is shown only from those the caller may read. Evaluated when it is read, so a change of a
/// document's access takes effect at once.
/// </summary>
public interface IDocumentAccessDirectory
{
    /// <summary>The documents of the set the current caller may not read; empty when they may read all.</summary>
    /// <param name="documents">The documents.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    Task<IReadOnlySet<DocumentId>> UnreadableAsync(IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken);
}
