using Microsoft.EntityFrameworkCore;
using PrismRag.Identity.Contracts;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// The datasets and documents of the current workspace as retrieval needs them (<see cref="IDatasetCatalog"/>): the
/// datasets the caller may read, by the rule the dataset routes use, and the names of documents.
/// </summary>
internal sealed class DatasetCatalog(KnowledgeDbContext context, IPermissionService permissions) : IDatasetCatalog
{
    public async Task<IReadOnlyList<SearchableDataset>> ReadableAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(datasets);
        var ids = datasets.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var found = await permissions.FilterReadable(context.Datasets.Live().Where(dataset => ids.Contains(dataset.Id)))
            .AsNoTracking()
            .Select(dataset => new { Searchable = new SearchableDataset(dataset.Id, dataset.WorkspaceId, dataset.Name, dataset.Language, dataset.EmbeddingModel, dataset.EmbeddingDimensions, dataset.Priority), dataset.ParsingMode })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. found.Select(dataset => dataset.Searchable with
        {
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

        return await permissions.FilterReadable(context.Datasets.Live().Where(dataset => keys.Contains(dataset.NameKey)))
            .AsNoTracking()
            .OrderBy(dataset => dataset.SharingScope)
            .ThenBy(dataset => dataset.CreatedAt)
            .Select(dataset => new SearchableDataset(dataset.Id, dataset.WorkspaceId, dataset.Name, dataset.Language, dataset.EmbeddingModel, dataset.EmbeddingDimensions, dataset.Priority))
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
