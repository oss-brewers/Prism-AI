using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.AzureAISearch;

/// <summary>
/// The records of one collection. Every call names the workspace and the datasets of its scope in its filter, and every
/// record read back is checked against the scope, so that a call cannot reach another workspace even through a filter.
/// </summary>
internal sealed class AzureSearchIndex(AzureSearchIndexProvider provider, CollectionName name) : ISearchIndex
{
    /// <summary>How many more neighbours than asked for a dense leg fetches, so that ties are broken by id.</summary>
    public const int DenseSlack = 32;

    /// <summary>The most records the service skips: an ordered scan reads no further.</summary>
    public const int MaximumSkip = 100_000;

    private string Path => provider.IndexPath(name);

    // The values of a keyword field and the records of each, under a filter, as a facet of the service counts them.
    private async Task<List<(string Value, long Count)>> FacetCountsAsync(string? filter, string field, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["search"] = "*",
            ["facets"] = new JsonArray { $"{field},count:{MaximumScopeFacets.ToString(CultureInfo.InvariantCulture)}" },
            ["top"] = 0,
            ["count"] = false,
        };
        if (filter is not null)
        {
            body["filter"] = filter;
        }

        var answer = await provider.Transport.SendAsync(HttpMethod.Post, $"{Path}/docs/search", body, cancellationToken).ConfigureAwait(false);
        return [.. (answer?["@search.facets"]?[field]?.AsArray().OfType<JsonObject>() ?? [])
            .Select(bucket => (Value: bucket["value"]?.GetValue<string>() ?? string.Empty, Count: bucket["count"]?.GetValue<long>() ?? 0))
            .Where(bucket => bucket.Value.Length > 0)];
    }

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
        var documents = new List<JsonObject>(records.Count);
        foreach (var record in records)
        {
            if (string.IsNullOrEmpty(record.Id) || record.Workspace.IsEmpty || record.Dataset.IsEmpty)
            {
                throw new PermanentPortException("A record needs an id, a workspace and a dataset.");
            }

            if (!record.Vector.IsEmpty && record.Vector.Length != dimensions)
            {
                throw new PermanentPortException(
                    $"The record '{record.Id}' has a vector of {record.Vector.Length} dimensions; the collection '{name}' holds vectors of {dimensions?.ToString(CultureInfo.InvariantCulture) ?? "none"}.");
            }

            var document = AzureSearchCodec.Document(record, layout);
            document["@search.action"] = "upload";
            documents.Add(document);
        }

        await IndexAsync(documents, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<long> DeleteAsync(IndexScope scope, Filter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(filter);
        var keys = new List<JsonObject>();
        await foreach (var key in KeysAsync(scope, filter, cancellationToken).ConfigureAwait(false))
        {
            keys.Add(new JsonObject { ["@search.action"] = "delete", [AzureSearchLayout.KeyField] = key });
        }

        await IndexAsync(keys, cancellationToken).ConfigureAwait(false);
        return keys.Count;
    }

    /// <inheritdoc />
    public async Task<long> PatchAsync(IndexScope scope, Filter filter, RecordPatch patch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(patch);
        provider.Require(SearchCapabilities.PartialUpdate);
        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var changed = patch.Set.Keys.Concat(patch.Remove).ToList();
        if (changed.FirstOrDefault(field => AzureSearchLayout.ScopeKeywords.Contains(field) || field == IndexFields.Generation || AzureSearchLayout.IsInternal(field) || layout.Find(field)?.Type is FieldType.DenseVector) is { } fixedField)
        {
            throw new PermanentPortException($"The field '{fixedField}' cannot be patched; write the record again instead.");
        }

        // A merge sets the fields it names and leaves the others: a removed field is set to null, a JSON field's leaves
        // are written again with it.
        var actions = new List<JsonObject>();
        await foreach (var key in KeysAsync(scope, filter, cancellationToken).ConfigureAwait(false))
        {
            var fields = new Dictionary<string, object?>(patch.Set, StringComparer.Ordinal);
            foreach (var field in patch.Remove)
            {
                fields[field] = null;
            }

            var document = AzureSearchCodec.Document(new IndexRecord { Id = "patch", Workspace = scope.Workspace, Dataset = scope.Datasets[0], Fields = fields }, layout);
            foreach (var scopeField in AzureSearchLayout.ScopeKeywords.Append(IndexFields.Generation))
            {
                document.Remove(scopeField);
            }

            document[AzureSearchLayout.KeyField] = key;
            document["@search.action"] = "merge";
            actions.Add(document);
        }

        await IndexAsync(actions, cancellationToken).ConfigureAwait(false);
        return actions.Count;
    }

    /// <inheritdoc />
    public async Task<IndexRecord?> GetAsync(IndexScope scope, string recordId, FieldSelection fields, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(recordId);
        ArgumentNullException.ThrowIfNull(fields);
        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var key = AzureSearchCodec.Key(scope.Workspace, recordId);
        var answer = await provider.Transport.SendAsync(
            HttpMethod.Get,
            $"{Path}/docs/{Uri.EscapeDataString(key)}?$select={Uri.EscapeDataString(Select(layout, fields.IncludeVectors))}",
            null,
            cancellationToken,
            missingIsNull: true).ConfigureAwait(false);
        if (answer is not JsonObject document)
        {
            return null;
        }

        var record = AzureSearchCodec.Record(document, layout, fields.IncludeVectors);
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
        if (request.Lexical is not null && request.Dense is not null && request.Fusion.Strategy is not (FusionSpec.WeightedSumStrategy or FusionSpec.ReciprocalRankStrategy))
        {
            throw new CapabilityNotSupportedException(provider.Key, $"fusion strategy '{request.Fusion.Strategy}'");
        }

        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var filter = AzureFilterTranslator.Scope(request.Scope, request.IncludeUnavailable, request.Filter, layout);

        // Each leg is a search of its own; both are sent at once.
        Task<IReadOnlyList<SearchHit>>? lexicalLeg = null;
        Task<IReadOnlyList<SearchHit>>? denseLeg = null;
        if (request.Lexical is { } lexical)
        {
            lexicalLeg = LexicalAsync(lexical, request.Highlight, filter, request.Scope, layout, cancellationToken);
        }

        if (request.Dense is { } dense)
        {
            denseLeg = DenseAsync(dense, filter, request.Scope, layout, cancellationToken);
        }

        var lexicalHits = lexicalLeg is null ? null : await lexicalLeg.ConfigureAwait(false);
        var denseHits = denseLeg is null ? null : await denseLeg.ConfigureAwait(false);

        List<SearchHit> candidates;
        if (lexicalHits is not null && denseHits is not null)
        {
            var highlighted = lexicalHits.ToDictionary(hit => hit.Record.Id, hit => hit.Highlights, StringComparer.Ordinal);
            candidates = [.. Fuse(lexicalHits, denseHits, request.Fusion).Select(hit => highlighted.TryGetValue(hit.Record.Id, out var fragments) ? hit with { Highlights = fragments } : hit)];
        }
        else if (lexicalHits is not null)
        {
            candidates = [.. lexicalHits.Select(hit => hit with { LexicalScore = hit.Score })];
        }
        else
        {
            candidates = [.. denseHits!.Select(hit => hit with { DenseScore = hit.Score })];
        }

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
        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        if (request.OrderBy.Count > 0)
        {
            provider.Require(SearchCapabilities.OrderedScan);
        }

        var order = OrderBy(request.OrderBy, layout);
        var scope = AzureFilterTranslator.Scope(request.Scope, request.IncludeUnavailable, request.Filter, layout);
        var select = Select(layout, request.Fields.IncludeVectors);
        var remaining = request.Limit ?? long.MaxValue;
        var batch = Math.Clamp(request.BatchSize, 1, 1000);
        var skip = 0;
        string? after = null;
        while (remaining > 0)
        {
            // Without an order, the records are walked by key, each page after the last key of the one before; in a given
            // order, a page is skipped to, which the service allows up to its limit.
            var size = (int)Math.Min(batch, remaining);
            var body = new JsonObject
            {
                ["search"] = "*",
                ["filter"] = after is null ? scope : $"({scope}) and {AzureSearchLayout.KeyField} gt {AzureFilterTranslator.Quote(after)}",
                ["orderby"] = order,
                ["select"] = select,
                ["top"] = size,
                ["count"] = false,
            };
            if (request.OrderBy.Count > 0)
            {
                if (skip + size > MaximumSkip)
                {
                    throw new PermanentPortException($"An ordered scan of Azure AI Search reads at most {MaximumSkip} records; narrow the filter or scan without an order.");
                }

                body["skip"] = skip;
            }

            var answer = await provider.Transport.SendAsync(HttpMethod.Post, $"{Path}/docs/search", body, cancellationToken).ConfigureAwait(false);
            var documents = answer?["value"]?.AsArray().OfType<JsonObject>().ToList() ?? [];
            foreach (var document in documents)
            {
                var record = AzureSearchCodec.Record(document, layout, request.Fields.IncludeVectors);
                if (InScope(record, request.Scope))
                {
                    yield return Narrowed(record, request.Fields);
                    remaining--;
                }
            }

            if (documents.Count < size)
            {
                yield break;
            }

            skip += documents.Count;
            if (request.OrderBy.Count == 0)
            {
                after = documents[^1][AzureSearchLayout.KeyField]?.GetValue<string>()
                    ?? throw new PermanentPortException($"Azure AI Search returned a record without its '{AzureSearchLayout.KeyField}'.");
            }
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
        var spec = layout.Find(request.Field);
        if (spec?.Type is null or FieldType.Text or FieldType.Json or FieldType.DenseVector or FieldType.SparseVector)
        {
            throw new PermanentPortException($"Records cannot be counted by '{request.Field}': count them by a keyword, number, truth value or instant field.");
        }

        var answer = await provider.Transport.SendAsync(
            HttpMethod.Post,
            $"{Path}/docs/search",
            new JsonObject
            {
                ["search"] = "*",
                ["filter"] = AzureFilterTranslator.Scope(request.Scope, request.IncludeUnavailable, request.Filter, layout),
                ["facets"] = new JsonArray { $"{request.Field},count:{request.MaximumBuckets.ToString(CultureInfo.InvariantCulture)},sort:count" },
                ["top"] = 0,
                ["count"] = false,
            },
            cancellationToken).ConfigureAwait(false);

        var buckets = new List<FacetBucket>();
        foreach (var bucket in answer?["@search.facets"]?[request.Field]?.AsArray().OfType<JsonObject>() ?? [])
        {
            if (Bucket(bucket["value"], spec) is { } value)
            {
                buckets.Add(new FacetBucket(value, bucket["count"]?.GetValue<long>() ?? 0));
            }
        }

        return [.. buckets.OrderByDescending(bucket => bucket.Count).ThenBy(bucket => bucket.Value.ToString(), StringComparer.Ordinal).Take(request.MaximumBuckets)];
    }

    /// <summary>The most tenants, and datasets of a tenant, one census reads: the count of the facets it asks for.</summary>
    internal const int MaximumScopeFacets = 10_000;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ScopeRecordCount>> CountScopesAsync(TenantId? tenant, CancellationToken cancellationToken)
    {
        // The tenants by a facet of the tenant field, then each tenant's datasets by a facet of the dataset field.
        await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string> tenants = tenant is { } only ? [only.Value] : [.. (await FacetCountsAsync(null, IndexFields.TenantId, cancellationToken).ConfigureAwait(false)).Select(bucket => bucket.Value)];
        var counts = new List<ScopeRecordCount>();
        foreach (var named in tenants)
        {
            foreach (var (value, count) in await FacetCountsAsync($"{IndexFields.TenantId} eq {AzureFilterTranslator.Quote(named)}", IndexFields.DatasetId, cancellationToken).ConfigureAwait(false))
            {
                if (count > 0 && DatasetId.TryParse(value, out var dataset))
                {
                    counts.Add(new ScopeRecordCount(new TenantId(named), dataset, count));
                }
            }
        }

        return [.. counts.OrderBy(count => count.Tenant.Value, StringComparer.Ordinal).ThenBy(count => count.Dataset.Value)];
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

    /// <summary>The similarity the port reports, from the vector the service returned: cosine, the dot product, or the negated Euclidean distance.</summary>
    internal static double Similarity(ReadOnlySpan<float> query, ReadOnlySpan<float> vector, VectorMetric metric)
    {
        double dot = 0, queryNorm = 0, vectorNorm = 0, squared = 0;
        for (var index = 0; index < query.Length && index < vector.Length; index++)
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

    /// <summary>The fields a read selects: the key, the scope, and the platform's fields, with the vector if asked.</summary>
    internal static string Select(AzureSearchLayout layout, bool withVector) => string.Join(',', new[] { AzureSearchLayout.KeyField, IndexFields.Generation }
        .Concat(AzureSearchLayout.ScopeKeywords)
        .Concat(layout.Fields.Where(field => withVector || field.Type != FieldType.DenseVector).Select(field => field.Name).Order(StringComparer.Ordinal)));

    /// <summary>The order of a scan: the fields given, then the key, so that the order is total.</summary>
    /// <exception cref="PermanentPortException">A field cannot be sorted by.</exception>
    internal static string OrderBy(IReadOnlyList<SortField> fields, AzureSearchLayout layout)
    {
        var order = new List<string>();
        foreach (var field in fields)
        {
            if (layout.Find(field.Field) is not { IsArray: false, Type: FieldType.Keyword or FieldType.Integer or FieldType.Float or FieldType.Boolean or FieldType.DateTime })
            {
                throw new PermanentPortException($"A scan cannot be ordered by '{field.Field}': order it by a keyword, number, truth value or instant field of one value.");
            }

            order.Add($"{field.Field} {(field.Descending ? "desc" : "asc")}");
        }

        order.Add($"{AzureSearchLayout.KeyField} asc");
        return string.Join(", ", order);
    }

    private static double Number(object? value) => value switch
    {
        long integer => integer,
        double number => number,
        int integer => integer,
        _ => 0,
    };

    private static bool InScope(IndexRecord record, IndexScope scope) => record.Workspace == scope.Workspace && scope.Datasets.Contains(record.Dataset);

    private static IndexRecord Narrowed(IndexRecord record, FieldSelection fields) =>
        fields.IsEverything ? record : record with { Fields = record.Fields.Where(pair => fields.Fields.Contains(pair.Key, StringComparer.Ordinal)).ToDictionary(StringComparer.Ordinal) };

    // A bucket's value, typed by the field.
    private static FilterValue? Bucket(JsonNode? value, FieldSpec spec)
    {
        if (value is not JsonValue scalar)
        {
            return null;
        }

        return scalar.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when spec.Type == FieldType.Float => scalar.GetValue<double>(),
            JsonValueKind.Number => (long)scalar.GetValue<double>(),
            JsonValueKind.String when spec.Type == FieldType.DateTime && AzureSearchCodec.TryInstant(scalar.GetValue<string>(), out var instant) => instant,
            JsonValueKind.String => scalar.GetValue<string>(),
            _ => null,
        };
    }

    private async Task<IReadOnlyList<SearchHit>> LexicalAsync(LexicalQuery lexical, HighlightSpec? highlight, string filter, IndexScope scope, AzureSearchLayout layout, CancellationToken cancellationToken)
    {
        if (AzureLexicalQuery.Build(lexical, layout) is not { } query)
        {
            return [];
        }

        var body = new JsonObject
        {
            ["search"] = query.Search,
            ["queryType"] = "full",
            ["searchMode"] = "any",
            ["searchFields"] = string.Join(',', query.Fields),
            ["filter"] = filter,
            ["select"] = Select(layout, withVector: true),
            ["top"] = lexical.K,
            ["count"] = false,
        };
        if (highlight is not null)
        {
            var fields = highlight.Fields.Where(field => layout.Find(field)?.Type is FieldType.Text or FieldType.Keyword).ToList();
            if (fields.Count > 0)
            {
                body["highlight"] = string.Join(',', fields);
                body["highlightPreTag"] = highlight.PreTag;
                body["highlightPostTag"] = highlight.PostTag;
            }
        }

        var answer = await provider.Transport.SendAsync(HttpMethod.Post, $"{Path}/docs/search", body, cancellationToken).ConfigureAwait(false);
        var hits = new List<SearchHit>();
        foreach (var document in answer?["value"]?.AsArray().OfType<JsonObject>() ?? [])
        {
            var record = AzureSearchCodec.Record(document, layout, withVector: true);
            if (InScope(record, scope))
            {
                hits.Add(new SearchHit(record, document["@search.score"]?.GetValue<double>() ?? 0) { Highlights = Fragments(document["@search.highlights"] as JsonObject, highlight) });
            }
        }

        return [.. hits.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Record.Id, StringComparer.Ordinal)];
    }

    private async Task<IReadOnlyList<SearchHit>> DenseAsync(DenseQuery dense, string filter, IndexScope scope, AzureSearchLayout layout, CancellationToken cancellationToken)
    {
        var vector = layout.Vector ?? throw new PermanentPortException($"The collection '{name}' has no vector to search.");
        if (dense.Vector.Length != vector.Dimensions)
        {
            throw new PermanentPortException($"The query vector has {dense.Vector.Length} dimensions; the collection '{name}' holds vectors of {vector.Dimensions}.");
        }

        var values = new JsonArray();
        foreach (var value in dense.Vector.Span)
        {
            values.Add(value);
        }

        // The service scores a neighbour on a scale of its own; the vector is read back and the similarity measured here.
        var k = dense.K + DenseSlack;
        var body = new JsonObject
        {
            ["vectorQueries"] = new JsonArray
            {
                new JsonObject { ["kind"] = "vector", ["vector"] = values, ["fields"] = vector.Name, ["k"] = k, ["exhaustive"] = provider.Options.Exhaustive },
            },
            ["vectorFilterMode"] = "preFilter",
            ["filter"] = filter,
            ["select"] = Select(layout, withVector: true),
            ["top"] = k,
            ["count"] = false,
        };

        var answer = await provider.Transport.SendAsync(HttpMethod.Post, $"{Path}/docs/search", body, cancellationToken).ConfigureAwait(false);
        var metric = vector.Metric ?? VectorMetric.Cosine;
        var hits = new List<SearchHit>();
        foreach (var document in answer?["value"]?.AsArray().OfType<JsonObject>() ?? [])
        {
            var record = AzureSearchCodec.Record(document, layout, withVector: true);
            var similarity = Similarity(dense.Vector.Span, record.Vector.Span, metric);
            if (InScope(record, scope) && (dense.MinimumSimilarity is not { } floor || similarity >= floor))
            {
                hits.Add(new SearchHit(record, similarity));
            }
        }

        return [.. hits.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Record.Id, StringComparer.Ordinal).Take(dense.K)];
    }

    private static Dictionary<string, IReadOnlyList<string>> Fragments(JsonObject? highlights, HighlightSpec? spec)
    {
        var fragments = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (highlights is null || spec is null)
        {
            return fragments;
        }

        foreach (var (field, list) in highlights)
        {
            if (list is JsonArray items)
            {
                fragments[field] = [.. items.Select(item => item?.GetValue<string>() ?? string.Empty).Take(spec.MaximumFragments)];
            }
        }

        return fragments;
    }

    private async IAsyncEnumerable<string> KeysAsync(IndexScope scope, Filter filter, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var selection = AzureFilterTranslator.Scope(scope, includeUnavailable: true, filter, layout);
        string? after = null;
        while (true)
        {
            var answer = await provider.Transport.SendAsync(
                HttpMethod.Post,
                $"{Path}/docs/search",
                new JsonObject
                {
                    ["search"] = "*",
                    ["filter"] = after is null ? selection : $"({selection}) and {AzureSearchLayout.KeyField} gt {AzureFilterTranslator.Quote(after)}",
                    ["orderby"] = $"{AzureSearchLayout.KeyField} asc",
                    ["select"] = AzureSearchLayout.KeyField,
                    ["top"] = 1000,
                    ["count"] = false,
                },
                cancellationToken).ConfigureAwait(false);
            var keys = answer?["value"]?.AsArray().Select(document => document?[AzureSearchLayout.KeyField]?.GetValue<string>()).OfType<string>().ToList() ?? [];
            foreach (var key in keys)
            {
                yield return key;
            }

            if (keys.Count < 1000)
            {
                yield break;
            }

            after = keys[^1];
        }
    }

    private async Task IndexAsync(List<JsonObject> actions, CancellationToken cancellationToken)
    {
        if (actions.Count == 0)
        {
            return;
        }

        foreach (var batch in actions.Chunk(Math.Clamp(provider.Options.WriteBatch, 1, 1000)))
        {
            var values = new JsonArray();
            foreach (var action in batch)
            {
                values.Add(action);
            }

            var answer = await provider.Transport.SendAsync(HttpMethod.Post, $"{Path}/docs/index", new JsonObject { ["value"] = values }, cancellationToken).ConfigureAwait(false);
            if (answer?["value"]?.AsArray().OfType<JsonObject>().FirstOrDefault(result => result["status"]?.GetValue<bool>() == false) is { } failed)
            {
                throw AzureSearchTransport.Failure(
                    (HttpStatusCode)(failed["statusCode"]?.GetValue<int>() ?? 400),
                    $"the record '{failed["key"]}' was not written: {failed["errorMessage"]}");
            }
        }

        await provider.VisibleAsync(cancellationToken).ConfigureAwait(false);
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
}
