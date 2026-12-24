using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Agents;
using PrismRag.AI.Canvas;
using PrismRag.AI.Runs;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.AI.Tests.Agents;

/// <summary>Other agents bound to an agent as tools (FR-AGT-011), run as child runs.</summary>
[Trait("Category", "Component")]
public sealed class SubAgentBinderTests
{
    private static readonly SubAgentRef _helper = new("agt_helper", "Sum helper!", "Adds numbers.", new WorkflowRef("agt_helper", "h1", RunKind.Agent));

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_sub_agent__is_invoked_as_a_tool__and_its_answer_returned_to_the_model()
    {
        var invoker = new Invoker(new SubAgentAnswer("4", new NodeUsage(30, 5)));
        var binder = new SubAgentBinder(invoker, depth: 0);
        var tools = binder.Bind([_helper]);
        using var model = new ScriptedChatClient().CallTool(tools[0].Name, new Dictionary<string, object?> { ["question"] = "2+2?" }).Reply("It is 4.");
        var agent = new AgentFactory().Create(model, new AgentSpec("parent") { Tools = tools });

        var response = await agent.RunAsync("Sum?", cancellationToken: Cancellation);

        tools.Single().Name.Should().Be("agent_sum_helper");
        tools.Single().Description.Should().Be("Adds numbers.");
        response.Text.Should().EndWith("It is 4.");
        invoker.Calls.Should().Equal(("2+2?", 0));
        model.Requests[1].Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Single().Result!.ToString().Should().Be("4");
    }

    [Fact]
    public async Task The_depth_limit__binds_no_sub_agent__so_an_agent_cannot_recurse_past_it()
    {
        new SubAgentBinder(new Invoker(), depth: 3, maximumDepth: 3).Bind([_helper]).Should().BeEmpty();
        new SubAgentBinder(new Invoker(), depth: 2, maximumDepth: 3).Bind([_helper]).Should().ContainSingle();

        var coordinator = new Coordinator { Refuse = true };
        var invoker = new ChildRunSubAgentInvoker(coordinator, new Queries(), new RunActivationContext(RunId.New(), WorkspaceId.New(), EnvironmentVariables.Empty) { Depth = 3 }, "agent");
        var refused = () => invoker.InvokeAsync(_helper, "q", 0, Cancellation);
        await refused.Should().ThrowAsync<RunLimitExceededException>();
    }

    [Fact]
    public async Task A_sub_agents_usage__is_attributed_to_the_parent__and_the_calls_are_capped()
    {
        var binder = new SubAgentBinder(new Invoker(new SubAgentAnswer("a", new NodeUsage(10, 2)), new SubAgentAnswer("b", new NodeUsage(20, 3)), new SubAgentAnswer("failed", new NodeUsage(1, 0), Failed: true)), depth: 0, maximumCalls: 3);
        var tool = binder.Bind([_helper]).Single();

        var answers = new List<string?>();
        for (var call = 0; call < 4; call++)
        {
            answers.Add((await tool.InvokeAsync(new AIFunctionArguments { ["question"] = $"q{call}" }, Cancellation))?.ToString());
        }

        answers[0].Should().Be("a");
        answers[2].Should().Contain("could not answer: failed");
        answers[3].Should().Contain("has made its 3 calls");
        binder.Usage.Should().Be(new NodeUsage(31, 5));
    }

    [Fact]
    public async Task A_child_run__is_started_with_the_question__and_its_content_and_tokens_read_back()
    {
        var coordinator = new Coordinator();
        var queries = new Queries
        {
            Content = "The answer.",
            Trace = [Entry(new { InputTokens = 12, OutputTokens = 3 }), Entry(new { inputTokens = 8, outputTokens = 1 }), Entry(null)],
        };
        var parent = new RunActivationContext(RunId.New(), WorkspaceId.New(), EnvironmentVariables.Empty);
        var invoker = new ChildRunSubAgentInvoker(coordinator, queries, parent, "ask");

        var answer = await invoker.InvokeAsync(_helper, "What?", 2, Cancellation);
        coordinator.Status = RunStatus.Failed;
        coordinator.Error = JsonSerializer.SerializeToElement(new { detail = "It broke." });
        var failed = await invoker.InvokeAsync(_helper, "What?", 3, Cancellation);
        coordinator.Error = null;
        var cancelled = await invoker.InvokeAsync(_helper, "What?", 4, Cancellation);

        answer.Should().Be(new SubAgentAnswer("The answer.", new NodeUsage(20, 4)));
        coordinator.Started.Should().HaveCount(3);
        var (nodeId, child) = coordinator.Started[0];
        nodeId.Should().Be("ask#agent2");
        child.Workflow.Should().Be(_helper.Workflow);
        AgentRunInput.From(child.Input).Query.Should().Be("What?");
        (failed.Failed, failed.Text).Should().Be((true, "It broke."));
        cancelled.Text.Should().Contain("Failed");
    }

    [Fact]
    public void Function_names__are_letters_digits_and_underscores__unique__and_at_most_66_characters()
    {
        var taken = new HashSet<string>(StringComparer.Ordinal);

        SubAgentBinder.FunctionName("Écrivain 2", taken).Should().Be("agent__crivain_2");
        SubAgentBinder.FunctionName("Écrivain 2", taken).Should().Be("agent__crivain_2_2");
        SubAgentBinder.FunctionName(new string('a', 100), taken).Length.Should().Be(60);
        FluentActions.Invoking(() => new SubAgentBinder(new Invoker(), depth: 0, maximumCalls: 0)).Should().Throw<ArgumentOutOfRangeException>();
    }

    private static RunTraceEntry Entry(object? usage) =>
        new("n", 1, "completed", DateTimeOffset.UnixEpoch, null, null, null, null, null, usage is null ? null : JsonSerializer.SerializeToElement(usage), null);

    private sealed class Invoker(params SubAgentAnswer[] answers) : ISubAgentInvoker
    {
        private int _next;

        public List<(string Question, int Call)> Calls { get; } = [];

        public Task<SubAgentAnswer> InvokeAsync(SubAgentRef agent, string question, int call, CancellationToken cancellationToken)
        {
            Calls.Add((question, call));
            return Task.FromResult(answers[_next++]);
        }
    }

    private sealed class Coordinator : IChildRunCoordinator
    {
        public List<(string NodeId, ChildRun Child)> Started { get; } = [];

        public bool Refuse { get; init; }

        public RunStatus Status { get; set; } = RunStatus.Succeeded;

        public JsonElement? Error { get; set; }

        public Task<IReadOnlyList<ChildRunResult>> RunAsync(RunActivationContext parent, string nodeId, IReadOnlyList<ChildRun> children, ChildRunOptions options, CancellationToken cancellationToken)
        {
            if (Refuse)
            {
                throw new RunLimitExceededException(RunLimits.DepthLimitCode, "Too deep.");
            }

            Started.Add((nodeId, children[0]));
            options.OnFailure.Should().Be(ChildFailurePolicy.CollectError, "a sub-agent's failure is the model's to read, not the parent's");
            return Task.FromResult<IReadOnlyList<ChildRunResult>>([new ChildRunResult(0, RunId.New(), Status, JsonSerializer.SerializeToElement(Array.Empty<object>()), Error)]);
        }
    }

    private sealed class Queries : IRunQueries
    {
        public string Content { get; init; } = string.Empty;

        public IReadOnlyList<RunTraceEntry> Trace { get; init; } = [];

        public Task<RunSummary?> GetAsync(RunId run, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<RunSummary>> ListAsync(RunFilter filter, int offset, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<RunTraceEntry>> TraceAsync(RunId run, CancellationToken cancellationToken) => Task.FromResult(Trace);

        public Task<RunTranscript> TranscriptAsync(RunId run, CancellationToken cancellationToken) => Task.FromResult(new RunTranscript(Content, new Dictionary<string, JsonElement>()));

        public Task<IReadOnlyList<RunId>> DeleteFinishedAsync(RunKind kind, DateTimeOffset before, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<RunId>> DeleteFinishedOfWorkspaceAsync(RunKind kind, DateTimeOffset before, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> CountActiveAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
