using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Models;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using static Prism.Agents.Tests.Models.ModelChains;

namespace Prism.Agents.Tests.Models;

/// <summary>WP-1.4: the order of the chain (design 05, sections 2 and 11): <c>FunctionInvokingChatClient</c> → the step journal → the context
/// strategy → the budget → the gateway's client. A replayed step reaches neither the budget nor the gateway, and the context strategy runs
/// before the reservation.</summary>
[Trait("Category", "Component")]
public sealed class ModelChainTests
{
    [Fact]
    public async Task The_chain_is_built_outermost_first_in_the_designs_order()
    {
        await using var host = await HostAsync(ScriptedSteps.Answer("ok"));
        var chain = Chain(host, Context(host));

        chain.Client.Should().BeSameAs(chain.FunctionInvoking);
        chain.Client.GetService<StepJournalChatClient>().Should().BeSameAs(chain.Journal);
        chain.Journal.Inner.Should().BeSameAs(chain.Context);
        chain.Context.Inner.Should().BeSameAs(chain.Budget);
        chain.Client.GetService<BudgetChatClient>().Should().BeSameAs(chain.Budget);
        chain.Budget.GetService(typeof(IChatClient), "key").Should().BeNull();
        (chain.FunctionInvoking.MaximumIterationsPerRequest, chain.FunctionInvoking.IncludeDetailedErrors, chain.FunctionInvoking.TerminateOnUnknownCalls,
            chain.FunctionInvoking.AllowConcurrentInvocation).Should().Be((1, false, false, false));
        chain.Budget.Dispose();
    }

    [Fact]
    public async Task The_function_invoking_client_can_be_configured_with_the_tool_pipeline()
    {
        await using var host = await HostAsync(ScriptedSteps.Answer("ok"));
        var chain = new ModelChainFactory(host.Services).Create(Context(host), new MemoryJournal(), f => f.AllowConcurrentInvocation = true);

        chain.FunctionInvoking.AllowConcurrentInvocation.Should().BeTrue();
    }

    [Fact]
    public async Task A_replayed_step_reaches_neither_the_budget_nor_the_gateway()
    {
        var recording = new RecordingGateway();
        await using var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.Answer("Order 42 left on Monday.").WithUsage(100, 20))
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/helper"))
            .RecordingRequests(recording)
            .BuildAsync(Ct);
        var context = Context(host);
        var journal = new MemoryJournal();
        context.BeginStep(0, TimeSpan.FromMinutes(10));
        await Chain(host, context, journal).Client.GetResponseAsync([Ask()], cancellationToken: Ct);
        var used = context.Budget.UsedTokens;

        // The step is entered again, by a new segment with a new chain: the journal answers.
        context.BeginStep(0, TimeSpan.FromMinutes(9));
        var replay = Chain(host, context, journal);
        var again = await replay.Client.GetResponseAsync([Ask()], cancellationToken: Ct);
        var streamed = await replay.Client.GetStreamingResponseAsync([Ask()], cancellationToken: Ct).ReadAllAsync();

        again.Text.Should().Be("Order 42 left on Monday.");
        streamed.ToChatResponse().Text.Should().Be("Order 42 left on Monday.");
        recording.Requests.Should().ContainSingle("the replay asked for no client");
        host.Model("helper").Calls.Should().Be(1);
        context.RequestsInStep.Should().Be(0);
        context.Budget.UsedTokens.Should().Be(used, "a replay reserves nothing and spends nothing");
        journal.Recorded.Should().ContainSingle("a replay records nothing");
    }

    [Fact]
    public async Task A_streamed_step_is_recorded_when_its_stream_ends()
    {
        await using var host = await HostAsync(new Prism.Gateway.Testing.ScriptedResponse { Text = "Order 42 left on Monday.", ChunkSize = 5 });
        var context = Context(host);
        context.BeginStep(0, TimeSpan.FromMinutes(10));
        var journal = new MemoryJournal();
        var seen = new List<int>();

        await foreach (var update in Chain(host, context, journal).Journal.GetStreamingResponseAsync([Ask()], cancellationToken: Ct))
        {
            seen.Add(journal.Recorded.Count);
        }

        seen.Should().NotBeEmpty().And.AllSatisfy(c => c.Should().Be(0, "every update is forwarded before the response is recorded"));
        journal.Recorded.Should().ContainSingle().Which.Response.Text.Should().Be("Order 42 left on Monday.");
    }

    [Fact]
    public async Task The_context_guard_runs_before_the_reservation_and_refuses_a_request_that_does_not_fit()
    {
        var recording = new RecordingGateway();
        await using var host = await AgentTestHost.Create()
            .WithModels(p => p.AddChatModel("tiny", contextWindow: 4_200).Enqueue(ScriptedSteps.Answer("never")))
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/tiny"))
            .RecordingRequests(recording)
            .BuildAsync(Ct);
        var context = Context(host, budget: new ModelBudget(100, null));
        context.BeginStep(0, TimeSpan.FromMinutes(10));
        var chain = Chain(host, context);

        var stream = () => chain.Client.GetStreamingResponseAsync([Ask(new string('x', 2_000))], cancellationToken: Ct).ReadAllAsync();
        var call = () => chain.Client.GetResponseAsync([Ask(new string('x', 2_000))], cancellationToken: Ct);

        foreach (var error in new[] { (await stream.Should().ThrowAsync<AgentException>()).Which.Error, (await call.Should().ThrowAsync<AgentException>()).Which.Error })
        {
            error.Code.Should().Be(AgentErrorCodes.ContextWindowExceeded, "the guard refused before the budget, whose 100 tokens could not have covered it either");
            error.Metadata!["usable"].Should().Be(104);
            ModelErrorMapper.Map(new AgentException(error))!.EndReason.Should().Be(RunEndReason.ModelFailed);
        }

        recording.Requests.Should().BeEmpty();
        context.Budget.OpenReservations.Should().Be(0);
    }

    private static Task<AgentTestHost> HostAsync(params Prism.Gateway.Testing.ScriptedResponse[] script) =>
        AgentTestHost.Create()
            .WithModel("helper", script)
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/helper"))
            .BuildAsync(Ct);
}
