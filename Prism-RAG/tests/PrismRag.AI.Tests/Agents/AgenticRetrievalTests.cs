using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using PrismRag.AI.Agents;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Tests.Agents;

/// <summary>A model that calls a tool on every request that offers tools, and answers otherwise; it reports the input tokens given.</summary>
internal sealed class LoopingModel(FakeTimeProvider? clock = null, long inputTokens = 100, int callsPerTurn = 1, TimeSpan? turnTime = null) : IChatClient
{
    public List<(IReadOnlyList<ChatMessage> Messages, ChatOptions? Options)> Requests { get; } = [];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var sent = messages.ToList();
        Requests.Add((sent, options));
        clock?.Advance(turnTime ?? TimeSpan.Zero);
        ChatMessage reply = options?.Tools is { Count: > 0 } && options.ToolMode is not NoneChatToolMode
            ? new(ChatRole.Assistant, [.. Enumerable.Range(0, callsPerTurn).Select(index => (AIContent)new FunctionCallContent($"call{Requests.Count}-{index}", "probe", new Dictionary<string, object?> { ["n"] = Requests.Count }))])
            : new(ChatRole.Assistant, "The answer from what was found.");
        return Task.FromResult(new ChatResponse(reply) { Usage = new UsageDetails { InputTokenCount = inputTokens, OutputTokenCount = 5 } });
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

/// <summary>The effort levels' budgets (WP-7.2; design document 06, section 14.2).</summary>
[Trait("Category", "Unit")]
public sealed class BudgetEnforcerTests
{
    private static readonly AIFunction _probe = AIFunctionFactory.Create((int n) => $"probed {n}", "probe");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // The model behind the enforcer behind the function-invoking loop, as the agent builder puts them.
    private static async Task<(ChatResponse Response, BudgetEnforcer Budget, LoopingModel Model)> RunAsync(EffortLevel level, LoopingModel model, FakeTimeProvider clock, bool stream = false)
    {
        var budget = EffortBudget.For(level);
        var enforcer = new BudgetEnforcer(model, budget, clock);
        using var invoking = enforcer.AsBuilder().UseFunctionInvocation(configure: invoker => invoker.MaximumIterationsPerRequest = budget.Iterations + 1).Build();
        var options = new ChatOptions { Tools = [_probe] };
        var response = stream
            ? await invoking.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "Investigate.")], options, Cancellation).ToChatResponseAsync(Cancellation)
            : await invoking.GetResponseAsync([new ChatMessage(ChatRole.User, "Investigate.")], options, Cancellation);
        return (response, enforcer, model);
    }

    [Theory]
    [InlineData(EffortLevel.Low, 4)]
    [InlineData(EffortLevel.Medium, 8)]
    [InlineData(EffortLevel.High, 16)]
    [InlineData(EffortLevel.Ultra, 32)]
    public async Task The_iteration_limit__makes_its_last_call_the_final_turn__which_answers(EffortLevel level, int iterations)
    {
        var clock = new FakeTimeProvider();

        var (response, budget, model) = await RunAsync(level, new LoopingModel(clock, inputTokens: 1, callsPerTurn: 1), clock, stream: level == EffortLevel.High);

        model.Requests.Should().HaveCount(iterations);
        budget.Exhausted.Should().Be(iterations <= EffortBudget.For(level).ToolCalls ? "iterations" : "tool calls");
        model.Requests[^1].Options!.Tools.Should().BeNullOrEmpty();
        model.Requests[^1].Messages[^1].Text.Should().Be(BudgetEnforcer.FinalTurn);
        model.Requests[..^1].Should().AllSatisfy(request => request.Options!.Tools.Should().NotBeEmpty());
        response.Text.Should().Be("The answer from what was found.");
    }

    [Fact]
    public async Task The_tool_call_limit__ends_the_investigation()
    {
        var clock = new FakeTimeProvider();

        var (response, budget, model) = await RunAsync(EffortLevel.Low, new LoopingModel(clock, inputTokens: 1, callsPerTurn: 3), clock);

        budget.Exhausted.Should().Be("tool calls");
        budget.ToolCalls.Should().Be(6);
        model.Requests.Should().HaveCount(3);
        response.Text.Should().Be("The answer from what was found.");
    }

    [Fact]
    public async Task The_token_limit__ends_the_investigation()
    {
        var clock = new FakeTimeProvider();

        var (response, budget, model) = await RunAsync(EffortLevel.Low, new LoopingModel(clock, inputTokens: 25_000), clock);

        budget.Exhausted.Should().Be("input tokens");
        model.Requests.Should().HaveCount(3, "two calls spend 50,000 of the 40,000 input tokens");
        response.Text.Should().Be("The answer from what was found.");
    }

    [Fact]
    public async Task The_wall_time_limit__ends_the_investigation()
    {
        var clock = new FakeTimeProvider();

        var (response, budget, model) = await RunAsync(EffortLevel.Medium, new LoopingModel(clock, inputTokens: 1, turnTime: TimeSpan.FromSeconds(50)), clock);

        budget.Exhausted.Should().Be("wall time");
        model.Requests.Should().HaveCount(4, "three calls of 50 seconds pass the two minutes");
        response.Text.Should().Be("The answer from what was found.");
    }

    [Fact]
    public async Task A_tool_call_in_the_final_turn__is_dropped__so_the_answer_is_what_there_is()
    {
        var clock = new FakeTimeProvider();
        var stubborn = new StubbornModel();
        using var enforcer = new BudgetEnforcer(stubborn, EffortBudget.For(EffortLevel.Low), clock);

        var response = await enforcer.GetResponseAsync([new ChatMessage(ChatRole.User, "x")], new ChatOptions { Tools = [_probe] }, Cancellation);
        for (var turn = 0; turn < 3; turn++)
        {
            response = await enforcer.GetResponseAsync([new ChatMessage(ChatRole.User, "x")], new ChatOptions { Tools = [_probe] }, Cancellation);
        }

        response.Messages.SelectMany(message => message.Contents).Should().NotContain(content => content is FunctionCallContent);
        response.Text.Should().Be("Partial answer.");
    }

    [Theory]
    [InlineData("low", EffortLevel.Low)]
    [InlineData("MEDIUM", EffortLevel.Medium)]
    [InlineData(" high ", EffortLevel.High)]
    [InlineData("ultra", EffortLevel.Ultra)]
    [InlineData("extreme", null)]
    [InlineData(null, null)]
    public void Effort_names__read_as_their_levels(string? name, EffortLevel? level) =>
        EffortBudget.Parse(name).Should().Be(level);

    [Fact]
    public void The_budgets__are_those_of_the_design()
    {
        EffortBudget.For(EffortLevel.Low).Should().Be(new EffortBudget(4, 6, 40_000, TimeSpan.FromSeconds(45)));
        EffortBudget.For(EffortLevel.Medium).Should().Be(new EffortBudget(8, 16, 120_000, TimeSpan.FromMinutes(2)));
        EffortBudget.For(EffortLevel.High).Should().Be(new EffortBudget(16, 40, 400_000, TimeSpan.FromMinutes(6)));
        EffortBudget.For(EffortLevel.Ultra).Should().Be(new EffortBudget(32, 100, 1_200_000, TimeSpan.FromMinutes(15)));
        EffortBudget.Name(EffortLevel.Ultra).Should().Be("ultra");
    }

    private sealed class StubbornModel : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [new TextContent("Partial answer."), new FunctionCallContent("c", "probe")])));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}

/// <summary>Tool calls as progress a person reads (WP-7.2, FR-RET-053).</summary>
[Trait("Category", "Unit")]
public sealed class AgenticProgressProjectorTests
{
    private static FunctionCallContent Call(string name, object arguments) =>
        new("c1", name, JsonSerializer.SerializeToElement(arguments).EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value.Clone()));

    [Fact]
    public void Searches_and_reads__are_described_in_neutral_words__without_ids_or_tool_names()
    {
        var handles = new AgenticHandles();
        var document = DocumentId.New();
        var handle = handles.Of(document, "Contract 2023.pdf");
        var progress = new AgenticProgressProjector(handles);

        var lines = new[]
        {
            progress.Describe(Call("grep_chunks", new { pattern = "warranty" })),
            progress.Describe(Call("search_keyword_chunks", new { queries = new[] { "warranty period", "guarantee", "repairs", "returns" } })),
            progress.Describe(Call("search_semantic_chunks", new { queries = new[] { "how long the warranty lasts" } })),
            progress.Describe(Call("list_chunks", new { doc_id = handle, chunk_ids = new[] { "3" } })),
            progress.Describe(Call("list_chunks", new { doc_id = "d42", chunk_ids = new[] { "3" } })),
            progress.Describe(Call("search_metadata", new { conditions = Array.Empty<object>() })),
            progress.Describe(Call("navigate_tree", new { query = "x" })),
            progress.Describe(Call("navigate_structure", new { doc_id = handle, query = "x" })),
            progress.Describe(Call("web_search", new { queries = new[] { "warranty law" } })),
            progress.Describe(Call("web_search", new { query = "warranty law" })),
            progress.Describe(Call("think", new { thought = "plan" })),
            progress.Describe(Call("run_script", new { code = "1+1" })),
            progress.Describe(Call("TodoList_Add", new { item = "a" })),
            progress.Describe(Call("something_else", new { })),
        };

        lines.Should().Equal(
            "Searching for “warranty”",
            "Searching for “warranty period”, “guarantee”, “repairs” and more",
            "Searching for “how long the warranty lasts”",
            "Reading Contract 2023.pdf",
            "Reading a document",
            "Selecting documents by their details",
            "Looking through the documents' outlines",
            "Looking through the outline of Contract 2023.pdf",
            "Searching the web for “warranty law”",
            "Searching the web for “warranty law”",
            "Planning",
            "Calculating",
            "Updating the plan",
            "Working");
        lines.Should().AllSatisfy(line => line.Should().NotContain("_").And.NotContain(document.ToString()).And.NotContain(handle));
    }

    [Fact]
    public void A_long_query__is_cut()
    {
        var line = new AgenticProgressProjector(new AgenticHandles()).Describe(Call("grep_chunks", new { pattern = new string('a', 200) }));

        line.Should().HaveLength("Searching for “".Length + 80 + "…”".Length);
    }
}

/// <summary>The shipped agentic template (WP-7.2, FR-RET-052).</summary>
[Trait("Category", "Unit")]
public sealed class AgenticTemplateResourceTests
{
    [Fact]
    public void The_shipped_template__tells_the_model_to_cite_by_ref__and_to_say_what_was_not_found()
    {
        AgenticTemplate.Default.Should().Contain("[ID:n]").And.Contain("not found").And.Contain("Never mention your tools");
        AgenticTemplate.Effective(null).Should().Be(AgenticTemplate.Default);
        AgenticTemplate.Effective("  Mine.  ").Should().Be("Mine.");
    }
}
