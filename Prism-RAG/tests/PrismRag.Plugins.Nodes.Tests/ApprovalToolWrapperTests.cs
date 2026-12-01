using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Agents;
using PrismRag.AI.Canvas;
using PrismRag.Testing.Models;
using static PrismRag.Plugins.Nodes.Tests.NodesHarness;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>A tool call that needs approval (FR-TOOL-005): the Agent node suspends its run, and the reply decides the call.</summary>
[Trait("Category", "Component")]
public sealed class ApprovalToolWrapperTests
{
    private static string AgentCanvas => Canvas([Begin(), Node("agent", "agent", new { tools = new[] { "send" } })], [Edge("begin", "agent")]);

    private static (ScriptedChatClient Model, ServiceProvider Services, List<string> Sent) Setup()
    {
        var sent = new List<string>();
        var send = new ApprovalRequiredAIFunction(AIFunctionFactory.Create((string to) => { sent.Add(to); return $"sent to {to}"; }, "send", "Sends."));
        var model = new ScriptedChatClient().CallTool("send", new Dictionary<string, object?> { ["to"] = "ann@example.org" }).Reply("Done.");
        return (model, ModelServices.Build(new FakeModels(model), collection => collection.AddSingleton<IAgentToolSource>(new FakeTools(send))), sent);
    }

    [Fact]
    public async Task A_call_that_needs_approval__suspends_the_run_with_the_tool_and_its_arguments()
    {
        var (model, services, sent) = Setup();
        using (model)
        await using (services)
        {
            JsonElement? asked = null;
            var run = await RunAsync(AgentCanvas, new AgentRunInput { Query = "Mail Ann" }, question => { asked = question; return null; }, services);

            run.Failures.Should().BeEmpty();
            asked!.Value.GetProperty("kind").GetString().Should().Be(NodeRequestKinds.Approval);
            var tool = asked.Value.GetProperty("data").GetProperty("tools")[0];
            (tool.GetProperty("name").GetString(), tool.GetProperty("arguments").GetProperty("to").GetString()).Should().Be(("send", "ann@example.org"));
            sent.Should().BeEmpty();
            run.Events.OfType<NodeCompletedEvent>().Should().NotContain(completed => completed.NodeId == "agent");
        }
    }

    [Fact]
    public async Task Approved__the_call_is_made__and_the_answer_goes_on()
    {
        var (model, services, sent) = Setup();
        using (model)
        await using (services)
        {
            var run = await RunAsync(AgentCanvas, new AgentRunInput { Query = "Mail Ann" }, _ => JsonSerializer.SerializeToElement(new { approved = true }), services);

            run.Failures.Should().BeEmpty();
            sent.Should().Equal("ann@example.org");
            run.Outputs("agent").GetProperty("content").GetString().Should().EndWith("Done.");
            model.Requests[1].Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Single().Result!.ToString().Should().Contain("sent to ann@example.org");
        }
    }

    [Fact]
    public async Task Rejected__the_model_is_told__and_goes_on_without_the_call()
    {
        var (model, services, sent) = Setup();
        using (model)
        await using (services)
        {
            var run = await RunAsync(AgentCanvas, new AgentRunInput { Query = "Mail Ann" }, _ => JsonSerializer.SerializeToElement(new { approved = false, reason = "not now" }), services);

            run.Failures.Should().BeEmpty();
            sent.Should().BeEmpty();
            run.Outputs("agent").GetProperty("content").GetString().Should().EndWith("Done.");
            model.Requests[1].Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Single().Result!.ToString().Should().Contain("not now");
        }
    }
}

/// <summary>The Tool node and the built-in tools (WP-6.8).</summary>
[Trait("Category", "Unit")]
public sealed class ToolNodeTests
{
    private static string ToolCanvas(object config) => Canvas([Begin(), Node("call", "tool", config)], [Edge("begin", "call")]);

    [Fact]
    public async Task The_tool_node__calls_one_tool_with_templated_arguments__and_writes_its_result()
    {
        var tools = new FakeTools(AIFunctionFactory.Create((string word) => word.ToUpperInvariant(), "shout"));
        await using var services = ModelServices.Build(new FakeModels(), collection => collection.AddSingleton<IAgentToolSource>(tools));

        var run = await RunAsync(ToolCanvas(new { tool = "shout", settings = new { loud = true }, arguments = new { word = "{{sys.query}}" } }), new AgentRunInput { Query = "hello" }, services: services);

        run.Failures.Should().BeEmpty();
        (run.Outputs("call").GetProperty("result").GetString(), run.Outputs("call").GetProperty("approved").GetBoolean()).Should().Be(("HELLO", true));
        tools.Requests.Single().Tools.Single().GetProperty("settings").GetProperty("loud").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task A_tool_that_needs_approval__waits__runs_when_approved__and_writes_the_rejection_when_not()
    {
        var calls = 0;
        var tools = new FakeTools(new ApprovalRequiredAIFunction(AIFunctionFactory.Create(() => { calls++; return "done"; }, "act")));
        await using var services = ModelServices.Build(new FakeModels(), collection => collection.AddSingleton<IAgentToolSource>(tools));

        var approved = await RunAsync(ToolCanvas(new { tool = "act" }), new AgentRunInput(), _ => JsonSerializer.SerializeToElement(new { approved = true }), services);
        var rejected = await RunAsync(ToolCanvas(new { tool = "act" }), new AgentRunInput(), _ => JsonSerializer.SerializeToElement(new { approved = false }), services);

        approved.Outputs("call").GetProperty("result").GetString().Should().Be("done");
        (rejected.Outputs("call").GetProperty("approved").GetBoolean(), calls).Should().Be((false, 1));
    }

    [Fact]
    public async Task Without_a_tool_framework_or_the_tool__the_node_fails()
    {
        await using var none = ModelServices.Build(new FakeModels());
        await using var empty = ModelServices.Build(new FakeModels(), collection => collection.AddSingleton<IAgentToolSource>(new FakeTools()));

        (await RunAsync(ToolCanvas(new { tool = "x" }), services: none)).Failures.Should().ContainSingle(failure => failure.StartsWith(ModelCalls.UnavailableCode, StringComparison.Ordinal));
        (await RunAsync(ToolCanvas(new { tool = "x" }), services: empty)).Failures.Should().ContainSingle(failure => failure.Contains("was not made", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("2 + 3 * (4 - 1)", "11")]
    [InlineData("-2 ^ 2", "4")]
    [InlineData("2 ^ 3 ^ 2", "512")]
    [InlineData("7 % 4 + 1.5", "4.5")]
    [InlineData("1 / 0", "Division by zero.")]
    [InlineData("5 % 0", "Division by zero.")]
    [InlineData("(1 + 2", "A parenthesis is not closed.")]
    [InlineData("2 x", "Unexpected 'x' at 3.")]
    [InlineData("", "The expression ends too soon.")]
    [InlineData("10 ^ 400", "The expression has no finite value.")]
    public void The_calculator__works_out_arithmetic__or_says_what_is_wrong(string expression, string expected) =>
        BuiltInToolProvider.Calculate(expression).Should().Be(expected);

    [Fact]
    public void The_time__is_the_clocks__in_UTC_or_a_zone()
    {
        var tools = new BuiltInToolProvider(new FakeTimeProvider(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero)));

        tools.Now(null).Should().StartWith("2026-07-01T12:00:00");
        tools.Now("Europe/Paris").Should().StartWith("2026-07-01T14:00:00");
        tools.Now("Mars/Base").Should().Contain("not a time zone");
    }
}
