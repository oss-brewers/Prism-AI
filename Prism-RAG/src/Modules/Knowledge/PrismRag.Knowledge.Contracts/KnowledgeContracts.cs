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

/// <summary>A built-in template, as the template catalogue describes it beside the template selector (FR-CHUNK-011).</summary>
/// <param name="Id">The template's id, as a dataset's parsing mode names it.</param>
/// <param name="DisplayName">Its name for people.</param>
/// <param name="Description">What it does with a document.</param>
/// <param name="Formats">The formats it suits, as file extensions.</param>
/// <param name="Example">A document it suits, and what becomes of it.</param>
public sealed record TemplateCatalogItem(string Id, string DisplayName, string Description, IReadOnlyList<string> Formats, string Example);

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
/// How a dataset turns its documents into chunks (FR-DS-006): a built-in template with its settings, or a published
/// version of a custom ingestion pipeline.
/// </summary>
/// <param name="Template">The built-in template, such as <c>general</c> or <c>one</c>.</param>
/// <param name="PipelineVersionId">The pinned version of a custom pipeline, instead of a template's built-in one.</param>
/// <param name="Parser">The parser's settings.</param>
/// <param name="Chunker">The chunker's settings.</param>
/// <param name="Indexer">The indexer's settings.</param>
/// <param name="Enrichment">The enrichment of the chunks; none when not given.</param>
public sealed record ParsingMode(string Template, Guid? PipelineVersionId, ParserSettings Parser, ChunkerSettings Chunker, IndexerSettings Indexer, EnrichmentSettings? Enrichment = null);

/// <summary>
/// How a dataset's chunks are enriched by a model before they are indexed (FR-ENR-001, 002, 004…007, FR-DS-012; design
/// document 05, section 9). Every enrichment is off until it is set.
/// </summary>
/// <param name="Keywords">The keywords of each chunk, 0 to 30; none when 0.</param>
/// <param name="Questions">The questions each chunk answers, 0 to 10; none when 0.</param>
/// <param name="Summary">Whether each chunk is given a contextual summary.</param>
/// <param name="MetadataFields">The document metadata the model fills in; none when not given.</param>
/// <param name="BuiltInMetadata">The built-in metadata filled without a model: <c>file_name</c>, <c>update_time</c>.</param>
/// <param name="Prompts">The dataset's own prompts, by enricher: <c>keywords</c>, <c>questions</c>, <c>summary</c>, <c>documentSummary</c>, <c>metadata</c>.</param>
/// <param name="Model">The chat model (<c>model@instance@provider</c>); the workspace's default chat model when not given.</param>
/// <param name="Required">Whether a failed enrichment fails the document's run, instead of a warning.</param>
public sealed record EnrichmentSettings(
    int Keywords = 0,
    int Questions = 0,
    bool Summary = false,
    IReadOnlyList<MetadataFieldDefinition>? MetadataFields = null,
    IReadOnlyList<string>? BuiltInMetadata = null,
    IReadOnlyDictionary<string, string>? Prompts = null,
    string? Model = null,
    bool Required = false);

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
/// <param name="Enrichment">How the chunks are enriched; none when not given.</param>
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
    IndexerSettings? Indexer = null,
    EnrichmentSettings? Enrichment = null);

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
/// <param name="Enrichment">New enrichment settings.</param>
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
    IndexerSettings? Indexer = null,
    EnrichmentSettings? Enrichment = null);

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
    UserId UploadedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>A change to a document; a field left out is kept.</summary>
/// <param name="Name">A new name.</param>
/// <param name="Enabled">Whether retrieval uses it (FR-ING-007).</param>
public sealed record UpdateDocumentRequest(string? Name = null, bool? Enabled = null);

/// <summary>One action on several documents of a dataset.</summary>
/// <param name="Action"><c>enable</c>, <c>disable</c> or <c>delete</c>.</param>
/// <param name="DocumentIds">The documents, at most 500.</param>
public sealed record DocumentBatchRequest(string Action, IReadOnlyList<DocumentId> DocumentIds);

/// <summary>What a batch did.</summary>
/// <param name="Affected">The documents it changed.</param>
/// <param name="NotFound">The ids it was given that name no document of the dataset.</param>
public sealed record DocumentBatchResponse(int Affected, IReadOnlyList<DocumentId> NotFound);

/// <summary>Documents were uploaded to a dataset.</summary>
/// <param name="WorkspaceId">The workspace.</param>
/// <param name="DatasetId">The dataset.</param>
/// <param name="DocumentIds">The new documents, each <c>pending</c>.</param>
/// <param name="AutoParse">True when the upload asked for them to be parsed at once (FR-ING-003), which ingestion does.</param>
public sealed record DocumentsUploaded(WorkspaceId WorkspaceId, DatasetId DatasetId, IReadOnlyList<DocumentId> DocumentIds, bool AutoParse) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "knowledge.documents_uploaded";
}

/// <summary>Documents were deleted, with their index records; an ingestion run of one is cancelled by ingestion.</summary>
/// <param name="WorkspaceId">The workspace.</param>
/// <param name="DatasetId">The dataset.</param>
/// <param name="DocumentIds">The documents.</param>
public sealed record DocumentsDeleted(WorkspaceId WorkspaceId, DatasetId DatasetId, IReadOnlyList<DocumentId> DocumentIds) : IIntegrationEventPayload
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
}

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
/// <param name="ParsingMode">Its dataset's parsing settings.</param>
/// <param name="EmbeddingModel">Its dataset's embedding model.</param>
/// <param name="StorageKey">The blob key of its content in the blob store.</param>
public sealed record IngestibleDocument(DocumentId Id, DatasetId Dataset, string Name, string MediaType, long SizeBytes, string Sha256, string Status, int ActiveGeneration, ParsingMode ParsingMode, string EmbeddingModel, string StorageKey);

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
}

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
public sealed record DocumentIndexContext(DocumentId Document, WorkspaceId Workspace, DatasetId Dataset, string Name, bool Enabled, int Priority, string Language, string EmbeddingModel, int EmbeddingDimensions, int ActiveGeneration);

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
public sealed record SearchableDataset(DatasetId Id, WorkspaceId Workspace, string Name, string Language, string EmbeddingModel, int EmbeddingDimensions, int Priority)
{
    /// <summary>The dataset's metadata fields, generated and built in, which metadata filters name (FR-RET-013).</summary>
    public IReadOnlyList<MetadataFieldDefinition> MetadataFields { get; init; } = [];
}

/// <summary>
/// The datasets and documents of the current workspace as retrieval needs them (WP-4.3): the datasets the caller may
/// read, by the rule the dataset routes use, and the names of documents.
/// </summary>
public interface IDatasetCatalog
{
    /// <summary>The datasets among those named that exist and that the caller may read; one the caller cannot see is left out like one that does not exist.</summary>
    Task<IReadOnlyList<SearchableDataset>> ReadableAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken);

    /// <summary>The names of the documents among those named that exist.</summary>
    Task<IReadOnlyDictionary<DocumentId, string>> DocumentNamesAsync(IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken);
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
public sealed record ChunkView(string Id, int Ordinal, string Kind, string Text, int TokenCount, IReadOnlyList<int> Pages, IReadOnlyList<string> HeadingPath, bool Available, string? ImageId = null);

/// <summary>
/// Reads the chunks of documents through the search index (WP-3.12), of their active generation only, so that a document
/// being re-parsed shows its chunks of before until the new ones are active.
/// </summary>
public interface IChunkStore
{
    /// <summary>
    /// A page of a document's chunks in reading order, of those whose text holds the search when one is given (case
    /// ignored); empty when it has none yet, and null when the dataset has no such document.
    /// </summary>
    Task<IReadOnlyList<ChunkView>?> ListAsync(DatasetId dataset, DocumentId document, string? search, int offset, int limit, CancellationToken cancellationToken);

    /// <summary>One chunk of a document's active generation, or null.</summary>
    Task<ChunkView?> GetAsync(DatasetId dataset, DocumentId document, string chunkId, CancellationToken cancellationToken);
}
