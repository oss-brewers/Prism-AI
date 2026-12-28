using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Text;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Analysis;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Ranking;
using PrismRag.SharedKernel;

namespace PrismRag.Retrieval.Pipeline;

/// <summary>The ids and slots of the built-in steps (design document 06, section 1).</summary>
internal static class RetrievalSteps
{
    public const string Scope = "retrieval.scope";
    public const string Access = "retrieval.access";
    public const string Rewrite = "retrieval.rewrite";
    public const string Expansion = "retrieval.expansion";
    public const string MetadataFilter = "retrieval.metadata-filter";
    public const string QueryAnalysis = "retrieval.query-analysis";
    public const string Recall = "retrieval.recall";
    public const string GenerationGuard = "retrieval.generation-guard";
    public const string CompiledAccess = "retrieval.compiled-access";
    public const string Ranking = "retrieval.ranking";
    public const string ThresholdAndPage = "retrieval.threshold-and-page";
    public const string Expand = "retrieval.expand";
    public const string StructureExpansion = "retrieval.structure-expansion";
    public const string GraphExpansion = "retrieval.graph-expansion";
    public const string ShapeResults = "retrieval.shape-results";
}

/// <summary>
/// Step 100 (design document 06, section 2): the datasets the caller may read, every one of them or not found, without
/// saying which; one embedding model across them; the scope and the base filter of the documents and kinds asked for;
/// the datasets' priorities and the transition set.
/// </summary>
internal sealed class ScopeStep(IDatasetCatalog catalog, ITransitionSetProvider transitions) : IBuiltInRetrievalStep
{
    public string Id => RetrievalSteps.Scope;

    public int Order => 100;

    public async Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        var run = RetrievalRun.Of(context);
        var ids = run.Request.Datasets.Distinct().ToList();
        var found = await catalog.ReadableAsync(ids, cancellationToken).ConfigureAwait(false);
        if (found.Count != ids.Count || found.Any(dataset => dataset.Workspace != context.Workspace))
        {
            run.Error = Error.NotFound(RetrievalErrors.DatasetNotFound, "A dataset does not exist, or you cannot see it.");
            return;
        }

        var models = found.Select(dataset => dataset.EmbeddingModel).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (models.Count > 1 || found.Select(dataset => dataset.EmbeddingDimensions).Distinct().Count() > 1)
        {
            run.Error = Error.Validation(RetrievalErrors.EmbeddingModelsDiffer, $"The datasets use different embedding models ({string.Join(", ", models)}). Search datasets of one embedding model together.");
            return;
        }

        run.Datasets = [.. ids.Select(id => found.Single(dataset => dataset.Id == id))];
        run.EmbeddingModel = models[0];
        run.Collection = CollectionName.Chunks(found[0].EmbeddingDimensions);
        run.Language = run.Datasets[0].Language;
        context.Scope = new IndexScope(context.Workspace, ids);
        context.Filter = BaseFilter(run.Request) is { } scope
            ? run.ExtraFilter is { } extra ? Filter.And(scope, extra) : scope
            : run.ExtraFilter;
        run.Transition = await transitions.GetAsync(ids, cancellationToken).ConfigureAwait(false);
        if (run.Transition.Active.Count > 0)
        {
            run.Note($"{run.Transition.Active.Count} documents are being indexed again; only their active generation is shown.");
        }

        await next(context, cancellationToken).ConfigureAwait(false);
    }

    // Records that are available are the store's own rule; the request narrows them to its documents and kinds.
    public static Filter? BaseFilter(RetrievalRequest request)
    {
        var filters = new List<Filter>();
        if (request.Documents is { Count: > 0 } documents)
        {
            filters.Add(Filter.In(IndexFields.DocumentId, [.. documents.Distinct().Select(document => (FilterValue)document.ToString())]));
        }

        if (request.Settings.Kinds is { Count: > 0 } kinds)
        {
            filters.Add(Filter.In(IndexFields.Kind, [.. kinds.Distinct(StringComparer.Ordinal).Select(kind => (FilterValue)kind)]));
        }

        return filters.Count switch
        {
            0 => null,
            1 => filters[0],
            _ => Filter.And([.. filters]),
        };
    }
}

/// <summary>
/// Step 500 (design document 06, section 5): analyses the working query in the language of the first dataset and
/// embeds it, through the cache, with the datasets' embedding model. A query that cannot be embedded searches by its
/// terms alone, and the trace says why.
/// </summary>
internal sealed class QueryAnalysisStep(IQueryAnalyzer analyzer, AnalyzerRegistry analyzers, QueryEmbeddingCache cache, IModelResolver models) : IBuiltInRetrievalStep
{
    /// <summary>The feature that model calls are counted against.</summary>
    public const string Feature = ModelFeatures.RetrievalEmbed;

    public string Id => RetrievalSteps.QueryAnalysis;

    public int Order => 500;

    public async Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        var run = RetrievalRun.Of(context);
        var analysis = await analyzer.AnalyzeAsync(new QueryAnalysisRequest(context.Query, run.Language, context.Workspace, [.. run.Datasets.Select(dataset => dataset.Id)]), cancellationToken).ConfigureAwait(false);
        run.Analyzer = analyzers.For(analysis.Language ?? run.Language);
        analysis = Expanded(analysis, run, run.Analyzer);
        run.Analysis = analysis;
        if (run.EmbeddingModel is not { } model || !ModelTarget.IsValid(model))
        {
            run.Note($"The datasets' embedding model {run.EmbeddingModel} is not a model reference; only the keyword leg searched.");
        }
        else
        {
            try
            {
                context.QueryVector = await cache.GetAsync(run.EmbeddingModel, analysis.Normalized, async token =>
                {
                    var generator = await models.EmbeddingAsync(new ModelUse(Feature), model, token).ConfigureAwait(false);
                    return await generator.GenerateVectorAsync(analysis.Normalized, cancellationToken: token).ConfigureAwait(false);
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is ModelUnavailableException or PortException or HttpRequestException)
            {
                run.Note($"The query could not be embedded ({exception.Message}); only the keyword leg searched.");
            }
        }

        await next(context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The query with what step 300 found (design document 06, section 3): the key terms at the weight of the query's
    /// strongest term, and the terms of each translation, analysed in its language, at the query's mean weight, in the
    /// keyword leg only. The term match required is lowered in proportion, so that the query's own terms match as before
    /// and a translation matches as the query would.
    /// </summary>
    public AnalyzedQuery Expanded(AnalyzedQuery analysis, RetrievalRun run, PrismRag.Abstractions.Documents.ITextAnalyzer analyzer)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(analyzer);
        if (analysis.Lexical is not { } lexical || (run.KeyTerms.Count == 0 && run.Variants.Count == 0))
        {
            return analysis;
        }

        var strongest = lexical.Terms.Count == 0 ? 1.0 : lexical.Terms.Max(term => term.Weight);
        var mean = lexical.Terms.Count == 0 ? 1.0 : lexical.Terms.Average(term => term.Weight);
        var added = new List<WeightedTerm>();
        foreach (var term in run.KeyTerms)
        {
            added.AddRange(analyzer.Analyze(term, PrismRag.Abstractions.Documents.AnalysisMode.Query).Select(token => new WeightedTerm(token.Text, strongest)));
        }

        foreach (var variant in run.Variants)
        {
            added.AddRange(analyzers.For(variant.Language).Analyze(variant.Text, PrismRag.Abstractions.Documents.AnalysisMode.Query).Select(token => new WeightedTerm(token.Text, mean)));
        }

        var known = lexical.Terms.Select(term => term.Text).ToHashSet(StringComparer.Ordinal);
        List<WeightedTerm> fresh = [.. added.Where(term => term.Text.Length > 0 && !known.Contains(term.Text)).GroupBy(term => term.Text, StringComparer.Ordinal).Select(group => new WeightedTerm(group.Key, group.Max(term => term.Weight)))];
        if (fresh.Count == 0)
        {
            return analysis;
        }

        var share = lexical.Terms.Count / (double)(lexical.Terms.Count + fresh.Count);
        return analysis with { Lexical = lexical with { Terms = [.. lexical.Terms, .. fresh], MinimumShouldMatch = lexical.MinimumShouldMatch * share } };
    }
}

/// <summary>
/// Step 600 (design document 06, section 6): one request with both legs when the store fuses, or each leg on its own,
/// at once, fused by the strategy the request names; only the legs the store and the query allow; and a relaxed pass,
/// with a lower term match and a higher dense floor, when the first finds nothing. The candidate window is the larger
/// of the rerank candidates and the end of the page asked for, plus the documents in transition.
/// </summary>
internal sealed class RecallStep(ISearchIndexProvider search, IEnumerable<IFusionStrategy> fusions, PipelineOptions options, RankingOptions ranking, RetrievalMetrics metrics) : IBuiltInRetrievalStep
{
    public string Id => RetrievalSteps.Recall;

    public int Order => 600;

    public async Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        var run = RetrievalRun.Of(context);
        var settings = run.Settings;
        run.CandidateLimit = Math.Min(SearchRequest.MaximumLimit, Math.Max(settings.RerankCandidates, run.Request.Offset + settings.TopN) + run.Transition.Active.Count);
        var lexical = search.Capabilities.HasFlag(SearchCapabilities.Lexical) && run.Analysis?.Lexical is { } query ? query with { K = options.LexicalTopK } : null;
        var dense = search.Capabilities.HasFlag(SearchCapabilities.Dense) && !context.QueryVector.IsEmpty
            ? new DenseQuery(context.QueryVector, options.DenseTopK, MinimumSimilarity: options.MinimumSimilarity)
            : null;
        if (lexical is null && dense is null)
        {
            run.Note("Neither leg could search: the query has no terms the store can match, and no vector.");
            await next(context, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (lexical is null)
        {
            run.Note("Only the dense leg searched.");
        }
        else if (dense is null)
        {
            run.Note("Only the keyword leg searched.");
        }

        var legs = new Legs(lexical, dense);
        IReadOnlyList<SearchHit> hits;
        try
        {
            hits = await FetchAsync(context, run, legs, 0, run.CandidateLimit, cancellationToken).ConfigureAwait(false);
        }
        catch (CollectionNotFoundException)
        {
            // No document of the datasets' embedding dimension has been indexed yet, so the store has no collection for
            // it: there is nothing to find, which is an empty result, not a failure (D-R1-02).
            run.Note($"The search store has no collection {run.Collection} yet: nothing of this embedding dimension has been indexed.");
            context.Candidates.Clear();
            metrics.Recalled(0);
            await next(context, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (hits.Count == 0 && run.PostFilter is null)
        {
            legs = legs.Relaxed(options);
            run.Note($"The first pass found nothing; the relaxed pass matched {options.RelaxedMinimumShouldMatch:P0} of the terms with a dense floor of {options.RelaxedMinimumSimilarity}.");
            hits = await FetchAsync(context, run, legs, 0, run.CandidateLimit, cancellationToken).ConfigureAwait(false);
        }

        context.Candidates.Clear();
        foreach (var hit in hits)
        {
            context.Candidates.Add(hit);
        }

        run.Fetch = (offset, limit, token) => FetchAsync(context, run, legs, offset, limit, token);
        metrics.Recalled(hits.Count);
        await next(context, cancellationToken).ConfigureAwait(false);
    }

    public FusionSpec Fusion(RetrievalSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var keyword = settings.KeywordWeight;
        return settings.Fusion switch
        {
            FusionSpec.WeightedSumStrategy => FusionSpec.WeightedSum(keyword, 1 - keyword),
            FusionSpec.ReciprocalRankStrategy => FusionSpec.ReciprocalRank(ranking.RankConstant),
            var strategy => FusionSpec.Custom(strategy, keyword, 1 - keyword, ranking.RankConstant),
        };
    }

    private async Task<IReadOnlyList<SearchHit>> FetchAsync(RetrievalContext context, RetrievalRun run, Legs legs, int offset, int limit, CancellationToken cancellationToken)
    {
        var index = search.GetIndex(run.Collection);
        var spec = Fusion(run.Settings);
        var request = new SearchRequest(context.Scope!) { Filter = context.Filter, Fusion = spec, Fields = FieldSelection.All, Offset = offset, Limit = limit };
        var storeFuses = search.Capabilities.HasFlag(SearchCapabilities.ServerSideFusion) && spec.Strategy is FusionSpec.WeightedSumStrategy or FusionSpec.ReciprocalRankStrategy;
        if (legs.Lexical is null || legs.Dense is null || storeFuses)
        {
            var response = await index.SearchAsync(request with { Lexical = legs.Lexical, Dense = legs.Dense }, cancellationToken).ConfigureAwait(false);
            return Filtered(run, response.Hits);
        }

        var window = request with { Offset = 0, Limit = Math.Min(SearchRequest.MaximumLimit, offset + limit) };
        var lexicalHits = index.SearchAsync(window with { Lexical = legs.Lexical }, cancellationToken);
        var denseHits = index.SearchAsync(window with { Dense = legs.Dense }, cancellationToken);
        await Task.WhenAll(lexicalHits, denseHits).ConfigureAwait(false);
        var strategy = fusions.FirstOrDefault(fusion => string.Equals(fusion.Id, spec.Strategy, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"No fusion strategy has the id {spec.Strategy}.");
        var fused = strategy.Fuse([new RankedList(RankedList.Lexical, (await lexicalHits.ConfigureAwait(false)).Hits), new RankedList(RankedList.Dense, (await denseHits.ConfigureAwait(false)).Hits)], spec);
        return Filtered(run, [.. fused.Skip(offset).Take(limit).Select(hit => new SearchHit(hit.Record, hit.Score)
        {
            LexicalScore = hit.SourceScores.TryGetValue(RankedList.Lexical, out var keyword) ? keyword : null,
            DenseScore = hit.SourceScores.TryGetValue(RankedList.Dense, out var vector) ? vector : null,
        })]);
    }

    // The hits that pass the metadata filter the store could not apply in its query.
    private static IReadOnlyList<SearchHit> Filtered(RetrievalRun run, IReadOnlyList<SearchHit> hits) =>
        run.PostFilter is { } filter ? [.. hits.Where(hit => FilterEvaluator.Matches(filter, hit.Record))] : hits;

    private sealed record Legs(LexicalQuery? Lexical, DenseQuery? Dense)
    {
        public Legs Relaxed(PipelineOptions options) => new(
            Lexical is null ? null : Lexical with { MinimumShouldMatch = options.RelaxedMinimumShouldMatch },
            Dense is null ? null : Dense with { MinimumSimilarity = options.RelaxedMinimumSimilarity });
    }
}

/// <summary>
/// Step 700 (design document 06, section 7): drops the hits of a document in transition that are not of its active
/// generation, and when that leaves a full window short, fetches the next page of candidates once.
/// </summary>
internal sealed class GenerationGuardStep : IBuiltInRetrievalStep
{
    public string Id => RetrievalSteps.GenerationGuard;

    public int Order => 700;

    public async Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        var run = RetrievalRun.Of(context);
        var all = context.Candidates.ToList();
        var visible = all.Where(hit => run.Transition.IsVisible(hit.Record.Document, hit.Record.Generation)).ToList();
        var dropped = all.Count - visible.Count;
        if (dropped > 0)
        {
            run.Note($"{dropped} hits of a generation being replaced were dropped.");
            if (all.Count >= run.CandidateLimit && run.Fetch is { } fetch)
            {
                var seen = visible.Select(hit => hit.Record.Id).ToHashSet(StringComparer.Ordinal);
                var more = await fetch(all.Count, dropped, cancellationToken).ConfigureAwait(false);
                var added = more.Where(hit => run.Transition.IsVisible(hit.Record.Document, hit.Record.Generation) && seen.Add(hit.Record.Id)).ToList();
                visible.AddRange(added);
                run.Note($"The next page of candidates added {added.Count}.");
            }

            context.Candidates.Clear();
            foreach (var hit in visible)
            {
                context.Candidates.Add(hit);
            }
        }

        await next(context, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Step 800 (design document 06, section 8): the hybrid ranker over the candidates, with each record's priority taken
/// from its dataset as it is now rather than as it was indexed, times the record's own share of it (the references of a
/// paper rank lower); with a rerank model, the model's scores of the candidates replace the vector similarity, and a model
/// that fails or takes too long leaves the hybrid scores, with a note.
/// </summary>
internal sealed class RankingStep(HybridRanker ranker, RerankInvoker reranks, IModelResolver models, QueryTagInference tags) : IBuiltInRetrievalStep
{
    /// <summary>The feature the rerank calls are metered under.</summary>
    public const string RerankFeature = ModelFeatures.RetrievalRerank;

    public string Id => RetrievalSteps.Ranking;

    public int Order => 800;

    public async Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        var run = RetrievalRun.Of(context);
        if (run.Analysis is { } analysis && run.Analyzer is { } analyzer)
        {
            var priorities = run.Datasets.ToDictionary(dataset => dataset.Id, dataset => (double)dataset.Priority);
            var candidates = context.Candidates.Select(hit => new RankingCandidate(WithPriority(hit.Record, priorities))).ToList();
            var scores = await RerankAsync(run, context.Query, candidates, cancellationToken).ConfigureAwait(false);
            var queryTags = candidates.Count == 0 ? null : await InferTagsAsync(run, context.Query, cancellationToken).ConfigureAwait(false);
            run.Ranked = ranker.Rank(candidates, new RankingRequest(analysis, context.QueryVector, run.Settings.KeywordWeight, queryTags, scores), analyzer);
        }
        else
        {
            run.Ranked = [];
        }

        await next(context, cancellationToken).ConfigureAwait(false);
    }

    // The query's tags from the tag sets the datasets name; a tag set that cannot be read weighs nothing, with a note.
    private async Task<IReadOnlyDictionary<string, double>?> InferTagsAsync(RetrievalRun run, string query, CancellationToken cancellationToken)
    {
        if (!run.Datasets.Any(dataset => dataset.TagSource is not null))
        {
            return null;
        }

        try
        {
            return await tags.InferAsync(run.Datasets, query, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (QueryModelCalls.IsSkippable(failure))
        {
            run.Note($"The query's tags could not be inferred ({failure.GetType().Name}); tags did not weigh the results.");
            return null;
        }
    }

    // The rerank model's scores of the candidates, or null without one, or when it fails, with a note.
    private async Task<IReadOnlyList<double>?> RerankAsync(RetrievalRun run, string query, List<RankingCandidate> candidates, CancellationToken cancellationToken)
    {
        if (run.Settings.RerankModel is not { Length: > 0 } name || candidates.Count == 0)
        {
            return null;
        }

        if (name is not { } model || !ModelTarget.IsValid(model))
        {
            run.Note($"The rerank model {name} is not a model reference; the hybrid scores were used.");
            return null;
        }

        try
        {
            var reranker = await models.RerankerAsync(new ModelUse(RerankFeature), model, cancellationToken).ConfigureAwait(false);
            // The batches are cut by the cautious estimate of a token for every three characters.
            var outcome = await reranks.RerankAsync(reranker, query, candidates, text => (text.Length + 2) / 3, null, cancellationToken).ConfigureAwait(false);
            if (outcome.Note is { } note)
            {
                run.Note(note);
            }
            else
            {
                run.Note($"The rerank model {name} scored {candidates.Count} candidates.");
            }

            return outcome.Scores;
        }
        catch (ModelUnavailableException exception)
        {
            run.Note($"The rerank model cannot be used ({exception.Message}); the hybrid scores were used.");
            return null;
        }
    }

    // The record's dataset's priority as it is now, times the record's own share of it, as indexed: the priority it was
    // indexed with is its dataset's then, times its share, which is under 1 only for a record that lowers itself.
    private static IndexRecord WithPriority(IndexRecord record, Dictionary<PrismRag.SharedKernel.Ids.DatasetId, double> priorities)
    {
        if (!priorities.TryGetValue(record.Dataset, out var priority))
        {
            return record;
        }

        var share = RankFeatureScorer.Number(record.Fields.GetValueOrDefault(IndexFields.Share)) is var given && given is > 0 and < 1 ? given : 1.0;
        return record with { Fields = new Dictionary<string, object?>(record.Fields, StringComparer.Ordinal) { [IndexFields.Priority] = priority * share } };
    }
}

/// <summary>
/// Step 900 (design document 06, section 9): drops the results below the threshold, keeps the ranker's stable order,
/// and takes the page asked for. A page is cut from the same window every time, so page 2 never repeats page 1.
/// </summary>
internal sealed class ThresholdAndPageStep : IBuiltInRetrievalStep
{
    public string Id => RetrievalSteps.ThresholdAndPage;

    public int Order => 900;

    public Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        var run = RetrievalRun.Of(context);
        var kept = ThresholdFilter.Apply(run.Ranked ?? [], run.Settings.SimilarityThreshold);
        run.Kept = kept;
        run.Page = [.. kept.Skip(run.Request.Offset).Take(run.Settings.TopN)];
        return next(context, cancellationToken);
    }
}

/// <summary>
/// Step 1100 (design document 06, section 11): each result of the page with its text, highlighted text, document and
/// dataset, pages, positions, image, headings, metadata, source and its three scores and feature boost; and the
/// documents of every kept result, by best score.
/// </summary>
internal sealed class ShapeResultsStep(IDatasetCatalog catalog) : IBuiltInRetrievalStep
{
    public string Id => RetrievalSteps.ShapeResults;

    public int Order => 1100;

    public async Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        var run = RetrievalRun.Of(context);
        var kept = run.Kept ?? [];
        var page = run.Page ?? [];
        var documents = kept.Select(record => record.Record.Document).OfType<PrismRag.SharedKernel.Ids.DocumentId>().Distinct().ToList();
        var names = await catalog.DocumentNamesAsync(documents, cancellationToken).ConfigureAwait(false);
        var terms = run.Analysis is { } analysis ? (IReadOnlyCollection<string>)[.. analysis.Terms.Select(term => term.Text), .. analysis.FineTokens] : [];
        var chunks = page.Select(record => Shape(record, names, run.Settings.Highlight && run.Analyzer is not null ? terms : null, run.Analyzer)).ToList();
        var aggregates = kept.Where(record => record.Record.Document is not null)
            .GroupBy(record => record.Record.Document!.Value)
            .Select(group => new DocumentAggregate(group.Key, names.GetValueOrDefault(group.Key, string.Empty), group.First().Record.Dataset, group.Count(), group.Max(record => record.Relevance)))
            .OrderByDescending(aggregate => aggregate.BestScore)
            .ThenBy(aggregate => aggregate.Document.Value)
            .ToList();
        run.Response = new RetrievalResponse(chunks, aggregates, kept.Count, null);
        await next(context, cancellationToken).ConfigureAwait(false);
    }

    private static RankedChunk Shape(RankedRecord ranked, IReadOnlyDictionary<PrismRag.SharedKernel.Ids.DocumentId, string> names, IReadOnlyCollection<string>? terms, PrismRag.Abstractions.Documents.ITextAnalyzer? analyzer)
    {
        var record = ranked.Record;
        var fields = record.Fields;
        var text = RecordFields.Text(fields.GetValueOrDefault(IndexFields.Text)) ?? string.Empty;
        var document = record.Document ?? default;
        return new RankedChunk(
            record.Id,
            RecordFields.Text(fields.GetValueOrDefault(IndexFields.Kind)) ?? "text",
            text,
            terms is null ? null : Highlighter.Highlight(text, terms, analyzer!, ranked.MatchedSpans),
            document,
            names.GetValueOrDefault(document, string.Empty),
            record.Dataset,
            [.. RecordFields.List(fields.GetValueOrDefault(IndexFields.Pages)).Select(page => (int)RankFeatureScorer.Number(page))],
            RecordFields.Json(fields.GetValueOrDefault(IndexFields.Positions)),
            RecordFields.Text(fields.GetValueOrDefault(IndexFields.ImageRef)),
            [.. RecordFields.List(fields.GetValueOrDefault(IndexFields.HeadingPath)).Select(RecordFields.Text).OfType<string>()],
            RecordFields.Json(fields.GetValueOrDefault(IndexFields.Metadata)),
            Uri.TryCreate(RecordFields.Text(fields.GetValueOrDefault(IndexFields.SourceUrl)), UriKind.Absolute, out var source) ? source : null,
            ranked.Relevance,
            ranked.KeywordSimilarity,
            ranked.SemanticSimilarity,
            ranked.Features)
        {
            Via = ranked.Via,
        };
    }
}
