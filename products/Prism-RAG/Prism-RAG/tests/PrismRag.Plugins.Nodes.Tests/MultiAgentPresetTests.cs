using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Agents;
using PrismRag.AI.Canvas;
using PrismRag.Testing.Models;
using static PrismRag.Plugins.Nodes.Tests.NodesHarness;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>
/// The multi-agent node (WP-8.10, FR-AGT-055): published agents in sequence, each given the answer before it; all at
/// once, their answers together; and a hand-off to the one a model chooses, with the conversation so far. The
/// supervisor arrangement, an Agent node calling agents as tools, is the agent node's (WP-6.6).
/// </summary>
[Trait("Category", "Component")]
public sealed class MultiAgentPresetTests
{
    private static readonly WorkflowRef _workflow = new("agt", "hash", RunKind.Agent);
    private static readonly SubAgentRef _researcher = new("agt_research", "Researcher", "Finds facts.", _workflow);
    private static readonly SubAgentRef _writer = new("agt_write", "Writer", "Writes the answer.", _workflow);
    private static readonly SubAgentRef _billing = new("agt_billing", "Billing", "Questions about invoices and payments.", _workflow);

    private static string Canvas(object config) => NodesHarness.Canvas([Begin(new { mode = "task" }), Node("team", "multi-agent", config)], [Edge("begin", "team")]);

    private static async Task<(RunResult Run, RecordingAgents Agents)> RunAsync(object config, string query, ScriptedChatClient? model = null, bool fail = false)
    {
        var agents = new RecordingAgents(fail);
        await using var services = ModelServices.Build(new FakeModels(model), collection => collection
            .AddSingleton<ISubAgentDirectory>(new Directory(_researcher, _writer, _billing))
            .AddSingleton<ISubAgentInvoker>(agents));
        var run = await NodesHarness.RunAsync(Canvas(config), new AgentRunInput { Query = query }, services: services);
        return (run, agents);
    }

    [Fact]
    public async Task Sequential__passes_each_agent_s_answer_to_the_next__and_answers_with_the_last()
    {
        var (run, agents) = await RunAsync(new { mode = "sequential", agents = new[] { "agt_research", "agt_write" }, question = "{{sys.query}}" }, "Leave in 2027?");

        run.Failures.Should().BeEmpty();
        agents.Calls.Select(call => call.Agent).Should().Equal("Researcher", "Writer");
        agents.Calls[1].Question.Should().Contain("Leave in 2027?").And.Contain("Researcher answered:").And.Contain("Researcher on: Leave in 2027?");
        var outputs = run.Outputs("team");
        outputs.GetProperty("text").GetString().Should().StartWith("Writer on: Leave in 2027?");
        outputs.GetProperty("answers").GetArrayLength().Should().Be(2);
        outputs.GetProperty("usage").GetProperty("inputTokens").GetInt64().Should().Be(20, "each agent's tokens count as the node's");
    }

    [Fact]
    public async Task Concurrent__asks_every_agent_the_same_question__and_answers_with_all_of_them()
    {
        var (run, agents) = await RunAsync(new { mode = "concurrent", agents = new[] { "agt_research", "agt_write" }, question = "{{sys.query}}" }, "Status?");

        run.Failures.Should().BeEmpty();
        agents.Calls.Select(call => call.Question).Should().OnlyContain(question => question == "Status?");
        agents.Calls.Select(call => call.Agent).Should().BeEquivalentTo("Researcher", "Writer");
        var text = run.Outputs("team").GetProperty("text").GetString();
        text.Should().Contain("**Researcher**: Researcher on: Status?").And.Contain("**Writer**: Writer on: Status?");
    }

    [Fact]
    public async Task A_hand_off__goes_to_the_agent_the_model_chooses__with_the_conversation_so_far()
    {
        using var model = new ScriptedChatClient().Reply("Billing");

        var (run, agents) = await RunAsync(new { mode = "handoff", agents = new[] { "agt_research", "agt_billing" }, question = "{{sys.query}}", history = "user: I was charged twice." }, "Can I get a refund?", model);

        run.Failures.Should().BeEmpty();
        var call = agents.Calls.Should().ContainSingle().Subject;
        call.Agent.Should().Be("Billing");
        call.Question.Should().StartWith("user: I was charged twice.").And.EndWith("Can I get a refund?");
        run.Outputs("team").GetProperty("chosen").GetString().Should().Be("agt_billing");
        model.Requests.Single().Messages[0].Text.Should().Contain("Billing: Questions about invoices and payments.");
    }

    [Fact]
    public void The_choice__is_read_by_name_or_id__in_a_sentence__or_falls_back_to_the_first()
    {
        SubAgentRef[] agents = [_researcher, _billing];

        MultiAgentNodeFactory.Chosen(agents, "billing").Should().Be(_billing);
        MultiAgentNodeFactory.Chosen(agents, "agt_billing").Should().Be(_billing);
        MultiAgentNodeFactory.Chosen(agents, "I would ask Billing.").Should().Be(_billing);
        MultiAgentNodeFactory.Chosen(agents, "nobody").Should().Be(_researcher);
        MultiAgentNodeFactory.Chosen(agents, null).Should().Be(_researcher);
    }

    [Fact]
    public async Task An_agent_that_fails__or_one_that_is_not_there__fails_the_node_with_its_code()
    {
        var (failed, _) = await RunAsync(new { mode = "sequential", agents = new[] { "agt_research", "agt_write" } }, "q", fail: true);
        var (missing, _) = await RunAsync(new { mode = "concurrent", agents = new[] { "agt_nobody" } }, "q");

        failed.Failures.Should().ContainSingle().Which.Should().StartWith(MultiAgentNodeFactory.FailedCode).And.Contain("Researcher");
        missing.Failures.Should().ContainSingle().Which.Should().Contain("agt_nobody");
    }

    private sealed class Directory(params SubAgentRef[] agents) : ISubAgentDirectory
    {
        public Task<SubAgentRef?> FindAsync(string agentId, CancellationToken cancellationToken) => Task.FromResult(agents.FirstOrDefault(agent => agent.AgentId == agentId));
    }

    private sealed class RecordingAgents(bool fail) : ISubAgentInvoker
    {
        private readonly ConcurrentQueue<(string Agent, string Question)> _calls = new();

        public IReadOnlyList<(string Agent, string Question)> Calls => [.. _calls];

        public Task<SubAgentAnswer> InvokeAsync(SubAgentRef agent, string question, int call, CancellationToken cancellationToken)
        {
            _calls.Enqueue((agent.Name, question));
            var firstLine = question.Split('\n')[0];
            return Task.FromResult(fail
                ? new SubAgentAnswer("The run failed.", new NodeUsage(10, 1), Failed: true)
                : new SubAgentAnswer($"{agent.Name} on: {firstLine}", new NodeUsage(10, 5)));
        }
    }
}

/// <summary>The multi-agent node's descriptor and settings against <c>TCK-NODE</c>, with agents to run.</summary>
public sealed class MultiAgentNodeFixture : FlowNodeFixture
{
    private readonly ServiceProvider _services = ModelServices.Build(new FakeModels(), collection => collection
        .AddSingleton<ISubAgentDirectory>(new OneAgent())
        .AddSingleton<ISubAgentInvoker>(new Answering()));

    public override IWorkflowNodeFactory Factory { get; } = new MultiAgentNodeFactory();

    public override IServiceProvider Services => _services;

    public override JsonElement ValidConfig { get; } = JsonSerializer.SerializeToElement(new { mode = "sequential", agents = new[] { "agt_one" }, question = "q" });

    public override async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await base.DisposeAsync();
    }

    private sealed class OneAgent : ISubAgentDirectory
    {
        public Task<SubAgentRef?> FindAsync(string agentId, CancellationToken cancellationToken) =>
            Task.FromResult<SubAgentRef?>(new SubAgentRef(agentId, "One", "Answers.", new WorkflowRef(agentId, "hash", RunKind.Agent)));
    }

    private sealed class Answering : ISubAgentInvoker
    {
        public Task<SubAgentAnswer> InvokeAsync(SubAgentRef agent, string question, int call, CancellationToken cancellationToken) =>
            Task.FromResult(new SubAgentAnswer("done", new NodeUsage(1, 1)));
    }
}

[Trait("Category", "Conformance")]
public sealed class MultiAgentNodeConformance(MultiAgentNodeFixture fixture) : PrismRag.Conformance.NodeFactoryConformanceTests<MultiAgentNodeFixture>(fixture), IClassFixture<MultiAgentNodeFixture>;
