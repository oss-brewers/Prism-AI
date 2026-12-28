using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// Tag sets (FR-DS-010): a dataset designated a tag source, whose tagged chunks other datasets are tagged from (their
/// enrichment's auto-tags name it); its tags listed with the chunks that carry them, across the tag source and the
/// datasets that use it; and a tag renamed, tags merged, or a tag deleted in every chunk that carries it, in the index
/// and in the manual changes of chunks, so that a document parsed again keeps the change. The permission filter has
/// checked the dataset a route names before any of these runs.
/// </summary>
internal sealed class TagSetService(KnowledgeDbContext context, ISearchIndexProvider search, TimeProvider clock)
{
    /// <summary>The longest tag.</summary>
    public const int MaximumTagLength = 128;

    /// <summary>The most tags a list gives.</summary>
    public const int MaximumListed = 500;

    private static readonly Error _notFound = Error.NotFound(KnowledgeErrors.DatasetNotFound, "The dataset does not exist, or you cannot see it.");

    public async Task<Result<DatasetDto>> DesignateAsync(DatasetId id, bool enabled, CancellationToken cancellationToken)
    {
        if (await context.Datasets.Live().FirstOrDefaultAsync(dataset => dataset.Id == id, cancellationToken).ConfigureAwait(false) is not { } dataset)
        {
            return _notFound;
        }

        dataset.DesignateTagSource(enabled, clock.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return (await Datasets.VersionedAsync(context, dataset, cancellationToken).ConfigureAwait(false)).Dataset;
    }

    /// <summary>The tags of the tag set, with how many chunks carry each, the most used first.</summary>
    public async Task<Result<IReadOnlyList<TagCountDto>>> ListAsync(DatasetId id, CancellationToken cancellationToken)
    {
        if (await DatasetsOfAsync(id, cancellationToken).ConfigureAwait(false) is not { } datasets)
        {
            return _notFound;
        }

        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var dataset in datasets)
        {
            IReadOnlyList<FacetBucket> buckets;
            try
            {
                buckets = await search.GetIndex(CollectionName.Chunks(dataset.EmbeddingDimensions))
                    .FacetAsync(new FacetRequest(Scope(dataset), IndexFields.Tags) { MaximumBuckets = MaximumListed, IncludeUnavailable = true }, cancellationToken).ConfigureAwait(false);
            }
            catch (PermanentPortException)
            {
                // A dataset that never indexed a chunk has no collection, and no tags.
                continue;
            }

            foreach (var bucket in buckets.Where(bucket => bucket.Value.Kind == FilterValueKind.String))
            {
                var tag = bucket.Value.ToString();
                counts[tag] = counts.GetValueOrDefault(tag) + bucket.Count;
            }
        }

        return counts.OrderByDescending(entry => entry.Value).ThenBy(entry => entry.Key, StringComparer.Ordinal).Take(MaximumListed)
            .Select(entry => new TagCountDto(entry.Key, entry.Value)).ToList();
    }

    public Task<Result<TagChangeResponse>> RenameAsync(DatasetId id, RenameTagRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var from = request.From?.Trim() ?? string.Empty;
        var to = request.To?.Trim() ?? string.Empty;
        return Invalid(from, to) is { } invalid
            ? Task.FromResult<Result<TagChangeResponse>>(invalid)
            : ChangeAsync(id, [from], tags => Replace(tags, [from], to), cancellationToken);
    }

    public Task<Result<TagChangeResponse>> MergeAsync(DatasetId id, MergeTagsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var merged = (request.Tags ?? []).Select(tag => tag?.Trim() ?? string.Empty).Distinct(StringComparer.Ordinal).ToList();
        var into = request.Into?.Trim() ?? string.Empty;
        return merged.Count == 0 || merged.Any(tag => Invalid(tag, into) is not null)
            ? Task.FromResult<Result<TagChangeResponse>>(new ValidationError([new("tags", $"Name the tags to merge and the tag they become, each of 1 to {MaximumTagLength} characters.")], KnowledgeErrors.DatasetInvalid))
            : ChangeAsync(id, merged, tags => Replace(tags, merged, into), cancellationToken);
    }

    public Task<Result<TagChangeResponse>> DeleteAsync(DatasetId id, string tag, CancellationToken cancellationToken)
    {
        var removed = tag?.Trim() ?? string.Empty;
        return Invalid(removed, "x") is { } invalid
            ? Task.FromResult<Result<TagChangeResponse>>(invalid)
            : ChangeAsync(id, [removed], tags => tags.Where(kept => kept.Value is not null && !string.Equals(kept.Key, removed, StringComparison.Ordinal)).ToList(), cancellationToken);
    }

    /// <summary>The tags with the ones named replaced by one: its weight the sum of theirs and its own.</summary>
    public static IReadOnlyList<KeyValuePair<string, double?>> Replace(IReadOnlyList<KeyValuePair<string, double?>> tags, IReadOnlyList<string> replaced, string with)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(replaced);
        var result = new List<KeyValuePair<string, double?>>();
        double? weight = null;
        var placed = false;
        foreach (var tag in tags)
        {
            if (replaced.Contains(tag.Key, StringComparer.Ordinal) || string.Equals(tag.Key, with, StringComparison.Ordinal))
            {
                weight = tag.Value is { } value ? (weight ?? 0) + value : weight;
                if (!placed)
                {
                    result.Add(new(with, null));
                    placed = true;
                }

                continue;
            }

            result.Add(tag);
        }

        return [.. result.Select(tag => tag.Key == with ? new KeyValuePair<string, double?>(with, weight) : tag)];
    }

    private static ValidationError? Invalid(string tag, string other) =>
        tag.Length is 0 or > MaximumTagLength || other.Length is 0 or > MaximumTagLength
            ? new ValidationError([new("tag", $"A tag has 1 to {MaximumTagLength} characters.")], KnowledgeErrors.DatasetInvalid)
            : null;

    private static IndexScope Scope(Dataset dataset) => new(dataset.TenantId, [dataset.Id]);

    // The tag source and the datasets of its workspace whose auto-tags name it; null when there is no such dataset.
    private async Task<IReadOnlyList<Dataset>?> DatasetsOfAsync(DatasetId id, CancellationToken cancellationToken)
    {
        if (await context.Datasets.Live().AsNoTracking().FirstOrDefaultAsync(dataset => dataset.Id == id, cancellationToken).ConfigureAwait(false) is not { } source)
        {
            return null;
        }

        var others = await context.Datasets.Live().AsNoTracking().Where(dataset => dataset.TenantId == source.TenantId && dataset.Id != id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [source, .. others.Where(dataset => dataset.Settings.AutoTags?.TagSource == id)];
    }

    // Applies a change to the tags of every chunk that carries one of the tags named: their records and their manual changes.
    private async Task<Result<TagChangeResponse>> ChangeAsync(DatasetId id, IReadOnlyList<string> named, Func<IReadOnlyList<KeyValuePair<string, double?>>, IReadOnlyList<KeyValuePair<string, double?>>> change, CancellationToken cancellationToken)
    {
        if (await DatasetsOfAsync(id, cancellationToken).ConfigureAwait(false) is not { } datasets)
        {
            return _notFound;
        }

        var changed = 0L;
        foreach (var dataset in datasets)
        {
            var index = search.GetIndex(CollectionName.Chunks(dataset.EmbeddingDimensions));
            var scope = Scope(dataset);
            var records = new List<IndexRecord>();
            try
            {
                await foreach (var record in index.ScanAsync(new ScanRequest(scope) { Filter = Filter.In(IndexFields.Tags, [.. named.Select(tag => (FilterValue)tag)]), IncludeUnavailable = true }, cancellationToken).ConfigureAwait(false))
                {
                    records.Add(record);
                }
            }
            catch (PermanentPortException)
            {
                continue;
            }

            foreach (var record in records)
            {
                var features = Features(record.Fields.GetValueOrDefault(IndexFields.TagFeatures));
                var tags = Tags(record.Fields.GetValueOrDefault(IndexFields.Tags)).Select(tag => new KeyValuePair<string, double?>(tag, features.TryGetValue(tag, out var weight) ? weight : null)).ToList();
                var after = change(tags);
                var set = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    [IndexFields.Tags] = after.Select(tag => tag.Key).ToArray(),
                    [IndexFields.TagFeatures] = after.Where(tag => tag.Value is not null).ToDictionary(tag => tag.Key, tag => tag.Value!.Value, StringComparer.Ordinal),
                };
                await index.PatchAsync(scope, Filter.Eq(IndexFields.Id, record.Id), new RecordPatch(set), cancellationToken).ConfigureAwait(false);
                changed++;
            }

            // A person's tags of a chunk are kept with its manual change; they change with it.
            var overrides = await context.ChunkOverrides.Where(entry => entry.DatasetId == dataset.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var entry in overrides.Where(entry => entry.Patch.Tags is { } tags && tags.Any(tag => named.Contains(tag, StringComparer.Ordinal))))
            {
                entry.Merge(new ChunkPatch(Tags: [.. change([.. entry.Patch.Tags!.Select(tag => new KeyValuePair<string, double?>(tag, null))]).Select(tag => tag.Key)]), clock.GetUtcNow());
            }
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new TagChangeResponse(changed);
    }

    internal static IReadOnlyList<string> Tags(object? value) => value switch
    {
        IEnumerable<string> tags => [.. tags],
        JsonElement { ValueKind: JsonValueKind.Array } array => [.. array.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)],
        IEnumerable<object?> items => [.. items.OfType<string>()],
        _ => [],
    };

    internal static Dictionary<string, double> Features(object? value) => value switch
    {
        IReadOnlyDictionary<string, double> features => new(features, StringComparer.Ordinal),
        IReadOnlyDictionary<string, object?> features => features.Where(entry => entry.Value is double or int or long or JsonElement { ValueKind: JsonValueKind.Number })
            .ToDictionary(entry => entry.Key, entry => entry.Value is JsonElement element ? element.GetDouble() : Convert.ToDouble(entry.Value, System.Globalization.CultureInfo.InvariantCulture), StringComparer.Ordinal),
        JsonElement { ValueKind: JsonValueKind.Object } element => element.EnumerateObject().Where(entry => entry.Value.ValueKind == JsonValueKind.Number)
            .ToDictionary(entry => entry.Name, entry => entry.Value.GetDouble(), StringComparer.Ordinal),
        _ => new(StringComparer.Ordinal),
    };
}
