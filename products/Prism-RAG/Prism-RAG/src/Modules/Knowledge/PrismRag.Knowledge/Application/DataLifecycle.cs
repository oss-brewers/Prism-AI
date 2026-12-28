using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// Measures a tenant's knowledge for its limits (FR-ADM-007; C3.5): the bytes of the content it keeps, each distinct
/// content once as the blob store keeps it; the documents of its datasets that are not deleted; the chunks of those
/// documents' active generations; and its datasets that are not deleted.
/// </summary>
internal sealed class KnowledgeQuotaMeasure(IServiceScopeFactory scopes) : IQuotaMeasure
{
    public IReadOnlyCollection<QuotaKind> Kinds { get; } = [QuotaKind.Storage, QuotaKind.Documents, QuotaKind.Chunks, QuotaKind.Datasets];

    public async Task<long> MeasureAsync(TenantId workspace, QuotaKind kind, CancellationToken cancellationToken)
    {
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            return kind switch
            {
                QuotaKind.Storage => await context.Blobs.Where(blob => blob.RefCount > 0).SumAsync(blob => (long?)blob.SizeBytes, cancellationToken).ConfigureAwait(false) ?? 0,
                QuotaKind.Chunks => await (from document in context.Documents
                                           join dataset in context.Datasets.Live() on document.DatasetId equals dataset.Id
                                           join generation in context.DocumentGenerations on new { Document = document.Id, Number = document.ActiveGeneration } equals new { Document = generation.DocumentId, Number = generation.Generation }
                                           select (long?)generation.ChunkCount).SumAsync(cancellationToken).ConfigureAwait(false) ?? 0,
                QuotaKind.Datasets => await context.Datasets.Live().LongCountAsync(cancellationToken).ConfigureAwait(false),
                _ => await (from document in context.Documents
                            join dataset in context.Datasets.Live() on document.DatasetId equals dataset.Id
                            select document.Id).LongCountAsync(cancellationToken).ConfigureAwait(false),
            };
        }
    }
}

/// <summary>The usage records of uploads (FR-ADM-006): one per document, its bytes as the units, through the usage sink.</summary>
internal static class UploadUsage
{
    /// <summary>The feature the records are written under.</summary>
    public const string Feature = "knowledge.upload";

    public static async Task RecordAsync(IUsageSink? sink, IReadOnlyList<Document> documents, string? user, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (documents.Count == 0 || sink is null)
        {
            return;
        }

        await sink.WriteAsync(
            [.. documents.Select(document => new UsageRecord
            {
                Workspace = document.TenantId,
                Kind = UsageKind.DocumentUpload,
                Provider = "knowledge",
                OccurredAt = now,
                User = user,
                Source = Feature,
                Resource = document.DatasetId.ToString(),
                Units = document.SizeBytes,
            })],
            cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Looks for what a deleted document, dataset or tenant left in the search store and the blob store (NFR-PRIV-003): index
/// records of its scope in the chunk collections of the widths the platform's datasets use, and folders of documents
/// under the tenant's <c>doc</c> prefix that belong to no document any more. For a tenant, every chunk collection the
/// store holds is asked for the tenant's records by dataset, so that those of a dataset whose rows are already gone are
/// found in every provider (C7.2); a store that cannot count across datasets is read through the scopes of the datasets
/// the tenant's rows still name. The tables are the checker's own to look in.
/// </summary>
internal sealed class KnowledgeDeletionProbe(IServiceScopeFactory scopes, SystemScope system, ISearchIndexProvider search, IBlobStore blobs) : IDeletionProbe
{
    public string Name => "knowledge";

    public async Task<IReadOnlyList<DeletionRemnant>> FindAsync(DeletionTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        var remnants = new List<DeletionRemnant>();
        if (target.Kind == DeletionTargetKind.Tenant)
        {
            return await TenantRecordsAsync(target.Tenant, cancellationToken).ConfigureAwait(false);
        }

        var dataset = target.Kind == DeletionTargetKind.Dataset ? target.Value : target.Dataset;
        if (dataset is { } inScope)
        {
            var filter = target.Kind == DeletionTargetKind.Document ? Filter.Eq(IndexFields.DocumentId, DocumentId.FromGuid(target.Value).ToString()) : null;
            foreach (var dimensions in await WidthsAsync(cancellationToken).ConfigureAwait(false))
            {
                var collection = CollectionName.Chunks(dimensions);
                long count;
                try
                {
                    count = await CountAsync(search.GetIndex(collection), new ScanRequest(new IndexScope(target.Tenant, DatasetId.FromGuid(inScope))) { Filter = filter, IncludeUnavailable = true }, cancellationToken).ConfigureAwait(false);
                }
                catch (PermanentPortException)
                {
                    continue;
                }

                if (count > 0)
                {
                    remnants.Add(new DeletionRemnant("index", collection.ToString(), count));
                }
            }
        }

        // A document's own folder is the checker's to look in; a dataset's documents are known no more, so every folder is.
        if (target.Kind == DeletionTargetKind.Dataset)
        {
            remnants.AddRange(await OrphanedDocumentBlobsAsync(target.Tenant, cancellationToken).ConfigureAwait(false));
        }

        return remnants;
    }

    // The tenant's index records in every chunk collection, whichever datasets its rows still name; or, from a store that
    // cannot count across datasets, those of every dataset the tenant's rows still name, deleted ones not yet purged included.
    private async Task<IReadOnlyList<DeletionRemnant>> TenantRecordsAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        if (await TenantSearchRecords.FindAsync(search, TenantSearchRecords.Chunks, tenant, cancellationToken).ConfigureAwait(false) is { } found)
        {
            return [.. found.Select(collection => new DeletionRemnant("index", collection.Collection.ToString(), collection.Records))];
        }

        List<(DatasetId Id, int Dimensions)> datasets;
        await using (var scope = scopes.CreateAsyncScope())
        {
            datasets = [.. (await scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>().Datasets.AsNoTracking().Where(dataset => dataset.TenantId == tenant)
                .Select(dataset => new { dataset.Id, dataset.EmbeddingDimensions }).ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(dataset => (dataset.Id, dataset.EmbeddingDimensions))];
        }

        var remnants = new List<DeletionRemnant>();
        foreach (var group in datasets.GroupBy(dataset => dataset.Dimensions))
        {
            var collection = CollectionName.Chunks(group.Key);
            long count;
            try
            {
                count = await CountAsync(search.GetIndex(collection), new ScanRequest(new IndexScope(tenant, group.Select(dataset => dataset.Id).ToArray())) { IncludeUnavailable = true }, cancellationToken).ConfigureAwait(false);
            }
            catch (PermanentPortException)
            {
                continue;
            }

            if (count > 0)
            {
                remnants.Add(new DeletionRemnant("index", collection.ToString(), count));
            }
        }

        return remnants;
    }

    private static async Task<long> CountAsync(ISearchIndex index, ScanRequest request, CancellationToken cancellationToken)
    {
        long count = 0;
        await foreach (var _ in index.ScanAsync(request, cancellationToken).ConfigureAwait(false))
        {
            count++;
        }

        return count;
    }

    // The widths of the chunk collections: those of every dataset of the platform, deleted ones not yet purged included.
    private async Task<IReadOnlyList<int>> WidthsAsync(CancellationToken cancellationToken)
    {
        using (system.Begin("deletion check: the widths of the chunk collections"))
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>().Datasets.AcrossWorkspaces()
                .Select(dataset => dataset.EmbeddingDimensions).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    // A document's blobs sit under ws/{workspace}/doc/{document}/: a folder whose document is gone is left behind.
    private async Task<IReadOnlyList<DeletionRemnant>> OrphanedDocumentBlobsAsync(TenantId workspace, CancellationToken cancellationToken)
    {
        var root = BlobPrefix.ForWorkspace(workspace).ToString() + "doc/";
        var folders = new Dictionary<string, long>(StringComparer.Ordinal);
        await foreach (var blob in blobs.ListAsync(BlobPrefix.ForWorkspace(workspace), cancellationToken).ConfigureAwait(false))
        {
            var key = blob.Key.ToString();
            if (key.StartsWith(root, StringComparison.Ordinal) && key[root.Length..].Split('/') is [var folder, ..] && folder.Length > 0)
            {
                folders[folder] = folders.GetValueOrDefault(folder) + 1;
            }
        }

        if (folders.Count == 0)
        {
            return [];
        }

        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        var ids = folders.Keys.Select(folder => DocumentId.TryParse(folder, out var id) ? id : (DocumentId?)null).OfType<DocumentId>().ToList();
        var live = (await context.Documents.Where(document => ids.Contains(document.Id)).Select(document => document.Id).ToListAsync(cancellationToken).ConfigureAwait(false))
            .Select(id => id.ToString()).ToHashSet(StringComparer.Ordinal);
        return [.. folders.Where(folder => !live.Contains(folder.Key)).Select(folder => new DeletionRemnant("blobs", root + folder.Key + "/", folder.Value))];
    }
}

/// <summary>
/// The datasets of a tenant's export (NFR-PRIV-004): <c>datasets/datasets.json</c> with each dataset's settings, and for
/// each dataset its documents (<c>documents.json</c>), their original files (<c>documents/{documentId}/{name}</c>) and the
/// chunks of their active generation (<c>chunks/{documentId}.jsonl</c>), without vectors.
/// </summary>
internal sealed class KnowledgeExportContributor(KnowledgeDbContext context, ISearchIndexProvider search, IBlobStore blobs) : ITenantExportContributor
{
    public string Section => "datasets";

    public async Task<int> ExportAsync(TenantId tenant, ITenantExportWriter writer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var datasets = await context.Datasets.AsNoTracking().Live().OrderBy(dataset => dataset.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        await writer.WriteJsonAsync("datasets/datasets.json", await Datasets.ToDtosAsync(context, datasets, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        var items = datasets.Count;
        foreach (var dataset in datasets)
        {
            var folder = $"datasets/{dataset.Id}";
            var documents = await (from document in context.Documents.AsNoTracking().Where(row => row.DatasetId == dataset.Id)
                                   join blob in context.Blobs.AsNoTracking() on document.BlobId equals blob.Id
                                   orderby document.CreatedAt
                                   select new { Document = document, blob.StorageKey }).ToListAsync(cancellationToken).ConfigureAwait(false);
            await writer.WriteJsonAsync($"{folder}/documents.json", documents.Select(row => Documents.ToDto(row.Document)).ToList(), cancellationToken).ConfigureAwait(false);
            foreach (var row in documents)
            {
                var content = await blobs.OpenReadAsync(BlobKey.Parse(row.StorageKey), null, cancellationToken).ConfigureAwait(false);
                await using (content.ConfigureAwait(false))
                {
                    await writer.WriteFileAsync($"{folder}/documents/{row.Document.Id}/{row.Document.Name}", content, cancellationToken).ConfigureAwait(false);
                }

                if (row.Document.ActiveGeneration > 0)
                {
                    var scan = new ScanRequest(new IndexScope(tenant, dataset.Id)) { Filter = ChunkStore.Of(row.Document.Id, row.Document.ActiveGeneration), IncludeUnavailable = true };
                    await writer.WriteJsonLinesAsync($"{folder}/chunks/{row.Document.Id}.jsonl", ChunksAsync(search.GetIndex(CollectionName.Chunks(dataset.EmbeddingDimensions)), scan, cancellationToken), cancellationToken).ConfigureAwait(false);
                }

                items++;
            }
        }

        return items;
    }

    private static async IAsyncEnumerable<object> ChunksAsync(ISearchIndex index, ScanRequest scan, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var record in index.ScanAsync(scan, cancellationToken).ConfigureAwait(false))
        {
            yield return ChunkStore.View(record);
        }
    }
}
