using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// Whether a dataset may change to another embedding model (FR-DS-003): freely while it has no chunks; otherwise the
/// model must give vectors of the dataset's width, and a sample of its chunks embedded again with it, as the indexer
/// embeds them, must lie close to their stored vectors, with a mean cosine similarity of at least 0.90. Nothing is
/// embedded again for good: the check embeds the sample only.
/// </summary>
internal sealed class EmbeddingCompatibilityChecker(KnowledgeDbContext context, ISearchIndexProvider search, IChunkIndexer indexer, IModelResolver models)
{
    /// <summary>The chunks a check embeds again.</summary>
    public const int SampleSize = 32;

    /// <summary>The least mean cosine similarity a compatible model gives.</summary>
    public const double MinimumSimilarity = 0.90;

    /// <summary>Checks the model named against the dataset.</summary>
    public async Task<Result<EmbeddingCompatibility>> CheckAsync(DatasetId datasetId, string model, CancellationToken cancellationToken)
    {
        if (await Datasets.FindAsync(context, datasetId, cancellationToken).ConfigureAwait(false) is not { } dataset)
        {
            return Datasets.NotFound;
        }

        var resolved = await Datasets.EmbeddingModelAsync(models, model, cancellationToken).ConfigureAwait(false);
        return resolved.IsFailure ? resolved.Error : await CheckAsync(dataset, resolved.Value.Model, resolved.Value.Dimensions, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks a model, already resolved to its reference and width, against the dataset.</summary>
    public async Task<Result<EmbeddingCompatibility>> CheckAsync(Dataset dataset, string model, int dimensions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        if (dataset.Stats.Chunks == 0 || dimensions != dataset.EmbeddingDimensions)
        {
            return Judge(model, dataset.Stats.Chunks, dataset.EmbeddingDimensions, dimensions, []);
        }

        var similarities = new List<double>();
        try
        {
            foreach (var group in (await SampleAsync(dataset, cancellationToken).ConfigureAwait(false)).GroupBy(record => record.Document!.Value))
            {
                var records = group.ToList();
                var vectors = await indexer.EmbedAsync(group.Key, records, model, cancellationToken).ConfigureAwait(false);
                similarities.AddRange(records.Select((record, index) => Cosine(record.Vector.Span, vectors[index])));
            }
        }
        catch (PermanentPortException exception)
        {
            return Error.Unprocessable(KnowledgeErrors.EmbeddingModelLocked, $"The model cannot be checked: {exception.Message}");
        }

        return Judge(model, dataset.Stats.Chunks, dataset.EmbeddingDimensions, dimensions, similarities);
    }

    /// <summary>
    /// The verdict on a model: free for a dataset without chunks or stored vectors; refused when its vectors are of
    /// another width; otherwise compatible when the mean of the similarities of the sample is at least 0.90.
    /// </summary>
    public static EmbeddingCompatibility Judge(string model, long chunks, int dimensions, int candidateDimensions, IReadOnlyList<double> similarities)
    {
        ArgumentNullException.ThrowIfNull(similarities);
        if (chunks == 0)
        {
            return new EmbeddingCompatibility(true, model, 0, dimensions, candidateDimensions, null, "may be used freely: the dataset has no chunks.");
        }

        if (candidateDimensions != dimensions)
        {
            return new EmbeddingCompatibility(false, model, 0, dimensions, candidateDimensions, null, $"gives vectors of {candidateDimensions} dimensions, and the dataset's have {dimensions}.");
        }

        if (similarities.Count == 0)
        {
            return new EmbeddingCompatibility(true, model, 0, dimensions, candidateDimensions, null, "may be used freely: the dataset has no stored vectors.");
        }

        var mean = similarities.Average();
        var text = mean.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
        return mean >= MinimumSimilarity
            ? new EmbeddingCompatibility(true, model, similarities.Count, dimensions, candidateDimensions, mean, $"is compatible: the mean cosine similarity of {similarities.Count} chunks is {text}.")
            : new EmbeddingCompatibility(false, model, similarities.Count, dimensions, candidateDimensions, mean, $"is not compatible: the mean cosine similarity of {similarities.Count} chunks is {text}, under 0.90.");
    }

    /// <summary>The cosine similarity of two vectors; 0 when either is zero or they differ in width.</summary>
    public static double Cosine(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        if (left.Length != right.Length || left.Length == 0)
        {
            return 0;
        }

        double dot = 0, a = 0, b = 0;
        for (var i = 0; i < left.Length; i++)
        {
            dot += left[i] * (double)right[i];
            a += left[i] * (double)left[i];
            b += right[i] * (double)right[i];
        }

        return a == 0 || b == 0 ? 0 : dot / Math.Sqrt(a * b);
    }

    // Chunks of the dataset with their stored vectors, of those retrieval reads.
    private async Task<List<IndexRecord>> SampleAsync(Dataset dataset, CancellationToken cancellationToken)
    {
        var sample = new List<IndexRecord>();
        try
        {
            var request = new ScanRequest(new IndexScope(dataset.WorkspaceId, dataset.Id)) { Fields = FieldSelection.All, Limit = SampleSize };
            await foreach (var record in search.GetIndex(CollectionName.Chunks(dataset.EmbeddingDimensions)).ScanAsync(request, cancellationToken).ConfigureAwait(false))
            {
                if (record.Document is not null && !record.Vector.IsEmpty)
                {
                    sample.Add(record);
                }
            }
        }
        catch (PermanentPortException)
        {
            // No collection of the dataset's width: nothing was indexed in it.
        }

        return sample;
    }
}
