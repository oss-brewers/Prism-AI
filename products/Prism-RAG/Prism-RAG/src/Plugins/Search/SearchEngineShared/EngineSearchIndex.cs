using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.Engines;

/// <summary>
/// The records of one collection. Every call is routed to its workspace and names the workspace and the datasets of its
/// scope in its query, so that a call cannot reach another workspace even through a filter.
/// </summary>
internal sealed class EngineSearchIndex(EngineSearchIndexProvider provider, CollectionName name) : ISearchIndex
{
    /// <summary>How many more neighbours than asked for a dense leg fetches, so that ties are broken by id.</summary>
    public const int DenseSlack = 32;

    private const string PatchScript =
        "for (def entry : params.set.entrySet()) { ctx._source[entry.getKey()] = entry.getValue(); } for (def field : params.remove) { ctx._source.remove(field); }";

    private string Index => provider.IndexName(name);

    private string Path => Uri.EscapeDataString(Index);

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
                    $"The record '{record.Id}' has a vector of {record.Vector.Length} dimensions; the collection '{name}' holds vectors of {dimensions?.ToString(CultureInfo.InvariantCulture) ?? "none"}.");
            }
        }

        var refresh = provider.Options.RefreshOnWrite ? "?refresh=wait_for" : string.Empty;
        foreach (var batch in records.Chunk(Math.Max(1, provider.Options.WriteBatch)))
        {
            var lines = new List<JsonNode>(batch.Length * 2);
            foreach (var record in batch)
            {
                lines.Add(new JsonObject
                {
                    ["index"] = new JsonObject { ["_index"] = Index, ["_id"] = EngineLayout.DocumentId(record.Workspace, record.Id), ["routing"] = record.Workspace.ToString() },
                });
                lines.Add(EngineCodec.Document(record, layout, provider.Languages));
            }

            var answer = await provider.Transport.SendLinesAsync($"_bulk{refresh}", lines, cancellationToken).ConfigureAwait(false);
            if (answer?["errors"]?.GetValue<bool>() == true)
            {
                var failed = answer["items"]!.AsArray().Select(item => item!["index"]!).First(item => item["error"] is not null);
                throw provider.Transport.Failure(
                    (System.Net.HttpStatusCode)failed["status"]!.GetValue<int>(),
                    $"{failed["error"]!["type"]}: {failed["error"]!["reason"]}");
            }
        }
    }

    /// <inheritdoc />
    public async Task<long> DeleteAsync(IndexScope scope, Filter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(filter);
        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var answer = await provider.Transport.SendAsync(
            HttpMethod.Post,
            $"{Path}/_delete_by_query?routing={Routing(scope)}&refresh=true&conflicts=proceed",
            new JsonObject { ["query"] = EngineQueries.Scope(scope, includeUnavailable: true, filter, layout, provider.Languages) },
            cancellationToken).ConfigureAwait(false);
        return Counted(answer, "deleted");
    }

    /// <inheritdoc />
    public async Task<long> PatchAsync(IndexScope scope, Filter filter, RecordPatch patch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(patch);
        provider.Require(SearchCapabilities.PartialUpdate);
        var changed = patch.Set.Keys.Concat(patch.Remove).ToList();
        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        if (changed.FirstOrDefault(field => EngineLayout.ScopeFields.Contains(field) || field.StartsWith(EngineLayout.InternalPrefix, StringComparison.Ordinal) || layout.Find(field)?.Type is FieldType.DenseVector) is { } fixedField)
        {
            throw new PermanentPortException($"The field '{fixedField}' cannot be patched; write the record again instead.");
        }

        // A change to a text field, to the language or to a JSON field changes what the plugin derives from them: the
        // records are read and written again. Any other change is made by the engine where the records lie.
        if (changed.Any(field => layout.IsText(field) || field == IndexFields.Language || layout.Find(field)?.Type == FieldType.Json))
        {
            var rewritten = new List<IndexRecord>();
            await foreach (var record in ScanAsync(new ScanRequest(scope) { Filter = filter, IncludeUnavailable = true, Fields = FieldSelection.All }, cancellationToken).ConfigureAwait(false))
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

        var set = new JsonObject();
        foreach (var (field, value) in patch.Set)
        {
            set[field] = EngineCodec.Node(value);
        }

        var remove = new JsonArray();
        foreach (var field in patch.Remove)
        {
            remove.Add(field);
        }

        var answer = await provider.Transport.SendAsync(
            HttpMethod.Post,
            $"{Path}/_update_by_query?routing={Routing(scope)}&refresh=true&conflicts=proceed",
            new JsonObject
            {
                ["query"] = EngineQueries.Scope(scope, includeUnavailable: true, filter, layout, provider.Languages),
                ["script"] = new JsonObject { ["lang"] = "painless", ["source"] = PatchScript, ["params"] = new JsonObject { ["set"] = set, ["remove"] = remove } },
            },
            cancellationToken).ConfigureAwait(false);
        return Counted(answer, "total");
    }

    /// <inheritdoc />
    public async Task<IndexRecord?> GetAsync(IndexScope scope, string recordId, FieldSelection fields, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(recordId);
        ArgumentNullException.ThrowIfNull(fields);
        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var answer = await provider.Transport.SendAsync(
            HttpMethod.Get,
            $"{Path}/_doc/{Uri.EscapeDataString(EngineLayout.DocumentId(scope.Workspace, recordId))}?routing={Routing(scope)}&_source_excludes={EngineQueries.SourceExcludes(layout, fields.IncludeVectors)}",
            null,
            cancellationToken,
            missingIsNull: true).ConfigureAwait(false);
        if (answer?["found"]?.GetValue<bool>() != true || answer["_source"] is not JsonObject source)
        {
            return null;
        }

        var record = EngineCodec.Record(source, layout, fields.IncludeVectors);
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
        var scope = EngineQueries.Scope(request.Scope, request.IncludeUnavailable, request.Filter, layout, provider.Languages);
        var source = EngineQueries.Source(layout, withVector: request.Fields.IncludeVectors);

        // Each leg is one search of a multi-search: both are answered in one round trip.
        var bodies = new List<(string Leg, JsonObject Body)>();
        if (request.Lexical is { } lexical)
        {
            if (EngineLexical.Query(lexical, layout, provider.Languages) is { } query)
            {
                var body = new JsonObject
                {
                    ["size"] = lexical.K,
                    ["track_total_hits"] = false,
                    ["_source"] = source.DeepClone(),
                    ["query"] = new JsonObject { ["bool"] = new JsonObject { ["must"] = new JsonArray { query }, ["filter"] = new JsonArray { scope.DeepClone() } } },
                };
                if (request.Highlight is { } highlight)
                {
                    body["highlight"] = EngineLexical.Highlight(highlight, layout);
                }

                bodies.Add(("lexical", body));
            }
        }

        DenseQuery? denseQuery = null;
        FieldSpec? vector = null;
        if (request.Dense is { } dense)
        {
            vector = layout.Vector ?? throw new PermanentPortException($"The collection '{name}' has no vector to search.");
            if (dense.Vector.Length != vector.Dimensions)
            {
                throw new PermanentPortException($"The query vector has {dense.Vector.Length} dimensions; the collection '{name}' holds vectors of {vector.Dimensions}.");
            }

            denseQuery = dense;
            var body = new JsonObject { ["size"] = dense.K + DenseSlack, ["track_total_hits"] = false, ["_source"] = source.DeepClone() };
            provider.Dialect.AddNearestNeighbours(body, vector.Name, dense.Vector, dense.K + DenseSlack, scope.DeepClone());
            bodies.Add(("dense", body));
        }

        var answers = await SearchAllAsync(request.Scope, bodies.Select(body => body.Body).ToList(), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<SearchHit>? lexicalHits = request.Lexical is null ? null : [];
        IReadOnlyList<SearchHit>? denseHits = null;
        for (var position = 0; position < bodies.Count; position++)
        {
            var hits = Hits(answers[position], layout, withVector: true).ToList();
            if (bodies[position].Leg == "lexical")
            {
                lexicalHits = [.. hits.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Record.Id, StringComparer.Ordinal)];
            }
            else
            {
                var metric = vector!.Metric ?? VectorMetric.Cosine;
                var floor = denseQuery!.MinimumSimilarity;
                denseHits = [.. hits
                    .Select(hit => hit with { Score = provider.Dialect.Similarity(hit.Score, metric) })
                    .Where(hit => floor is null || hit.Score >= floor.Value)
                    .OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Record.Id, StringComparer.Ordinal)
                    .Take(denseQuery.K)];
            }
        }

        List<SearchHit> candidates;
        if (lexicalHits is not null && denseHits is not null)
        {
            candidates = [.. Fuse(lexicalHits, denseHits, request.Fusion)];
            var highlighted = lexicalHits.ToDictionary(hit => hit.Record.Id, hit => hit.Highlights, StringComparer.Ordinal);
            candidates = [.. candidates.Select(hit => highlighted.TryGetValue(hit.Record.Id, out var fragments) ? hit with { Highlights = fragments } : hit)];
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
        var page = ranked.Skip(request.Offset).Take(request.Limit).Select(hit => hit with { Record = Narrowed(hit.Record, request.Fields) }).ToList();
        return new SearchResponse(page, ranked.Count);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<IndexRecord> ScanAsync(ScanRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var layout = await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var remaining = request.Limit ?? long.MaxValue;
        if (request.OrderBy.Count > 0)
        {
            provider.Require(SearchCapabilities.OrderedScan);
        }

        var sort = EngineQueries.Sort(request.OrderBy, layout);
        var query = EngineQueries.Scope(request.Scope, request.IncludeUnavailable, request.Filter, layout, provider.Languages);
        JsonArray? after = null;
        while (remaining > 0)
        {
            var size = (int)Math.Min(Math.Clamp(request.BatchSize, 1, 10_000), remaining);
            var body = new JsonObject
            {
                ["size"] = size,
                ["track_total_hits"] = false,
                ["query"] = query.DeepClone(),
                ["sort"] = sort.DeepClone(),
                ["_source"] = EngineQueries.Source(layout, request.Fields.IncludeVectors),
            };
            if (after is not null)
            {
                body["search_after"] = after;
            }

            var answer = await provider.Transport.SendAsync(HttpMethod.Post, $"{Path}/_search?routing={Routing(request.Scope)}", body, cancellationToken).ConfigureAwait(false);
            var hits = answer?["hits"]?["hits"]?.AsArray() ?? [];
            foreach (var hit in hits)
            {
                yield return Narrowed(EngineCodec.Record(hit!["_source"]!.AsObject(), layout, request.Fields.IncludeVectors), request.Fields);
                remaining--;
            }

            if (hits.Count < size)
            {
                yield break;
            }

            after = hits[^1]!["sort"]!.AsArray().DeepClone().AsArray();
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
        if (!EngineLayout.ScopeFields.Contains(request.Field) && spec?.Type is null or FieldType.Json or FieldType.DenseVector or FieldType.SparseVector)
        {
            throw new PermanentPortException($"Records cannot be counted by '{request.Field}': count them by a keyword, number, truth value, instant or text field.");
        }

        var answer = await provider.Transport.SendAsync(
            HttpMethod.Post,
            $"{Path}/_search?routing={Routing(request.Scope)}",
            new JsonObject
            {
                ["size"] = 0,
                ["track_total_hits"] = false,
                ["query"] = EngineQueries.Scope(request.Scope, request.IncludeUnavailable, request.Filter, layout, provider.Languages),
                ["aggs"] = new JsonObject
                {
                    ["values"] = new JsonObject
                    {
                        ["terms"] = new JsonObject
                        {
                            ["field"] = request.Field,
                            ["size"] = request.MaximumBuckets,
                            ["order"] = new JsonArray { new JsonObject { ["_count"] = "desc" }, new JsonObject { ["_key"] = "asc" } },
                        },
                    },
                },
            },
            cancellationToken).ConfigureAwait(false);

        var buckets = new List<FacetBucket>();
        foreach (var bucket in answer?["aggregations"]?["values"]?["buckets"]?.AsArray() ?? [])
        {
            if (Bucket(bucket!, spec) is { } value)
            {
                buckets.Add(new FacetBucket(value, bucket!["doc_count"]!.GetValue<long>()));
            }
        }

        return [.. buckets.OrderByDescending(bucket => bucket.Count).ThenBy(bucket => bucket.Value.ToString(), StringComparer.Ordinal)];
    }

    /// <summary>
    /// The reference fusion, as the kit defines it. Weighted sum: each leg scaled to 0–1 by its own lowest and highest
    /// score (a leg of equal scores counts as all 1), times its weight, added. Reciprocal rank: the weight of each leg
    /// over the rank constant plus the rank in that leg, counted from 1. The engines' own fusion is not defined this way
    /// (how a leg of equal scores is normalised, which rank a sum counts from) and keeps single precision, so the plugin
    /// fuses the two legs it fetched in one round trip.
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

    /// <inheritdoc />
    public async Task<IReadOnlyList<ScopeRecordCount>> CountScopesAsync(TenantId? tenant, CancellationToken cancellationToken)
    {
        // A composite aggregation by tenant and dataset, a page of buckets at a time, over one tenant's shard or every shard.
        await provider.LayoutAsync(name, cancellationToken).ConfigureAwait(false);
        var counts = new List<ScopeRecordCount>();
        JsonNode? after = null;
        do
        {
            var composite = new JsonObject
            {
                ["size"] = 1_000,
                ["sources"] = new JsonArray
                {
                    new JsonObject { ["tenant"] = new JsonObject { ["terms"] = new JsonObject { ["field"] = IndexFields.TenantId } } },
                    new JsonObject { ["dataset"] = new JsonObject { ["terms"] = new JsonObject { ["field"] = IndexFields.DatasetId } } },
                },
            };
            if (after is not null)
            {
                composite["after"] = after.DeepClone();
            }

            var answer = await provider.Transport.SendAsync(
                HttpMethod.Post,
                tenant is { } only ? $"{Path}/_search?routing={Uri.EscapeDataString(only.ToString())}" : $"{Path}/_search",
                new JsonObject
                {
                    ["size"] = 0,
                    ["track_total_hits"] = false,
                    ["query"] = tenant is { } named
                        ? new JsonObject { ["term"] = new JsonObject { [IndexFields.TenantId] = named.Value } }
                        : new JsonObject { ["match_all"] = new JsonObject() },
                    ["aggs"] = new JsonObject { ["scopes"] = new JsonObject { ["composite"] = composite } },
                },
                cancellationToken).ConfigureAwait(false);
            var scopes = answer?["aggregations"]?["scopes"];
            foreach (var bucket in scopes?["buckets"]?.AsArray() ?? [])
            {
                var text = bucket!["key"]!["dataset"]!.GetValue<string>();
                var dataset = DatasetId.TryParse(text, out var parsed) ? parsed : new DatasetId(Guid.Parse(text));
                counts.Add(new ScopeRecordCount(TenantId.Parse(bucket["key"]!["tenant"]!.GetValue<string>()), dataset, bucket["doc_count"]!.GetValue<long>()));
            }

            after = scopes?["buckets"]?.AsArray().Count > 0 ? scopes["after_key"] : null;
        }
        while (after is not null);

        return [.. counts.OrderBy(count => count.Tenant.Value, StringComparer.Ordinal).ThenBy(count => count.Dataset.Value)];
    }

    private static string Routing(IndexScope scope) => Uri.EscapeDataString(scope.Workspace.ToString());

    private static long Counted(JsonNode? answer, string property)
    {
        if (answer?["failures"] is JsonArray { Count: > 0 } failures)
        {
            throw new TransientPortException($"Some records could not be changed: {failures[0]?["cause"]?["reason"]}");
        }

        return answer?[property]?.GetValue<long>() ?? 0;
    }

    private static IndexRecord Narrowed(IndexRecord record, FieldSelection fields) =>
        fields.IsEverything ? record : record with { Fields = record.Fields.Where(pair => fields.Fields.Contains(pair.Key, StringComparer.Ordinal)).ToDictionary(StringComparer.Ordinal) };

    private static IEnumerable<SearchHit> Hits(JsonNode answer, EngineLayout layout, bool withVector)
    {
        foreach (var hit in answer["hits"]?["hits"]?.AsArray() ?? [])
        {
            var record = EngineCodec.Record(hit!["_source"]!.AsObject(), layout, withVector);
            yield return new SearchHit(record, hit["_score"]?.GetValue<double>() ?? 0) { Highlights = EngineLexical.Fragments(hit["highlight"] as JsonObject) };
        }
    }

    // A bucket's value, typed by the field: a truth value and an instant from their text, a number as it is.
    private static FilterValue? Bucket(JsonNode bucket, FieldSpec? spec)
    {
        var key = bucket["key"];
        var text = bucket["key_as_string"]?.GetValue<string>();
        return spec?.Type switch
        {
            FieldType.Boolean => text == "true",
            FieldType.DateTime when EngineCodec.TryInstant(text, out var instant) => instant,
            FieldType.Integer => key!.GetValue<long>(),
            FieldType.Float => key!.GetValue<double>(),
            _ => key is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : key?.ToJsonString(),
        };
    }

    private async Task<IReadOnlyList<JsonNode>> SearchAllAsync(IndexScope scope, List<JsonObject> bodies, CancellationToken cancellationToken)
    {
        if (bodies.Count == 0)
        {
            return [];
        }

        var lines = new List<JsonNode>();
        foreach (var body in bodies)
        {
            lines.Add(new JsonObject { ["index"] = Index, ["routing"] = scope.Workspace.ToString() });
            lines.Add(body);
        }

        var answer = await provider.Transport.SendLinesAsync("_msearch", lines, cancellationToken).ConfigureAwait(false);
        var responses = answer?["responses"]?.AsArray() ?? [];
        var results = new List<JsonNode>();
        foreach (var response in responses)
        {
            if (response?["error"] is { } error)
            {
                throw provider.Transport.Failure(
                    (System.Net.HttpStatusCode)(response["status"]?.GetValue<int>() ?? 500),
                    error is JsonObject detail ? $"{detail["type"]}: {detail["reason"]} {detail["root_cause"]?[0]?["reason"]}" : error.ToString());
            }

            results.Add(response!);
        }

        return results;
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
