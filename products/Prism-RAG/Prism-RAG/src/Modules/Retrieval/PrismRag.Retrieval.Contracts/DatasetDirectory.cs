using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Contracts;

/// <summary>A dataset's id with its name.</summary>
/// <param name="Id">The dataset.</param>
/// <param name="Name">Its name.</param>
public sealed record DatasetName(DatasetId Id, string Name);

/// <summary>
/// The names of the datasets the caller may read, for the modules that name datasets in what they keep, such as an agent's
/// canvas, and must show or carry them by name: an export names its datasets, and an import maps those names back to the
/// workspace's datasets (FR-AGT-006).
/// </summary>
public interface IDatasetDirectory
{
    /// <summary>The names of the datasets among those given that exist and that the caller may read.</summary>
    Task<IReadOnlyList<DatasetName>> NamesAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken);

    /// <summary>The datasets the caller may read whose names are among those given, ignoring case; the caller's own first.</summary>
    Task<IReadOnlyList<DatasetName>> FindByNameAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken);
}
