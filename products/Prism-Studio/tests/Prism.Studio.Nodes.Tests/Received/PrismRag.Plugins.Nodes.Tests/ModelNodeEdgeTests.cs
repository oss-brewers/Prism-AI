using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.AI.Agents;
using PrismRag.AI.Canvas;
using PrismRag.AI.Context;
using PrismRag.AI.Conversations;
using PrismRag.AI.Runs;
using PrismRag.Models.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;
using static PrismRag.Plugins.Nodes.Tests.NodesHarness;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>What the model nodes do at the edges of their settings and of the services a host gives them (WP-6.6).</summary>
[Trait("Category", "Unit")]
public sealed class ModelNodeEdgeTests
{
    private static string AgentCanvas(object config) => Canvas([Begin(), Node("agent", "agent", config)], [Edge("begin", "agent")]);

    [Fact]
    public async Task MCP_tools__are_asked_for_with_the_catalogue_tools__and_a_model_without_a_window_gets_the_default_one()
    {
        var tools = new FakeTools();
        using var model = new ScriptedChatClient().Reply("Done.");
        var models = new FakeModels(model) { Descriptor = new("unlisted", ModelCapabilities.Chat, MaxOutputTokens: 512) };
        await using var services = new ServiceCollection().AddSingleton<IPlatformModelResolver>(models).AddSingleton<PrismRag.Abstractions.Models.IModelResolver>(models).AddSingleton<IAgentToolSource>(tools).BuildServiceProvider();

        var run = await RunAsync(
            AgentCanvas(new { mcpTools = new object[] { new { server = "docs", tools = new[] { "search" } } }, generation = new { topP = 0.5 } }),
            new AgentRunInput { Query = "q" },
            services: services);

        run.Failures.Should().BeEmpty();
        tools.Requests.Single().Tools.Should().ContainSingle().Which.GetProperty("server").GetString().Should().Be("docs");
        model.Requests.Single().Options!.TopP.Should().Be(0.5f);
    }

    [Fact]
    public async Task History_turns_that_are_not_a_users_or_an_assistants__or_say_nothing__are_left_out()
    {
        using var model = new ScriptedChatClient().Reply("Fine.");
        await using var services = ModelServices.Build(new FakeModels(model));

        await RunAsync(AgentCanvas(new { }), new AgentRunInput { Query = "q", History = [new HistoryMessage("system", "rules"), new HistoryMessage("user", ""), new HistoryMessage("assistant", "Hello")] }, services: services);

        model.Requests.Single().Messages.Select(message => message.Text).Should().Equal("Hello", "q");
    }

    [Fact]
    public async Task Sub_agents_without_a_directory__or_without_child_runs__fail_the_node__and_with_child_runs_are_called_through_them()
    {
        var helper = new SubAgentRef("agt_helper", "Helper", "Helps.", new WorkflowRef("agt_helper", "h", RunKind.Agent));
        using var model = new ScriptedChatClient().CallTool("agent_helper", new Dictionary<string, object?> { ["question"] = "Why?" }).Reply("Because.");
        await using var noDirectory = ModelServices.Build(new FakeModels(model));
        await using var noChildren = ModelServices.Build(new FakeModels(model), collection => collection.AddSingleton<ISubAgentDirectory>(new Directory(helper)));
        var children = new Children();
        await using var withChildren = ModelServices.Build(new FakeModels(model), collection => collection
            .AddSingleton<ISubAgentDirectory>(new Directory(helper))
            .AddSingleton<IChildRunCoordinator>(children)
            .AddSingleton<IRunQueries>(new Queries()));

        var withoutDirectory = await RunAsync(AgentCanvas(new { subAgents = new[] { "agt_helper" } }), new AgentRunInput { Query = "q" }, services: noDirectory);
        var withoutChildren = await RunAsync(AgentCanvas(new { subAgents = new[] { "agt_helper" } }), new AgentRunInput { Query = "q" }, services: noChildren);
        var called = await RunAsync(AgentCanvas(new { subAgents = new[] { "agt_helper" } }), new AgentRunInput { Query = "q" }, services: withChildren);

        withoutDirectory.Failures.Should().ContainSingle(failure => failure.Contains("cannot find agents", StringComparison.Ordinal));
        withoutChildren.Failures.Should().ContainSingle(failure => failure.Contains("cannot start child runs", StringComparison.Ordinal));
        called.Failures.Should().BeEmpty();
        children.Questions.Should().Equal("Why?");
    }

    [Fact]
    public async Task Without_a_registered_agent_factory_or_retrieval_service__the_nodes_make_one__or_fail_with_their_code()
    {
        using var model = new ScriptedChatClient().Reply("Made.");
        await using var bare = new ServiceCollection().AddSingleton<PrismRag.Abstractions.Models.IModelResolver>(new FakeModels(model)).BuildServiceProvider();

        var agent = await RunAsync(AgentCanvas(new { }), new AgentRunInput { Query = "q" }, services: bare);
        var retrieval = await RunAsync(Canvas([Begin(), Node("search", "retrieval", new { datasets = new[] { DatasetId.New().ToString() } })], [Edge("begin", "search")]), new AgentRunInput { Query = "q" }, services: bare);

        agent.Outputs("agent").GetProperty("content").GetString().Should().Be("Made.");
        retrieval.Failures.Should().ContainSingle(failure => failure.StartsWith(ModelCalls.UnavailableCode, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_cited_source_without_a_document__is_written_with_none()
    {
        var citations = new SourceOnly();
        using var model = new ScriptedChatClient().Reply("Answer [1].");
        await using var services = ModelServices.Build(new FakeModels(model), collection => collection.AddSingleton<IRetrievalService>(new FakeRetrieval(FakeRetrieval.Chunk("x"))).AddSingleton<ICitationService>(citations));

        var run = await RunAsync(
            Canvas([Begin(), Node("search", "retrieval", new { datasets = new[] { DatasetId.New().ToString() } }), Node("agent", "agent", new { citations = true })], [Edge("begin", "search"), Edge("search", "agent")]),
            new AgentRunInput { Query = "q" },
            services: services);

        var source = run.Outputs("agent").GetProperty("references").GetProperty("sources")[0];
        (source.GetProperty("document").ValueKind, source.GetProperty("dataset").ValueKind).Should().Be((JsonValueKind.Null, JsonValueKind.Null));
    }

    [Fact]
    public void The_shared_parts__read_configurations_and_failures_as_the_nodes_do()
    {
        var config = ModelServices.Json(new { flag = "yes", on = true, retrieval = (object?)null, settings = new { topN = 2 }, model = " " });

        ModelCalls.Flag(config, "flag", fallback: true).Should().BeTrue();
        ModelCalls.Flag(config, "on", fallback: false).Should().BeTrue();
        ModelCalls.Flag(ModelServices.Json(1), "on", fallback: false).Should().BeFalse();
        ModelCalls.Integer(ModelServices.Json(new { n = 1.5 }), "n", 7).Should().Be(7);
        ModelCalls.Retrieval(config, "retrieval").Should().BeSameAs(RetrievalSettings.Default);
        ModelCalls.Retrieval(config, "settings").TopN.Should().Be(2);
        ModelCalls.Model(config, "model").Should().BeNull();
        ModelCalls.Usage((UsageDetails?)null).Should().Be(new NodeUsage(0, 0));
        ModelCalls.IsTransient(new HttpRequestException()).Should().BeTrue();
        ModelCalls.IsTransient(new TransientPortException("busy")).Should().BeTrue();
        ModelCalls.IsTransient(new InvalidOperationException()).Should().BeFalse();
        ModelCalls.AsNodeFailure(new InvalidOperationException()).Should().BeNull();
        ModelCalls.AsNodeFailure(new KnowledgeRetrievalException(PrismRag.SharedKernel.Error.NotFound("dataset.not_found", "Gone.")))!.Code.Should().Be("dataset.not_found");
        FluentActions.Invoking(() => ModelCalls.Resolver(new ServiceCollection().BuildServiceProvider())).Should().Throw<NodeFailedException>().Which.Code.Should().Be(ModelCalls.UnavailableCode);
        FluentActions.Invoking(() => ModelCalls.Scope(NoServices.Instance)).Should().Throw<NodeFailedException>();
        CategorizeNodeFactory.Categories(ModelServices.Json(new { categories = new object[] { new { description = "nameless" } } })).Single().Name.Should().BeEmpty();

    }

    private sealed class Directory(params SubAgentRef[] agents) : ISubAgentDirectory
    {
        public Task<SubAgentRef?> FindAsync(string agentId, CancellationToken cancellationToken) => Task.FromResult(agents.FirstOrDefault(agent => agent.AgentId == agentId));
    }

    private sealed class Children : IChildRunCoordinator
    {
        public List<string?> Questions { get; } = [];

        public Task<IReadOnlyList<ChildRunResult>> RunAsync(RunActivationContext parent, string nodeId, IReadOnlyList<ChildRun> children, ChildRunOptions options, CancellationToken cancellationToken)
        {
            Questions.Add(AgentRunInput.From(children[0].Input).Query);
            return Task.FromResult<IReadOnlyList<ChildRunResult>>([new ChildRunResult(0, RunId.New(), PrismRag.AI.Runs.RunStatus.Succeeded, ModelServices.Json(Array.Empty<object>()), null)]);
        }
    }

    private sealed class Queries : IRunQueries
    {
        public Task<RunSummary?> GetAsync(RunId run, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<RunSummary>> ListAsync(RunFilter filter, int offset, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<RunTraceEntry>> TraceAsync(RunId run, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<RunTraceEntry>>([]);

        public Task<RunTranscript> TranscriptAsync(RunId run, CancellationToken cancellationToken) => Task.FromResult(new RunTranscript("Because of it.", new Dictionary<string, JsonElement>()));

        public Task<IReadOnlyList<RunId>> DeleteFinishedAsync(RunKind kind, DateTimeOffset before, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<RunId>> DeleteFinishedOfWorkspaceAsync(RunKind kind, DateTimeOffset before, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> CountActiveAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class SourceOnly : ICitationService
    {
        public Task<CitedAnswer> AttributeAsync(string answer, IReadOnlyList<SuppliedSource> sources, CitationOptions options, CancellationToken cancellationToken) =>
            Task.FromResult(new CitedAnswer(answer, [], [new SourceRef(1, "corpus", null, null, null, null, [], null, null, null, "x")]));

        public string RenderInline(CitedAnswer answer) => answer.Text;
    }
}
