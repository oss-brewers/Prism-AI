using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Plugins.Strategies;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Tests;

/// <summary>The graph strategy in local mode (C5.5, <c>GraphLocalTests</c>; L08, section 4).</summary>
[Trait("Category", "Unit")]
public sealed class GraphLocalTests
{
    internal static readonly DatasetId _dataset = DatasetId.New();

    internal static RankedChunk Chunk(string id, double relevance = 0.5) =>
        new(id, "text", $"Text of {id}.", null, DocumentId.New(), "Handbook", _dataset, [1], null, null, [], null, null, relevance, relevance, relevance, 0);

    // Answers entity searches with the entity records given, read-backs with the chunks they name, and other runs with the plain result.
    // Community searches are answered with the reports given, at the level given only.
    internal sealed class Pipeline(IReadOnlyList<RankedChunk> entities, IReadOnlyList<RankedChunk> plain, IReadOnlyList<RankedChunk>? communities = null, long communityLevel = 1) : IRetrievalPipeline
    {
        public List<PipelineRequest> Requests { get; } = [];

        public Task<Result<PipelineResult>> RunAsync(PipelineRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            IReadOnlyList<RankedChunk> chunks = request.Settings?.Kinds is [CompiledRecords.Community]
                ? request.ExtraFilter is EqualsFilter { Field: IndexFields.Level } level && level.Value.Value is long asked && asked == communityLevel ? communities ?? [] : []
                : request.Settings?.Kinds is [CompiledRecords.Entity]
                ? entities
                : request.ExtraFilter is InFilter { Field: IndexFields.ChunkId } wanted
                    ? [.. wanted.Values.Select(value => value.Value as string).Where(id => id is not null && _known.Contains(id)).Select(id => Chunk(id!, 0.6))]
                    : plain;
            return Task.FromResult(Result.Success(new PipelineResult(chunks, [], chunks.Count) { Query = request.Question }));
        }

        private static readonly string[] _known = ["leave-policy", "manager-approval", "carry-over", "payroll"];
    }

    internal sealed class Navigation(bool compiled = true) : INavigationService
    {
        public Task<bool> HasArtifactsAsync(IReadOnlyList<DatasetId> datasets, CancellationToken cancellationToken) => Task.FromResult(compiled);

        public Task<IReadOnlyList<NavigatedDocument>> RouteAsync(IReadOnlyList<DatasetId> datasets, string query, int limit, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<NavigatedDocument>>([]);

        public Task<DocumentStructure?> StructureAsync(IReadOnlyList<DatasetId> datasets, DocumentId document, string? query, CancellationToken cancellationToken) => Task.FromResult<DocumentStructure?>(null);

        public Task<IReadOnlyList<string>> SectionOfAsync(DatasetId dataset, DocumentId document, string chunkId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<GraphNeighbourhood>> NeighboursAsync(IReadOnlyList<DatasetId> datasets, string query, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<GraphNeighbourhood>>([]);

        public Task<IReadOnlyList<GraphEntity>> EntitiesAsync(IReadOnlyList<DatasetId> datasets, string? query, IReadOnlyList<string>? keys, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GraphEntity>>([.. new[]
            {
                new GraphEntity(_dataset, "entity/annual-leave", "Annual leave", "policy", "Paid time off.") { SourceChunkIds = ["leave-policy"] },
            }.Where(entity => keys is null || keys.Contains(entity.Key))]);

        public Task<IReadOnlyList<GraphRelation>> RelationsAsync(DatasetId dataset, string key, int depth, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GraphRelation>>(key == "entity/annual-leave"
                ? [
                    new GraphRelation("entity/annual-leave", "entity/manager", "approved by", 4, 1) { FromName = "Annual leave", ToName = "Manager", SourceChunkIds = ["manager-approval"] },
                    new GraphRelation("entity/annual-leave", "entity/carry-over", "limited by", 2, 1) { SourceChunkIds = ["carry-over"] },
                ]
                : []);
    }

    internal sealed class Services(INavigationService? navigation) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(INavigationService) ? navigation : null;
    }

    internal sealed class NoModels : IStrategyModels
    {
        public ValueTask<IChatClient> ChatAsync(string feature, string? target, CancellationToken cancellationToken) => throw new InvalidOperationException("The graph strategy calls no model in local mode.");
    }

    internal static StrategyContext Context(IRetrievalPipeline pipeline, INavigationService? navigation, object? settings = null, int topN = 5, IStrategyModels? models = null)
    {
        var request = new RetrievalRequest("Who approves annual leave?", [_dataset]);
        return new StrategyContext
        {
            Request = new ResolvedRetrieval(request, GraphStrategy.Id, RetrievalSettings.Default with { TopN = topN }, [_dataset]),
            Principal = new KnowledgePrincipal(WorkspaceId.New(), "dana", PrincipalKind.User),
            Settings = JsonSerializer.SerializeToElement(settings ?? new { }),
            Deadline = DateTimeOffset.UtcNow.AddMinutes(1),
            Budget = new StrategyBudget(8, 50_000),
            Pipeline = pipeline,
            Models = models ?? new NoModels(),
            Services = new Services(navigation),
        };
    }

    internal static readonly IReadOnlyList<RankedChunk> _entityRecords = [Chunk("entity/annual-leave@" + _dataset, 0.9)];

    internal static readonly IReadOnlyList<RankedChunk> _plain = [Chunk("payroll", 0.8), Chunk("travel", 0.7), Chunk("leave-policy", 0.65), Chunk("expenses", 0.6), Chunk("canteen", 0.5), Chunk("parking", 0.4)];

    [Fact]
    public async Task Entities_the_question_names__bring_the_passages_of_their_relations__marked_as_through_an_entity()
    {
        var pipeline = new Pipeline(_entityRecords, _plain);

        var response = (await new GraphStrategy().RetrieveAsync(Context(pipeline, new Navigation(), new { share = 0.6 }), TestContext.Current.CancellationToken)).Value;

        var viaEntity = response.Chunks.Where(chunk => chunk.Via == "entity").Select(chunk => chunk.Id).ToList();
        viaEntity.Should().BeEquivalentTo(["leave-policy", "manager-approval", "carry-over"]);
        viaEntity[0].Should().Be("leave-policy", "the entity's own passage weighs most, then the stronger relation's");
        viaEntity[1].Should().Be("manager-approval");
        response.Chunks.Single(chunk => chunk.Id == "manager-approval").ViaRelation.Should().Be("Annual leave approved by Manager");
        response.Chunks.Single(chunk => chunk.Id == "leave-policy").ViaRelation.Should().Be("Annual leave");
        response.Chunks.Select(chunk => chunk.Id).Should().OnlyHaveUniqueItems().And.HaveCount(5);
        response.Graph!.Entities.Should().ContainSingle().Which.Name.Should().Be("Annual leave");
        response.Graph.Relations.Should().HaveCount(2);
        response.Completeness.Should().Be(Completeness.Complete);
    }

    [Fact]
    public async Task The_share__bounds_how_many_results_come_through_the_graph()
    {
        var pipeline = new Pipeline(_entityRecords, _plain);

        var response = (await new GraphStrategy().RetrieveAsync(Context(pipeline, new Navigation(), new { share = 0.2 }), TestContext.Current.CancellationToken)).Value;

        response.Chunks.Count(chunk => chunk.Via == "entity").Should().Be(1);
        response.Chunks[0].Id.Should().Be("leave-policy");
        response.Chunks.Skip(1).Select(chunk => chunk.Id).Should().Equal("payroll", "travel", "expenses", "canteen");
    }

    [Fact]
    public async Task Entity_types__narrow_the_entity_search__and_entity_records_are_searched_by_kind()
    {
        var pipeline = new Pipeline(_entityRecords, _plain);

        await new GraphStrategy().RetrieveAsync(Context(pipeline, new Navigation(), new { entityTypes = new[] { "policy" }, entities = 3 }), TestContext.Current.CancellationToken);

        var entitySearch = pipeline.Requests[0];
        entitySearch.Settings!.Kinds.Should().Equal(CompiledRecords.Entity);
        entitySearch.Settings.TopN.Should().Be(3);
        entitySearch.ExtraFilter.Should().Be(Filter.In(IndexFields.EntityType, "policy"));
    }

    [Fact]
    public async Task Without_a_compiled_graph__answers_as_hybrid__partial_at_requirements()
    {
        var pipeline = new Pipeline(_entityRecords, _plain);
        var context = Context(pipeline, new Navigation(compiled: false));

        var response = (await new GraphStrategy().RetrieveAsync(context, TestContext.Current.CancellationToken)).Value;

        pipeline.Requests.Should().ContainSingle();
        response.Chunks.Select(chunk => chunk.Id).Should().Equal(_plain.Select(chunk => chunk.Id));
        response.Completeness.Should().Be(Completeness.StoppedAt("requirements"));
        context.Trace.Should().ContainSingle().Which.Notes.Single().Should().Contain("no compiled graph");
    }

    [Fact]
    public async Task When_no_entity_matches__answers_as_hybrid_with_a_note()
    {
        var pipeline = new Pipeline([Chunk("travel", 0.3)], _plain);
        var context = Context(pipeline, new Navigation());

        var response = (await new GraphStrategy().RetrieveAsync(context, TestContext.Current.CancellationToken)).Value;

        response.Chunks.Should().OnlyContain(chunk => chunk.Via != "entity");
        response.Completeness.Should().Be(Completeness.Complete);
        response.Graph.Should().BeNull();
        context.Trace.Should().ContainSingle().Which.Notes.Single().Should().Contain("No entity matched");
    }

    [Theory]
    [InlineData("entity/annual-leave@6a1f", "entity/annual-leave")]
    [InlineData("entity/a@b@6a1f", "entity/a@b")]
    [InlineData("chunk-12", null)]
    [InlineData("claim/x@6a1f", null)]
    public void The_entity_key__is_read_from_the_record_id(string id, string? key) => GraphStrategy.KeyOf(id).Should().Be(key);

    [Fact]
    public async Task Graph__keeps_the_rules_of_the_pipeline_as_a_service()
    {
        var faults = await PrismRag.Conformance.StrategyKit.RunAsync(new GraphStrategy(), TestContext.Current.CancellationToken);

        faults.Should().BeEmpty();
    }
}

/// <summary>The graph strategy in global and mixed modes (C5.6, <c>GraphGlobalTests</c>; L08, section 4).</summary>
[Trait("Category", "Unit")]
public sealed class GraphGlobalTests
{
    private static RankedChunk Report(string key, string title, string text) =>
        GraphLocalTests.Chunk($"{key}@{GraphLocalTests._dataset}", 0.5) with { Kind = CompiledRecords.Community, DocumentName = title, Text = text };

    private static readonly IReadOnlyList<RankedChunk> _reports =
    [
        Report("community/1/leave", "Leave and approvals", "Managers approve annual leave."),
        Report("community/1/canteen", "Canteen", "The canteen opens at noon."),
        Report("community/1/payroll", "Payroll", "Pay is monthly."),
    ];

    // Rates each report in the prompt by its title: leave reports matter, others hardly; counts its calls and can run out of budget.
    private sealed class MapModels(int budget = int.MaxValue) : IStrategyModels
    {
        private int _calls;

        public List<string> Features { get; } = [];

        public ValueTask<IChatClient> ChatAsync(string feature, string? target, CancellationToken cancellationToken)
        {
            lock (Features)
            {
                Features.Add(feature);
            }

            return Interlocked.Increment(ref _calls) > budget ? throw new StrategyBudgetExhaustedException() : ValueTask.FromResult<IChatClient>(new Chat());
        }

        private sealed class Chat : IChatClient
        {
            public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            {
                var prompt = messages.Last().Text;
                var reports = prompt.Split("<report n=\"", StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(part =>
                {
                    var n = int.Parse(part[..part.IndexOf('"', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture);
                    var leave = part.Contains("Leave", StringComparison.Ordinal);
                    return new
                    {
                        n,
                        rating = leave ? 0.9 : 0.1,
                        points = leave
                            ? new object[] { new { text = "Managers approve leave.", rating = 0.9 }, new { text = "Approval comes before booking.", rating = 0.6 } }
                            : [new { text = "Something unrelated.", rating = 0.1 }],
                    };
                });
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, JsonSerializer.Serialize(new { reports }))));
            }

            public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public object? GetService(Type serviceType, object? serviceKey = null) => null;

            public void Dispose()
            {
            }
        }
    }

    [Fact]
    public async Task A_corpus_wide_question__is_answered_by_points_with_their_community__best_first__above_the_threshold()
    {
        var pipeline = new GraphLocalTests.Pipeline([], GraphLocalTests._plain, _reports);
        var models = new MapModels();

        var response = (await new GraphStrategy().RetrieveAsync(GraphLocalTests.Context(pipeline, new GraphLocalTests.Navigation(), new { mode = "global", mapBatch = 2 }, models: models), TestContext.Current.CancellationToken)).Value;

        response.Chunks.Select(chunk => chunk.Text).Should().Equal("Managers approve leave.", "Approval comes before booking.");
        response.Chunks.Should().OnlyContain(chunk => chunk.Via == "community" && chunk.ViaRelation == "Leave and approvals" && chunk.Kind == CompiledRecords.Community);
        response.Chunks[0].Id.Should().StartWith("community/1/leave@");
        response.Completeness.Should().Be(Completeness.Complete);
        models.Features.Should().HaveCount(2, "three reports in batches of two").And.OnlyContain(feature => feature == "graph.map");
        pipeline.Requests[0].Settings!.Kinds.Should().Equal(CompiledRecords.Community);
    }

    [Fact]
    public async Task The_map_s_budget__ends_it_as_partial()
    {
        var pipeline = new GraphLocalTests.Pipeline([], GraphLocalTests._plain, _reports);

        var response = (await new GraphStrategy().RetrieveAsync(GraphLocalTests.Context(pipeline, new GraphLocalTests.Navigation(), new { mode = "global", mapBatch = 1 }, models: new MapModels(budget: 1)), TestContext.Current.CancellationToken)).Value;

        response.Completeness.Should().Be(Completeness.StoppedAt("budget"));
    }

    [Fact]
    public async Task Without_reports_at_the_level__level_0_is_read__and_without_any__it_answers_as_hybrid()
    {
        var atZero = new GraphLocalTests.Pipeline([], GraphLocalTests._plain, _reports, communityLevel: 0);
        var none = new GraphLocalTests.Pipeline([], GraphLocalTests._plain);

        var fromZero = (await new GraphStrategy().RetrieveAsync(GraphLocalTests.Context(atZero, new GraphLocalTests.Navigation(), new { mode = "global" }, models: new MapModels()), TestContext.Current.CancellationToken)).Value;
        var hybrid = (await new GraphStrategy().RetrieveAsync(GraphLocalTests.Context(none, new GraphLocalTests.Navigation(), new { mode = "global" }, models: new MapModels()), TestContext.Current.CancellationToken)).Value;

        fromZero.Chunks.Should().NotBeEmpty();
        hybrid.Chunks.Select(chunk => chunk.Id).Should().Equal(GraphLocalTests._plain.Select(chunk => chunk.Id));
        hybrid.Completeness.Should().Be(Completeness.StoppedAt("requirements"));
    }

    [Fact]
    public async Task Mixed__adds_the_points_after_the_local_passages_only_when_the_entities_are_few_or_weak()
    {
        var weak = new GraphLocalTests.Pipeline([], GraphLocalTests._plain, _reports);
        var strong = new GraphLocalTests.Pipeline([.. Enumerable.Range(0, 8).Select(i => GraphLocalTests.Chunk($"entity/e{i}@{GraphLocalTests._dataset}", 0.9))], GraphLocalTests._plain, _reports);
        var models = new MapModels();

        var withPoints = (await new GraphStrategy().RetrieveAsync(GraphLocalTests.Context(weak, new GraphLocalTests.Navigation(), new { mode = "mixed" }, models: models), TestContext.Current.CancellationToken)).Value;
        var without = (await new GraphStrategy().RetrieveAsync(GraphLocalTests.Context(strong, new GraphLocalTests.Navigation(), new { mode = "mixed" }, models: new GraphLocalTests.NoModels()), TestContext.Current.CancellationToken)).Value;

        withPoints.Chunks.TakeLast(2).Should().OnlyContain(chunk => chunk.Via == "community");
        withPoints.Chunks.SkipLast(2).Should().NotBeEmpty().And.OnlyContain(chunk => chunk.Via != "community");
        without.Chunks.Should().NotContain(chunk => chunk.Via == "community");
    }

    [Theory]
    [InlineData("""{"reports":[{"n":1,"rating":0.8,"points":[{"text":"A."},{"text":"B.","rating":0.2}]}]}""", 2)]
    [InlineData("""{"reports":[{"n":3,"rating":0.8,"points":[{"text":"Out of range."}]}]}""", 0)]
    [InlineData("not json", 0)]
    public void The_map_answer__is_read_by_report__each_point_with_its_rating_or_its_report_s(string answer, int points)
    {
        var parsed = GraphStrategy.ParseMap(answer, 2).ToList();

        parsed.Should().HaveCount(points);
        if (points == 2)
        {
            parsed.Select(point => point.Rating).Should().Equal(0.8, 0.2);
        }
    }
}
