using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Pipeline;
using PrismRag.Retrieval.Ranking;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Tests;

/// <summary>A step that writes its id to a log, and hands on unless told to stop.</summary>
internal sealed class LoggingStep(string id, int order, List<string> log, bool stops = false) : IBuiltInRetrievalStep
{
    public string Id { get; } = id;

    public int Order { get; } = order;

    public Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        log.Add(Id);
        if (stops)
        {
            RetrievalRun.Of(context).Note($"{Id} stopped the retrieval.");
            return Task.CompletedTask;
        }

        context.Candidates.Add(new SearchHit(Records.Record(Id), 1));
        return next(context, cancellationToken);
    }
}

internal sealed class PluginStep(string id, int order, List<string> log) : IRetrievalStep
{
    public string Id { get; } = id;

    public int Order { get; } = order;

    public Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        log.Add(Id);
        context.Items["plugin.seen"] = context.Query;
        return next(context, cancellationToken);
    }
}

internal static class Contexts
{
    public static (RetrievalContext Context, RetrievalRun Run) For(RetrievalRequest? request = null)
    {
        var context = new RetrievalContext(Records.Workspace, request?.Question ?? "question");
        var run = new RetrievalRun(request ?? new RetrievalRequest("question", [Records.Dataset]));
        context.Items[RetrievalRun.Key] = run;
        return (context, run);
    }

    public static RetrievalPipeline Pipeline(IEnumerable<IBuiltInRetrievalStep> builtIn, IEnumerable<IRetrievalStep>? plugins = null) =>
        new(builtIn, plugins ?? [], new RetrievalMetrics(), TimeProvider.System);

    public static Task Done(RetrievalContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}

[Trait("Category", "Unit")]
public sealed class RetrievalPipelineTests
{
    [Fact]
    public async Task Steps_run_in_slot_order__whatever_order_they_were_registered_in()
    {
        var log = new List<string>();
        var pipeline = Contexts.Pipeline([new LoggingStep("c", 900, log), new LoggingStep("a", 100, log), new LoggingStep("b", 500, log)]);

        await pipeline.RunAsync(Contexts.For().Context, TestContext.Current.CancellationToken);

        log.Should().Equal("a", "b", "c");
        pipeline.Steps.Select(step => step.Order).Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task A_plugin_step__runs_between_two_slots__and_after_a_built_in_step_of_its_own_slot()
    {
        var log = new List<string>();
        var (context, _) = Contexts.For();
        var pipeline = Contexts.Pipeline([new LoggingStep("scope", 100, log), new LoggingStep("recall", 600, log)], [new PluginStep("plugin", 550, log), new PluginStep("same-slot", 100, log)]);

        await pipeline.RunAsync(context, TestContext.Current.CancellationToken);

        log.Should().Equal("scope", "same-slot", "plugin", "recall");
        context.Items["plugin.seen"].Should().Be("question");
    }

    [Fact]
    public async Task A_step_that_does_not_hand_on__ends_the_retrieval__and_the_trace_still_records_it()
    {
        var log = new List<string>();
        var (context, _) = Contexts.For();
        var pipeline = Contexts.Pipeline([new LoggingStep("a", 100, log), new LoggingStep("stop", 200, log, stops: true), new LoggingStep("never", 300, log)]);

        var trace = await pipeline.RunAsync(context, TestContext.Current.CancellationToken);

        log.Should().Equal("a", "stop");
        trace.Select(step => step.Id).Should().Equal("a", "stop");
        trace[1].Notes.Should().Equal("stop stopped the retrieval.");
    }

    [Fact]
    public async Task The_trace_records_each_step__in_order__with_its_slot__time__and_the_candidates_it_handed_on()
    {
        var log = new List<string>();
        var (context, _) = Contexts.For();
        var pipeline = Contexts.Pipeline([new LoggingStep("a", 100, log), new LoggingStep("b", 200, log)]);

        var trace = await pipeline.RunAsync(context, TestContext.Current.CancellationToken);

        trace.Select(step => (step.Id, step.Order, step.Candidates)).Should().Equal(("a", 100, 1), ("b", 200, 2));
        trace.Should().OnlyContain(step => step.DurationMs >= 0 && step.Notes.Count == 0);
    }

    [Fact]
    public async Task A_built_in_step_outside_a_retrieval_of_the_service__refuses_to_run()
    {
        var context = new RetrievalContext(Records.Workspace, "question");

        await FluentActions.Awaiting(() => new ThresholdAndPageStep().InvokeAsync(context, Contexts.Done, TestContext.Current.CancellationToken))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public void The_module_registers_the_twelve_built_in_slots()
    {
        using var harness = new RetrievalHarness();
        using var scope = harness.Services.CreateScope();

        scope.ServiceProvider.GetRequiredService<RetrievalPipeline>().Steps.Select(step => (step.Order, step.Id)).Should().Equal(
            (100, RetrievalSteps.Scope), (150, RetrievalSteps.Access), (200, RetrievalSteps.Rewrite), (300, RetrievalSteps.Expansion), (400, RetrievalSteps.MetadataFilter),
            (500, RetrievalSteps.QueryAnalysis), (600, RetrievalSteps.Recall), (690, RetrievalSteps.CompiledAccess), (700, RetrievalSteps.GenerationGuard), (800, RetrievalSteps.Ranking),
            (900, RetrievalSteps.ThresholdAndPage), (1000, RetrievalSteps.Expand), (1000, RetrievalSteps.StructureExpansion), (1000, RetrievalSteps.GraphExpansion),
            (1100, RetrievalSteps.ShapeResults));
    }
}

[Trait("Category", "Unit")]
public sealed class ScopeStepTests
{
    [Fact]
    public async Task An_unknown_dataset__is_not_found()
    {
        using var harness = new RetrievalHarness();

        var result = await harness.RetrieveAsync("budget", request => request with { Datasets = [harness.Dataset, DatasetId.New()] });

        result.Error.Kind.Should().Be(ErrorKind.NotFound);
        result.Error.Code.Should().Be(RetrievalErrors.DatasetNotFound);
    }

    [Fact]
    public async Task A_private_dataset_the_caller_cannot_see__is_not_found__in_the_same_words()
    {
        using var harness = new RetrievalHarness();
        var unknown = await harness.RetrieveAsync("budget", request => request with { Datasets = [DatasetId.New()] });
        harness.Catalog.Hidden.Add(harness.Dataset);

        var hidden = await harness.RetrieveAsync("budget");

        hidden.Error.Should().Be(unknown.Error, "a dataset the caller cannot see is not told apart from one that does not exist");
    }

    [Fact]
    public async Task Datasets_of_two_embedding_models__are_refused__naming_both()
    {
        using var harness = new RetrievalHarness();
        var other = DatasetId.New();
        harness.Catalog.Datasets[other] = new SearchableDataset(other, harness.Workspace, "Other", "en", "wide@main@scripted", 32, 0);

        var result = await harness.RetrieveAsync("budget", request => request with { Datasets = [harness.Dataset, other] });

        result.Error.Code.Should().Be(RetrievalErrors.EmbeddingModelsDiffer);
        result.Error.Kind.Should().Be(ErrorKind.Validation);
        result.Error.Message.Should().Contain(RetrievalHarness.Model).And.Contain("wide@main@scripted");
    }

    [Fact]
    public async Task The_documents_asked_for__are_the_only_ones_searched__through_the_base_filter()
    {
        using var harness = new RetrievalHarness();
        var other = DocumentId.New();
        await harness.SeedAsync(new Seed("kept", "travel budget rules"), new Seed("other", "travel budget rules", Document: other));

        var response = await harness.ResponseAsync("travel budget", request => request with { Documents = [harness.Document] });

        response.Chunks.Select(chunk => chunk.Id).Should().Equal("kept");
        harness.Search.Searches.Should().OnlyContain(search => search.Filter != null);
        ScopeStep.BaseFilter(new RetrievalRequest("q", [harness.Dataset])).Should().BeNull("without documents or kinds the store's own rule is the filter");
    }

    [Fact]
    public async Task Disabled_documents__are_left_out__and_the_kinds_asked_for_narrow_the_search()
    {
        using var harness = new RetrievalHarness();
        await harness.SeedAsync(new Seed("on", "expense claim form"), new Seed("off", "expense claim form", Document: DocumentId.New(), Available: false), new Seed("table", "expense claim form", Kind: "table", Document: DocumentId.New()));

        var all = await harness.ResponseAsync("expense claim");
        var tables = await harness.ResponseAsync("expense claim", request => request with { Settings = request.Settings with { Kinds = ["table"] } });

        all.Chunks.Select(chunk => chunk.Id).Should().BeEquivalentTo(["on", "table"]);
        tables.Chunks.Select(chunk => chunk.Id).Should().Equal("table");
    }

    [Fact]
    public async Task The_scope_is_the_workspace_and_datasets__and_the_transition_set_is_read_once()
    {
        using var harness = new RetrievalHarness();
        await harness.SeedAsync(new Seed("a", "holiday allowance"));

        await harness.ResponseAsync("holiday allowance");

        harness.Search.Searches.Should().OnlyContain(search => search.Scope.Workspace == harness.Workspace && search.Scope.Datasets.SequenceEqual(new[] { harness.Dataset }));
        harness.Transitions.Reads.Should().Be(1);
    }
}

[Trait("Category", "Unit")]
public sealed class RecallStepTests
{
    [Fact]
    public async Task A_store_that_fuses__gets_one_request_with_both_legs()
    {
        using var harness = new RetrievalHarness();
        await harness.SeedAsync(new Seed("a", "parental leave policy"));

        await harness.ResponseAsync("parental leave");

        var search = harness.Search.Searches.Should().ContainSingle().Subject;
        (search.Lexical, search.Dense).Should().Match<(LexicalQuery?, DenseQuery?)>(legs => legs.Item1 != null && legs.Item2 != null);
        search.Lexical!.K.Should().Be(1024);
        (search.Dense!.K, search.Dense.MinimumSimilarity).Should().Be((1024, 0.1));
        (search.Fusion.Strategy, search.Fusion.LexicalWeight).Should().Be((FusionSpec.WeightedSumStrategy, 0.7));
        search.Fusion.DenseWeight.Should().BeApproximately(0.3, 1e-12);
        search.Fields.IncludeVectors.Should().BeTrue("ranking reads each candidate's vector");
    }

    [Fact]
    public async Task A_store_that_does_not_fuse__gets_each_leg_on_its_own__and_the_legs_are_fused_here()
    {
        using var harness = new RetrievalHarness(SearchCapabilities.ServerSideFusion);
        await harness.SeedAsync(new Seed("words", "parental leave policy"), new Seed("near", "leave for new parents", Vector: HashEmbeddingProbe.Of("parental leave")));

        var response = await harness.ResponseAsync("parental leave", request => request with { Settings = request.Settings with { SimilarityThreshold = 0 } });

        harness.Search.Searches.Should().HaveCount(2);
        harness.Search.Searches.Should().ContainSingle(search => search.Lexical != null && search.Dense == null);
        harness.Search.Searches.Should().ContainSingle(search => search.Dense != null && search.Lexical == null);
        response.Chunks.Select(chunk => chunk.Id).Should().Contain(["words", "near"]);
    }

    [Fact]
    public async Task A_plugin_fusion__is_computed_here_even_when_the_store_fuses()
    {
        var fusion = new CountingFusion();
        using var harness = new RetrievalHarness(configure: services => services.AddSingleton<IFusionStrategy>(fusion));
        await harness.SeedAsync(new Seed("a", "parental leave policy"));

        await harness.ResponseAsync("parental leave", request => request with { Settings = request.Settings with { Fusion = CountingFusion.StrategyId } });

        fusion.Calls.Should().Be(1);
        harness.Search.Searches.Should().HaveCount(2);
    }

    [Fact]
    public async Task The_relaxed_pass_runs_only_when_the_first_finds_nothing__with_its_own_term_match_and_dense_floor()
    {
        using var harness = new RetrievalHarness(SearchCapabilities.Dense);
        await harness.SeedAsync(new Seed("near-miss", "annual leave carry over rules for staff"));

        // Two of eight terms match: under the 30 % of the first pass, over the 10 % of the relaxed one.
        var response = await harness.ResponseAsync("annual leave zebra quokka marmot ferret otter badger", request => request with { IncludeTrace = true, Settings = request.Settings with { SimilarityThreshold = 0 } });
        var found = await harness.ResponseAsync("annual leave carry over");

        response.Chunks.Select(chunk => chunk.Id).Should().Equal("near-miss");
        var searches = harness.Search.Searches.ToList();
        searches.Should().HaveCount(3, "two passes for the near miss and one for the query that matches at once");
        searches[0].Lexical!.MinimumShouldMatch.Should().Be(0.3);
        searches[1].Lexical!.MinimumShouldMatch.Should().Be(0.1);
        response.Trace!.Steps.Single(step => step.Id == RetrievalSteps.Recall).Notes.Should().Contain(note => note.Contains("relaxed", StringComparison.Ordinal));
        found.Chunks.Should().NotBeEmpty();
    }

    [Fact]
    public async Task The_relaxed_pass_raises_the_dense_floor_to_0_17()
    {
        using var harness = new RetrievalHarness(SearchCapabilities.Lexical);

        await harness.ResponseAsync("nothing indexed yet");

        harness.Search.Searches.Select(search => search.Dense!.MinimumSimilarity).Should().Equal(0.1, 0.17);
    }

    [Fact]
    public async Task A_store_without_full_text__searches_by_vector_alone__and_keyword_similarity_is_still_ranked()
    {
        using var harness = new RetrievalHarness(SearchCapabilities.Lexical);
        await harness.SeedAsync(new Seed("a", "remote working allowance"));

        var response = await harness.ResponseAsync("remote working allowance", request => request with { IncludeTrace = true });

        harness.Search.Searches.Should().ContainSingle().Which.Lexical.Should().BeNull();
        response.Chunks.Single().KeywordSimilarity.Should().BePositive();
        response.Trace!.Steps.Single(step => step.Id == RetrievalSteps.Recall).Notes.Should().Contain("Only the dense leg searched.");
    }

    [Fact]
    public async Task A_query_that_cannot_be_embedded__searches_by_its_terms__and_the_trace_says_why()
    {
        using var harness = new RetrievalHarness();
        harness.Models.Unavailable = true;
        await harness.SeedAsync(new Seed("a", "remote working allowance"));

        var response = await harness.ResponseAsync("remote working allowance", request => request with { IncludeTrace = true, Settings = request.Settings with { SimilarityThreshold = 0 } });

        harness.Search.Searches.Should().ContainSingle().Which.Dense.Should().BeNull();
        response.Chunks.Should().ContainSingle();
        response.Trace!.Steps.Single(step => step.Id == RetrievalSteps.QueryAnalysis).Notes.Should().ContainSingle().Which.Should().Contain("deleted");
    }

    [Fact]
    public async Task The_candidate_limit__is_the_ranking_window_or_the_page_end__plus_the_documents_in_transition()
    {
        using var harness = new RetrievalHarness();
        harness.Transitions.Set = new TransitionSet(new Dictionary<DocumentId, int> { [DocumentId.New()] = 1, [DocumentId.New()] = 1, [DocumentId.New()] = 2 });
        await harness.SeedAsync(new Seed("a", "pension scheme"));

        await harness.ResponseAsync("pension scheme");
        await harness.ResponseAsync("pension scheme", request => request with { Offset = 100, Settings = request.Settings with { TopN = 8 } });

        harness.Search.Searches.Select(search => search.Limit).Should().Equal(64 + 3, 108 + 3);
    }

    [Fact]
    public void The_fusion_spec__follows_the_keyword_weight_and_the_strategy()
    {
        using var harness = new RetrievalHarness();
        using var scope = harness.Services.CreateScope();
        var recall = scope.ServiceProvider.GetServices<IBuiltInRetrievalStep>().OfType<RecallStep>().Single();

        recall.Fusion(new RetrievalSettings { KeywordWeight = 0.25 }).Should().Be(FusionSpec.WeightedSum(0.25, 0.75));
        recall.Fusion(new RetrievalSettings { Fusion = "rrf" }).Should().Be(FusionSpec.ReciprocalRank(60));
        recall.Fusion(new RetrievalSettings { Fusion = "plugin", KeywordWeight = 1 }).Should().Be(FusionSpec.Custom("plugin", 1, 0, 60));
    }

    private sealed class CountingFusion : IFusionStrategy
    {
        public const string StrategyId = "counting";

        public int Calls { get; private set; }

        public string Id => StrategyId;

        public IReadOnlyList<FusedHit> Fuse(IReadOnlyList<RankedList> lists, FusionSpec spec)
        {
            Calls++;
            return new WeightedSumFusion().Fuse(lists, FusionSpec.WeightedSum(0.5, 0.5));
        }
    }
}

/// <summary>The vector the harness's model gives a text.</summary>
internal static class HashEmbeddingProbe
{
    public static float[] Of(string text)
    {
        using var generator = new PrismRag.Testing.Models.HashEmbeddingGenerator(RetrievalHarness.Dimensions);
        return generator.Embed(text);
    }
}

[Trait("Category", "Unit")]
public sealed class GenerationGuardStepTests
{
    private static SearchHit Hit(string id, DocumentId document, int generation) =>
        new(Records.Record(id, document: document) with { Generation = generation }, 1);

    private static async Task<(RetrievalContext Context, RetrievalRun Run, List<(int Offset, int Limit)> Fetches)> GuardAsync(TransitionSet transition, int limit, IReadOnlyList<SearchHit> hits, IReadOnlyList<SearchHit>? more = null)
    {
        var (context, run) = Contexts.For();
        var fetches = new List<(int Offset, int Limit)>();
        run.Transition = transition;
        run.CandidateLimit = limit;
        run.Fetch = (offset, count, _) =>
        {
            fetches.Add((offset, count));
            return Task.FromResult(more ?? []);
        };
        foreach (var hit in hits)
        {
            context.Candidates.Add(hit);
        }

        await new GenerationGuardStep().InvokeAsync(context, Contexts.Done, TestContext.Current.CancellationToken);
        return (context, run, fetches);
    }

    [Fact]
    public async Task A_hit_of_a_generation_that_is_not_active__is_dropped__and_a_document_not_in_transition_is_untouched()
    {
        var moving = DocumentId.New();
        var settled = DocumentId.New();
        var transition = new TransitionSet(new Dictionary<DocumentId, int> { [moving] = 2 });

        var (context, run, _) = await GuardAsync(transition, 10, [Hit("old", moving, 1), Hit("new", moving, 2), Hit("other", settled, 7)]);

        context.Candidates.Select(hit => hit.Record.Id).Should().Equal("new", "other");
        run.TakeNotes().Should().ContainSingle().Which.Should().Contain("1 hits");
    }

    [Fact]
    public async Task A_full_window_left_short__is_refilled_from_the_next_page__once__without_repeats_or_stale_hits()
    {
        var moving = DocumentId.New();
        var transition = new TransitionSet(new Dictionary<DocumentId, int> { [moving] = 2 });

        var (context, _, fetches) = await GuardAsync(transition, 3, [Hit("a", moving, 2), Hit("stale", moving, 1), Hit("b", moving, 2)], [Hit("a", moving, 2), Hit("stale-2", moving, 1), Hit("c", moving, 2)]);

        fetches.Should().Equal((3, 1));
        context.Candidates.Select(hit => hit.Record.Id).Should().Equal("a", "b", "c");
    }

    [Fact]
    public async Task A_window_that_was_not_full__has_nothing_more_to_fetch()
    {
        var moving = DocumentId.New();
        var transition = new TransitionSet(new Dictionary<DocumentId, int> { [moving] = 2 });

        var (context, _, fetches) = await GuardAsync(transition, 10, [Hit("stale", moving, 1), Hit("b", moving, 2)]);

        fetches.Should().BeEmpty();
        context.Candidates.Should().ContainSingle();
    }
}

[Trait("Category", "Unit")]
public sealed class ThresholdAndPageStepTests
{
    private static RankedRecord Ranked(string id, double relevance) => new(Records.Record(id), relevance, 0, 0, 0);

    private static async Task<RetrievalRun> PageAsync(IReadOnlyList<RankedRecord> ranked, double threshold, int topN, int offset = 0)
    {
        var request = new RetrievalRequest("q", [Records.Dataset]) { Offset = offset, Settings = new RetrievalSettings { SimilarityThreshold = threshold, TopN = topN } };
        var (context, run) = Contexts.For(request);
        run.Ranked = ranked;
        await new ThresholdAndPageStep().InvokeAsync(context, Contexts.Done, TestContext.Current.CancellationToken);
        return run;
    }

    [Fact]
    public async Task The_threshold_drops_what_is_below_it__and_keeps_what_is_at_it()
    {
        var run = await PageAsync([Ranked("a", 0.9), Ranked("at", 0.2), Ranked("below", 0.19)], 0.2, 8);

        run.Kept!.Select(record => record.Record.Id).Should().Equal("a", "at");
        run.Page.Should().HaveCount(2);
    }

    [Fact]
    public async Task Top_N_is_never_exceeded__and_page_2_never_repeats_page_1()
    {
        RankedRecord[] ranked = [.. Enumerable.Range(0, 20).Select(index => Ranked($"r{index:00}", 1 - (index / 100.0)))];

        var first = await PageAsync(ranked, 0, 8);
        var second = await PageAsync(ranked, 0, 8, offset: 8);

        first.Page.Should().HaveCount(8);
        second.Page!.Select(record => record.Record.Id).Should().NotIntersectWith(first.Page!.Select(record => record.Record.Id));
        second.Page!.Select(record => record.Record.Id).Should().Equal(ranked.Skip(8).Take(8).Select(record => record.Record.Id));
    }

    [Fact]
    public async Task Equal_scores_keep_the_order_the_ranker_gave__on_every_call()
    {
        RankedRecord[] ranked = [Ranked("x", 0.5), Ranked("a", 0.5), Ranked("m", 0.5)];

        var once = await PageAsync(ranked, 0, 2);
        var again = await PageAsync(ranked, 0, 2);

        once.Page!.Select(record => record.Record.Id).Should().Equal("x", "a").And.Equal(again.Page!.Select(record => record.Record.Id));
    }

    [Fact]
    public async Task Paging_over_the_service__is_stable_for_a_query__and_top_N_stays_within_the_candidates()
    {
        using var harness = new RetrievalHarness();
        await harness.SeedAsync([.. Enumerable.Range(0, 12).Select(index => new Seed($"c{index:00}", $"meal allowance rule {index}", Ordinal: index))]);
        RetrievalRequest Page(RetrievalRequest request, int offset) => request with { Offset = offset, Settings = request.Settings with { TopN = 5, RerankCandidates = 5, SimilarityThreshold = 0 } };

        var first = await harness.ResponseAsync("meal allowance", request => Page(request, 0));
        var second = await harness.ResponseAsync("meal allowance", request => Page(request, 5));
        var firstAgain = await harness.ResponseAsync("meal allowance", request => Page(request, 0));

        first.Chunks.Should().HaveCount(5);
        second.Chunks.Select(chunk => chunk.Id).Should().NotIntersectWith(first.Chunks.Select(chunk => chunk.Id));
        firstAgain.Chunks.Select(chunk => chunk.Id).Should().Equal(first.Chunks.Select(chunk => chunk.Id));
        (await harness.RetrieveAsync("meal", request => request with { Settings = request.Settings with { TopN = 9, RerankCandidates = 8 } })).Error.Code.Should().Be(RetrievalErrors.Invalid);
    }
}

[Trait("Category", "Unit")]
public sealed class HighlighterTests
{
    private static string Highlight(string text, params string[] queryWords)
    {
        var analyzer = Analysis.Analyzers.For("en");
        var terms = queryWords.SelectMany(word => analyzer.Analyze(word, PrismRag.Abstractions.Documents.AnalysisMode.Query)).Select(token => token.Text).ToList();
        return Highlighter.Highlight(text, terms, analyzer);
    }

    [Fact]
    public void Matched_tokens_are_marked__stemmed_forms_included()
    {
        Highlight("Employees claim travel expenses monthly.", "employee", "expense")
            .Should().Be("<em>Employees</em> claim travel <em>expenses</em> monthly.");
    }

    [Fact]
    public void Markup_in_the_source_text__is_escaped__inside_and_outside_a_mark()
    {
        Highlight("<script>alert('budget')</script> & \"budget\"", "budget")
            .Should().Be("&lt;script&gt;alert(&#39;<em>budget</em>&#39;)&lt;/script&gt; &amp; &quot;<em>budget</em>&quot;");
    }

    [Fact]
    public void CJK_text_without_spaces__has_its_matching_tokens_marked()
    {
        var marked = Highlight("年度预算报告已经发布", "预算");

        marked.Should().Contain("<em>").And.Contain("预").And.Contain("</em>");
        marked.Replace("<em>", string.Empty, StringComparison.Ordinal).Replace("</em>", string.Empty, StringComparison.Ordinal).Should().Be("年度预算报告已经发布");
    }

    [Fact]
    public void Without_terms_nothing_is_marked__and_adjacent_marks_are_joined()
    {
        Highlighter.Highlight("a < b", [], Analysis.Analyzers.For("en")).Should().Be("a &lt; b");
        Highlight("annual leave", "annual", "leave").Should().Be("<em>annual</em> <em>leave</em>");
        Highlight("budget-budget", "budget").Should().Contain("<em>budget</em>");
    }
}

[Trait("Category", "Unit")]
public sealed class QueryEmbeddingCacheTests
{
    [Fact]
    public async Task A_query_is_embedded_once_while_its_vector_is_kept__and_again_after_it_expires()
    {
        var clock = new FakeTimeProvider();
        var cache = new QueryEmbeddingCache(new PipelineOptions(), clock);
        var calls = 0;
        Task<ReadOnlyMemory<float>> Embed(CancellationToken _)
        {
            calls++;
            return Task.FromResult<ReadOnlyMemory<float>>(new float[] { calls });
        }

        await cache.GetAsync("m", "q", Embed, TestContext.Current.CancellationToken);
        await cache.GetAsync("m", "q", Embed, TestContext.Current.CancellationToken);
        await cache.GetAsync("other", "q", Embed, TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMinutes(10));
        var fresh = await cache.GetAsync("m", "q", Embed, TestContext.Current.CancellationToken);

        calls.Should().Be(3);
        fresh.Span[0].Should().Be(3);
    }

    [Fact]
    public async Task A_full_cache__drops_its_oldest_vectors()
    {
        var clock = new FakeTimeProvider();
        var cache = new QueryEmbeddingCache(new PipelineOptions { QueryEmbeddingCapacity = 2 }, clock);
        static Task<ReadOnlyMemory<float>> Embed(CancellationToken _) => Task.FromResult<ReadOnlyMemory<float>>(new float[] { 1 });

        await cache.GetAsync("m", "a", Embed, TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromSeconds(1));
        await cache.GetAsync("m", "b", Embed, TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromSeconds(1));
        await cache.GetAsync("m", "c", Embed, TestContext.Current.CancellationToken);

        cache.Count.Should().Be(2);
    }

    [Fact]
    public async Task A_vector_one_host_embedded__is_read_by_another_from_the_shared_cache_without_embedding()
    {
        var shared = new Microsoft.Extensions.Caching.Distributed.MemoryDistributedCache(Microsoft.Extensions.Options.Options.Create(new Microsoft.Extensions.Caching.Memory.MemoryDistributedCacheOptions()));
        var first = new QueryEmbeddingCache(new PipelineOptions(), TimeProvider.System, shared);
        var second = new QueryEmbeddingCache(new PipelineOptions(), TimeProvider.System, shared);
        var calls = 0;
        Task<ReadOnlyMemory<float>> Embed(CancellationToken _)
        {
            calls++;
            return Task.FromResult<ReadOnlyMemory<float>>(new[] { 0.25f, -1.5f, 3f });
        }

        await first.GetAsync("embed@main", "pension scheme", Embed, TestContext.Current.CancellationToken);
        var read = await second.GetAsync("embed@main", "pension scheme", Embed, TestContext.Current.CancellationToken);
        await second.GetAsync("embed@other", "pension scheme", Embed, TestContext.Current.CancellationToken);

        read.ToArray().Should().Equal(0.25f, -1.5f, 3f);
        calls.Should().Be(2, "the second host read the first host's vector, and another model is another vector");
        QueryEmbeddingCache.SharedKey("embed@main", "pension scheme").Should().StartWith("prismrag:query-vector:").And.HaveLength(22 + 64);
    }

    [Fact]
    public async Task Callers_asking_at_once_for_a_query__wait_for_one_embedding()
    {
        var cache = new QueryEmbeddingCache(new PipelineOptions(), TimeProvider.System);
        var release = new TaskCompletionSource<ReadOnlyMemory<float>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        Task<ReadOnlyMemory<float>> Embed(CancellationToken _)
        {
            Interlocked.Increment(ref calls);
            return release.Task;
        }

        var callers = Enumerable.Range(0, 32).Select(_ => cache.GetAsync("m", "q", Embed, TestContext.Current.CancellationToken)).ToList();
        release.SetResult(new float[] { 7 });
        var vectors = await Task.WhenAll(callers);

        calls.Should().Be(1, "the stampede of a popular query embeds it once");
        vectors.Select(vector => vector.ToArray()[0]).Should().OnlyContain(first => first == 7);
    }

    [Fact]
    public async Task A_caller_whose_embedding_was_given_up__by_the_caller_who_started_it__embeds_the_query_itself()
    {
        var cache = new QueryEmbeddingCache(new PipelineOptions(), TimeProvider.System);
        using var first = new CancellationTokenSource();
        var calls = 0;
        async Task<ReadOnlyMemory<float>> Embed(CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(TimeSpan.FromSeconds(30), token);
            return new float[] { 1 };
        }

        var started = cache.GetAsync("m", "q", Embed, first.Token);
        var waiting = cache.GetAsync("m", "q", token => Task.FromResult<ReadOnlyMemory<float>>(new float[] { 2 }), TestContext.Current.CancellationToken);
        await first.CancelAsync();

        await FluentActions.Awaiting(() => started).Should().ThrowAsync<OperationCanceledException>();
        (await waiting).Span[0].Should().Be(2);
    }

    [Fact]
    public async Task A_shared_cache_that_fails__is_a_miss__and_the_query_is_embedded()
    {
        var cache = new QueryEmbeddingCache(new PipelineOptions(), TimeProvider.System, new FailingCache());

        var vector = await cache.GetAsync("m", "q", _ => Task.FromResult<ReadOnlyMemory<float>>(new float[] { 4 }), TestContext.Current.CancellationToken);

        vector.Span[0].Should().Be(4);
    }

    [Fact]
    public async Task The_service_embeds_a_repeated_query_once()
    {
        using var harness = new RetrievalHarness();

        await harness.ResponseAsync("pension scheme");
        await harness.ResponseAsync("Pension   scheme?");

        harness.Models.Resolved.Should().ContainSingle("the normalised query is the key");
    }
}

[Trait("Category", "Unit")]
public sealed class RetrievalServiceTests
{
    private static async Task<RetrievalHarness> SeededAsync()
    {
        var harness = new RetrievalHarness();
        harness.Catalog.Datasets[harness.Dataset] = harness.Catalog.Datasets[harness.Dataset] with { Priority = 0 };
        await harness.SeedAsync(
            new Seed("keyword", "Form RX-4471 must be filed by the end of March.", Ordinal: 0),
            new Seed("semantic", "Staff may stay at home two days a week.", Document: DocumentId.New(), Vector: HashEmbeddingProbe.Of("remote working policy RX-4471")),
            new Seed("unrelated", "The canteen opens at eight.", Document: DocumentId.New()));
        return harness;
    }

    [Fact]
    public async Task A_keyword_only_match_and_a_semantic_only_match__are_both_returned()
    {
        using var harness = await SeededAsync();

        var response = await harness.ResponseAsync("remote working policy RX-4471", request => request with { Settings = request.Settings with { SimilarityThreshold = 0.05 } });

        var keyword = response.Chunks.Single(chunk => chunk.Id == "keyword");
        var semantic = response.Chunks.Single(chunk => chunk.Id == "semantic");
        keyword.KeywordSimilarity.Should().BePositive();
        semantic.KeywordSimilarity.Should().Be(0);
        semantic.SemanticSimilarity.Should().BeApproximately(1, 1e-6);
    }

    [Fact]
    public async Task A_threshold_of_1__returns_nothing()
    {
        using var harness = await SeededAsync();

        var response = await harness.ResponseAsync("remote working policy RX-4471", request => request with { Settings = request.Settings with { SimilarityThreshold = 1 } });

        response.Chunks.Should().BeEmpty();
        response.Total.Should().Be(0);
        response.Documents.Should().BeEmpty();
    }

    [Fact]
    public async Task A_keyword_weight_of_1__orders_by_keyword_similarity()
    {
        using var harness = await SeededAsync();

        var response = await harness.ResponseAsync("remote working policy RX-4471", request => request with { Settings = request.Settings with { KeywordWeight = 1, SimilarityThreshold = 0 } });

        response.Chunks.Select(chunk => chunk.KeywordSimilarity).Should().BeInDescendingOrder();
        response.Chunks[0].Id.Should().Be("keyword");
    }

    [Fact]
    public async Task The_response_carries_the_three_scores__the_source_of_each_chunk__and_the_document_aggregates()
    {
        using var harness = await SeededAsync();

        var response = await harness.ResponseAsync("RX-4471 filed", request => request with { Settings = request.Settings with { SimilarityThreshold = 0 } });

        var chunk = response.Chunks.Single(found => found.Id == "keyword");
        chunk.Relevance.Should().BeApproximately((0.7 * chunk.KeywordSimilarity) + (0.3 * chunk.SemanticSimilarity) + chunk.FeatureBoost, 1e-9);
        (chunk.Document, chunk.DocumentName, chunk.Dataset, chunk.Kind).Should().Be((harness.Document, $"{harness.Document}.txt", harness.Dataset, "text"));
        chunk.Pages.Should().Equal(1);
        chunk.HeadingPath.Should().Equal("Chapter");
        chunk.HighlightedText.Should().Contain("<em>");
        response.Documents.Should().HaveCount(response.Total).And.BeInDescendingOrder(aggregate => aggregate.BestScore);
        response.Documents.Single(aggregate => aggregate.Document == harness.Document).Should().BeEquivalentTo(new { Name = $"{harness.Document}.txt", Hits = 1, BestScore = chunk.Relevance });
    }

    [Fact]
    public async Task The_trace_is_returned_only_when_asked_for__and_names_every_step()
    {
        using var harness = await SeededAsync();

        var without = await harness.ResponseAsync("RX-4471");
        var with = await harness.ResponseAsync("RX-4471", request => request with { IncludeTrace = true });

        without.Trace.Should().BeNull();
        with.Trace!.Steps.Should().HaveCount(15, "the expansion slot holds the parent, structure and graph expansions, slot 150 the document access lists and slot 690 compiled access");
        with.Trace.Query.Should().Be("rx-4471");
    }

    [Fact]
    public async Task Highlighting_off__leaves_the_highlighted_text_out__and_the_datasets_priority_is_the_one_used()
    {
        using var harness = await SeededAsync();
        harness.Catalog.Datasets[harness.Dataset] = harness.Catalog.Datasets[harness.Dataset] with { Priority = 3 };

        var response = await harness.ResponseAsync("RX-4471", request => request with { Settings = request.Settings with { Highlight = false } });

        response.Chunks.Should().OnlyContain(chunk => chunk.HighlightedText == null);
        response.Chunks.Should().OnlyContain(chunk => chunk.FeatureBoost == 3, "the dataset's priority now, not the one it was indexed with");
    }

    [Theory]
    [InlineData("question")]
    [InlineData("datasets")]
    [InlineData("documents")]
    [InlineData("similarityThreshold")]
    [InlineData("keywordWeight")]
    [InlineData("rerankCandidates")]
    [InlineData("topN")]
    [InlineData("offset")]
    [InlineData("fusion")]
    [InlineData("kinds")]
    public async Task A_field_out_of_its_range__is_refused__naming_it(string field)
    {
        using var harness = new RetrievalHarness();

        var result = await harness.RetrieveAsync("budget", request => field switch
        {
            "question" => request with { Question = " " },
            "datasets" => request with { Datasets = [] },
            "documents" => request with { Documents = [default] },
            "similarityThreshold" => request with { Settings = request.Settings with { SimilarityThreshold = 1.5 } },
            "keywordWeight" => request with { Settings = request.Settings with { KeywordWeight = -0.1 } },
            "rerankCandidates" => request with { Settings = request.Settings with { RerankCandidates = 1025 } },
            "topN" => request with { Settings = request.Settings with { TopN = 0 } },
            "offset" => request with { Offset = -1 },
            "fusion" => request with { Settings = request.Settings with { Fusion = "unknown" } },
            _ => request with { Settings = request.Settings with { Kinds = [] } },
        });

        result.Error.Code.Should().Be(RetrievalErrors.Invalid);
        result.Error.Message.Should().StartWith(field);
    }

    [Fact]
    public async Task The_bounds_of_the_ranges__are_accepted()
    {
        using var harness = new RetrievalHarness();

        var low = await harness.RetrieveAsync("budget", request => request with { Settings = new RetrievalSettings { SimilarityThreshold = 0, KeywordWeight = 0, RerankCandidates = 1, TopN = 1 } });
        var high = await harness.RetrieveAsync("budget", request => request with { Offset = 0, Settings = new RetrievalSettings { SimilarityThreshold = 1, KeywordWeight = 1, RerankCandidates = 1024, TopN = 1024, Fusion = "rrf" } });

        low.IsSuccess.Should().BeTrue();
        high.IsSuccess.Should().BeTrue();
    }
}

[Trait("Category", "Unit")]
public sealed class PipelineOptionsTests
{
    [Fact]
    public void The_defaults_are_those_of_the_design__and_settings_out_of_range_are_refused()
    {
        var options = new PipelineOptions();

        (options.LexicalTopK, options.DenseTopK, options.MinimumSimilarity, options.RelaxedMinimumShouldMatch, options.RelaxedMinimumSimilarity).Should().Be((1024, 1024, 0.1, 0.1, 0.17));
        (options.QueryEmbeddingLifetime, options.QueryEmbeddingCapacity).Should().Be((TimeSpan.FromMinutes(10), 10_000));
        options.Problem().Should().BeNull();
        new PipelineOptions { LexicalTopK = 1025 }.Problem().Should().Contain("candidates");
        new PipelineOptions { DenseTopK = 0 }.Problem().Should().Contain("candidates");
        new PipelineOptions { RelaxedMinimumSimilarity = 1.1 }.Problem().Should().Contain("floors");
        new PipelineOptions { QueryEmbeddingCapacity = 0 }.Problem().Should().Contain("kept");
        new PipelineOptions { QueryEmbeddingLifetime = TimeSpan.Zero }.Problem().Should().Contain("kept");
        new RetrievalOptions { Pipeline = new PipelineOptions { DenseTopK = 0 } }.Problem().Should().Contain("candidates");
    }
}

[Trait("Category", "Unit")]
public sealed class RetrievalCheckTests
{
    private static async Task<Result> CheckAsync(RetrievalHarness harness, IReadOnlyList<DatasetId> datasets, RetrievalSettings? settings = null)
    {
        await using var scope = harness.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IRetrievalService>().CheckAsync(datasets, settings ?? RetrievalSettings.Default, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task No_datasets_and_readable_datasets_of_one_model__pass()
    {
        using var harness = new RetrievalHarness();

        (await CheckAsync(harness, [])).IsSuccess.Should().BeTrue("an assistant may chat without datasets");
        (await CheckAsync(harness, [harness.Dataset, harness.Dataset])).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Settings_out_of_range__an_unknown_fusion__an_unseen_dataset__and_two_models__are_refused()
    {
        using var harness = new RetrievalHarness();
        var other = DatasetId.New();
        harness.Catalog.Datasets[other] = new SearchableDataset(other, harness.Workspace, "Other", "en", "wide@main@scripted", 32, 0);

        var range = await CheckAsync(harness, [], new RetrievalSettings { TopN = 100 });
        var fusion = await CheckAsync(harness, [], new RetrievalSettings { Fusion = "unknown" });
        var unseen = await CheckAsync(harness, [DatasetId.New()]);
        var models = await CheckAsync(harness, [harness.Dataset, other]);

        ((ValidationError)range.Error).Errors.Keys.Should().Equal("topN");
        ((ValidationError)fusion.Error).Errors.Keys.Should().Equal("fusion");
        unseen.Error.Code.Should().Be(RetrievalErrors.DatasetNotFound);
        models.Error.Code.Should().Be(RetrievalErrors.EmbeddingModelsDiffer);
    }

    [Fact]
    public void The_settings_check_their_own_ranges()
    {
        RetrievalSettings.Default.Problem().Should().BeNull();
        new RetrievalSettings { Fusion = " " }.Problem().Should().StartWith("fusion");
        new RetrievalSettings { RerankCandidates = RetrievalSettings.MaximumCandidates + 1 }.Problem().Should().StartWith("rerankCandidates");
        new RetrievalSettings { Kinds = [] }.Problem().Should().StartWith("kinds");
        FluentActions.Invoking(() => RetrievalService.SettingsProblem(null!, [])).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => RetrievalService.SettingsProblem(RetrievalSettings.Default, null!)).Should().Throw<ArgumentNullException>();
    }
}

/// <summary>A distributed cache whose server cannot be reached.</summary>
internal sealed class FailingCache : Microsoft.Extensions.Caching.Distributed.IDistributedCache
{
    public byte[]? Get(string key) => throw Unreachable();

    public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => throw Unreachable();

    public void Set(string key, byte[] value, Microsoft.Extensions.Caching.Distributed.DistributedCacheEntryOptions options) => throw Unreachable();

    public Task SetAsync(string key, byte[] value, Microsoft.Extensions.Caching.Distributed.DistributedCacheEntryOptions options, CancellationToken token = default) => throw Unreachable();

    public void Refresh(string key) => throw Unreachable();

    public Task RefreshAsync(string key, CancellationToken token = default) => throw Unreachable();

    public void Remove(string key) => throw Unreachable();

    public Task RemoveAsync(string key, CancellationToken token = default) => throw Unreachable();

    private static PrismRag.Abstractions.Errors.TransientPortException Unreachable() => new("The cache cannot be reached.");
}
