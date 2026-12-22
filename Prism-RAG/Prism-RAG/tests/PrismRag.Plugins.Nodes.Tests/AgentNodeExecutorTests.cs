using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.AI.Agents;
using PrismRag.AI.Canvas;
using PrismRag.AI.Conversations;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;
using static PrismRag.Plugins.Nodes.Tests.NodesHarness;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>The Agent node over a scripted model, in lockstep (WP-6.6).</summary>
[Trait("Category", "Unit")]
public sealed class AgentNodeExecutorTests
{
    private static string AgentCanvas(object config, params object[] before) =>
        Canvas([Begin(), .. before, Node("agent", "agent", config)], [.. Chain(["begin", .. before.Select(Id), "agent"])]);

    [Fact]
    public async Task Prompts_are_rendered_with_their_references__and_the_conversation_comes_before_the_message()
    {
        using var model = new ScriptedChatClient().Reply("Fine.");
        await using var services = ModelServices.Build(new FakeModels(model));

        var run = await RunAsync(
            AgentCanvas(new { systemPrompt = "You answer {{sys.user_id}}.", userPrompt = "Question: {{sys.query}}", model = "gpt@main@openai" }),
            new AgentRunInput { Query = "How?", UserId = "usr_1", History = [new HistoryMessage("user", "Hi"), new HistoryMessage("assistant", "Hello")] },
            services: services);

        run.Failures.Should().BeEmpty();
        var request = model.Requests.Single();
        request.Options!.Instructions.Should().Be("You answer usr_1.");
        request.Messages.Select(message => (message.Role.Value, message.Text)).Should().Equal(("user", "Hi"), ("assistant", "Hello"), ("user", "Question: How?"));
    }

    [Fact]
    public async Task Content_is_streamed_as_events__and_written_with_the_usage()
    {
        using var model = new ScriptedChatClient().ReplyStreaming("Hel", "lo.");
        await using var services = ModelServices.Build(new FakeModels(model));

        var run = await RunAsync(AgentCanvas(new { history = false }), new AgentRunInput { Query = "Say hello" }, services: services);

        run.Deltas.Where(delta => delta.Length > 0).Should().Equal("Hel", "lo.");
        var outputs = run.Outputs("agent");
        outputs.GetProperty("content").GetString().Should().Be("Hello.");
        outputs.GetProperty("usage").GetProperty("totalTokens").GetInt64().Should().BePositive();
        run.Events.OfType<NodeCompletedEvent>().Single(completed => completed.NodeId == "agent").Usage!.TotalTokens
            .Should().Be(outputs.GetProperty("usage").GetProperty("totalTokens").GetInt64());
    }

    [Fact]
    public async Task A_tool_call__round_trips_as_tool_events__and_its_result_reaches_the_model()
    {
        var weather = AIFunctionFactory.Create(() => "sunny", "weather", "The weather.");
        var tools = new FakeTools(weather);
        using var model = new ScriptedChatClient().CallTool("weather").Reply("It is sunny.");
        await using var services = ModelServices.Build(new FakeModels(model), collection => collection.AddSingleton<IAgentToolSource>(tools));

        var run = await RunAsync(AgentCanvas(new { tools = new[] { "weather" }, toolSettings = new { weather = new { unit = "c" } } }), new AgentRunInput { Query = "Weather?" }, services: services);

        run.Failures.Should().BeEmpty();
        var contents = run.Events.OfType<AgentResponseUpdateEvent>().SelectMany(update => update.Update.Contents).ToList();
        contents.OfType<FunctionCallContent>().Should().ContainSingle(call => call.Name == "weather");
        contents.OfType<FunctionResultContent>().Should().ContainSingle(result => Equals(result.Result!.ToString(), "sunny"));
        run.Outputs("agent").GetProperty("content").GetString().Should().EndWith("It is sunny.");
        var asked = tools.Requests.Single();
        (asked.NodeId, asked.Tools.Single().GetProperty("settings").GetProperty("unit").GetString()).Should().Be(("agent", "c"));
    }

    [Fact]
    public async Task The_maximum_reflection_rounds__stop_a_model_that_keeps_calling_tools()
    {
        var calls = 0;
        var loop = AIFunctionFactory.Create(() => { calls++; return "again"; }, "loop", "Loops.");
        using var model = new ScriptedChatClient().CallTool("loop").CallTool("loop").CallTool("loop").CallTool("loop").Reply("Done.");
        await using var services = ModelServices.Build(new FakeModels(model), collection => collection.AddSingleton<IAgentToolSource>(new FakeTools(loop)));

        var run = await RunAsync(AgentCanvas(new { tools = new[] { "loop" }, maxReflectionRounds = 2 }), new AgentRunInput { Query = "Go" }, services: services);

        run.Failures.Should().BeEmpty();
        calls.Should().Be(2, "two rounds of tool calls are allowed");
        run.Completed.Should().Contain("agent:default");
    }

    [Fact]
    public async Task A_transient_model_failure__is_tried_again_after_the_delay__and_fails_the_node_when_no_retry_is_left()
    {
        using var flaky = new ScriptedChatClient().Throw(new TransientPortException("busy")).Reply("Recovered.");
        await using var services = ModelServices.Build(new FakeModels(flaky));
        var retried = await RunAsync(AgentCanvas(new { retries = 1, retryDelayMs = 1 }), new AgentRunInput { Query = "q" }, services: services);

        using var failing = new ScriptedChatClient().Throw(new TransientPortException("busy"));
        await using var failingServices = ModelServices.Build(new FakeModels(failing));
        var failed = await RunAsync(AgentCanvas(new { retries = 0 }), new AgentRunInput { Query = "q" }, services: failingServices);

        retried.Outputs("agent").GetProperty("content").GetString().Should().Be("Recovered.");
        flaky.Requests.Should().HaveCount(2);
        failed.Failures.Should().ContainSingle(failure => failure.StartsWith("node.transient", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Structured_output__is_asked_for_with_the_schema__and_parsed_into_structured()
    {
        using var model = new ScriptedChatClient().Reply("```json\n{\"city\":\"Oslo\"}\n```");
        await using var services = ModelServices.Build(new FakeModels(model));

        var run = await RunAsync(AgentCanvas(new { outputSchema = Schema }), new AgentRunInput { Query = "Capital of Norway?" }, services: services);

        run.Outputs("agent").GetProperty("structured").GetProperty("city").GetString().Should().Be("Oslo");
        model.Requests.Single().Options!.ResponseFormat.Should().BeOfType<ChatResponseFormatJson>().Which.Schema!.Value.GetProperty("required")[0].GetString().Should().Be("city");
    }

    [Fact]
    public async Task An_answer_that_is_not_valid_JSON__is_repaired_once__and_one_still_not_valid_fails_the_node()
    {
        using var repaired = new ScriptedChatClient().Reply("It is Oslo.").Reply("{\"city\":\"Oslo\"}");
        await using var services = ModelServices.Build(new FakeModels(repaired));
        var fixedRun = await RunAsync(AgentCanvas(new { outputSchema = Schema }), new AgentRunInput { Query = "q" }, services: services);

        using var stubborn = new ScriptedChatClient().Reply("Oslo.").Reply("{\"town\":1}");
        await using var stubbornServices = ModelServices.Build(new FakeModels(stubborn));
        var failed = await RunAsync(AgentCanvas(new { outputSchema = Schema }), new AgentRunInput { Query = "q" }, services: stubbornServices);

        fixedRun.Outputs("agent").GetProperty("structured").GetProperty("city").GetString().Should().Be("Oslo");
        repaired.Requests[1].LastUserText.Should().Contain("does not match the JSON Schema");
        repaired.Requests[1].Messages.Should().Contain(message => message.Role == ChatRole.Assistant && message.Text == "It is Oslo.");
        failed.Failures.Should().ContainSingle(failure => failure.StartsWith(StructuredOutputHandler.InvalidCode, StringComparison.Ordinal));
        stubborn.Requests.Should().HaveCount(2, "an answer is repaired once");
    }

    [Fact]
    public async Task Citations__attach_the_answer_to_the_sources_a_retrieval_registered()
    {
        var retrieval = new FakeRetrieval(FakeRetrieval.Chunk("Oslo is the capital."), FakeRetrieval.Chunk("Norway is a country."));
        var citations = new FakeCitations();
        using var model = new ScriptedChatClient().Reply("Oslo [1].");
        await using var services = ModelServices.Build(new FakeModels(model), collection => collection.AddSingleton<IRetrievalService>(retrieval).AddSingleton<ICitationService>(citations));
        var dataset = DatasetId.New().ToString();

        var run = await RunAsync(
            Canvas(
                [Begin(), Node("search", "retrieval", new { datasets = new[] { dataset } }), Node("agent", "agent", new { citations = true, userPrompt = "{{search.formalized_content}}\n\n{{sys.query}}" })],
                [Edge("begin", "search"), Edge("search", "agent")]),
            new AgentRunInput { Query = "Capital?" },
            services: services);

        run.Failures.Should().BeEmpty();
        citations.Given.Single().Select(source => source.Id).Should().Equal(1, 2);
        var references = run.Outputs("agent").GetProperty("references");
        references.GetProperty("citations")[0].GetProperty("sources")[0].GetInt32().Should().Be(1);
        references.GetProperty("sources")[0].GetProperty("documentName").GetString().Should().Be("Handbook");
        model.Requests.Single().LastUserText.Should().Contain("<source id=\"1\"");
    }

    [Fact]
    public async Task Without_citations_or_sources__references_are_empty__and_the_citation_service_is_not_asked()
    {
        var citations = new FakeCitations();
        using var model = new ScriptedChatClient().Reply("Answer.").Reply("Answer.");
        await using var services = ModelServices.Build(new FakeModels(model), collection => collection.AddSingleton<ICitationService>(citations));

        var off = await RunAsync(AgentCanvas(new { citations = false }), new AgentRunInput { Query = "q" }, services: services);
        var none = await RunAsync(AgentCanvas(new { citations = true }), new AgentRunInput { Query = "q" }, services: services);

        off.Outputs("agent").GetProperty("references").GetProperty("citations").GetArrayLength().Should().Be(0);
        none.Outputs("agent").GetProperty("references").GetProperty("sources").GetArrayLength().Should().Be(0);
        citations.Given.Should().BeEmpty();
    }

    [Fact]
    public async Task The_agents_own_datasets__are_retrieved_for_the_message__given_after_the_instructions__and_cited()
    {
        var retrieval = new FakeRetrieval(FakeRetrieval.Chunk("Oslo is the capital."));
        var citations = new FakeCitations();
        using var model = new ScriptedChatClient().Reply("Oslo.");
        await using var services = ModelServices.Build(new FakeModels(model), collection => collection.AddSingleton<IRetrievalService>(retrieval).AddSingleton<ICitationService>(citations));

        var run = await RunAsync(
            AgentCanvas(new { datasets = new[] { DatasetId.New().ToString() }, retrieval = new { topN = 3 }, systemPrompt = "Be brief.", citations = true }),
            new AgentRunInput { Query = "Capital?" },
            services: services);

        run.Failures.Should().BeEmpty();
        retrieval.Requests.Single().Settings.TopN.Should().Be(3);
        model.Requests.Single().Options!.Instructions.Should().StartWith("Be brief.").And.Contain("Oslo is the capital.");
        citations.Given.Single().Should().ContainSingle();
    }

    [Fact]
    public async Task Other_agents__are_tools__and_their_tokens_count_as_the_nodes()
    {
        var helper = new SubAgentRef("agt_helper", "Helper", "Answers sums.", new WorkflowRefStub().Ref);
        var invoker = new RecordingInvoker();
        using var model = new ScriptedChatClient().CallTool("agent_helper", new Dictionary<string, object?> { ["question"] = "2+2?" }).Reply("It is 4.");
        await using var services = ModelServices.Build(new FakeModels(model), collection => collection
            .AddSingleton<ISubAgentDirectory>(new Directory(helper))
            .AddSingleton<ISubAgentInvoker>(invoker));

        var run = await RunAsync(AgentCanvas(new { subAgents = new[] { "agt_helper" } }), new AgentRunInput { Query = "Sum?" }, services: services);

        run.Failures.Should().BeEmpty();
        invoker.Questions.Should().Equal("2+2?");
        run.Events.OfType<AgentResponseUpdateEvent>().SelectMany(update => update.Update.Contents).OfType<FunctionResultContent>().Single().Result!.ToString().Should().Be("4");
        var usage = run.Outputs("agent").GetProperty("usage");
        usage.GetProperty("inputTokens").GetInt64().Should().BeGreaterThanOrEqualTo(100, "the sub-agent's 100 input tokens are the node's too");
    }

    [Fact]
    public async Task What_the_node_names_and_the_run_cannot_reach__fails_the_node_with_a_stable_code()
    {
        using var model = new ScriptedChatClient().Reply("x").Reply("x").Reply("x").Reply("x");
        await using var services = ModelServices.Build(new FakeModels(model), collection => collection.AddSingleton<ISubAgentDirectory>(new Directory()));
        await using var noModel = ModelServices.Build(new FakeModels());

        var tools = await RunAsync(AgentCanvas(new { tools = new[] { "web" } }), new AgentRunInput { Query = "q" }, services: services);
        var subAgent = await RunAsync(AgentCanvas(new { subAgents = new[] { "agt_missing" } }), new AgentRunInput { Query = "q" }, services: services);
        var model2 = await RunAsync(AgentCanvas(new { model = "not a reference" }), new AgentRunInput { Query = "q" }, services: services);
        var unconfigured = await RunAsync(AgentCanvas(new { }), new AgentRunInput { Query = "q" }, services: noModel);
        var noGateway = await RunAsync(AgentCanvas(new { }), new AgentRunInput { Query = "q" });

        tools.Failures.Should().ContainSingle(failure => failure.StartsWith("agent.unavailable", StringComparison.Ordinal));
        subAgent.Failures.Should().ContainSingle(failure => failure.StartsWith("agent.unavailable", StringComparison.Ordinal) && failure.Contains("agt_missing", StringComparison.Ordinal));
        model2.Failures.Should().ContainSingle(failure => failure.StartsWith(RunLimits.InputFailedCode, StringComparison.Ordinal));
        unconfigured.Failures.Should().ContainSingle(failure => failure.StartsWith("model.not_configured", StringComparison.Ordinal));
        noGateway.Failures.Should().ContainSingle(failure => failure.StartsWith("agent.unavailable", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_compaction__a_request_larger_than_the_window_fails_the_node__and_a_message_window_keeps_the_last_turns()
    {
        var history = Enumerable.Range(0, 10).SelectMany(turn => new[] { new HistoryMessage("user", $"Question {turn} " + new string('x', 200)), new HistoryMessage("assistant", $"Answer {turn}") }).ToList();
        using var model = new ScriptedChatClient().Reply("Fine.");
        var small = new FakeModels(model) { Descriptor = new("small", ModelCapabilities.Chat, ContextWindow: 300) };
        await using var services = ModelServices.Build(small);

        var off = await RunAsync(AgentCanvas(new { compaction = "off" }), new AgentRunInput { Query = "q", History = history }, services: services);
        var windowed = await RunAsync(AgentCanvas(new { compaction = "window", windowSize = 2 }), new AgentRunInput { Query = "q", History = history }, services: services);

        off.Failures.Should().ContainSingle(failure => failure.StartsWith(CompactionSelector.ContextExceededCode, StringComparison.Ordinal));
        windowed.Failures.Should().BeEmpty();
        model.Requests.Single().Messages.Count(message => message.Role == ChatRole.User).Should().BeLessThanOrEqualTo(2);
    }

    [Fact]
    public void Validation__refuses_a_window_without_a_size_and_retrieval_settings_out_of_range()
    {
        var graph = new PrismRag.Abstractions.Agents.GraphValidationContext(PrismRag.Abstractions.Agents.NodeCategory.Agent, [], []);
        var factory = new AgentNodeFactory();

        factory.Validate(new PrismRag.Abstractions.Agents.NodeDefinition("a", "agent", ModelServices.Json(new { compaction = "window" })), graph).Issues.Should().ContainSingle(issue => issue.Field == "windowSize");
        factory.Validate(new PrismRag.Abstractions.Agents.NodeDefinition("a", "agent", ModelServices.Json(new { retrieval = new { topN = 0 } })), graph).Issues.Should().ContainSingle(issue => issue.Field == "retrieval");
        factory.Validate(new PrismRag.Abstractions.Agents.NodeDefinition("a", "agent", ModelServices.Json(new { retrieval = new { topN = "many" } })), graph).IsValid.Should().BeFalse();
        AgentNodeFactory.Generation(ModelServices.Json(new { generation = new { temperature = 0.5, maxOutputTokens = 99 } })).Should().Be(new AgentGeneration(0.5f, null, null, null, 99));
        AgentNodeFactory.Generation(ModelServices.Json(new { generation = 1 })).Should().Be(new AgentGeneration());
    }

    private static JsonElement Schema => ModelServices.Json(new { type = "object", properties = new { city = new { type = "string" } }, required = new[] { "city" } });

    private static string Id(object node) => (string)node.GetType().GetProperty("id")!.GetValue(node)!;

    private static IEnumerable<object> Chain(IReadOnlyList<string> ids) => ids.Zip(ids.Skip(1), (from, to) => Edge(from, to));

    private sealed class WorkflowRefStub
    {
        public PrismRag.Abstractions.Agents.WorkflowRef Ref { get; } = new("agt_helper", "hash", PrismRag.Abstractions.Agents.RunKind.Agent);
    }

    private sealed class Directory(params SubAgentRef[] agents) : ISubAgentDirectory
    {
        public Task<SubAgentRef?> FindAsync(string agentId, CancellationToken cancellationToken) => Task.FromResult(agents.FirstOrDefault(agent => agent.AgentId == agentId));
    }

    private sealed class RecordingInvoker : ISubAgentInvoker
    {
        public List<string> Questions { get; } = [];

        public Task<SubAgentAnswer> InvokeAsync(SubAgentRef agent, string question, int call, CancellationToken cancellationToken)
        {
            Questions.Add(question);
            return Task.FromResult(new SubAgentAnswer("4", new NodeUsage(100, 10)));
        }
    }
}
