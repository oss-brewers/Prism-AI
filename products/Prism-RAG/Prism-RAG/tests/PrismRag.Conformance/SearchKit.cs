using System.Text.RegularExpressions;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conformance;

/// <summary>Says which capability a conformance case needs, as a trait, so that a run can be filtered by capability.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequiresCapabilityAttribute(object capability) : Attribute, Xunit.v3.ITraitAttribute
{
    /// <summary>The capability, a member of one of the capability enumerations.</summary>
    public object Capability { get; } = capability;

    /// <inheritdoc />
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() => [new("Capability", Capability.ToString() ?? string.Empty)];
}

/// <summary>The records the search kit works on, in a workspace of their own.</summary>
/// <param name="Workspace">The workspace of the corpus.</param>
/// <param name="Main">The dataset that holds the ranking fixtures.</param>
/// <param name="Invoices">A second dataset, with the records the regular-expression and scan cases use.</param>
/// <param name="Document">The document the records of the main dataset belong to.</param>
/// <param name="OtherWorkspace">Another workspace, which holds a record that must never be seen from the first.</param>
/// <param name="OtherDataset">The dataset of that record.</param>
public sealed record SearchKitCorpus(TenantId Workspace, DatasetId Main, DatasetId Invoices, DocumentId Document, TenantId OtherWorkspace, DatasetId OtherDataset)
{
    /// <summary>The scope of the ranking fixtures.</summary>
    public IndexScope Scope => new(Workspace, Main);

    /// <summary>The scope of both datasets of the corpus.</summary>
    public IndexScope Everything => new(Workspace, Main, Invoices);

    /// <summary>The scope of the second dataset.</summary>
    public IndexScope InvoiceScope => new(Workspace, Invoices);
}

/// <summary>A named search over the kit's corpus whose ranking must be the same with and without a capability.</summary>
/// <param name="Name">What the search exercises.</param>
/// <param name="Request">The search.</param>
public sealed record SearchKitScenario(string Name, SearchRequest Request);

/// <summary>
/// The corpus of the search kit and its reference computations. A search goes through
/// <see cref="SearchAsync"/>: what the store declares it can do is asked of the store, and what it does not
/// declare is computed here from simpler requests. The computations are written against the port alone, so
/// the kit never tests an implementation against itself, and they are the definition of the fallbacks.
/// </summary>
public static class SearchKit
{
    /// <summary>The width of the vectors of the corpus.</summary>
    public const int Dimensions = 4;

    /// <summary>The collection the kit uses.</summary>
    public static CollectionName Collection { get; } = CollectionName.Chunks(Dimensions);

    /// <summary>
    /// The collection of the cases about the chunk schema of L03, section 2.1 (C7.2): every field of
    /// <see cref="ChunkCollection.Spec"/>, under a name of its own so that the corpus keeps its narrower schema.
    /// </summary>
    public static CollectionSpec ChunkSpec { get; } = new(new CollectionName($"tck_schema_d{Dimensions}"), ChunkCollection.Spec(Dimensions).Fields);

        /// <summary>The vector the dense cases search with.</summary>
    public static ReadOnlyMemory<float> QueryVector { get; } = new float[] { 1, 0, 0, 0 };

    /// <summary>The description of the collection.</summary>
    public static CollectionSpec Spec { get; } = new(Collection,
    [
        FieldSpec.Keyword(IndexFields.Kind),
        FieldSpec.Integer(IndexFields.Ordinal),
        FieldSpec.Text(IndexFields.Text),
        FieldSpec.Text(IndexFields.Title),
        FieldSpec.Keyword(IndexFields.Tags, isArray: true),
        FieldSpec.Json(IndexFields.TagFeatures),
        FieldSpec.Float(IndexFields.Priority),
        FieldSpec.Boolean(IndexFields.Available),
        FieldSpec.Integer(IndexFields.Pages, isArray: true),
        FieldSpec.Keyword(IndexFields.ImageRef),
        FieldSpec.Integer(IndexFields.TokenCount),
        FieldSpec.Keyword(IndexFields.Language),
        FieldSpec.Json(IndexFields.Metadata),
        FieldSpec.Keyword(IndexFields.SourceUrl),
        FieldSpec.DateTime(IndexFields.UpdatedAt),
        FieldSpec.Keyword(IndexFields.AclPrincipals, isArray: true),
        FieldSpec.DenseVector(IndexFields.Vector, Dimensions),
    ]);

    /// <summary>Ensures the collection and writes the corpus into workspaces of its own.</summary>
    public static async Task<SearchKitCorpus> SeedAsync(ISearchIndexProvider provider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(provider);

        var corpus = new SearchKitCorpus(TenantId.New(), DatasetId.New(), DatasetId.New(), DocumentId.New(), TenantId.New(), DatasetId.New());
        await provider.EnsureCollectionAsync(Spec, cancellationToken).ConfigureAwait(false);
        await provider.GetIndex(Collection).UpsertAsync(Records(corpus), cancellationToken).ConfigureAwait(false);
        return corpus;
    }

    /// <summary>The records of the corpus. Each one is there for a reason, which its comment gives.</summary>
    public static IReadOnlyList<IndexRecord> Records(SearchKitCorpus corpus)
    {
        ArgumentNullException.ThrowIfNull(corpus);
        var invoices = DocumentId.New();
        var day = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        IndexRecord Main(string id, int ordinal, string text, string title, float[] vector, Action<Dictionary<string, object?>>? more = null)
        {
            var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [IndexFields.Kind] = "chunk",
                [IndexFields.Ordinal] = ordinal,
                [IndexFields.Text] = text,
                [IndexFields.Title] = title,
                [IndexFields.Tags] = Array.Empty<string>(),
                [IndexFields.Priority] = 0.0,
                [IndexFields.Available] = true,
                [IndexFields.TokenCount] = text.Split(' ').Length,
                [IndexFields.Language] = "en",
                [IndexFields.UpdatedAt] = day.AddDays(ordinal),
                [IndexFields.Metadata] = new Dictionary<string, object?> { ["author"] = ordinal % 2 == 0 ? "ada" : "grace" },
                [IndexFields.SourceUrl] = $"https://example.org/energy/{id}.html",
            };
            more?.Invoke(fields);
            return new IndexRecord { Id = id, Workspace = corpus.Workspace, Dataset = corpus.Main, Document = corpus.Document, Generation = 1, Fields = fields, Vector = vector };
        }

        IndexRecord Invoice(string id, int ordinal, string text) => new()
        {
            Id = id,
            Workspace = corpus.Workspace,
            Dataset = corpus.Invoices,
            Document = invoices,
            Generation = 1,
            Fields = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [IndexFields.Kind] = "chunk",
                [IndexFields.Ordinal] = ordinal,
                [IndexFields.Text] = text,
                [IndexFields.Title] = "Invoices",
                [IndexFields.Available] = true,
            },
            Vector = new float[] { 0, 0, 0, 1 },
        };

        return
        [
            // Three occurrences of "solar" in a short text: the best lexical match for it, and the nearest vector.
            Main("c1", 0, "solar power solar panels solar energy", "Energy notes", [1, 0, 0, 0], fields => fields[IndexFields.Tags] = new[] { "energy", "solar" }),

            // One occurrence in a short text: second for "solar". Carries the tag feature the rank-feature case boosts.
            Main("c2", 1, "solar power for homes", "Energy notes", [0.9f, 0.1f, 0, 0], fields =>
            {
                fields[IndexFields.TagFeatures] = new Dictionary<string, object?> { ["featured"] = 1.0 };
                fields[IndexFields.Tags] = new[] { "energy" };
            }),

            // One occurrence in a long text: third for "solar". Carries the priority the rank-feature case boosts.
            Main(
                "c3",
                2,
                "wind power and turbines generate clean electricity for many homes across the windy northern coastal regions and solar is mentioned once",
                "Energy notes",
                [0.7f, 0.7f, 0, 0],
                fields => fields[IndexFields.Priority] = 1.0),

            // No "solar" at all: the best match for "wind". A table, for the facet and filter cases.
            Main("c4", 3, "wind turbines", "Wind", [0, 1, 0, 0], fields => fields[IndexFields.Kind] = "table"),

            // "solar" only in the title: found first when the title is boosted. Has an image, for the exists filter.
            Main("c5", 4, "installation guide", "Solar handbook", [0, 0, 1, 0], fields =>
            {
                fields[IndexFields.Kind] = "table";
                fields[IndexFields.ImageRef] = "t/img/c5.png";
                fields[IndexFields.Pages] = new[] { 4, 5 };
            }),

            // "solar" and "panels" one word apart: a phrase match only with slop. The vector opposite to the query.
            Main("c6", 5, "solar roof panels", "Roofing", [-1, 0, 0, 0]),

            // Switched off: a default search never returns it.
            Main("c7", 6, "solar archive", "Archive", [0.5f, 0.5f, 0.5f, 0.5f], fields => fields[IndexFields.Available] = false),

            // Text outside ASCII, which must come back exactly as it went in.
            Main("c8", 7, "太陽光発電 and café résumé naïve Ünïcödé", "日本語のタイトル", [0, 0, 0, 1], fields => fields[IndexFields.Language] = "ja"),

            // The second dataset. Written out of reading order, so that an ordered result is not an accident.
            Invoice("i2", 1, "invoice INV-200 paid"),
            Invoice("i1", 0, "invoice INV-100 open"),
            Invoice("i3", 2, "a note without a number"),

            // Another workspace, with the words every lexical case searches for.
            new IndexRecord
            {
                Id = "x1",
                Workspace = corpus.OtherWorkspace,
                Dataset = corpus.OtherDataset,
                Generation = 1,
                Fields = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    [IndexFields.Kind] = "chunk",
                    [IndexFields.Text] = "solar solar solar wind secret of another workspace",
                    [IndexFields.Title] = "Solar",
                    [IndexFields.Available] = true,
                },
                Vector = new float[] { 1, 0, 0, 0 },
            },
        ];
    }

    /// <summary>The searches whose ranking must not depend on which capabilities the store has itself.</summary>
    public static IReadOnlyList<SearchKitScenario> Scenarios(SearchKitCorpus corpus)
    {
        ArgumentNullException.ThrowIfNull(corpus);
        var solar = new LexicalQuery { Terms = [new WeightedTerm("solar")] };
        var dense = new DenseQuery(QueryVector, K: 5);

        return
        [
            new("lexical", new SearchRequest(corpus.Scope) { Lexical = solar }),
            new("dense", new SearchRequest(corpus.Scope) { Dense = dense }),
            new("weighted-sum fusion", new SearchRequest(corpus.Scope) { Lexical = solar, Dense = dense }),
            new("weighted-sum fusion, dense heavy", new SearchRequest(corpus.Scope) { Lexical = solar, Dense = dense, Fusion = FusionSpec.WeightedSum(0.2, 0.8) }),
            new("reciprocal-rank fusion", new SearchRequest(corpus.Scope) { Lexical = solar, Dense = dense, Fusion = FusionSpec.ReciprocalRank() }),
            new("fusion with a filter", new SearchRequest(corpus.Scope) { Lexical = solar, Dense = dense, Filter = Filter.Eq(IndexFields.Kind, "chunk") }),
            new("fusion, second page", new SearchRequest(corpus.Scope) { Lexical = solar, Dense = dense, Offset = 2, Limit = 2 }),
            new("priority feature", new SearchRequest(corpus.Scope) { Lexical = solar, RankFeatures = new RankFeatures { PriorityWeight = 100 } }),
            new("tag feature", new SearchRequest(corpus.Scope)
            {
                Lexical = solar,
                RankFeatures = new RankFeatures { TagWeights = new Dictionary<string, double> { ["featured"] = 100 } },
            }),
            new("fusion with features", new SearchRequest(corpus.Scope)
            {
                Lexical = solar,
                Dense = dense,
                RankFeatures = new RankFeatures { PriorityWeight = 0.5, TagWeights = new Dictionary<string, double> { ["featured"] = 0.25 } },
            }),
            new("highlight", new SearchRequest(corpus.Scope) { Lexical = solar, Highlight = new HighlightSpec() }),
            new("regular expression", new SearchRequest(corpus.InvoiceScope) { Regex = new RegexQuery(@"INV-\d+") }),
            new("unavailable included", new SearchRequest(corpus.Scope) { Lexical = solar, IncludeUnavailable = true }),
        ];
    }

    /// <summary>
    /// Runs a search. What the store declares is asked of the store; fusion, rank features, highlighting and
    /// a regular expression it does not declare are computed here from requests it can answer.
    /// </summary>
    public static async Task<SearchResponse> SearchAsync(ISearchIndexProvider provider, SearchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(request);

        var index = provider.GetIndex(Collection);
        var has = provider.Capabilities;

        // A leg the store cannot search is left out when the other leg can search, as the platform's recall step leaves it out.
        if (request.Lexical is not null && request.Dense is not null)
        {
            request = !has.HasFlag(SearchCapabilities.Lexical) ? request with { Lexical = null }
                : !has.HasFlag(SearchCapabilities.Dense) ? request with { Dense = null }
                : request;
        }

        var legs = (request.Lexical is null ? 0 : 1) + (request.Dense is null ? 0 : 1);

        var fuseHere = legs > 1 && !has.HasFlag(SearchCapabilities.ServerSideFusion);
        var boostHere = request.RankFeatures is not null && !has.HasFlag(SearchCapabilities.RankFeatures);
        var highlightHere = request.Highlight is not null && !has.HasFlag(SearchCapabilities.Highlight);
        var matchHere = request.Regex is not null && !has.HasFlag(SearchCapabilities.Regex);

        if (!fuseHere && !boostHere && !highlightHere && !matchHere)
        {
            return await index.SearchAsync(request, cancellationToken).ConfigureAwait(false);
        }

        List<SearchHit> candidates;
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> storeHighlights =
            new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>();
        if (matchHere)
        {
            candidates = await MatchByScanAsync(index, request, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // Everything the store cannot do is taken out of the request, and the whole candidate set is fetched.
            var plain = request with { Offset = 0, Highlight = highlightHere ? null : request.Highlight, RankFeatures = boostHere ? null : request.RankFeatures };

            if (fuseHere)
            {
                var lexical = await index.SearchAsync(plain with { Dense = null, RankFeatures = null, Limit = request.Lexical!.K }, cancellationToken).ConfigureAwait(false);
                var dense = await index.SearchAsync(plain with { Lexical = null, RankFeatures = null, Limit = request.Dense!.K }, cancellationToken).ConfigureAwait(false);
                candidates = [.. Fuse(lexical.Hits, dense.Hits, request.Fusion)];
                boostHere = request.RankFeatures is not null;

                // Fusing builds new hits; the highlights the store made for the lexical leg are kept for them.
                storeHighlights = lexical.Hits.ToDictionary(hit => hit.Record.Id, hit => hit.Highlights, StringComparer.Ordinal);
            }
            else
            {
                var limit = Math.Min(SearchRequest.MaximumLimit, (request.Lexical?.K ?? 0) + (request.Dense?.K ?? 0));
                candidates = [.. (await index.SearchAsync(plain with { Limit = limit }, cancellationToken).ConfigureAwait(false)).Hits];
            }

            if (boostHere)
            {
                candidates = [.. candidates.Select(hit => hit with { Score = hit.Score + Boost(hit.Record, request.RankFeatures!) })];
            }

            candidates = [.. candidates.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Record.Id, StringComparer.Ordinal)];
        }

        var page = candidates.Skip(request.Offset).Take(request.Limit);
        if (highlightHere)
        {
            page = page.Select(hit => hit with { Highlights = Highlight(hit.Record, request.Highlight!, request.Lexical) });
        }
        else if (request.Highlight is not null)
        {
            page = page.Select(hit => storeHighlights.TryGetValue(hit.Record.Id, out var highlights) ? hit with { Highlights = highlights } : hit);
        }

        return new SearchResponse([.. page], candidates.Count);
    }

    /// <summary>
    /// The reference fusion. Weighted sum: each list is scaled to 0–1 by its own lowest and highest score (a
    /// list of equal scores counts as all 1), multiplied by its weight, and added. Reciprocal rank: a record
    /// scores the weight of each list divided by the rank constant plus its rank in that list, counted from 1.
    /// </summary>
    public static IReadOnlyList<SearchHit> Fuse(IReadOnlyList<SearchHit> lexical, IReadOnlyList<SearchHit> dense, FusionSpec fusion)
    {
        ArgumentNullException.ThrowIfNull(lexical);
        ArgumentNullException.ThrowIfNull(dense);
        ArgumentNullException.ThrowIfNull(fusion);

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

        return [.. totals.Values
            .Select(total => new SearchHit(total.Record, total.Score) { LexicalScore = total.Lexical, DenseScore = total.Dense })
            .OrderByDescending(hit => hit.Score)
            .ThenBy(hit => hit.Record.Id, StringComparer.Ordinal)];
    }

    /// <summary>The reference rank features: the priority times its weight, plus the weight of each tag times the record's feature for it.</summary>
    public static double Boost(IndexRecord record, RankFeatures features)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(features);

        var boost = features.PriorityWeight * Number(record.Fields.GetValueOrDefault(IndexFields.Priority));
        if (record.Fields.GetValueOrDefault(IndexFields.TagFeatures) is IReadOnlyDictionary<string, object?> tagFeatures)
        {
            boost += features.TagWeights.Sum(tag => tag.Value * Number(tagFeatures.GetValueOrDefault(tag.Key)));
        }

        return boost;
    }

    private static double Number(object? value) => value is IConvertible convertible and not string ? convertible.ToDouble(System.Globalization.CultureInfo.InvariantCulture) : 0;

    /// <summary>A regular expression without the store's help: an ordered scan in reading order, matched here.</summary>
    private static async Task<List<SearchHit>> MatchByScanAsync(ISearchIndex index, SearchRequest request, CancellationToken cancellationToken)
    {
        var regex = request.Regex!;
        var pattern = new Regex(regex.Pattern, (regex.IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None) | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        var scan = new ScanRequest(request.Scope)
        {
            Filter = request.Filter,
            IncludeUnavailable = request.IncludeUnavailable,
            OrderBy = [new SortField(IndexFields.DocumentId), new SortField(IndexFields.Ordinal)],
        };

        var hits = new List<SearchHit>();
        await foreach (var record in index.ScanAsync(scan, cancellationToken).ConfigureAwait(false))
        {
            if (record.Fields.GetValueOrDefault(regex.Field) is string text && pattern.IsMatch(text))
            {
                hits.Add(new SearchHit(record, 1.0));
            }
        }

        return hits;
    }

    /// <summary>Highlighting without the store's help: every whole word of the text that is a query term is wrapped.</summary>
    private static Dictionary<string, IReadOnlyList<string>> Highlight(IndexRecord record, HighlightSpec spec, LexicalQuery? query)
    {
        var terms = (query?.Terms.Select(term => term.Text) ?? []).Concat(query?.Phrases.SelectMany(phrase => phrase.Terms) ?? []).ToArray();
        var highlights = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (terms.Length == 0)
        {
            return highlights;
        }

        var pattern = new Regex(
            $@"\b(?:{string.Join('|', terms.Select(Regex.Escape))})\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(2));

        foreach (var field in spec.Fields)
        {
            if (record.Fields.GetValueOrDefault(field) is string text && pattern.IsMatch(text))
            {
                var fragment = text.Length > spec.FragmentSize ? text[..spec.FragmentSize] : text;
                highlights[field] = [pattern.Replace(fragment, match => spec.PreTag + match.Value + spec.PostTag)];
            }
        }

        return highlights;
    }
}
