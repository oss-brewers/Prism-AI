using Microsoft.Extensions.AI;
using Prism.Agents.Models;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Models.ModelChains;

namespace Prism.Agents.Tests.Models;

/// <summary>WP-1.4: the run's budget, before and after each call (design 04, section 6; design 05, section 2): a call it cannot cover is refused
/// with the reason before any provider is reached, and the reported usage is what it spends.</summary>
[Trait("Category", "Unit")]
public sealed class BudgetChatClientTests
{
    [Fact]
    public async Task A_call_within_the_budget_passes()
    {
        await using var host = await HostAsync(l => l with { MaxTokens = 10_000 }, ScriptedSteps.Answer("ok").WithUsage(10, 5));
        var context = Begin(host);

        var response = await Chain(host, context).Budget.GetResponseAsync([Ask()], cancellationToken: Ct);

        response.Text.Should().Be("ok");
        (context.Budget.UsedTokens, context.Budget.RemainingTokens, context.Budget.OpenReservations).Should().Be((15L, 9_985L, 0));
    }

    [Fact]
    public async Task A_call_whose_estimate_exceeds_the_remaining_tokens_is_refused_with_the_reason()
    {
        var recording = new RecordingGateway();
        await using var host = await HostAsync(l => l with { MaxTokens = 4_000 }, [ScriptedSteps.Answer("never")], recording);
        var context = Begin(host);

        var call = () => Chain(host, context).Client.GetResponseAsync([Ask()], cancellationToken: Ct);

        var error = (await call.Should().ThrowAsync<AgentException>()).Which.Error;
        error.Code.Should().Be(AgentErrorCodes.RunTokenBudget);
        error.Message.Should().Contain("4,000").And.Contain("the maximum output");
        error.Metadata!["remaining"].Should().Be(4_000L);
        ((long)error.Metadata["needed"]!).Should().BeGreaterThan(4_096, "the estimated prompt and the model's maximum output of 4,096");
        ModelErrorMapper.Map(new AgentException(error))!.EndReason.Should().Be(RunEndReason.TokenBudget);
        recording.Requests.Should().BeEmpty("a refused call asks the gateway for nothing");
        host.Model("helper").Calls.Should().Be(0);
        context.Budget.OpenReservations.Should().Be(0);
    }

    [Fact]
    public async Task A_call_whose_estimated_cost_exceeds_the_remaining_cost_is_refused()
    {
        await using var host = await HostAsync(l => l with { MaxCost = 0.001m }, ScriptedSteps.Answer("never"));
        var context = Begin(host);

        var call = () => Chain(host, context).Client.GetResponseAsync([Ask()], new ChatOptions { MaxOutputTokens = 1_000 }, Ct);

        var error = (await call.Should().ThrowAsync<AgentException>()).Which.Error;
        error.Code.Should().Be(AgentErrorCodes.RunCostBudget);
        ModelErrorMapper.Map(new AgentException(error))!.EndReason.Should().Be(RunEndReason.CostBudget);
        host.Model("helper").Calls.Should().Be(0);

        // Within the budget, with a smaller maximum output, the same request passes.
        var response = await Chain(host, context).Client.GetResponseAsync([Ask()], new ChatOptions { MaxOutputTokens = 100 }, Ct);
        response.Text.Should().Be("never");
    }

    [Fact]
    public async Task Usage_after_the_call_reduces_the_budget()
    {
        await using var host = await HostAsync(l => l with { MaxTokens = 20_000, MaxCost = 1m },
            ScriptedSteps.Answer("one").WithUsage(100, 20), ScriptedSteps.Answer("two").WithUsage(300, 40));
        var context = Begin(host);
        var chain = Chain(host, context);

        var first = await chain.Budget.GetResponseAsync([Ask()], cancellationToken: Ct);
        var second = await chain.Budget.GetStreamingResponseAsync([Ask()], cancellationToken: Ct).ReadAllAsync();

        context.Budget.UsedTokens.Should().Be(460);
        context.Budget.RemainingTokens.Should().Be(19_540);
        context.Budget.UsedCost.Should().Be(first.GetGatewayUsageCost() + second.ToChatResponse().GetGatewayUsageCost());
        context.Budget.RemainingCost.Should().Be(1m - context.Budget.UsedCost);
        context.Budget.OpenReservations.Should().Be(0);
    }

    [Fact]
    public async Task A_failed_call_releases_its_reservation()
    {
        await using var host = await HostAsync(l => l, ScriptedResponse.Failing(new Prism.Gateway.ModelRequestException("400", null, null)));
        var context = Begin(host);

        var call = () => Chain(host, context).Budget.GetStreamingResponseAsync([Ask()], cancellationToken: Ct).ReadAllAsync();

        await call.Should().ThrowAsync<Prism.Gateway.ModelRequestException>();
        (context.Budget.UsedTokens, context.Budget.OpenReservations, context.Budget.RemainingTokens).Should().Be((0L, 0, context.Budget.MaxTokens));
    }

    [Fact]
    public void The_budget_reserves_settles_releases_and_is_restored_from_the_runs_totals()
    {
        var budget = new ModelBudget(1_000, 1m, usedTokens: 100, usedCost: 0.1m);
        var reservation = budget.Reserve(500, 0.5m);
        (budget.RemainingTokens, budget.RemainingCost, budget.OpenReservations).Should().Be((400L, 0.4m, 1));

        // A second call cannot spend what the first holds, though neither has used anything yet.
        budget.Invoking(b => b.Reserve(401, 0)).Should().Throw<AgentException>().Which.Error.Code.Should().Be(AgentErrorCodes.RunTokenBudget);
        budget.Invoking(b => b.Reserve(10, 0.5m)).Should().Throw<AgentException>().Which.Error.Code.Should().Be(AgentErrorCodes.RunCostBudget);
        budget.Invoking(b => b.Reserve(10, null)).Should().Throw<AgentException>().Which.Error.Code.Should().Be(AgentErrorCodes.LimitsCostUnpriced);

        reservation.Settle(new StepUsage { InputTokens = 50, OutputTokens = 10, Cost = 0.05m });
        reservation.Settle(new StepUsage { InputTokens = 999, OutputTokens = 999 });
        reservation.Release();
        (budget.UsedTokens, budget.UsedCost, budget.OpenReservations).Should().Be((160L, 0.15m, 0), "a reservation closes once");

        var unknown = budget.Reserve(200, 0.2m);
        unknown.Settle(StepUsage.Unknown);
        (budget.UsedTokens, budget.UsedCost).Should().Be((360L, 0.35m), "unknown is not free: the reservation stays charged");

        var released = budget.Reserve(100, 0.1m);
        released.Release();
        budget.RemainingTokens.Should().Be(640);

        var run = new RunRecord
        {
            Tenant = Tenancy.TenantId.Default,
            Id = RunId.New(TimeProvider.System),
            RootRun = RunId.New(TimeProvider.System),
            Session = SessionId.New(TimeProvider.System),
            AgentName = "support",
            AgentVersion = "1",
            ConfigHash = "h",
            Limits = RunLimits.Default,
            StatusAt = DateTimeOffset.UnixEpoch,
            CreatedAt = DateTimeOffset.UnixEpoch,
            InputTokens = 1_000,
            OutputTokens = 500,
            Cost = 0.2m,
        };
        var restored = ModelBudget.For(RunLimits.Default with { MaxCost = 1m }, run);
        (restored.UsedTokens, restored.UsedCost, restored.RemainingTokens, restored.RemainingCost).Should().Be((1_500L, 0.2m, 198_500L, 0.8m));
        ModelBudget.For(RunLimits.Default).RemainingCost.Should().BeNull("a run with no cost budget");
        new ModelBudget(10, null).Reserve(10, null).Should().NotBeNull("no cost budget, no price needed");

        var negative = () => new ModelBudget(10, -1m);
        negative.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task Without_a_catalogue_nothing_is_estimated_and_a_cost_budget_cannot_be_bounded()
    {
        var gateway = Substitute.For<Prism.Gateway.IModelGateway>();
        gateway.GetChatClientAsync(default!, default).ReturnsForAnyArgs(_ => ValueTask.FromResult<IChatClient>(new ScriptedChatClient(ScriptedSteps.Answer("ok").WithUsage(3, 2))));
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton(services, gateway);
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var definition = Definition.Agents.Support().Build();
        RunModelContext Begin(ModelBudget budget)
        {
            var context = new RunModelContext(Tenancy.TenantId.Default, RunId.New(TimeProvider.System), SessionId.New(TimeProvider.System), null, definition, budget, TimeProvider.System);
            context.BeginStep(0, TimeSpan.FromMinutes(1));
            return context;
        }

        var tokens = Begin(new ModelBudget(100, null));
        (await new ModelChainFactory(provider).Create(tokens, new MemoryJournal()).Client.GetResponseAsync([Ask()], cancellationToken: Ct)).Text.Should().Be("ok");
        tokens.Budget.UsedTokens.Should().Be(5, "the gateway's own usage is reported even with no estimate");

        var cost = Begin(new ModelBudget(100, 1m));
        var call = () => new ModelChainFactory(provider).Create(cost, new MemoryJournal()).Client.GetResponseAsync([Ask()], cancellationToken: Ct);
        (await call.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.LimitsCostUnpriced);
    }

    private static Task<AgentTestHost> HostAsync(Func<RunLimits, RunLimits> limits, params ScriptedResponse[] script) => HostAsync(limits, script, null);

    private static Task<AgentTestHost> HostAsync(Func<RunLimits, RunLimits> limits, ScriptedResponse[] script, RecordingGateway? recording)
    {
        var builder = AgentTestHost.Create()
            .WithModel("helper", script)
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/helper").WithLimits(limits))
            .WithModelGateway(g => g.WithPrices("scripted/helper", inputPerMillion: 1m, outputPerMillion: 2m));
        return (recording is null ? builder : builder.RecordingRequests(recording)).BuildAsync(Ct);
    }

    private static RunModelContext Begin(AgentTestHost host)
    {
        var context = Context(host);
        context.BeginStep(0, TimeSpan.FromMinutes(10));
        return context;
    }
}

internal static class GatewayUsageCost
{
    public static decimal GetGatewayUsageCost(this ChatResponse response) => Prism.Gateway.GatewayUsageExtensions.GetGatewayUsage(response)!.Cost!.Value;
}
