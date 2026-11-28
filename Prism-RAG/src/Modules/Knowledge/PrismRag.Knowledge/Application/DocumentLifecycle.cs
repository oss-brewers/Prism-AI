using Microsoft.EntityFrameworkCore;
using PrismRag.Identity.Contracts;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// The documents as the Ingestion module sees them (<see cref="IDocumentLifecycle"/>): what a run needs to know of a
/// document, its state mirrored from the latest run, and the datasets a caller may read, by the rule the dataset routes use.
/// </summary>
internal sealed class DocumentLifecycle(KnowledgeDbContext context, IPermissionService permissions, TimeProvider timeProvider) : IDocumentLifecycle
{
    public async Task<IReadOnlyList<IngestibleDocument>> FindAsync(DatasetId dataset, IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var ids = documents.Distinct().ToList();
        var rows = await Rows(context.Documents.Where(document => document.DatasetId == dataset && ids.Contains(document.Id))).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(Ingestible)];
    }

    public async Task<IngestibleDocument?> FindAsync(DocumentId document, CancellationToken cancellationToken) =>
        await Rows(context.Documents.Where(candidate => candidate.Id == document)).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) is { } row ? Ingestible(row) : null;

    public async Task<bool> SetIngestionStatusAsync(DocumentId document, DocumentIngestionStatus status, CancellationToken cancellationToken)
    {
        var found = await context.Documents.FirstOrDefaultAsync(candidate => candidate.Id == document, cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            return false;
        }

        var target = status switch
        {
            DocumentIngestionStatus.Queued => DocumentStatus.Queued,
            DocumentIngestionStatus.Running => DocumentStatus.Running,
            DocumentIngestionStatus.Succeeded => DocumentStatus.Succeeded,
            DocumentIngestionStatus.Failed => DocumentStatus.Failed,
            _ => DocumentStatus.Cancelled,
        };
        if (found.Status == target)
        {
            return true;
        }

        if (found.MoveTo(target, timeProvider.GetUtcNow()).IsFailure)
        {
            return false;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<DatasetId>> ReadableDatasetsAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(datasets);
        var ids = datasets.Distinct().ToList();
        return await permissions.FilterReadable(context.Datasets.Live().Where(dataset => ids.Contains(dataset.Id))).Select(dataset => dataset.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private static IngestibleDocument Ingestible(Row row) =>
        new(row.Id, row.Dataset, row.Name, row.MediaType, row.SizeBytes, row.Sha256, DocumentTransitions.Name(row.Status), row.ActiveGeneration, row.ParsingMode, row.EmbeddingModel);

    private IQueryable<Row> Rows(IQueryable<Document> documents) =>
        from document in documents
        join dataset in context.Datasets.Live() on document.DatasetId equals dataset.Id
        join blob in context.Blobs on document.BlobId equals blob.Id
        select new Row(document.Id, document.DatasetId, document.Name, document.MediaType, document.SizeBytes, blob.Sha256, document.Status, document.ActiveGeneration, dataset.ParsingMode, dataset.EmbeddingModel);

    private sealed record Row(DocumentId Id, DatasetId Dataset, string Name, string MediaType, long SizeBytes, string Sha256, DocumentStatus Status, int ActiveGeneration, ParsingMode ParsingMode, string EmbeddingModel);
}
