using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval;

/// <summary>The names of the datasets the caller may read, from the Knowledge module's catalogue (<see cref="IDatasetDirectory"/>).</summary>
/// <param name="catalog">The datasets of the workspace as retrieval reads them.</param>
internal sealed class DatasetDirectory(IDatasetCatalog catalog) : IDatasetDirectory
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<DatasetName>> NamesAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(datasets);
        return [.. (await catalog.ReadableAsync(datasets, cancellationToken).ConfigureAwait(false)).Select(dataset => new DatasetName(dataset.Id, dataset.Name))];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DatasetName>> FindByNameAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(names);
        return [.. (await catalog.ReadableByNameAsync(names, cancellationToken).ConfigureAwait(false)).Select(dataset => new DatasetName(dataset.Id, dataset.Name))];
    }
}
