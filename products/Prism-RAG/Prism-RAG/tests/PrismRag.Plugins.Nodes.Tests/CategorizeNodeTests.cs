using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.Testing.Models;
using static PrismRag.Plugins.Nodes.Tests.NodesHarness;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>The Categorize node with a chat model and with a decision model (WP-6.6).</summary>
[Trait("Category", "Unit")]
public sealed class CategorizeNodeTests
{
    private static readonly object[] _categories =
    [
        new { name = "billing", description = "Invoices and payments.", examples = new[] { "Where is my invoice?" } },
        new { name = "support", description = "Something does not work." },
    ];

    private static string CategorizeCanvas(object config) => Canvas(
        [Begin(), Node("sort", "categorize", config), Node("pay", "message", new { text = "billing" }), Node("help", "message", new { text = "support" }), Node("other", "message", new { text = "other" })],
        [Edge("begin", "sort"), Edge("sort", "pay", "billing"), Edge("sort", "help", "support"), Edge("sort", "other", "default")]);

    [Fact]
    public async Task A_chat_model_chooses_a_category__with_structured_output__and_the_run_goes_on_its_port()
    {
        using var model = new ScriptedChatClient().Reply("{\"category\":\"billing\"}");
        await using var services = ModelServices.Build(new FakeModels(model));

        var run = await RunAsync(CategorizeCanvas(new { categories = _categories, instructions = "Be strict." }), new AgentRunInput { Query = "My invoice is wrong" }, services: services);

        run.Completed.Should().Equal("begin:default", "sort:billing", "pay:default");
        run.Outputs("sort").GetProperty("category_name").GetString().Should().Be("billing");
        var request = model.Requests.Single();
        request.LastUserText.Should().Be("My invoice is wrong");
        request.Messages[0].Text.Should().Contain("billing: Invoices and payments. Examples: Where is my invoice?").And.Contain("Be strict.");
        request.Options!.ResponseFormat.Should().BeOfType<ChatResponseFormatJson>();
    }

    [Fact]
    public async Task A_category_the_model_does_not_know__takes_the_default_port__and_a_bare_name_is_read_as_one()
    {
        using var model = new ScriptedChatClient().Reply("{\"category\":\"sales\"}").Reply("Support.");
        await using var services = ModelServices.Build(new FakeModels(model));

        var unknown = await RunAsync(CategorizeCanvas(new { categories = _categories }), new AgentRunInput { Query = "Buy" }, services: services);
        var bare = await RunAsync(CategorizeCanvas(new { categories = _categories, query = "It broke: {{sys.query}}" }), new AgentRunInput { Query = "x" }, services: services);

        unknown.Completed.Should().Contain("sort:default").And.Contain("other:default");
        bare.Completed.Should().Contain("sort:support");
        model.Requests[1].LastUserText.Should().Be("It broke: x");
    }

    [Theory]
    [InlineData(new[] { 0.2, 0.9 }, "support")]
    [InlineData(new[] { 0.7, 0.7 }, "billing")]
    [InlineData(new[] { 0.0, 0.0 }, "default")]
    public async Task A_decision_model__the_highest_score_wins__the_first_of_equal_ones__and_all_zero_is_the_default(double[] scores, string port)
    {
        var reranker = FakeReranker.Fixed(scores);
        await using var services = ModelServices.Build(new FakeModels(reranker: reranker));

        var run = await RunAsync(CategorizeCanvas(new { categories = _categories, decisionModel = "judge@main@local" }), new AgentRunInput { Query = "q" }, services: services);

        run.Completed.Should().Contain($"sort:{port}");
        run.Outputs("sort").GetProperty("scores").GetProperty("support").GetDouble().Should().Be(scores[1]);
    }

    [Fact]
    public async Task A_decision_model__scores_more_than_16_categories_in_batches_of_16()
    {
        var categories = Enumerable.Range(0, 20).Select(index => new { name = $"c{index}" }).ToArray();
        var reranker = new FakeReranker((_, documents, _) => Task.FromResult<IReadOnlyList<double>>([.. documents.Select(document => document == "c17" ? 0.8 : 0.1)]));
        await using var services = ModelServices.Build(new FakeModels(reranker: reranker));

        var run = await RunAsync(Canvas([Begin(), Node("sort", "categorize", new { categories, decisionModel = "judge@main@local" })], [Edge("begin", "sort")]), new AgentRunInput { Query = "q" }, services: services);

        reranker.Batches.Select(batch => batch.Count).Should().Equal(16, 4);
        run.Outputs("sort").GetProperty("category_name").GetString().Should().Be("c17");
    }

    [Fact]
    public async Task A_decision_model_that_does_not_score_in_30_s__fails_the_node()
    {
        var time = new FakeTimeProvider();
        var asked = new TaskCompletionSource();
        var reranker = new FakeReranker(async (_, _, cancellationToken) =>
        {
            asked.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return [];
        });
        await using var services = ModelServices.Build(new FakeModels(reranker: reranker), collection => collection.AddSingleton<TimeProvider>(time));

        var running = RunAsync(CategorizeCanvas(new { categories = _categories, decisionModel = "judge@main@local" }), new AgentRunInput { Query = "q" }, services: services);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        time.Advance(CategorizeNodeFactory.DecisionTimeout + TimeSpan.FromSeconds(1));
        var run = await running;

        run.Failures.Should().ContainSingle(failure => failure.StartsWith(CategorizeNodeFactory.TimeoutCode, StringComparison.Ordinal));
    }

    [Fact]
    public void Validation__wants_categories_with_names_of_their_own__none_called_default()
    {
        var graph = new GraphValidationContext(NodeCategory.Agent, [], []);
        var factory = new CategorizeNodeFactory();
        NodeDefinition Node(object config) => new("sort", "categorize", ModelServices.Json(config));

        factory.Validate(Node(new { categories = _categories }), graph).IsValid.Should().BeTrue();
        factory.Validate(Node(new { categories = Array.Empty<object>() }), graph).Issues.Should().ContainSingle();
        factory.Validate(Node(new { categories = new[] { new { name = "default" } } }), graph).Issues.Should().ContainSingle();
        factory.Validate(Node(new { categories = new[] { new { name = "a" }, new { name = "a" } } }), graph).Issues.Should().ContainSingle();
        factory.Validate(new NodeDefinition("sort", "categorize", ModelServices.Json(new[] { 1 })), graph).IsValid.Should().BeFalse();
    }

    [Fact]
    public void The_winner_and_the_chosen_name__read_scores_and_answers_as_the_node_does()
    {
        var options = CategorizeNodeFactory.Categories(ModelServices.Json(new { categories = _categories }));

        CategorizeNodeFactory.Winner([]).Should().BeNull();
        CategorizeNodeFactory.Winner([-1, 0.5, 0.5]).Should().Be(1);
        CategorizeNodeFactory.Chosen("\"BILLING\"", options).Should().Be("billing");
        CategorizeNodeFactory.Chosen("{\"other\":1}", options).Should().BeNull();
        options[1].Describe().Should().Be("support: Something does not work.");
        new CategoryOption("x", null, []).Describe().Should().Be("x");
    }
}
