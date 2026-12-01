using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.AI.Context;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using static PrismRag.Plugins.Nodes.Tests.NodesHarness;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>The Retrieval node over a recorded retrieval service (WP-6.6).</summary>
[Trait("Category", "Unit")]
public sealed class RetrievalNodeTests
{
    private static readonly string _dataset = DatasetId.New().ToString();

    private static async Task<RunResult> SearchAsync(FakeRetrieval retrieval, object config, string query = "Capital?")
    {
        await using var services = ModelServices.Build(new FakeModels(), collection => collection.AddSingleton<IRetrievalService>(retrieval));
        return await RunAsync(Canvas([Begin(), Node("search", "retrieval", config)], [Edge("begin", "search")]), new AgentRunInput { Query = query }, services: services);
    }

    [Fact]
    public async Task The_query_datasets_and_settings__are_passed_to_the_retrieval_service()
    {
        var retrieval = new FakeRetrieval(FakeRetrieval.Chunk("Oslo."));

        await SearchAsync(retrieval, new { datasets = new[] { _dataset }, query = "About {{sys.query}}", settings = new { topN = 3, similarityThreshold = 0.5, keywordWeight = 0.3 } });

        var request = retrieval.Requests.Single();
        (request.Question, request.Datasets.Single().ToString()).Should().Be(("About Capital?", _dataset));
        (request.Settings.TopN, request.Settings.SimilarityThreshold, request.Settings.KeywordWeight).Should().Be((3, 0.5, 0.3));
    }

    [Fact]
    public async Task The_formatted_content__is_the_knowledge_format__and_the_results_carry_documents_and_scores()
    {
        var chunks = new[] { FakeRetrieval.Chunk("Oslo is the capital.", "Atlas", page: 4, relevance: 0.8), FakeRetrieval.Chunk("Bergen is a city.") };
        var run = await SearchAsync(new FakeRetrieval(chunks), new { datasets = new[] { _dataset } });

        var outputs = run.Outputs("search");
        var expected = KnowledgeFormatter.Knowledge([.. chunks.Select((chunk, index) => KnowledgeContextProvider.Source(index + 1, chunk))]);
        outputs.GetProperty("formalized_content").GetString().Should().Be(expected);
        var first = outputs.GetProperty("results")[0];
        (first.GetProperty("id").GetInt32(), first.GetProperty("documentName").GetString(), first.GetProperty("score").GetDouble(), first.GetProperty("pages")[0].GetInt32())
            .Should().Be((1, "Atlas", 0.8, 4));
    }

    [Fact]
    public async Task An_empty_result__writes_empty_outputs__and_is_not_an_error()
    {
        var empty = await SearchAsync(new FakeRetrieval(), new { datasets = new[] { _dataset } });
        var noDatasets = await SearchAsync(new FakeRetrieval(FakeRetrieval.Chunk("x")), new { });
        var noQuery = await SearchAsync(new FakeRetrieval(FakeRetrieval.Chunk("x")), new { datasets = new[] { _dataset } }, query: string.Empty);

        foreach (var run in new[] { empty, noDatasets, noQuery })
        {
            run.Failures.Should().BeEmpty();
            run.Outputs("search").GetProperty("formalized_content").GetString().Should().BeEmpty();
            run.Outputs("search").GetProperty("results").GetArrayLength().Should().Be(0);
        }
    }

    [Fact]
    public async Task A_second_retrieval__numbers_its_sources_after_the_first()
    {
        var retrieval = new FakeRetrieval(FakeRetrieval.Chunk("a"), FakeRetrieval.Chunk("b"));
        await using var services = ModelServices.Build(new FakeModels(), collection => collection.AddSingleton<IRetrievalService>(retrieval));

        var run = await RunAsync(
            Canvas([Begin(), Node("one", "retrieval", new { datasets = new[] { _dataset } }), Node("two", "retrieval", new { datasets = new[] { _dataset } })], [Edge("begin", "one"), Edge("one", "two")]),
            new AgentRunInput { Query = "q" },
            services: services);

        run.Outputs("two").GetProperty("results").EnumerateArray().Select(result => result.GetProperty("id").GetInt32()).Should().Equal(3, 4);
    }

    [Fact]
    public async Task A_refused_retrieval__a_dataset_that_is_not_an_id__and_no_retrieval_service__fail_the_node()
    {
        var refused = await SearchAsync(new FakeRetrieval { Failure = Error.NotFound("dataset.not_found", "No such dataset.") }, new { datasets = new[] { _dataset } });
        var notAnId = await SearchAsync(new FakeRetrieval(), new { datasets = new[] { "manual" } });
        var noService = await RunAsync(Canvas([Begin(), Node("search", "retrieval", new { datasets = new[] { _dataset } })], [Edge("begin", "search")]), new AgentRunInput { Query = "q" });

        refused.Failures.Should().ContainSingle(failure => failure.StartsWith("dataset.not_found", StringComparison.Ordinal));
        notAnId.Failures.Should().ContainSingle(failure => failure.StartsWith(RunLimits.InputFailedCode, StringComparison.Ordinal));
        noService.Failures.Should().ContainSingle(failure => failure.StartsWith("agent.unavailable", StringComparison.Ordinal));
    }

    [Fact]
    public void Validation__refuses_settings_out_of_range()
    {
        var graph = new GraphValidationContext(NodeCategory.Agent, [], []);
        var factory = new RetrievalNodeFactory();

        factory.Validate(new NodeDefinition("s", "retrieval", ModelServices.Json(new { settings = new { topN = 3 } })), graph).IsValid.Should().BeTrue();
        factory.Validate(new NodeDefinition("s", "retrieval", ModelServices.Json(new { settings = new { similarityThreshold = 7 } })), graph).Issues.Should().ContainSingle(issue => issue.Field == "settings");
    }
}
