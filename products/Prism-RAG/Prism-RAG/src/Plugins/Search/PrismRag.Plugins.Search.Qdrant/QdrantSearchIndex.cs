using System.Runtime.CompilerServices;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;
using Qdrant.Client.Grpc;
using static Qdrant.Client.Grpc.Conditions;
using FieldType = PrismRag.Abstractions.Search.FieldType;
using PortFilter = PrismRag.Abstractions.Search.Filter;
using QdrantFilter = Qdrant.Client.Grpc.Filter;
using SearchResponse = PrismRag.Abstractions.Search.SearchResponse;

namespace PrismRag.Plugins.Search.Qdrant;

/// <summary>
/// The records of one collection. Every call names the scope's workspace and datasets in its conditions, so that a
/// query cannot reach another workspace even through a filter, and Qdrant searches the workspace's own graph.
/// </summary>
internal sealed class QdrantSearchIndex(QdrantSearchIndexProvider provider, CollectionName name) : ISearchIndex
{
    /// <summary>How many points one write sends.</summary>
    public const int WriteBatch = 256;

    /// <summary>How many more neighbours than asked for a dense leg fetches, so that ties are broken by id.</summary>
    public const int DenseSlack = 32;

    /// <summary>The most points a search reads while testing again the records of a filter Qdrant could not run exactly.</summary>
    public const int MaximumRetested = 10_000;

    /// <summary>
    /// The most points one page of a leg reads with their payloads, to test them again here: a page's answer must stay
    /// within one gRPC message however large the records are.
    /// </summary>
    public const int RetestPage = 256;

    /// <summary>
    /// The most combinations of a share of the terms that a search asks Qdrant to match itself; past it the share is
    /// tested here. On Qdrant 1.20.4, 4,368 combinations (5 of 16 terms) cost 40 ms and 735,471 (8 of 24) cost 3.5 s and
    /// a gigabyte (D-R1-94).
    /// </summary>
    public const long MaximumMinShouldCombinations = 10_000;

    /// <summary>How many records of a search's page one call reads in full, with their vectors when asked for.</summary>
    public const int PageReadBatch = 64;

    private string Collection => name.Value;

    /// <inheritdoc />
    public async Task UpsertAsync(IReadOnlyList<IndexRecord> records, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
        {
            return;
        }

        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var dimensions = layout.Vector?.Dimensions;
        foreach (var record in records)
        {
            if (string.IsNullOrEmpty(record.Id) || record.Workspace.IsEmpty || record.Dataset.IsEmpty)
            {
                throw new PermanentPortException("A record needs an id, a workspace and a dataset.");
            }

            if (!record.Vector.IsEmpty && record.Vector.Length != dimensions)
            {
                throw new PermanentPortException(
                    $"The record '{record.Id}' has a vector of {record.Vector.Length} dimensions; the collection '{name}' holds vectors of {dimensions?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}.");
            }
        }

        // The last of two records with the same id wins, as two upserts one after the other would have it.
        var latest = records
            .Select((record, position) => (record, position))
            .GroupBy(item => (item.record.Workspace, item.record.Id))
            .Select(group => group.MaxBy(item => item.position).record)
            .ToList();

        foreach (var batch in latest.Chunk(WriteBatch))
        {
            var points = batch.Select(record => Point(record, layout)).ToList();
            await QdrantSearchIndexProvider.CallAsync(() => provider.Client.UpsertAsync(Collection, points, wait: true, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<long> DeleteAsync(IndexScope scope, PortFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(filter);
        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var translated = QdrantFilterTranslator.Translate(filter);
        if (translated.IsExact)
        {
            var conditions = Combined(scope, includeUnavailable: true, translated);
            var count = await QdrantSearchIndexProvider.CallAsync(() => provider.Client.CountAsync(Collection, conditions, exact: true, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false);
            if (count > 0)
            {
                await QdrantSearchIndexProvider.CallAsync(() => provider.Client.DeleteAsync(Collection, conditions, wait: true, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            return (long)count;
        }

        var ids = new List<Guid>();
        await foreach (var (point, _) in MatchingAsync(layout, scope, filter, includeUnavailable: true, FieldSelection.Default, cancellationToken).ConfigureAwait(false))
        {
            ids.Add(point);
        }

        foreach (var batch in ids.Chunk(1_000))
        {
            await QdrantSearchIndexProvider.CallAsync(() => provider.Client.DeleteAsync(Collection, batch, wait: true, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        return ids.Count;
    }

    /// <inheritdoc />
    public async Task<long> PatchAsync(IndexScope scope, PortFilter filter, RecordPatch patch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(patch);
        provider.Require(SearchCapabilities.PartialUpdate);
        var changed = patch.Set.Keys.Concat(patch.Remove).ToList();
        if (changed.FirstOrDefault(field => PayloadCodec.ScopeFields.Contains(field) || field == IndexFields.Vector || field == PayloadCodec.TermsKey) is { } fixedField)
        {
            throw new PermanentPortException($"The field '{fixedField}' cannot be patched; write the record again instead.");
        }

        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var translated = QdrantFilterTranslator.Translate(filter);

        // A change to the text or to its language changes the lexical vector: the records are written again.
        var reanalyse = changed.Any(field => layout.IsText(field) || field == IndexFields.Language);
        if (translated.IsExact && !reanalyse)
        {
            var conditions = Combined(scope, includeUnavailable: true, translated);
            var count = await QdrantSearchIndexProvider.CallAsync(() => provider.Client.CountAsync(Collection, conditions, exact: true, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false);
            if (count > 0 && patch.Set.Count > 0)
            {
                var payload = patch.Set.ToDictionary(pair => pair.Key, pair => PayloadCodec.Encode(pair.Value), StringComparer.Ordinal);
                await QdrantSearchIndexProvider.CallAsync(() => provider.Client.SetPayloadAsync(Collection, payload, conditions, wait: true, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            if (count > 0 && patch.Remove.Count > 0)
            {
                await QdrantSearchIndexProvider.CallAsync(() => provider.Client.DeletePayloadAsync(Collection, [.. patch.Remove], conditions, wait: true, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            return (long)count;
        }

        var rewritten = new List<IndexRecord>();
        await foreach (var (_, record) in MatchingAsync(layout, scope, filter, includeUnavailable: true, FieldSelection.All, cancellationToken).ConfigureAwait(false))
        {
            var fields = new Dictionary<string, object?>(record.Fields, StringComparer.Ordinal);
            foreach (var (field, value) in patch.Set)
            {
                fields[field] = value;
            }

            foreach (var field in patch.Remove)
            {
                fields.Remove(field);
            }

            rewritten.Add(record with { Fields = fields });
        }

        await UpsertAsync(rewritten, cancellationToken).ConfigureAwait(false);
        return rewritten.Count;
    }

    /// <inheritdoc />
    public async Task<IndexRecord?> GetAsync(IndexScope scope, string recordId, FieldSelection fields, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(recordId);
        ArgumentNullException.ThrowIfNull(fields);
        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var points = await QdrantSearchIndexProvider.CallAsync(
            () => provider.Client.RetrieveAsync(Collection, [CollectionLayout.PointId(scope.Workspace, recordId)], Payload(), Vectors(layout, fields), cancellationToken: cancellationToken),
            cancellationToken).ConfigureAwait(false);
        var record = points.Count == 0 ? null : Record(points[0].Payload, points[0].Vectors, layout, fields);
        return record is not null && record.Workspace == scope.Workspace && record.Id == recordId && scope.Datasets.Contains(record.Dataset) ? Narrowed(record, fields) : null;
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
        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var translated = QdrantFilterTranslator.Translate(request.Filter);
        var leg = new Leg(layout, Combined(request.Scope, request.IncludeUnavailable, translated), translated.IsExact ? null : request.Filter);

        var lexicalHits = request.Lexical is { } lexical ? LexicalAsync(leg, lexical, cancellationToken) : null;
        var denseHits = request.Dense is { } dense ? DenseAsync(leg, dense, cancellationToken) : null;
        List<SearchHit> candidates;
        if (lexicalHits is not null && denseHits is not null)
        {
            if (request.Fusion.Strategy is not (FusionSpec.WeightedSumStrategy or FusionSpec.ReciprocalRankStrategy))
            {
                throw new CapabilityNotSupportedException(provider.Key, $"fusion strategy '{request.Fusion.Strategy}'");
            }

            await Task.WhenAll(lexicalHits, denseHits).ConfigureAwait(false);
            candidates = [.. Fuse(await lexicalHits.ConfigureAwait(false), await denseHits.ConfigureAwait(false), request.Fusion)];
        }
        else if (lexicalHits is not null)
        {
            candidates = [.. (await lexicalHits.ConfigureAwait(false)).Select(hit => hit with { LexicalScore = hit.Score })];
        }
        else
        {
            candidates = [.. (await denseHits!.ConfigureAwait(false)).Select(hit => hit with { DenseScore = hit.Score })];
        }

        if (request.RankFeatures is { } features)
        {
            candidates = [.. candidates.Select(hit => hit with { Score = hit.Score + Boost(hit.Record, features) })];
        }

        var ranked = candidates.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Record.Id, StringComparer.Ordinal).ToList();
        var page = await ReadPageAsync(layout, request.Scope.Workspace, [.. ranked.Skip(request.Offset).Take(request.Limit)], request.Fields, cancellationToken).ConfigureAwait(false);
        return new SearchResponse([.. page.Select(hit => hit with { Record = Narrowed(hit.Record, request.Fields) })], ranked.Count);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<IndexRecord> ScanAsync(ScanRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var remaining = request.Limit ?? long.MaxValue;
        if (remaining <= 0)
        {
            yield break;
        }

        if (request.OrderBy.Count == 0)
        {
            await foreach (var (_, record) in MatchingAsync(layout, request.Scope, request.Filter, request.IncludeUnavailable, request.Fields, cancellationToken, request.BatchSize).ConfigureAwait(false))
            {
                yield return Narrowed(record, request.Fields);
                if (--remaining == 0)
                {
                    yield break;
                }
            }

            yield break;
        }

        // Qdrant orders a scroll by one numeric field only: the records of the scan are read and ordered here.
        provider.Require(SearchCapabilities.OrderedScan);
        var records = new List<IndexRecord>();
        await foreach (var (_, record) in MatchingAsync(layout, request.Scope, request.Filter, request.IncludeUnavailable, request.Fields.IncludeVectors ? FieldSelection.All : FieldSelection.Default, cancellationToken, request.BatchSize).ConfigureAwait(false))
        {
            records.Add(record);
            if (records.Count > provider.Options.MaximumOrderedScan)
            {
                throw new PermanentPortException(
                    $"An ordered scan of more than {provider.Options.MaximumOrderedScan} records is refused: narrow it with a filter, or raise Prism:Rag:Plugins:Catalogue:search.qdrant:MaximumOrderedScan.");
            }
        }

        records.Sort(new RecordOrder(request.OrderBy));
        foreach (var record in records.Take((int)Math.Min(remaining, int.MaxValue)))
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

        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var translated = QdrantFilterTranslator.Translate(request.Filter);
        var indexed = request.Field switch
        {
            IndexFields.Id or IndexFields.DatasetId or IndexFields.DocumentId or IndexFields.Generation => true,
            _ => layout.Find(request.Field)?.Type is FieldType.Keyword or FieldType.Integer or FieldType.Boolean,
        };

        IEnumerable<(FilterValue Value, long Count)> counted;
        if (indexed && translated.IsExact)
        {
            var conditions = Combined(request.Scope, request.IncludeUnavailable, translated);

            // A few buckets more than asked for, so that buckets of equal counts are cut in a stable order.
            var response = await QdrantSearchIndexProvider.CallAsync(
                () => provider.Client.FacetAsync(Collection, request.Field, conditions, (ulong)request.MaximumBuckets + 64, exact: true, cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(false);
            counted = response.Hits.Select(hit => (Value(request.Field, hit.Value), (long)hit.Count)).Where(bucket => bucket.Item1 is not null).Select(bucket => (bucket.Item1!.Value, bucket.Item2));
        }
        else
        {
            var counts = new Dictionary<string, (FilterValue Value, long Count)>(StringComparer.Ordinal);
            await foreach (var (_, record) in MatchingAsync(layout, request.Scope, request.Filter, request.IncludeUnavailable, FieldSelection.Default, cancellationToken).ConfigureAwait(false))
            {
                foreach (var value in RecordFilter.Values(record, request.Field).Select(PayloadCodec.ToFilterValue).OfType<FilterValue>().DistinctBy(value => value.ToString()))
                {
                    var key = value.ToString();
                    counts[key] = (value, counts.GetValueOrDefault(key).Count + 1);
                }
            }

            counted = counts.Values;
        }

        return [.. counted
            .OrderByDescending(bucket => bucket.Count)
            .ThenBy(bucket => bucket.Value.ToString(), StringComparer.Ordinal)
            .Take(request.MaximumBuckets)
            .Select(bucket => new FacetBucket(bucket.Value, bucket.Count))];
    }

    /// <summary>
    /// The reference fusion, as the kit defines it. Weighted sum: each leg scaled to 0–1 by its own lowest and highest
    /// score (a leg of equal scores counts as all 1), times its weight, added. Reciprocal rank: the weight of each leg
    /// over the rank constant plus the rank in that leg, counted from 1.
    /// </summary>
    internal static IReadOnlyList<SearchHit> Fuse(IReadOnlyList<SearchHit> lexical, IReadOnlyList<SearchHit> dense, FusionSpec fusion)
    {
        var totals = new Dictionary<string, (IndexRecord Record, double Score, double? Lexical, double? Dense)>(StringComparer.Ordinal);

        void Add(IReadOnlyList<SearchHit> list, double weight, bool isLexical)
        {
            if (list.Count == 0)
            {
                return;
            }

            var lowest = list.Min(hit => hit.Score);
            var spread = list.Max(hit => hit.Score) - lowest;
            for (var rank = 0; rank < list.Count; rank++)
            {
                var hit = list[rank];
                var part = fusion.Strategy == FusionSpec.ReciprocalRankStrategy
                    ? weight / (fusion.RankConstant + rank + 1)
                    : weight * (spread == 0 ? 1.0 : (hit.Score - lowest) / spread);
                var total = totals.TryGetValue(hit.Record.Id, out var existing) ? existing : (hit.Record, 0.0, null, null);
                totals[hit.Record.Id] = (total.Record, total.Score + part, isLexical ? hit.Score : total.Lexical, isLexical ? total.Dense : hit.Score);
            }
        }

        Add(lexical, fusion.LexicalWeight, isLexical: true);
        Add(dense, fusion.DenseWeight, isLexical: false);
        return [.. totals.Values.Select(total => new SearchHit(total.Record, total.Score) { LexicalScore = total.Lexical, DenseScore = total.Dense })];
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

    // A bucket's value; a scope id in the platform's spelling, as the records read back give it.
    private static FilterValue? Value(string field, FacetValue value) => value.VariantCase switch
    {
        FacetValue.VariantOneofCase.StringValue when PayloadCodec.IsScopeId(field) && Guid.TryParse(value.StringValue, out var id) => PayloadCodec.PlatformId(field, id),
        FacetValue.VariantOneofCase.StringValue => value.StringValue,
        FacetValue.VariantOneofCase.IntegerValue => value.IntegerValue,
        FacetValue.VariantOneofCase.BoolValue => value.BoolValue,
        _ => null,
    };

    // The scope of a call: the workspace, the datasets, and unless asked otherwise only the records that are switched on.
    /// <inheritdoc />
    public async Task<IReadOnlyList<ScopeRecordCount>> CountScopesAsync(TenantId? tenant, CancellationToken cancellationToken)
    {
        // A scroll of the tenant's points, or of every point, reading only the two scope fields of each.
        await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var conditions = tenant is { } only ? new QdrantFilter { Must = { MatchKeyword(IndexFields.TenantId, only.Value) } } : null;
        var selector = new WithPayloadSelector { Include = new PayloadIncludeSelector { Fields = { IndexFields.TenantId, IndexFields.DatasetId } } };
        var counts = new Dictionary<(TenantId Tenant, DatasetId Dataset), long>();
        PointId? offset = null;
        do
        {
            var page = await QdrantSearchIndexProvider.CallAsync(
                () => provider.Client.ScrollAsync(Collection, conditions, 1_000, offset, selector, new WithVectorsSelector { Enable = false }, cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(false);
            foreach (var point in page.Result)
            {
                var key = (new TenantId(point.Payload[IndexFields.TenantId].StringValue), new DatasetId(Guid.Parse(point.Payload[IndexFields.DatasetId].StringValue)));
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }

            offset = page.NextPageOffset;
        }
        while (offset is not null);

        return [.. counts
            .Select(pair => new ScopeRecordCount(pair.Key.Tenant, pair.Key.Dataset, pair.Value))
            .OrderBy(count => count.Tenant.Value, StringComparer.Ordinal)
            .ThenBy(count => count.Dataset.Value)];
    }

    private static QdrantFilter Combined(IndexScope scope, bool includeUnavailable, TranslatedFilter filter)
    {
        var conditions = new QdrantFilter
        {
            Must =
            {
                MatchKeyword(IndexFields.TenantId, scope.Workspace.Value),
                Match(IndexFields.DatasetId, [.. scope.Datasets.Select(dataset => PayloadCodec.Uuid(dataset.Value))]),
            },
        };
        if (!includeUnavailable)
        {
            conditions.MustNot.Add(Match(IndexFields.Available, false));
        }

        conditions.Must.AddRange(filter.Conditions.Must);
        return conditions;
    }

    private static WithPayloadSelector Payload() => new() { Exclude = new PayloadExcludeSelector { Fields = { PayloadCodec.TermsKey } } };

    // What a leg reads of a candidate it need not test: its identity and the fields of the rank features.
    private static WithPayloadSelector Identifying() => new()
    {
        Include = new PayloadIncludeSelector { Fields = { PayloadCodec.IdKey, IndexFields.TenantId, IndexFields.DatasetId, IndexFields.DocumentId, IndexFields.Generation, IndexFields.Priority, IndexFields.TagFeatures } },
    };

    private static WithVectorsSelector Vectors(CollectionLayout layout, FieldSelection fields) =>
        fields.IncludeVectors && layout.Vector is { } vector ? new WithVectorsSelector { Include = new VectorsSelector { Names = { vector.Name } } } : new WithVectorsSelector { Enable = false };

    private static IndexRecord Narrowed(IndexRecord record, FieldSelection fields) =>
        fields.IsEverything ? record : record with { Fields = record.Fields.Where(pair => fields.Fields.Contains(pair.Key, StringComparer.Ordinal)).ToDictionary(StringComparer.Ordinal) };

    private static IndexRecord Record(Google.Protobuf.Collections.MapField<string, Value> payload, VectorsOutput? vectors, CollectionLayout layout, FieldSelection selection)
    {
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in payload)
        {
            if (!PayloadCodec.ScopeFields.Contains(key) && key != PayloadCodec.TermsKey)
            {
                fields[key] = PayloadCodec.Decode(value, layout.Find(key));
            }
        }

        ReadOnlyMemory<float> vector = default;
        if (selection.IncludeVectors && layout.Vector is { } spec && vectors?.Vectors?.Vectors.TryGetValue(spec.Name, out var output) == true)
        {
            vector = output.Dense?.Data.ToArray() ?? default(ReadOnlyMemory<float>);
        }

        return new IndexRecord
        {
            Id = payload.TryGetValue(PayloadCodec.IdKey, out var id) ? id.StringValue : string.Empty,
            Workspace = TenantId.Parse(payload[IndexFields.TenantId].StringValue),
            Dataset = new DatasetId(Guid.Parse(payload[IndexFields.DatasetId].StringValue)),
            Document = payload.TryGetValue(IndexFields.DocumentId, out var document) && Guid.TryParse(document.StringValue, out var documentId) ? new DocumentId(documentId) : null,
            Generation = payload.TryGetValue(IndexFields.Generation, out var generation) ? (int)generation.IntegerValue : 0,
            Fields = fields,
            Vector = vector,
        };
    }

    private PointStruct Point(IndexRecord record, CollectionLayout layout)
    {
        var vectors = new Dictionary<string, Vector>(StringComparer.Ordinal);
        if (!record.Vector.IsEmpty && layout.Vector is { } spec)
        {
            vectors[spec.Name] = record.Vector.ToArray();
        }

        var lexical = provider.Lexical.Encode(record.Fields, layout.TextFields);
        if (!lexical.IsEmpty)
        {
            vectors[CollectionLayout.LexicalVector] = (lexical.Values, lexical.Indices);
        }

        var point = new PointStruct { Id = CollectionLayout.PointId(record.Workspace, record.Id), Vectors = vectors };
        foreach (var (field, value) in record.Fields)
        {
            if (!PayloadCodec.ScopeFields.Contains(field) && field != PayloadCodec.TermsKey)
            {
                point.Payload[field] = PayloadCodec.Encode(value);
            }
        }

        point.Payload[PayloadCodec.IdKey] = record.Id;
        point.Payload[IndexFields.TenantId] = record.Workspace.Value;
        point.Payload[IndexFields.DatasetId] = PayloadCodec.Uuid(record.Dataset.Value);
        if (record.Document is { } document)
        {
            point.Payload[IndexFields.DocumentId] = PayloadCodec.Uuid(document.Value);
        }

        point.Payload[IndexFields.Generation] = record.Generation;
        point.Payload[PayloadCodec.TermsKey] = PayloadCodec.Encode(lexical.Indices.Select(index => (long)index).ToArray());
        return point;
    }

    // The records of a search's page in full, with their vectors when asked for, a batch at a time; a record deleted since
    // its leg found it is left out.
    private async Task<List<SearchHit>> ReadPageAsync(CollectionLayout layout, TenantId workspace, List<SearchHit> hits, FieldSelection fields, CancellationToken cancellationToken)
    {
        var read = new Dictionary<Guid, IndexRecord>();
        foreach (var batch in hits.Chunk(PageReadBatch))
        {
            var ids = batch.Select(hit => (PointId)CollectionLayout.PointId(workspace, hit.Record.Id)).ToList();
            var points = await QdrantSearchIndexProvider.CallAsync(
                () => provider.Client.RetrieveAsync(Collection, ids, Payload(), Vectors(layout, fields), cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(false);
            foreach (var point in points)
            {
                read[Guid.Parse(point.Id.Uuid)] = Record(point.Payload, point.Vectors, layout, fields);
            }
        }

        return [.. hits
            .Select(hit => read.TryGetValue(CollectionLayout.PointId(workspace, hit.Record.Id), out var record) ? hit with { Record = record } : null)
            .OfType<SearchHit>()];
    }

    // The records of a scope that pass a filter, a page at a time, tested again when Qdrant could not run the filter exactly.
    private async IAsyncEnumerable<(Guid Point, IndexRecord Record)> MatchingAsync(
        CollectionLayout layout, IndexScope scope, PortFilter? filter, bool includeUnavailable, FieldSelection fields, [EnumeratorCancellation] CancellationToken cancellationToken, int batchSize = 500)
    {
        var translated = QdrantFilterTranslator.Translate(filter);
        var conditions = Combined(scope, includeUnavailable, translated);
        var limit = (uint)Math.Clamp(batchSize, 1, 10_000);
        PointId? offset = null;
        do
        {
            var page = await QdrantSearchIndexProvider.CallAsync(
                () => provider.Client.ScrollAsync(Collection, conditions, limit, offset, Payload(), Vectors(layout, fields), cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(false);
            foreach (var point in page.Result)
            {
                var record = Record(point.Payload, point.Vectors, layout, fields);
                if (translated.IsExact || RecordFilter.Matches(filter, record))
                {
                    yield return (Guid.Parse(point.Id.Uuid), record);
                }
            }

            offset = page.NextPageOffset;
        }
        while (offset is not null);
    }

    // The best matches of the lexical leg: a weighted sparse vector of the terms over the fields searched, the share of
    // terms a record must match as conditions on its terms, and each phrase tested on the records that hold its terms.
    private async Task<IReadOnlyList<SearchHit>> LexicalAsync(Leg leg, LexicalQuery query, CancellationToken cancellationToken)
    {
        var encoder = provider.Lexical;
        var fields = (query.Fields.Count > 0 ? query.Fields : [new FieldBoost(IndexFields.Text)])
            .Where(field => leg.Layout.IsText(field.Field)).DistinctBy(field => field.Field, StringComparer.Ordinal).ToList();
        var terms = query.Terms.Where(term => !string.IsNullOrWhiteSpace(term.Text)).ToList();
        if (terms.Count == 0 && query.Phrases.Count == 0 && query.RawText is { } raw)
        {
            terms = [.. LexicalEncoder.Words(raw).Select(word => new WeightedTerm(word))];
        }

        var phrases = query.Phrases.Select(phrase => phrase with { Terms = [.. phrase.Terms.Where(term => !string.IsNullOrWhiteSpace(term))] }).Where(phrase => phrase.Terms.Count > 0).ToList();
        if (fields.Count == 0 || (terms.Count == 0 && phrases.Count == 0))
        {
            return [];
        }

        var encoded = terms.Select(term => encoder.Term(term.Text, term.Weight, fields)).Where(term => term.Entries.Count > 0).ToList();
        var required = terms.Count == 0 ? 0 : Math.Max(1, (int)Math.Ceiling(query.MinimumShouldMatch * terms.Count));
        List<(Guid Point, SearchHit Hit)>? termHits = null;
        if (terms.Count > 0)
        {
            if (encoded.Count < required)
            {
                return [];
            }

            var conditions = leg.Conditions.Clone();
            Func<IndexRecord, bool>? enough = null;
            if (required > 1 && Combinations(encoded.Count, required, MaximumMinShouldCombinations) <= MaximumMinShouldCombinations)
            {
                var minimum = new MinShould { MinCount = (ulong)required };
                minimum.Conditions.AddRange(encoded.Select(TermCondition));
                conditions.MinShould = minimum;
            }
            else if (required > 1)
            {
                // Qdrant plans a min_should through every combination of its conditions: 30 terms of which 9 must match
                // are 14 million combinations, and the server ran out of memory planning one (D-R1-94). Past the bound
                // Qdrant is asked for the records with any of the terms, and those with too few are passed over here.
                conditions.Must.Add(Match(PayloadCodec.TermsKey, [.. encoded.SelectMany(term => term.Entries).Select(entry => (long)entry.Index).Distinct()]));
                enough = record => encoder.Matched(record, encoded, fields) >= required;
            }

            termHits = await QueryAsync(leg, conditions, Sparse(encoded.SelectMany(term => term.Entries)), CollectionLayout.LexicalVector, query.K, null, enough, cancellationToken).ConfigureAwait(false);
        }

        var phraseScores = new Dictionary<string, (SearchHit Hit, double Score)>(StringComparer.Ordinal);
        foreach (var phrase in phrases)
        {
            var parts = phrase.Terms.Select(term => encoder.Term(term, phrase.Weight, fields)).ToList();
            if (parts.Any(part => part.Entries.Count == 0))
            {
                continue;
            }

            var conditions = leg.Conditions.Clone();
            conditions.Must.AddRange(parts.Select(TermCondition));
            if (termHits is not null)
            {
                // With terms, a phrase only adds to the score of a record the terms found.
                if (termHits.Count == 0)
                {
                    break;
                }

                conditions.Must.Add(HasId([.. termHits.Select(hit => hit.Point)]));
            }

            var limit = termHits?.Count ?? query.K;
            var found = await QueryAsync(leg, conditions, Sparse(parts.SelectMany(part => part.Entries)), CollectionLayout.LexicalVector, limit, null, record => encoder.HasPhrase(record, phrase, fields), cancellationToken).ConfigureAwait(false);
            foreach (var (_, hit) in found)
            {
                var sum = phraseScores.TryGetValue(hit.Record.Id, out var existing) ? existing.Score : 0;
                phraseScores[hit.Record.Id] = (hit, sum + hit.Score);
            }
        }

        var hits = termHits is not null
            ? termHits.Select(item => item.Hit with { Score = item.Hit.Score + (phraseScores.TryGetValue(item.Hit.Record.Id, out var phrase) ? phrase.Score : 0) })
            : phraseScores.Values.Select(item => item.Hit with { Score = item.Score });
        return [.. hits.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Record.Id, StringComparer.Ordinal).Take(query.K)];
    }

    // The nearest neighbours of the dense leg, a few more fetched than asked for so that equal scores are cut by id.
    private async Task<IReadOnlyList<SearchHit>> DenseAsync(Leg leg, DenseQuery query, CancellationToken cancellationToken)
    {
        var vector = leg.Layout.Vector ?? throw new PermanentPortException($"The collection '{name}' has no vector to search.");
        if (query.Vector.Length != vector.Dimensions)
        {
            throw new PermanentPortException($"The query vector has {query.Vector.Length} dimensions; the collection '{name}' holds vectors of {vector.Dimensions}.");
        }

        // Qdrant scores a Euclidean neighbour by its distance; the port wants a similarity, higher nearer: its negation.
        var euclidean = vector.Metric == VectorMetric.Euclidean;
        float? threshold = query.MinimumSimilarity is { } floor ? (float)(euclidean ? -floor : floor) : null;
        var hits = await QueryAsync(leg, leg.Conditions, query.Vector.ToArray(), vector.Name, query.K + DenseSlack, threshold, null, cancellationToken).ConfigureAwait(false);
        return [.. hits.Select(item => euclidean ? item.Hit with { Score = -item.Hit.Score } : item.Hit)
            .OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Record.Id, StringComparer.Ordinal).Take(query.K)];
    }

    // One leg's query; with a filter or a phrase Qdrant could not test, pages are read until enough records pass. A leg
    // reads no vectors, and the payload only when it tests the records here: otherwise only what identifies a record and
    // what the rank features read, so that its answer stays small whatever the records hold (found by WP-10.4, whose
    // legs of 1,024 candidates with their vectors and payloads went past the gRPC client's message limit). The page of
    // the search is read in full afterwards.
    private async Task<List<(Guid Point, SearchHit Hit)>> QueryAsync(
        Leg leg, QdrantFilter conditions, Query query, string vector, int needed, float? threshold, Func<IndexRecord, bool>? test, CancellationToken cancellationToken)
    {
        var retest = leg.Residual is not null || test is not null;
        var pageSize = retest ? Math.Clamp(needed * 2, 64, RetestPage) : needed;
        var parameters = new SearchParams { HnswEf = (ulong)Math.Max(provider.Options.HnswEf, needed) };
        var found = new List<(Guid, SearchHit)>();
        for (var offset = 0; ; offset += pageSize)
        {
            var points = await QdrantSearchIndexProvider.CallAsync(
                () => provider.Client.QueryAsync(
                    Collection,
                    query,
                    usingVector: vector,
                    filter: conditions,
                    scoreThreshold: threshold,
                    searchParams: parameters,
                    offset: (ulong)offset,
                    limit: (ulong)pageSize,
                    payloadSelector: retest ? Payload() : Identifying(),
                    vectorsSelector: new WithVectorsSelector { Enable = false },
                    cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(false);
            foreach (var point in points)
            {
                var record = Record(point.Payload, null, leg.Layout, FieldSelection.Default);
                if (RecordFilter.Matches(leg.Residual, record) && (test is null || test(record)))
                {
                    found.Add((Guid.Parse(point.Id.Uuid), new SearchHit(record, point.Score)));
                }
            }

            if (!retest || found.Count >= needed || points.Count < pageSize || offset + pageSize >= MaximumRetested)
            {
                return found.Count > needed ? found[..needed] : found;
            }
        }
    }

    /// <summary>
    /// The number of ways to choose <paramref name="k"/> of <paramref name="n"/>, or a number past
    /// <paramref name="limit"/> as soon as it passes it, so that it never overflows.
    /// </summary>
    internal static long Combinations(int n, int k, long limit)
    {
        k = Math.Min(k, n - k);
        long result = 1;
        for (var i = 1; i <= k && result <= limit; i++)
        {
            // C(n - k + i, i) from C(n - k + i - 1, i - 1): exact at every step.
            result = result * (n - k + i) / i;
        }

        return k < 0 ? 0 : result;
    }

    private static Condition TermCondition(EncodedTerm term) => Match(PayloadCodec.TermsKey, [.. term.Entries.Select(entry => (long)entry.Index).Distinct()]);

    private static Query Sparse(IEnumerable<(uint Index, float Value)> entries)
    {
        var merged = entries.GroupBy(entry => entry.Index).Select(group => (Index: group.Key, Value: group.Sum(entry => entry.Value))).OrderBy(entry => entry.Index).ToList();
        return (merged.Select(entry => entry.Value).ToArray(), merged.Select(entry => entry.Index).ToArray());
    }

    private void RequireCapabilities(SearchRequest request)
    {
        var legs = 0;
        if (request.Lexical is not null)
        {
            provider.Require(SearchCapabilities.Lexical);
            legs++;
        }

        if (request.Dense is { } dense)
        {
            provider.Require(SearchCapabilities.Dense);
            if (dense.Field != IndexFields.Vector)
            {
                provider.Require(SearchCapabilities.MultiVector);
            }

            legs++;
        }

        if (request.Sparse is not null)
        {
            provider.Require(SearchCapabilities.Sparse);
        }

        if (legs > 1)
        {
            provider.Require(SearchCapabilities.ServerSideFusion);
        }

        if (request.RankFeatures is not null)
        {
            provider.Require(SearchCapabilities.RankFeatures);
        }

        if (request.Regex is not null)
        {
            provider.Require(SearchCapabilities.Regex);
        }

        if (request.Highlight is not null)
        {
            provider.Require(SearchCapabilities.Highlight);
        }
    }

    /// <summary>What every leg of a search shares: the collection, the conditions, and what Qdrant could not test.</summary>
    private sealed record Leg(CollectionLayout Layout, QdrantFilter Conditions, PortFilter? Residual);

    /// <summary>The order of a scan: each field in turn, a missing value after the others ascending and before them descending, then the id.</summary>
    private sealed class RecordOrder(IReadOnlyList<SortField> fields) : IComparer<IndexRecord>
    {
        public int Compare(IndexRecord? x, IndexRecord? y)
        {
            ArgumentNullException.ThrowIfNull(x);
            ArgumentNullException.ThrowIfNull(y);
            foreach (var field in fields)
            {
                var left = RecordFilter.Values(x, field.Field).FirstOrDefault();
                var right = RecordFilter.Values(y, field.Field).FirstOrDefault();
                var compared = (left, right) switch
                {
                    (null, null) => 0,
                    (null, _) => 1,
                    (_, null) => -1,
                    _ => RecordFilter.Compare(left, right) ?? string.CompareOrdinal(left.ToString(), right.ToString()),
                };
                if (compared != 0)
                {
                    return field.Descending ? -compared : compared;
                }
            }

            return string.CompareOrdinal(x.Id, y.Id);
        }
    }
}
