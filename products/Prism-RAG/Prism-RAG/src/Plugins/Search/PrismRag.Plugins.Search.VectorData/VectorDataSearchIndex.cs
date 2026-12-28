using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.VectorData;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.VectorData;

/// <summary>
/// The records of one collection. Every read asks the connector for the records of its scope only, and checks the scope of
/// each record it gets back, so that a call cannot reach another workspace even through a filter.
/// </summary>
internal sealed class VectorDataSearchIndex(VectorDataSearchIndexProvider provider, CollectionName name) : ISearchIndex
{
    /// <summary>How many more neighbours than asked for a dense search reads, so that ties are broken by id and a filter has some to spare.</summary>
    public const int DenseSlack = 32;

    /// <inheritdoc />
    public async Task UpsertAsync(IReadOnlyList<IndexRecord> records, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
        {
            return;
        }

        var collection = await provider.ExistingAsync(name, cancellationToken).ConfigureAwait(false);
        var dimensions = provider.Shape(name).Dimensions;
        var stored = new List<BridgeRecord>(records.Count);
        foreach (var record in records)
        {
            if (string.IsNullOrEmpty(record.Id) || record.Workspace.IsEmpty || record.Dataset.IsEmpty)
            {
                throw new PermanentPortException("A record needs an id, a workspace and a dataset.");
            }

            if (!record.Vector.IsEmpty && record.Vector.Length != dimensions)
            {
                throw new PermanentPortException($"The record '{record.Id}' has a vector of {record.Vector.Length} dimensions; the collection '{name}' holds vectors of {dimensions}.");
            }

            stored.Add(Stored(record));
        }

        foreach (var batch in stored.Chunk(provider.Options.ReadBatch))
        {
            await VectorDataSearchIndexProvider.CallAsync(() => collection.UpsertAsync(batch, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<long> DeleteAsync(IndexScope scope, Filter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(filter);
        var collection = await provider.ExistingAsync(name, cancellationToken).ConfigureAwait(false);
        var keys = new List<string>();
        await foreach (var record in ReadAsync(collection, scope, includeUnavailable: true, filter, includeVectors: false, cancellationToken).ConfigureAwait(false))
        {
            keys.Add(BridgeRecord.KeyOf(record.Workspace.ToString(), record.Id));
        }

        foreach (var batch in keys.Chunk(provider.Options.ReadBatch))
        {
            await VectorDataSearchIndexProvider.CallAsync(() => collection.DeleteAsync(batch, cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        return keys.Count;
    }

    /// <inheritdoc />
    public async Task<long> PatchAsync(IndexScope scope, Filter filter, RecordPatch patch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(patch);
        provider.Require(SearchCapabilities.PartialUpdate);
        if (patch.Set.Keys.Concat(patch.Remove).FirstOrDefault(field => PayloadCodec.IsScopeField(field) || field == IndexFields.Vector) is { } fixedField)
        {
            throw new PermanentPortException($"The field '{fixedField}' cannot be patched; write the record again instead.");
        }

        // The connector writes whole records: each one the filter selects is read with its vector, changed and written again.
        var collection = await provider.ExistingAsync(name, cancellationToken).ConfigureAwait(false);
        var changed = new List<IndexRecord>();
        await foreach (var record in ReadAsync(collection, scope, includeUnavailable: true, filter, includeVectors: true, cancellationToken).ConfigureAwait(false))
        {
            Bounded(changed.Count);
            var fields = new Dictionary<string, object?>(record.Fields, StringComparer.Ordinal);
            foreach (var (field, value) in patch.Set)
            {
                fields[field] = value;
            }

            foreach (var field in patch.Remove)
            {
                fields.Remove(field);
            }

            changed.Add(record with { Fields = fields });
        }

        await UpsertAsync(changed, cancellationToken).ConfigureAwait(false);
        return changed.Count;
    }

    /// <inheritdoc />
    public async Task<IndexRecord?> GetAsync(IndexScope scope, string recordId, FieldSelection fields, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(recordId);
        ArgumentNullException.ThrowIfNull(fields);
        var collection = await provider.ExistingAsync(name, cancellationToken).ConfigureAwait(false);
        var stored = await VectorDataSearchIndexProvider.CallAsync(() => collection.GetAsync(
            BridgeRecord.KeyOf(scope.Workspace.ToString(), recordId),
            new RecordRetrievalOptions { IncludeVectors = fields.IncludeVectors },
            cancellationToken), cancellationToken).ConfigureAwait(false);
        if (stored is null)
        {
            return null;
        }

        var record = Read(stored, fields.IncludeVectors);
        return record.Workspace == scope.Workspace && record.Id == recordId && scope.Datasets.Contains(record.Dataset) ? Narrowed(record, fields) : null;
    }

    /// <inheritdoc />
    public async Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var outcome = request.Validate();
        if (!outcome.IsValid)
        {
            throw new PermanentPortException($"The search request is not valid. {string.Join(" ", outcome.Issues.Select(issue => issue.Message))}");
        }

        RequireCapabilities(request);
        var dense = request.Dense!;
        var (dimensions, metric) = provider.Shape(name);
        if (dense.Vector.Length != dimensions)
        {
            throw new PermanentPortException($"The query vector has {dense.Vector.Length} dimensions; the collection '{name}' holds vectors of {dimensions}.");
        }

        var collection = await provider.ExistingAsync(name, cancellationToken).ConfigureAwait(false);
        var options = new VectorSearchOptions<BridgeRecord> { Filter = VectorDataSearchIndexProvider.ScopeFilter(request.Scope, request.IncludeUnavailable, vectorsOnly: true), IncludeVectors = true };
        var maximum = Math.Max(1, provider.Options.MaximumCandidates);
        var top = Math.Min(maximum, dense.K + DenseSlack);
        List<SearchHit> found;
        while (true)
        {
            // The connector finds the nearest records of the scope; the rest of the filter and the floor are applied here,
            // so a filter that keeps few of them asks for more until enough pass or the connector has no more.
            var read = 0;
            found = [];
            await foreach (var result in collection.SearchAsync(dense.Vector, top, options, cancellationToken).ConfigureAwait(false))
            {
                read++;
                var record = Read(result.Record, includeVector: true);
                if (!InScope(record, request.Scope) || !RecordMatcher.Matches(request.Filter, record))
                {
                    continue;
                }

                var similarity = Similarity(dense.Vector.Span, record.Vector.Span, metric);
                if (dense.MinimumSimilarity is not { } floor || similarity >= floor)
                {
                    found.Add(new SearchHit(record, similarity) { DenseScore = similarity });
                }
            }

            if (found.Count >= dense.K || read < top || top >= maximum || (request.Filter is null && dense.MinimumSimilarity is null))
            {
                break;
            }

            top = (int)Math.Min(maximum, top * 4L);
        }

        var candidates = found.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Record.Id, StringComparer.Ordinal).Take(dense.K).ToList();
        if (request.RankFeatures is { } features)
        {
            candidates = [.. candidates.Select(hit => hit with { Score = hit.Score + Boost(hit.Record, features) })];
        }

        var ranked = candidates.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Record.Id, StringComparer.Ordinal).ToList();
        var page = ranked.Skip(request.Offset).Take(request.Limit)
            .Select(hit => hit with { Record = Narrowed(request.Fields.IncludeVectors ? hit.Record : hit.Record with { Vector = default }, request.Fields) })
            .ToList();
        return new SearchResponse(page, ranked.Count);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<IndexRecord> ScanAsync(ScanRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var collection = await provider.ExistingAsync(name, cancellationToken).ConfigureAwait(false);
        var remaining = request.Limit ?? long.MaxValue;
        if (remaining <= 0)
        {
            yield break;
        }

        if (request.OrderBy.Count == 0)
        {
            await foreach (var record in ReadAsync(collection, request.Scope, request.IncludeUnavailable, request.Filter, request.Fields.IncludeVectors, cancellationToken).ConfigureAwait(false))
            {
                yield return Narrowed(record, request.Fields);
                if (--remaining == 0)
                {
                    yield break;
                }
            }

            yield break;
        }

        // The connector orders by its own properties only: the records of the scan are read and ordered here.
        provider.Require(SearchCapabilities.OrderedScan);
        var records = new List<IndexRecord>();
        await foreach (var record in ReadAsync(collection, request.Scope, request.IncludeUnavailable, request.Filter, request.Fields.IncludeVectors, cancellationToken).ConfigureAwait(false))
        {
            Bounded(records.Count);
            records.Add(record);
        }

        records.Sort(new FieldOrder(request.OrderBy));
        foreach (var record in records.Take((int)Math.Min(int.MaxValue, remaining)))
        {
            yield return Narrowed(record, request.Fields);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FacetBucket>> FacetAsync(FacetRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        provider.Require(SearchCapabilities.Facets);
        if (request.MaximumBuckets <= 0)
        {
            return [];
        }

        var collection = await provider.ExistingAsync(name, cancellationToken).ConfigureAwait(false);
        var counts = new Dictionary<string, (FilterValue Value, long Count)>(StringComparer.Ordinal);
        var read = 0;
        await foreach (var record in ReadAsync(collection, request.Scope, request.IncludeUnavailable, request.Filter, includeVectors: false, cancellationToken).ConfigureAwait(false))
        {
            Bounded(read++);
            foreach (var value in RecordMatcher.Values(record, request.Field).Select(RecordMatcher.ToFilterValue).OfType<FilterValue>().DistinctBy(value => value.ToString()))
            {
                var key = $"{(int)value.Kind}:{value}";
                counts[key] = (value, counts.TryGetValue(key, out var existing) ? existing.Count + 1 : 1);
            }
        }

        return [.. counts.Values
            .OrderByDescending(bucket => bucket.Count)
            .ThenBy(bucket => bucket.Value.ToString(), StringComparer.Ordinal)
            .Take(request.MaximumBuckets)
            .Select(bucket => new FacetBucket(bucket.Value, bucket.Count))];
    }

    /// <summary>The similarity the port reports: cosine, the dot product, or the negated Euclidean distance.</summary>
    internal static double Similarity(ReadOnlySpan<float> query, ReadOnlySpan<float> vector, VectorMetric metric)
    {
        if (vector.Length != query.Length)
        {
            return double.NegativeInfinity;
        }

        double dot = 0, queryNorm = 0, vectorNorm = 0, squared = 0;
        for (var index = 0; index < query.Length; index++)
        {
            dot += (double)query[index] * vector[index];
            queryNorm += (double)query[index] * query[index];
            vectorNorm += (double)vector[index] * vector[index];
            var difference = (double)query[index] - vector[index];
            squared += difference * difference;
        }

        return metric switch
        {
            VectorMetric.DotProduct => dot,
            VectorMetric.Euclidean => -Math.Sqrt(squared),
            _ => queryNorm == 0 || vectorNorm == 0 ? 0 : dot / Math.Sqrt(queryNorm * vectorNorm),
        };
    }

    /// <summary>The rank features of a record: the priority times its weight, plus each tag's weight times the record's feature for it.</summary>
    internal static double Boost(IndexRecord record, RankFeatures features)
    {
        var boost = features.PriorityWeight * Number(record.Fields.GetValueOrDefault(IndexFields.Priority));
        if (record.Fields.GetValueOrDefault(IndexFields.TagFeatures) is IReadOnlyDictionary<string, object?> tags)
        {
            boost += features.TagWeights.Sum(tag => tag.Value * Number(tags.GetValueOrDefault(tag.Key)));
        }

        return boost;
    }

    private static double Number(object? value) => value switch
    {
        long integer => integer,
        double number => number,
        int integer => integer,
        _ => 0,
    };

    private static BridgeRecord Stored(IndexRecord record)
    {
        var workspace = record.Workspace.ToString();
        return new BridgeRecord
        {
            Key = BridgeRecord.KeyOf(workspace, record.Id),
            Workspace = workspace,
            Scope = BridgeRecord.ScopeOf(workspace, record.Dataset.ToString()),
            Available = record.Fields.GetValueOrDefault(IndexFields.Available) is not false,
            HasVector = !record.Vector.IsEmpty,
            Payload = PayloadCodec.Encode(record),
            Vector = record.Vector.IsEmpty ? null : record.Vector,
        };
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ScopeRecordCount>> CountScopesAsync(TenantId? tenant, CancellationToken cancellationToken)
    {
        // The connector selects by the workspace column alone; the dataset of each record is read from its payload.
        var collection = await provider.ExistingAsync(name, cancellationToken).ConfigureAwait(false);
        var workspace = tenant?.Value;
        Expression<Func<BridgeRecord, bool>> selection = workspace is null ? record => record.Workspace != string.Empty : record => record.Workspace == workspace;
        var counts = new Dictionary<(TenantId Tenant, DatasetId Dataset), long>();
        var batch = provider.Options.ReadBatch;
        var skip = 0;
        while (true)
        {
            var read = 0;
            await foreach (var stored in collection.GetAsync(selection, batch, VectorDataSearchIndexProvider.Ordered(skip), cancellationToken).ConfigureAwait(false))
            {
                read++;
                var record = Read(stored, includeVector: false);
                if (tenant is not { } only || record.Workspace == only)
                {
                    counts[(record.Workspace, record.Dataset)] = counts.GetValueOrDefault((record.Workspace, record.Dataset)) + 1;
                }
            }

            if (read < batch)
            {
                break;
            }

            skip += read;
        }

        return [.. counts
            .Select(pair => new ScopeRecordCount(pair.Key.Tenant, pair.Key.Dataset, pair.Value))
            .OrderBy(count => count.Tenant.Value, StringComparer.Ordinal)
            .ThenBy(count => count.Dataset.Value)];
    }

    private static IndexRecord Read(BridgeRecord stored, bool includeVector) =>
        PayloadCodec.Decode(stored.Payload, includeVector && stored.Vector is { } vector ? vector : default);

    private static bool InScope(IndexRecord record, IndexScope scope) => record.Workspace == scope.Workspace && scope.Datasets.Contains(record.Dataset);

    private static IndexRecord Narrowed(IndexRecord record, FieldSelection fields) =>
        fields.IsEverything ? record : record with { Fields = record.Fields.Where(pair => fields.Fields.Contains(pair.Key, StringComparer.Ordinal)).ToDictionary(StringComparer.Ordinal) };

    // Every record of a scope that passes a filter, read from the connector a page at a time in the order of the keys.
    private async IAsyncEnumerable<IndexRecord> ReadAsync(
        VectorStoreCollection<string, BridgeRecord> collection,
        IndexScope scope,
        bool includeUnavailable,
        Filter? filter,
        bool includeVectors,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var selection = VectorDataSearchIndexProvider.ScopeFilter(scope, includeUnavailable);
        var batch = provider.Options.ReadBatch;
        var skip = 0;
        while (true)
        {
            var page = new List<BridgeRecord>(batch);
            await foreach (var stored in collection.GetAsync(selection, batch, VectorDataSearchIndexProvider.Ordered(skip, includeVectors), cancellationToken).ConfigureAwait(false))
            {
                page.Add(stored);
            }

            foreach (var stored in page)
            {
                var record = Read(stored, includeVectors);
                if (InScope(record, scope) && RecordMatcher.Matches(filter, record))
                {
                    yield return record;
                }
            }

            if (page.Count < batch)
            {
                yield break;
            }

            skip += page.Count;
        }
    }

    private void Bounded(int count)
    {
        if (count >= provider.Options.MaximumScopeRead)
        {
            throw new PermanentPortException(
                $"The scope holds more than {provider.Options.MaximumScopeRead} records that pass the filter; the vector store reads them all to order, count or change them. Narrow the filter or raise MaximumScopeRead.");
        }
    }

    private void RequireCapabilities(SearchRequest request)
    {
        if (request.Lexical is not null)
        {
            provider.Require(SearchCapabilities.Lexical);
        }

        if (request.Sparse is not null)
        {
            provider.Require(SearchCapabilities.Sparse);
        }

        if (request.Regex is not null)
        {
            provider.Require(SearchCapabilities.Regex);
        }

        if (request.Highlight is not null)
        {
            provider.Require(SearchCapabilities.Highlight);
        }

        if (request.RankFeatures is not null)
        {
            provider.Require(SearchCapabilities.RankFeatures);
        }

        if (request.Dense is not { } dense)
        {
            throw new PermanentPortException("A search of the vector store needs a dense query.");
        }

        provider.Require(SearchCapabilities.Dense);
        if (dense.Field != IndexFields.Vector)
        {
            provider.Require(SearchCapabilities.MultiVector);
        }
    }

    /// <summary>The order of an ordered scan: by each field in turn, a missing value last, then by id.</summary>
    private sealed class FieldOrder(IReadOnlyList<SortField> fields) : IComparer<IndexRecord>
    {
        public int Compare(IndexRecord? x, IndexRecord? y)
        {
            foreach (var field in fields)
            {
                var left = RecordMatcher.Values(x!, field.Field).FirstOrDefault();
                var right = RecordMatcher.Values(y!, field.Field).FirstOrDefault();
                var compared = (left, right) switch
                {
                    (null, null) => 0,
                    (null, _) => 1,
                    (_, null) => -1,
                    _ => (RecordMatcher.Compare(left, right) ?? string.CompareOrdinal(left.ToString(), right.ToString())) * (field.Descending ? -1 : 1),
                };
                if (compared != 0)
                {
                    return compared;
                }
            }

            return string.CompareOrdinal(x!.Id, y!.Id);
        }
    }
}
