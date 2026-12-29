using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Ranking;

/// <summary>
/// The tag set of a tag-source dataset (FR-DS-010; <see cref="ITagExamples"/>): its tagged chunks nearest a text, by the
/// vectors of its own embedding model, and its tags by use. The tag source is read in the current workspace only, whoever
/// asks: a document's auto-tags are given in the background, and a query's tags only weigh its results.
/// </summary>
internal sealed class TagExamples(IDatasetCatalog datasets, ISearchIndexProvider search, IModelResolver models) : ITagExamples
{
    /// <summary>The feature the embedding of texts for tags is metered under.</summary>
    public const string Feature = ModelFeatures.RetrievalTags;

    public async Task<IReadOnlyList<TaggedExample>> NearestAsync(DatasetId tagSource, string text, int count, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(text) || count < 1 || await SourceAsync(tagSource, cancellationToken).ConfigureAwait(false) is not { } source
            || !search.Capabilities.HasFlag(SearchCapabilities.Dense) || source.EmbeddingModel is not { } model || !ModelTarget.IsValid(model))
        {
            return [];
        }

        var generator = await models.EmbeddingAsync(new ModelUse(Feature), model, cancellationToken).ConfigureAwait(false);
        var vector = await generator.GenerateVectorAsync(text, cancellationToken: cancellationToken).ConfigureAwait(false);
        SearchResponse found;
        try
        {
            found = await search.GetIndex(CollectionName.Chunks(source.EmbeddingDimensions)).SearchAsync(
                new SearchRequest(new IndexScope(source.Workspace, [source.Id])) { Dense = new DenseQuery(vector, count), Filter = Filter.Exists(IndexFields.Tags), Limit = count },
                cancellationToken).ConfigureAwait(false);
        }
        catch (PermanentPortException)
        {
            return [];
        }

        return [.. found.Hits
            .Select(hit => new TaggedExample(hit.Record.Fields.GetValueOrDefault(IndexFields.Text)?.ToString() ?? string.Empty, Tags(hit.Record.Fields.GetValueOrDefault(IndexFields.Tags)), Math.Clamp(hit.DenseScore ?? hit.Score, 0, 1)))
            .Where(example => example.Tags.Count > 0)];
    }

    public async Task<IReadOnlyList<string>> TagsAsync(DatasetId tagSource, CancellationToken cancellationToken)
    {
        if (await SourceAsync(tagSource, cancellationToken).ConfigureAwait(false) is not { } source)
        {
            return [];
        }

        try
        {
            var buckets = await search.GetIndex(CollectionName.Chunks(source.EmbeddingDimensions))
                .FacetAsync(new FacetRequest(new IndexScope(source.Workspace, [source.Id]), IndexFields.Tags) { MaximumBuckets = 500 }, cancellationToken).ConfigureAwait(false);
            return [.. buckets.Where(bucket => bucket.Value.Kind == FilterValueKind.String).OrderByDescending(bucket => bucket.Count).Select(bucket => bucket.Value.ToString())];
        }
        catch (PermanentPortException)
        {
            return [];
        }
    }

    /// <summary>The tags of a record's field, however the store gives them back.</summary>
    public static IReadOnlyList<string> Tags(object? value) => value switch
    {
        IEnumerable<string> tags => [.. tags],
        JsonElement { ValueKind: JsonValueKind.Array } array => [.. array.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)],
        IEnumerable<object?> items => [.. items.OfType<string>()],
        _ => [],
    };

    // The tag source in the current workspace, readable or not: the datasets that name it may be read by people who cannot read it.
    private async Task<SearchableDataset?> SourceAsync(DatasetId tagSource, CancellationToken cancellationToken)
    {
        if (tagSource.IsEmpty)
        {
            return null;
        }

        var all = await datasets.AllAsync(cancellationToken).ConfigureAwait(false);
        return all.FirstOrDefault(dataset => dataset.Id == tagSource && (WorkspaceScope.CurrentWorkspace is not { } current || dataset.Workspace == current));
    }
}

/// <summary>
/// The tags of a query (FR-RET-009; design document 06, section 8): the weighted vote of the tag-source examples nearest
/// it, for each tag source the datasets searched name, which the rank features multiply with the records' tag features.
/// </summary>
internal sealed class QueryTagInference(ITagExamples examples)
{
    /// <summary>How many examples vote.</summary>
    public const int Examples = 8;

    /// <summary>How many tags a query keeps.</summary>
    public const int MaximumTags = 10;

    /// <summary>The query's tag weights; empty when no dataset searched names a tag source.</summary>
    public async Task<IReadOnlyDictionary<string, double>> InferAsync(IReadOnlyList<SearchableDataset> datasets, string query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(datasets);
        var weights = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var source in datasets.Select(dataset => dataset.TagSource).OfType<DatasetId>().Distinct())
        {
            var nearest = await examples.NearestAsync(source, query, Examples, cancellationToken).ConfigureAwait(false);
            foreach (var (tag, weight) in TagVote.Of(nearest, MaximumTags))
            {
                weights[tag] = Math.Max(weights.GetValueOrDefault(tag), weight);
            }
        }

        return weights;
    }
}
