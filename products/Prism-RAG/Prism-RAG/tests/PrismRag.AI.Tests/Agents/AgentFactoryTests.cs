using System.Diagnostics;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PrismRag.AI.Agents;
using PrismRag.Testing.Models;

namespace PrismRag.AI.Tests.Agents;

/// <summary>The agents the factory builds from a spec (design document 04, section 3.1), over a scripted chat client.</summary>
[Trait("Category", "Unit")]
public sealed class AgentFactoryTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_instructions_and_generation_settings__reach_the_model()
    {
        using var client = new ScriptedChatClient().Reply("Answer.");
        var agent = new AgentFactory().Create(client, new AgentSpec("helper")
        {
            Instructions = "Be brief.",
            Generation = new AgentGeneration(0.2f, 0.75f, 0.5f, 0.4f, 256),
        });

        var response = await agent.RunAsync("Question?", cancellationToken: Cancellation);

        response.Text.Should().Be("Answer.");
        var request = client.Requests.Should().ContainSingle().Subject;
        request.Options!.Temperature.Should().Be(0.2f);
        request.Options.TopP.Should().Be(0.75f);
        request.Options.PresencePenalty.Should().Be(0.5f);
        request.Options.FrequencyPenalty.Should().Be(0.4f);
        request.Options.MaxOutputTokens.Should().Be(256);
        (request.Options.Instructions + string.Concat(request.Messages.Where(message => message.Role == ChatRole.System).Select(message => message.Text)))
            .Should().Contain("Be brief.");
        agent.Name.Should().Be("helper");
    }

    [Fact]
    public async Task Tools__are_offered__and_a_called_tool_runs()
    {
        var calls = 0;
        var tool = AIFunctionFactory.Create(() => { calls++; return "Sunny."; }, "weather", "The weather.");
        using var client = new ScriptedChatClient().CallTool("weather").Reply("It is sunny.");
        var agent = new AgentFactory().Create(client, new AgentSpec("helper") { Tools = [tool] });

        var response = await agent.RunAsync("Weather?", cancellationToken: Cancellation);

        response.Text.Should().Be("It is sunny.");
        calls.Should().Be(1);
        client.Requests[0].Options!.Tools.Should().ContainSingle().Which.Name.Should().Be("weather");
    }

    [Fact]
    public async Task The_iteration_cap__stops_a_model_that_keeps_calling_tools()
    {
        var calls = 0;
        var tool = AIFunctionFactory.Create(() => { calls++; return "again"; }, "loop", "Loops.");
        using var client = new ScriptedChatClient().CallTool("loop").CallTool("loop").CallTool("loop").Reply("Done.");
        var agent = new AgentFactory().Create(client, new AgentSpec("helper") { Tools = [tool], MaximumIterations = 2 });

        await agent.RunAsync("Go.", cancellationToken: Cancellation);

        calls.Should().Be(2, "the cap allows two rounds of tool calls");
    }

    [Fact]
    public async Task Context_providers__run_in_the_order_given__before_the_model_is_called()
    {
        var order = new List<string>();
        using var client = new ScriptedChatClient().Reply("Answer.");
        var agent = new AgentFactory().Create(client, new AgentSpec("helper")
        {
            ContextProviders = [new Recording("first", order), new Recording("second", order)],
        });

        await agent.RunAsync("Question?", cancellationToken: Cancellation);

        order.Should().Equal("first", "second");
        var sent = client.Requests[0];
        var instructions = sent.Options?.Instructions + string.Concat(sent.Messages.Select(message => message.Text));
        instructions.IndexOf("from first", StringComparison.Ordinal).Should().BeLessThan(instructions.IndexOf("from second", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_run__is_traced_under_the_telemetry_source()
    {
        var sources = new List<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == AgentFactory.TelemetrySource,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity => sources.Add(activity.Source.Name),
        };
        ActivitySource.AddActivityListener(listener);
        using var client = new ScriptedChatClient().Reply("Answer.");
        var agent = new AgentFactory().Create(client, new AgentSpec("helper"));

        await agent.RunAsync("Question?", cancellationToken: Cancellation);

        sources.Should().Contain(AgentFactory.TelemetrySource);
    }

    [Fact]
    public void A_spec_without_a_client__or_with_no_round__is_refused()
    {
        using var client = new ScriptedChatClient();
        var factory = new AgentFactory();

        FluentActions.Invoking(() => factory.Create(null!, new AgentSpec("a"))).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => factory.Create(client, null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => factory.Create(client, new AgentSpec("a") { MaximumIterations = 0 })).Should().Throw<ArgumentOutOfRangeException>();
    }

    private sealed class Recording(string name, List<string> order) : AIContextProvider
    {
        public override IReadOnlyList<string> StateKeys => [name];

        protected override ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default)
        {
            order.Add(name);
            return new(new AIContext { Instructions = $"Context from {name}." });
        }
    }
}
