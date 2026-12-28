using PrismRag.Abstractions.Hosting;
using Microsoft.EntityFrameworkCore;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// The documents as the Ingestion module sees them (<see cref="IDocumentLifecycle"/>): what a run needs to know of a
/// document, its state mirrored from the latest run, and the datasets a caller may read, by the rule the dataset routes use.
/// </summary>
internal sealed class DocumentLifecycle(KnowledgeDbContext context, IKnowledgeAuthorizer permissions, DatasetTemplates templates, TimeProvider timeProvider) : IDocumentLifecycle
{
    public async Task<IReadOnlyList<IngestibleDocument>> FindAsync(DatasetId dataset, IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var ids = documents.Distinct().ToList();
        var rows = await Rows(context.Documents.Where(document => document.DatasetId == dataset && ids.Contains(document.Id))).ToListAsync(cancellationToken).ConfigureAwait(false);
        var found = new List<IngestibleDocument>(rows.Count);
        foreach (var row in rows)
        {
            found.Add(await IngestibleAsync(row, cancellationToken).ConfigureAwait(false));
        }

        return found;
    }

    public async Task<IngestibleDocument?> FindAsync(DocumentId document, CancellationToken cancellationToken) =>
        await Rows(context.Documents.Where(candidate => candidate.Id == document)).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) is { } row ? await IngestibleAsync(row, cancellationToken).ConfigureAwait(false) : null;

    public Task<bool> SetThumbnailAsync(DocumentId document, string blobKey, CancellationToken cancellationToken) =>
        FreshAsync(() => SetThumbnailOnceAsync(document, blobKey, cancellationToken), cancellationToken);

    public Task<bool> SetIngestionStatusAsync(DocumentId document, DocumentIngestionStatus status, CancellationToken cancellationToken) =>
        FreshAsync(() => SetIngestionStatusOnceAsync(document, status, cancellationToken), cancellationToken);

    private async Task<bool> SetThumbnailOnceAsync(DocumentId document, string blobKey, CancellationToken cancellationToken)
    {
        var found = await context.Documents.FirstOrDefaultAsync(candidate => candidate.Id == document, cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            return false;
        }

        found.SetThumbnail(blobKey, timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> SetIngestionStatusOnceAsync(DocumentId document, DocumentIngestionStatus status, CancellationToken cancellationToken)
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

        var now = timeProvider.GetUtcNow();
        foreach (var step in Steps(found.Status, target))
        {
            if (found.MoveTo(step, now).IsFailure)
            {
                return false;
            }
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// The legal states from a document's state to its run's: the target alone when that is legal or is queued. A run's
    /// start or end can reach the document before its queued state has (a rebuild whose jobs are leased at once, journey
    /// J7), so the document passes through the states it missed rather than keep a state its run has left. A queued state
    /// that comes late is never walked to, so it cannot put back a document whose run has started.
    /// </summary>
    internal static IEnumerable<DocumentStatus> Steps(DocumentStatus from, DocumentStatus to)
    {
        if (to == DocumentStatus.Queued || DocumentTransitions.IsLegal(from, to))
        {
            yield return to;
            yield break;
        }

        var at = from;
        if (at is DocumentStatus.Succeeded or DocumentStatus.Failed or DocumentStatus.Cancelled)
        {
            yield return DocumentStatus.Queued;
            at = DocumentStatus.Queued;
        }

        if (at == DocumentStatus.Queued && to == DocumentStatus.Succeeded)
        {
            yield return DocumentStatus.Running;
        }

        yield return to;
    }

    public Task<bool> BeginGenerationAsync(DocumentId document, int generation, string configHash, CancellationToken cancellationToken) =>
        FreshAsync(() => BeginGenerationOnceAsync(document, generation, configHash, cancellationToken), cancellationToken);

    private async Task<bool> BeginGenerationOnceAsync(DocumentId document, int generation, string configHash, CancellationToken cancellationToken)
    {
        var found = await context.Documents.FirstOrDefaultAsync(candidate => candidate.Id == document, cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            return false;
        }

        var content = await context.Blobs.Where(blob => blob.Id == found.BlobId).Select(blob => blob.Sha256).SingleAsync(cancellationToken).ConfigureAwait(false);
        var existing = await context.DocumentGenerations.FirstOrDefaultAsync(row => row.DocumentId == document && row.Generation == generation, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            context.DocumentGenerations.Add(DocumentGeneration.Begin(new IdFactory(timeProvider).NewGuid(), found.TenantId, document, generation, configHash, content));
        }
        else
        {
            existing.Rebuild(configHash, content);
        }

        found.BeginIndexing(generation, timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<DatasetId>> ReadableDatasetsAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(datasets);
        var ids = datasets.Distinct().ToList();
        return await (await ReadableDatasets.FilterAsync(permissions, context.Datasets.Live().Where(dataset => ids.Contains(dataset.Id)), cancellationToken).ConfigureAwait(false)).Select(dataset => dataset.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<DocumentIndexContext?> IndexContextAsync(DocumentId document, CancellationToken cancellationToken)
    {
        var row = await (from found in context.Documents.Where(candidate => candidate.Id == document)
                         join dataset in context.Datasets.Live() on found.DatasetId equals dataset.Id
                         select new
                         {
                             Context = new DocumentIndexContext(found.Id, found.TenantId, found.DatasetId, found.Name, found.Enabled, dataset.Priority, dataset.Language, dataset.EmbeddingModel, dataset.EmbeddingDimensions, found.ActiveGeneration),
                             dataset.Settings,
                             found.MediaType,
                             found.Name,
                             found.TemplateVersionId,
                             found.Metadata,
                             found.SourceUrl,
                             found.AccessPrincipals,
                         })
            .AsNoTracking().FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        var mode = await templates.EffectiveModeAsync(row.Context.Dataset, row.Settings, new DocumentForMatch(row.MediaType, row.Name, row.Metadata, row.TemplateVersionId), cancellationToken).ConfigureAwait(false);
        return row.Context with { Indexer = mode.Indexer, Metadata = row.Metadata, SourceUrl = row.SourceUrl is { } source ? new Uri(source) : null, AclPrincipals = row.AccessPrincipals };
    }

    public async Task<IReadOnlyList<ChunkOverrideDto>> OverridesAsync(DocumentId document, CancellationToken cancellationToken) =>
        [.. (await context.ChunkOverrides.AsNoTracking().Where(change => change.DocumentId == document).OrderBy(change => change.CreatedAt).ThenBy(change => change.Id).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(change => change.ToDto())];

    public Task SettleOverridesAsync(DocumentId document, int generation, bool keep, CancellationToken cancellationToken) =>
        FreshAsync(() => SettleOverridesOnceAsync(document, generation, keep, cancellationToken), cancellationToken);

    private async Task<bool> SettleOverridesOnceAsync(DocumentId document, int generation, bool keep, CancellationToken cancellationToken)
    {
        var changes = await context.ChunkOverrides.Where(change => change.DocumentId == document).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (changes.Count == 0)
        {
            return true;
        }

        if (keep)
        {
            changes.ForEach(change => change.MoveTo(generation));
        }
        else
        {
            context.ChunkOverrides.RemoveRange(changes);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public Task<IReadOnlyDictionary<string, System.Text.Json.JsonElement>?> MergeMetadataAsync(DocumentId document, IReadOnlyDictionary<string, System.Text.Json.JsonElement> generated, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(generated);
        return FreshAsync(() => MergeMetadataOnceAsync(document, generated, cancellationToken), cancellationToken);
    }

    private async Task<IReadOnlyDictionary<string, System.Text.Json.JsonElement>?> MergeMetadataOnceAsync(DocumentId document, IReadOnlyDictionary<string, System.Text.Json.JsonElement> generated, CancellationToken cancellationToken)
    {
        var found = await context.Documents.FirstOrDefaultAsync(candidate => candidate.Id == document, cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            return null;
        }

        if (found.ChangeMetadata(generated, [], timeProvider.GetUtcNow()))
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return found.Metadata;
    }

    public Task<bool> ActivateGenerationAsync(DocumentId document, int generation, DocumentStats stats, IReadOnlyList<string> stageResults, CancellationToken cancellationToken) =>
        FreshAsync(() => ActivateGenerationOnceAsync(document, generation, stats, stageResults, cancellationToken), cancellationToken);

    private async Task<bool> ActivateGenerationOnceAsync(DocumentId document, int generation, DocumentStats stats, IReadOnlyList<string> stageResults, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentNullException.ThrowIfNull(stageResults);
        var found = await context.Documents.FirstOrDefaultAsync(candidate => candidate.Id == document, cancellationToken).ConfigureAwait(false);
        var built = await context.DocumentGenerations.FirstOrDefaultAsync(row => row.DocumentId == document && row.Generation == generation, cancellationToken).ConfigureAwait(false);
        var dataset = found is null ? null : await context.Datasets.FirstOrDefaultAsync(candidate => candidate.Id == found.DatasetId, cancellationToken).ConfigureAwait(false);
        if (found is null || built is null || dataset is null)
        {
            return false;
        }

        if (found.ActiveGeneration == generation && built.State == GenerationState.Active)
        {
            return true;
        }

        if (built.Activate(stats.Chunks, stageResults).IsFailure)
        {
            return false;
        }

        var replaced = await context.DocumentGenerations.FirstOrDefaultAsync(row => row.DocumentId == document && row.Generation == found.ActiveGeneration && row.State == GenerationState.Active, cancellationToken).ConfigureAwait(false);
        replaced?.MoveTo(GenerationState.Retiring);
        var before = found.Stats;
        dataset.RecordStats(dataset.Stats with
        {
            Chunks = Math.Max(0, dataset.Stats.Chunks - before.Chunks + stats.Chunks),
            Tokens = Math.Max(0, dataset.Stats.Tokens - before.Tokens + stats.Tokens),
        });
        found.Activate(generation, stats, timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public Task<IReadOnlyList<string>> CompleteGenerationAsync(DocumentId document, CancellationToken cancellationToken) =>
        FreshAsync(() => CompleteGenerationOnceAsync(document, cancellationToken), cancellationToken);

    private async Task<IReadOnlyList<string>> CompleteGenerationOnceAsync(DocumentId document, CancellationToken cancellationToken)
    {
        var found = await context.Documents.FirstOrDefaultAsync(candidate => candidate.Id == document, cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            return [];
        }

        var generations = await context.DocumentGenerations.Where(row => row.DocumentId == document).ToListAsync(cancellationToken).ConfigureAwait(false);
        var kept = generations.Where(row => row.State == GenerationState.Active).SelectMany(row => row.StageResults).ToHashSet(StringComparer.Ordinal);
        var released = new List<string>();
        foreach (var retired in generations.Where(row => row.State == GenerationState.Retiring))
        {
            retired.MoveTo(GenerationState.Removed);
            released.AddRange(retired.StageResults.Where(result => !kept.Contains(result)));
        }

        found.FinishIndexing(timeProvider.GetUtcNow());
        context.DatasetRows.RemoveRange(await context.DatasetRows.Where(row => row.DocumentId == document && row.Generation != found.ActiveGeneration).ToListAsync(cancellationToken).ConfigureAwait(false));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return [.. released.Distinct(StringComparer.Ordinal)];
    }

    public Task<bool> WriteRowsAsync(DocumentId document, int generation, IReadOnlyList<DatasetRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return FreshAsync(() => WriteRowsOnceAsync(document, generation, rows, cancellationToken), cancellationToken);
    }

    private async Task<bool> WriteRowsOnceAsync(DocumentId document, int generation, IReadOnlyList<DatasetRow> rows, CancellationToken cancellationToken)
    {
        var found = await context.Documents.FirstOrDefaultAsync(candidate => candidate.Id == document, cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            return false;
        }

        context.DatasetRows.RemoveRange(await context.DatasetRows.Where(row => row.DocumentId == document && row.Generation == generation).ToListAsync(cancellationToken).ConfigureAwait(false));
        var ids = new IdFactory(timeProvider);
        context.DatasetRows.AddRange(rows.Select(row => DatasetRowRecord.Create(ids.NewGuid(), found.TenantId, found.DatasetId, document, generation, row.RowIndex, row.Fields)));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public Task AbandonGenerationAsync(DocumentId document, int generation, CancellationToken cancellationToken) =>
        FreshAsync(() => AbandonGenerationOnceAsync(document, generation, cancellationToken), cancellationToken);

    private async Task<bool> AbandonGenerationOnceAsync(DocumentId document, int generation, CancellationToken cancellationToken)
    {
        var found = await context.Documents.FirstOrDefaultAsync(candidate => candidate.Id == document, cancellationToken).ConfigureAwait(false);
        if (found is null || found.ActiveGeneration == generation)
        {
            return false;
        }

        var built = await context.DocumentGenerations.FirstOrDefaultAsync(row => row.DocumentId == document && row.Generation == generation, cancellationToken).ConfigureAwait(false);
        if (built is { State: GenerationState.Building })
        {
            built.MoveTo(GenerationState.Removed);
        }

        context.DatasetRows.RemoveRange(await context.DatasetRows.Where(row => row.DocumentId == document && row.Generation == generation).ToListAsync(cancellationToken).ConfigureAwait(false));
        found.FinishIndexing(timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<IndexedDocument>> IndexedAsync(DatasetId dataset, CancellationToken cancellationToken)
    {
        var rows = await (from document in context.Documents.Where(candidate => candidate.DatasetId == dataset && candidate.ActiveGeneration > 0)
                          join generation in context.DocumentGenerations on document.Id equals generation.DocumentId
                          where generation.Generation == document.ActiveGeneration && generation.State == GenerationState.Active
                          orderby document.Id
                          select new { document.Id, document.ActiveGeneration, generation.StageResults, document.Stats })
            .AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(row => new IndexedDocument(row.Id, row.ActiveGeneration, row.StageResults, row.Stats))];
    }

    public Task<bool> SwitchEmbeddingModelAsync(DatasetId dataset, string model, int dimensions, IReadOnlyList<GenerationSwitch> generations, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentNullException.ThrowIfNull(generations);
        return FreshAsync(() => SwitchEmbeddingModelOnceAsync(dataset, model, dimensions, generations, cancellationToken), cancellationToken);
    }

    // Every generation and the dataset's model in one save: a step that cannot be made leaves the others unsaved.
    private async Task<bool> SwitchEmbeddingModelOnceAsync(DatasetId datasetId, string model, int dimensions, IReadOnlyList<GenerationSwitch> generations, CancellationToken cancellationToken)
    {
        var dataset = await context.Datasets.Live().FirstOrDefaultAsync(candidate => candidate.Id == datasetId, cancellationToken).ConfigureAwait(false);
        if (dataset is null)
        {
            return false;
        }

        var ids = generations.Select(change => change.Document).Distinct().ToList();
        var documents = await context.Documents.Where(document => document.DatasetId == datasetId && ids.Contains(document.Id)).ToDictionaryAsync(document => document.Id, cancellationToken).ConfigureAwait(false);
        var built = await context.DocumentGenerations.Where(row => ids.Contains(row.DocumentId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        var stats = dataset.Stats;
        foreach (var change in generations)
        {
            if (!documents.TryGetValue(change.Document, out var found) || built.FirstOrDefault(row => row.DocumentId == change.Document && row.Generation == change.Generation) is not { } generation)
            {
                return false;
            }

            if (found.ActiveGeneration == change.Generation && generation.State == GenerationState.Active)
            {
                continue;
            }

            if (generation.Activate(change.Stats.Chunks, change.StageResults).IsFailure)
            {
                return false;
            }

            built.FirstOrDefault(row => row.DocumentId == change.Document && row.Generation == found.ActiveGeneration && row.State == GenerationState.Active)?.MoveTo(GenerationState.Retiring);
            stats = stats with
            {
                Chunks = Math.Max(0, stats.Chunks - found.Stats.Chunks + change.Stats.Chunks),
                Tokens = Math.Max(0, stats.Tokens - found.Stats.Tokens + change.Stats.Tokens),
            };
            found.Activate(change.Generation, change.Stats, now);
        }

        dataset.RecordStats(stats);
        if (dataset.Reembed(model, dimensions, now).IsFailure)
        {
            return false;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    // Each change reads its rows afresh and is made again when another scope changed them first: a run's job, its nodes
    // and people's requests each change a document, and documents of one dataset change its counts, each in a scope of its own.
    private async Task<T> FreshAsync<T>(Func<Task<T>> change, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            context.ChangeTracker.Clear();
            try
            {
                return await change().ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException) when (attempt < MaximumAttempts)
            {
                // Read again and make the change on what is there now.
            }
        }
    }

    private const int MaximumAttempts = 5;

    // The document ingests with its own pin, else its dataset's pins (C4.4, C7.1); its own parser
    // settings take the place of those (FR-ING-008), so they change its configuration hash too.
    private async Task<IngestibleDocument> IngestibleAsync(Row row, CancellationToken cancellationToken)
    {
        var (mode, extractions, compilation) = await templates.EffectiveAsync(row.Dataset, row.Settings, new DocumentForMatch(row.MediaType, row.Name, row.Metadata, row.TemplateVersionId), cancellationToken).ConfigureAwait(false);
        return new(row.Id, row.Dataset, row.Name, row.MediaType, row.SizeBytes, row.Sha256, DocumentTransitions.Name(row.Status), row.ActiveGeneration, mode with { Parser = DocumentOverrides.Merge(mode.Parser, row.Overrides) }, row.EmbeddingModel, row.StorageKey)
        {
            Extractions = extractions,
            Compilation = compilation,
        };
    }

    private IQueryable<Row> Rows(IQueryable<Document> documents) =>
        from document in documents
        join dataset in context.Datasets.Live() on document.DatasetId equals dataset.Id
        join blob in context.Blobs on document.BlobId equals blob.Id
        select new Row(document.Id, document.DatasetId, document.Name, document.MediaType, document.SizeBytes, blob.Sha256, document.Status, document.ActiveGeneration, dataset.Settings, dataset.EmbeddingModel, blob.StorageKey, document.Overrides, document.Metadata, document.TemplateVersionId);

    private sealed record Row(DocumentId Id, DatasetId Dataset, string Name, string MediaType, long SizeBytes, string Sha256, DocumentStatus Status, int ActiveGeneration, DatasetSettings Settings, string EmbeddingModel, string StorageKey, ParserSettings? Overrides, Dictionary<string, System.Text.Json.JsonElement> Metadata, Guid? TemplateVersionId);
}
