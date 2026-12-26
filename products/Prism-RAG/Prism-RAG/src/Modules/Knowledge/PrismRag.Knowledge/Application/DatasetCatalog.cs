using PrismRag.Abstractions.Hosting;
using Microsoft.EntityFrameworkCore;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// The datasets and documents of the current workspace as retrieval needs them (<see cref="IDatasetCatalog"/>): the
/// datasets the caller may read, by the rule the dataset routes use, and the names of documents.
/// </summary>
internal sealed class DatasetCatalog(KnowledgeDbContext context, IKnowledgeAuthorizer permissions) : IDatasetCatalog
{
    public async Task<IReadOnlyList<SearchableDataset>> ReadableAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(datasets);
        var ids = datasets.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var found = await (await ReadableDatasets.FilterAsync(permissions, context.Datasets.Live().Where(dataset => ids.Contains(dataset.Id)), cancellationToken).ConfigureAwait(false))
            .AsNoTracking()
            .Select(dataset => new { Searchable = new SearchableDataset(dataset.Id, dataset.WorkspaceId, dataset.Name, dataset.Language, dataset.EmbeddingModel, dataset.EmbeddingDimensions, dataset.Priority), dataset.ParsingMode, dataset.OwnerUserId })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. found.Select(dataset => dataset.Searchable with
        {
            Owner = dataset.OwnerUserId,
            MetadataFields = MetadataFieldsOf(dataset.ParsingMode.Enrichment),
            Template = dataset.ParsingMode.Template,
            TagSource = dataset.ParsingMode.Enrichment?.AutoTags?.TagSource,
        })];
    }

    public async Task<IReadOnlyList<SearchableDataset>> ReadableByNameAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(names);
        var keys = names.Where(name => !string.IsNullOrWhiteSpace(name)).Select(Domain.Dataset.Normalise).Distinct().ToList();
        if (keys.Count == 0)
        {
            return [];
        }

        return await (await ReadableDatasets.FilterAsync(permissions, context.Datasets.Live().Where(dataset => keys.Contains(dataset.NameKey)), cancellationToken).ConfigureAwait(false))
            .AsNoTracking()
            .OrderBy(dataset => dataset.SharingScope)
            .ThenBy(dataset => dataset.CreatedAt)
            .Select(dataset => new SearchableDataset(dataset.Id, dataset.WorkspaceId, dataset.Name, dataset.Language, dataset.EmbeddingModel, dataset.EmbeddingDimensions, dataset.Priority) { Owner = dataset.OwnerUserId })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    // The metadata fields of a dataset, as filters name them: those it generates, and the built-in ones it fills.
    private static IReadOnlyList<MetadataFieldDefinition> MetadataFieldsOf(EnrichmentSettings? enrichment) =>
        [
            .. enrichment?.MetadataFields ?? [],
            .. (enrichment?.BuiltInMetadata ?? []).Select(name => new MetadataFieldDefinition(name, name == "update_time" ? "date" : "text")),
        ];

    public async Task<IReadOnlyList<SearchableDataset>> AllAsync(CancellationToken cancellationToken) =>
        await context.Datasets.Live().AsNoTracking()
            .OrderBy(dataset => dataset.WorkspaceId).ThenBy(dataset => dataset.Id)
            .Select(dataset => new SearchableDataset(dataset.Id, dataset.WorkspaceId, dataset.Name, dataset.Language, dataset.EmbeddingModel, dataset.EmbeddingDimensions, dataset.Priority))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyDictionary<DocumentId, string>> DocumentNamesAsync(IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var ids = documents.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<DocumentId, string>();
        }

        return await context.Documents.AsNoTracking()
            .Where(document => ids.Contains(document.Id))
            .ToDictionaryAsync(document => document.Id, document => document.Name, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// The datasets the caller may read (design document 07, section 3.1): their own, those shared with the workspace, and those
/// on which they or a group of theirs hold a grant (FR-ID-024).
/// </summary>
internal static class ReadableDatasets
{
    public static ValueTask<IQueryable<Dataset>> FilterAsync(IKnowledgeAuthorizer permissions, IQueryable<Dataset> source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        return permissions.FilterReadableAsync(source, DatasetRefResolver.Kind, Granted, cancellationToken);
    }

    private static System.Linq.Expressions.Expression<Func<Dataset, bool>> Granted(IReadOnlyCollection<string> ids)
    {
        var granted = ids.Select(id => DatasetId.TryParse(id, out var dataset) ? dataset : default).Where(dataset => !dataset.IsEmpty).ToList();
        return dataset => granted.Contains(dataset.Id);
    }
}
