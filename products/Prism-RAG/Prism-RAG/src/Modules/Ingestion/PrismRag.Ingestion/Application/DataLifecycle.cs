using PrismRag.Abstractions.Operations;
using Microsoft.EntityFrameworkCore;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Indexing;
using PrismRag.Ingestion.Infrastructure;
using PrismRag.Ingestion.Pipeline;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Application;

/// <summary>
/// The pipelines of a workspace export (NFR-PRIV-004): each custom pipeline that is not deleted as its export document
/// (FR-ING-032), its draft at <c>pipelines/{pipelineId}.json</c>.
/// </summary>
internal sealed class PipelineExportContributor(IngestionDbContext context) : IWorkspaceExportContributor
{
    public string Section => "pipelines";

    public async Task<int> ExportAsync(WorkspaceId workspace, IWorkspaceExportWriter writer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var pipelines = await context.Pipelines.AsNoTracking().Live().OrderBy(pipeline => pipeline.Name).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var pipeline in pipelines)
        {
            await writer.WriteJsonAsync($"pipelines/{pipeline.Id}.json", Pipelines.ExportOf(pipeline.Name, pipeline.Description, pipeline.Draft), cancellationToken).ConfigureAwait(false);
        }

        return pipelines.Count;
    }
}

/// <summary>
/// Removes what ingestion derived from deleted documents (NFR-PRIV-003): the cached vectors and enrichment answers made
/// from their text, each entry naming the document and dataset whose content first made it (another document with the
/// same text makes its entry again when it is ingested again), and the blobs under each document's folder: its stage
/// results, its parsed form and its images. A dataset's purge deletes its documents, so this runs for them too.
/// </summary>
internal sealed class DeletedDocumentCaches(IngestionDbContext context, PrismRag.Abstractions.Storage.IBlobStore blobs) : IIntegrationEventHandler<DocumentsDeleted>
{
    public const string Consumer = "ingestion.cache_erasure.documents";

    public async Task<Result> HandleAsync(DocumentsDeleted integrationEvent, IntegrationEventContext eventContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var documents = integrationEvent.DocumentIds.Select(document => (Guid?)document.Value).ToList();
        using (WorkspaceScope.Begin(integrationEvent.WorkspaceId))
        {
            await context.Set<EmbeddingCacheEntry>().Where(entry => documents.Contains(entry.DocumentId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.Set<EnrichmentCacheEntry>().Where(entry => documents.Contains(entry.DocumentId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var document in integrationEvent.DocumentIds)
        {
            var folder = new List<PrismRag.Abstractions.Storage.BlobKey>();
            await foreach (var blob in blobs.ListAsync(PrismRag.Abstractions.Storage.BlobPrefix.ForDocument(integrationEvent.WorkspaceId, document), cancellationToken).ConfigureAwait(false))
            {
                folder.Add(blob.Key);
            }

            foreach (var key in folder)
            {
                await blobs.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
            }
        }

        return Result.Success();
    }
}

/// <summary>Takes the cached vectors and enrichment answers made from a deleted dataset's content out of the caches (NFR-PRIV-003).</summary>
internal sealed class DeletedDatasetCaches(IngestionDbContext context) : IIntegrationEventHandler<DatasetDeleted>
{
    public const string Consumer = "ingestion.cache_erasure.dataset";

    public async Task<Result> HandleAsync(DatasetDeleted integrationEvent, IntegrationEventContext eventContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        Guid? dataset = integrationEvent.DatasetId.Value;
        using (WorkspaceScope.Begin(integrationEvent.WorkspaceId))
        {
            await context.Set<EmbeddingCacheEntry>().Where(entry => entry.DatasetId == dataset).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.Set<EnrichmentCacheEntry>().Where(entry => entry.DatasetId == dataset).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }
}
