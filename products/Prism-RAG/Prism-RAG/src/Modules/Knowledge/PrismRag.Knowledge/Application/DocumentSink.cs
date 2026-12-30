using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Storage;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// The documents of a connector's items (FR-CON-002, FR-CON-009; design document 05, section 14.1). The content streams
/// to the blob store as an upload does; a new item becomes a document, a changed one gives its document the new blob and
/// releases the old; the item's address and metadata become the document's. The caller names the document, a new one
/// too, so that a sync made again after a stop updates the document it made. A document is created by no user: its
/// uploader is the empty user, as for a system's work.
/// </summary>
internal sealed class DocumentSink(KnowledgeDbContext context, IBlobStore blobs, ContentStore store, DocumentRemover remover, DocumentAccessWriter access, IOptions<UploadOptions> options, TimeProvider timeProvider) : IDocumentSink
{
    public async Task<Result<DocumentId>> UpsertAsync(DatasetId datasetId, DocumentId documentId, SourceDocument item, bool autoParse, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (await Datasets.FindAsync(context, datasetId, cancellationToken).ConfigureAwait(false) is not { } dataset)
        {
            return Datasets.NotFound;
        }

        var ids = new IdFactory(timeProvider);
        var written = new List<BlobKey>();
        try
        {
            var stored = await store.StoreAsync(dataset.TenantId, new UploadedFile(item.Name, item.Content), options.Value, ids, written, null, "connector", cancellationToken).ConfigureAwait(false);
            if (stored.IsFailure)
            {
                return stored.Error;
            }

            var now = timeProvider.GetUtcNow();
            var blob = stored.Value;
            var document = await context.Documents.FirstOrDefaultAsync(candidate => candidate.Id == documentId && candidate.DatasetId == datasetId, cancellationToken).ConfigureAwait(false);
            if (document is null)
            {
                var created = Document.Create(documentId, dataset.TenantId, dataset.Id, blob, item.Name, string.Empty, now);
                if (created.IsFailure)
                {
                    return created.Error;
                }

                document = created.Value;
                context.Documents.Add(document);
                dataset.RecordUpload([document.Id], document.SizeBytes, autoParse, now);
            }
            else
            {
                var previousSize = document.SizeBytes;
                if (document.BlobId != blob.Id)
                {
                    var old = await context.Blobs.FirstOrDefaultAsync(candidate => candidate.Id == document.BlobId, cancellationToken).ConfigureAwait(false);
                    old?.Release(now);
                }
                else
                {
                    // The same content: the store referred to the blob once more, which the document already does.
                    blob.Release(now);
                }

                var replaced = document.ReplaceContent(blob, item.Name, now);
                if (replaced.IsFailure)
                {
                    return replaced.Error;
                }

                dataset.RecordContentChange([document.Id], document.SizeBytes - previousSize, autoParse, now);
            }

            document.SetSource(item.SourceUrl, now);
            if (item.Metadata.Count > 0)
            {
                document.ChangeMetadata(item.Metadata.ToDictionary(entry => entry.Key, entry => JsonSerializer.SerializeToElement(entry.Value), StringComparer.Ordinal), [], now);
            }

            // The access list is saved with the content, so that the ingestion it starts indexes the records with it; the
            // records of the generation being replaced take it at once (FR-CON-011).
            var accessChanged = item.Principals is { } principals && await access.ApplyAsync(document, principals, cancellationToken).ConfigureAwait(false);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            written.Clear();
            if (accessChanged)
            {
                await access.PatchAsync(dataset, document, cancellationToken).ConfigureAwait(false);
            }

            return document.Id;
        }
        finally
        {
            foreach (var key in written)
            {
                await blobs.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
            }

            Release();
        }
    }

    /// <summary>
    /// Removes documents of the dataset. Ingestion changes a dataset's counts and its documents' state while it runs, so a
    /// removal that lost the race with it reads the rows again and removes what is there now, as a batch of the API does;
    /// the prune of a link that synced a moment before met this (D-R1-55).
    /// </summary>
    public async Task<Result<int>> RemoveAsync(DatasetId datasetId, IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var wanted = documents.Distinct().ToList();
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                Release();
                if (await Datasets.FindAsync(context, datasetId, cancellationToken).ConfigureAwait(false) is not { } dataset)
                {
                    return Datasets.NotFound;
                }

                var found = await context.Documents.Where(document => document.DatasetId == datasetId && wanted.Contains(document.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
                var removed = await remover.RemoveAsync(dataset, found, cancellationToken).ConfigureAwait(false);
                try
                {
                    await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    return removed;
                }
                catch (DbUpdateConcurrencyException conflict)
                {
                    if (attempt == MaximumAttempts)
                    {
                        return PrismRag.Infrastructure.Persistence.PersistenceErrors.From(conflict);
                    }
                }
            }
        }
        finally
        {
            Release();
        }
    }

    /// <summary>
    /// Gives a document the access list of its item. Ingestion changes the document's state while it indexes it, so a change
    /// of access that lost the race with it reads the document again and sets the list on what is there now: a sync that
    /// met a document still being indexed ended failed with nothing counted, and its job ran again seconds later.
    /// </summary>
    public async Task<Result<DocumentAccessUpdate>> SetAccessAsync(DatasetId datasetId, DocumentId document, IReadOnlyCollection<string> principals, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(principals);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                Release();
                if (await Datasets.FindAsync(context, datasetId, cancellationToken).ConfigureAwait(false) is not { } dataset)
                {
                    return Datasets.NotFound;
                }

                try
                {
                    return await access.SetAsync(dataset, document, principals, cancellationToken).ConfigureAwait(false);
                }
                catch (DbUpdateConcurrencyException conflict)
                {
                    if (attempt == MaximumAttempts)
                    {
                        return PrismRag.Infrastructure.Persistence.PersistenceErrors.From(conflict);
                    }
                }
            }
        }
        finally
        {
            Release();
        }
    }

    // Each call stands alone: what it read or wrote is let go when it ends, so a sync of many items does not slow as the
    // tracked entities grow, and nothing a failed call left unsaved is saved by the next one.
    private void Release() => context.ChangeTracker.Clear();

    // How many times a removal or a change of access that lost a race with ingestion reads the rows again.
    private const int MaximumAttempts = 5;
}
