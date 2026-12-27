using PrismRag.Abstractions.Messaging;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Contracts;

/// <summary>The stable codes of the Ingestion module's errors.</summary>
public static class IngestionErrorCodes
{
    /// <summary>A document already has a run that has not ended.</summary>
    public const string RunInProgress = "document.run_in_progress";

    /// <summary>A request names no documents, or too many.</summary>
    public const string Invalid = "ingestion.invalid";

    /// <summary>A run that does not exist, or that the caller may not see.</summary>
    public const string RunNotFound = "ingestion.run_not_found";

    /// <summary>A retry of a run that has not failed or been cancelled.</summary>
    public const string NotRetryable = "ingestion.not_retryable";
}

/// <summary>What started an ingestion run.</summary>
public static class IngestionTriggers
{
    /// <summary>A person asked to parse the document.</summary>
    public const string Manual = "manual";

    /// <summary>The document was uploaded with automatic parsing.</summary>
    public const string Upload = "upload";

    /// <summary>A connector synchronised it.</summary>
    public const string Sync = "sync";

    /// <summary>The dataset's settings changed and were applied to it.</summary>
    public const string Reapply = "reapply";

    /// <summary>An operator rebuilt the search index.</summary>
    public const string Rebuild = "rebuild";
}

/// <summary>The documents of a dataset a request is about.</summary>
/// <param name="DocumentIds">The documents; at most <see cref="MaximumDocuments"/>.</param>
public sealed record IngestionDocumentsRequest(IReadOnlyList<DocumentId> DocumentIds)
{
    /// <summary>The most documents one request may name.</summary>
    public const int MaximumDocuments = 1_000;
}

/// <summary>A stage of an ingestion run, as the ingestion log shows it.</summary>
/// <param name="Stage">The stage: <c>begin</c>, <c>parse</c>, <c>chunk</c>, <c>enrich</c>, <c>compile</c> or <c>index</c>.</param>
/// <param name="Status">Where it stands: <c>running</c>, <c>succeeded</c> or <c>failed</c>.</param>
/// <param name="StartedAt">When it began.</param>
/// <param name="FinishedAt">When it ended.</param>
/// <param name="DurationMs">How long it took.</param>
/// <param name="Error">Why it failed.</param>
public sealed record IngestionStageDto(string Stage, string Status, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, long? DurationMs, string? Error);

/// <summary>A message of an ingestion run, for people to read. It never holds the document's content.</summary>
/// <param name="At">When.</param>
/// <param name="Level"><c>info</c>, <c>warning</c> or <c>error</c>.</param>
/// <param name="Stage">The stage it concerns, if one.</param>
/// <param name="Text">The message.</param>
public sealed record IngestionMessageDto(DateTimeOffset At, string Level, string? Stage, string Text);

/// <summary>An ingestion run (FR-DS-014, FR-ING-002, 010).</summary>
/// <param name="Id">The run.</param>
/// <param name="DocumentId">Its document.</param>
/// <param name="DatasetId">Its dataset.</param>
/// <param name="Trigger">What started it, one of <see cref="IngestionTriggers"/>.</param>
/// <param name="Status"><c>queued</c>, <c>running</c>, <c>succeeded</c>, <c>failed</c> or <c>cancelled</c>.</param>
/// <param name="Stage">The stage it is at, while it runs, or the one it failed at.</param>
/// <param name="Progress">From 0 to 100.</param>
/// <param name="Attempt">How many times it has begun.</param>
/// <param name="TargetGeneration">The generation of index records it builds.</param>
/// <param name="ConfigHash">The hash of the effective configuration it runs with.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="StartedAt">When it last began.</param>
/// <param name="FinishedAt">When it ended.</param>
/// <param name="Error">Why it failed.</param>
/// <param name="Version">A number that grows with every change of any run, by which a progress stream resumes.</param>
public sealed record IngestionRunDto(
    Guid Id,
    DocumentId DocumentId,
    DatasetId DatasetId,
    string Trigger,
    string Status,
    string? Stage,
    int Progress,
    int Attempt,
    int TargetGeneration,
    string ConfigHash,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    string? Error,
    long Version);

/// <summary>An ingestion run with its stages and its messages.</summary>
/// <param name="Run">The run.</param>
/// <param name="Stages">Its stages, in the order they began.</param>
/// <param name="Messages">Its messages, oldest first.</param>
public sealed record IngestionRunDetailDto(IngestionRunDto Run, IReadOnlyList<IngestionStageDto> Stages, IReadOnlyList<IngestionMessageDto> Messages);

/// <summary>How many documents a cancel reached.</summary>
/// <param name="Cancelled">The runs that were stopped or asked to stop.</param>
public sealed record IngestionCancelResponse(int Cancelled);

/// <summary>
/// Ingestion of documents (design document 05, section 2): runs are started, cancelled and retried for documents of a
/// dataset of the current workspace. Starting one queues a job that a worker with the <c>ingestion</c> role runs.
/// </summary>
public interface IIngestionService
{
    /// <summary>Starts one run per document; a document that already has a run that has not ended is refused.</summary>
    Task<Result<IReadOnlyList<IngestionRunDto>>> StartAsync(DatasetId dataset, IngestionDocumentsRequest request, string trigger, CancellationToken cancellationToken);

    /// <summary>Ingests again, or with a dry run counts, the documents whose effective configuration changed since their last run.</summary>
    Task<Result<ReapplyResponse>> ReapplyAsync(DatasetId dataset, ReapplyRequest request, CancellationToken cancellationToken);

    /// <summary>Cancels the documents' runs that have not ended; a queued one at once, a running one within seconds.</summary>
    Task<Result<IngestionCancelResponse>> CancelAsync(DatasetId dataset, IngestionDocumentsRequest request, CancellationToken cancellationToken);

    /// <summary>Retries the documents' latest runs that failed or were cancelled; a retry resumes rather than restarts.</summary>
    Task<Result<IReadOnlyList<IngestionRunDto>>> RetryAsync(DatasetId dataset, IngestionDocumentsRequest request, CancellationToken cancellationToken);
}

/// <summary>A document's ingestion succeeded: its new generation is the one search uses.</summary>
/// <param name="WorkspaceId">Its workspace.</param>
/// <param name="DatasetId">Its dataset.</param>
/// <param name="DocumentId">The document.</param>
/// <param name="RunId">The run.</param>
/// <param name="Generation">The generation it built.</param>
public sealed record DocumentIngested(WorkspaceId WorkspaceId, DatasetId DatasetId, DocumentId DocumentId, Guid RunId, int Generation) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "ingestion.document_ingested";
}

/// <summary>A document's ingestion failed; its previous generation, if any, is still the one search uses.</summary>
/// <param name="WorkspaceId">Its workspace.</param>
/// <param name="DatasetId">Its dataset.</param>
/// <param name="DocumentId">The document.</param>
/// <param name="RunId">The run.</param>
/// <param name="Stage">The stage it failed at.</param>
/// <param name="Error">Why.</param>
public sealed record DocumentIngestionFailed(WorkspaceId WorkspaceId, DatasetId DatasetId, DocumentId DocumentId, Guid RunId, string? Stage, string Error) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "ingestion.document_failed";
}

/// <summary>A run changed: its state, stage or progress. Published on the bus as it happens, for the progress streams.</summary>
/// <param name="WorkspaceId">Its workspace.</param>
/// <param name="Run">The run as it is now.</param>
public sealed record IngestionProgress(WorkspaceId WorkspaceId, IngestionRunDto Run) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "ingestion.progress";
}

/// <summary>A request to ingest again the documents whose configuration changed (L05, section 6).</summary>
/// <param name="DryRun">Only count them.</param>
/// <param name="DocumentIds">The documents to consider; all the dataset's ingested documents when absent.</param>
public sealed record ReapplyRequest(bool DryRun = false, IReadOnlyList<DocumentId>? DocumentIds = null);

/// <summary>Which documents' effective configuration differs from the one they were last ingested with.</summary>
/// <param name="Changed">Those documents.</param>
/// <param name="Unchanged">How many considered documents need nothing.</param>
/// <param name="Runs">The runs started; empty for a dry run.</param>
public sealed record ReapplyResponse(IReadOnlyList<DocumentId> Changed, int Unchanged, IReadOnlyList<IngestionRunDto> Runs);
