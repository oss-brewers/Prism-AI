using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Models;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Gateway;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Models.ModelChains;

namespace Prism.Agents.Tests.Models;

/// <summary>WP-1.4: a step's usage and cost come from the gateway's response alone (design 05, section 6; MDL-8, AGT-10), reach the step's record
/// and the run's totals through the journal, and what was not reported stays unknown.</summary>
[Trait("Category", "Component")]
public sealed class UsageAndCostTests
{
    [Fact]
    public async Task Tokens_by_kind_and_cost_reach_the_step_record_and_the_runs_totals()
    {
        var usage = new UsageDetails
        {
            InputTokenCount = 1_000,
            OutputTokenCount = 200,
            CachedInputTokenCount = 300,
            ReasoningTokenCount = 50,
            TotalTokenCount = 1_200,
            AdditionalCounts = new() { [GatewayKeys.CacheWriteTokens] = 100 },
        };
        await using var host = await PricedHostAsync(new ScriptedResponse { Text = "Order 42 left on Monday.", Usage = usage });
        var (context, journal) = await StartRunAsync(host);

        var response = await Chain(host, context, new StoreJournal(journal)).Client.GetResponseAsync([Ask()], cancellationToken: Ct);
        var gateway = response.GetGatewayUsage()!;
        var report = StepUsageReader.Read(response);
        await CommitAsync(host, context, report.Usage);

        var step = (await journal.ReadAsync(context.Tenant, context.Run, 0, Ct)).Step!;
        step.Response.Usage.Should().BeEquivalentTo(new StepUsage
        {
            InputTokens = 1_000,
            OutputTokens = 200,
            CachedTokens = 300,
            CacheWriteTokens = 100,
            ReasoningTokens = 50,
            Cost = gateway.Cost,
            Currency = "USD",
            PriceVersion = gateway.PriceVersion,
        });
        gateway.Cost.Should().BePositive("the gateway priced the call; Prism-Agents derives nothing");
        (step.Response.Model, step.Response.Attempts, step.Response.FailedOver).Should().Be(("scripted/helper", 1, false));
        var run = await host.Services.GetRequiredService<IRunStore>().GetAsync(context.Tenant, context.Run, Ct);
        (run!.InputTokens, run.OutputTokens, run.CachedTokens, run.Cost, run.Currency).Should().Be((1_000L, 200L, 300L, gateway.Cost, "USD"));
        context.Budget.UsedTokens.Should().Be(1_200, "the budget settled on the reported usage");
        context.Budget.UsedCost.Should().Be(gateway.Cost!.Value);
    }

    [Fact]
    public async Task A_response_with_no_usage_is_recorded_as_unknown_not_zero()
    {
        await using var host = await PricedHostAsync(new ScriptedResponse { Text = "No counts from this provider.", Usage = null });
        var (context, journal) = await StartRunAsync(host);
        var before = context.Budget.RemainingTokens;

        var response = await Chain(host, context, new StoreJournal(journal)).Client.GetResponseAsync([Ask()], cancellationToken: Ct);
        var report = StepUsageReader.Read(response);
        await CommitAsync(host, context, report.Usage);

        response.GetGatewayUsage()!.TokensReported.Should().BeFalse();
        var recorded = (await journal.ReadAsync(context.Tenant, context.Run, 0, Ct)).Step!.Response.Usage;
        (recorded.InputTokens, recorded.OutputTokens, recorded.CachedTokens, recorded.ReasoningTokens, recorded.Cost, recorded.Currency)
            .Should().Be(((long?)null, (long?)null, (long?)null, (long?)null, (decimal?)null, (string?)null));
        var run = await host.Services.GetRequiredService<IRunStore>().GetAsync(context.Tenant, context.Run, Ct);
        run!.Cost.Should().BeNull("an unknown cost is never added as zero");
        (before - context.Budget.RemainingTokens).Should().BeGreaterThan(0, "unknown is not free: the call's reservation stays charged");
    }

    [Fact]
    public async Task The_price_version_is_kept()
    {
        await using var host = await PricedHostAsync(ScriptedSteps.Answer("ok").WithUsage(10, 5));
        var (context, journal) = await StartRunAsync(host);

        var response = await Chain(host, context, new StoreJournal(journal)).Client.GetResponseAsync([Ask()], cancellationToken: Ct);

        var version = response.GetGatewayUsage()!.PriceVersion;
        version.Should().NotBeNullOrEmpty();
        StepUsageReader.Read(response).Usage.PriceVersion.Should().Be(version);
        (await journal.ReadAsync(context.Tenant, context.Run, 0, Ct)).Step!.Response.Usage.PriceVersion.Should().Be(version);
    }

    [Fact]
    public async Task A_streamed_response_reports_its_usage_from_the_last_update()
    {
        await using var host = await PricedHostAsync(new ScriptedResponse { Text = "Order 42 left on Monday.", ChunkSize = 4, Usage = new UsageDetails { InputTokenCount = 40, OutputTokenCount = 8 } });
        var (context, journal) = await StartRunAsync(host);

        var updates = await Chain(host, context, new StoreJournal(journal)).Client.GetStreamingResponseAsync([Ask()], cancellationToken: Ct).ReadAllAsync();

        updates.Count.Should().BeGreaterThan(2, "each update is forwarded as it arrives");
        updates.ToChatResponse().Text.Should().Be("Order 42 left on Monday.");
        var recorded = (await journal.ReadAsync(context.Tenant, context.Run, 0, Ct)).Step!.Response;
        (recorded.Usage.InputTokens, recorded.Usage.OutputTokens, recorded.Model).Should().Be((40L, 8L, "scripted/helper"));
        StepUsageReader.ToResponse(recorded).Text.Should().Be("Order 42 left on Monday.");
        context.Budget.UsedTokens.Should().Be(48);
    }

    [Fact]
    public void A_response_that_did_not_come_through_the_gateway_is_read_from_its_own_usage_with_an_unknown_cost()
    {
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, "hi"))
        {
            ModelId = "own-model",
            Usage = new UsageDetails { InputTokenCount = 7, OutputTokenCount = 3, CachedInputTokenCount = 2, ReasoningTokenCount = 1, AdditionalCounts = new() { [GatewayKeys.CacheWriteTokens] = 4 } },
        };

        var report = StepUsageReader.Read(response);

        report.Should().BeEquivalentTo(new ModelCallReport("own-model", [], 1,
            new StepUsage { InputTokens = 7, OutputTokens = 3, CachedTokens = 2, ReasoningTokens = 1, CacheWriteTokens = 4 }, null, false));
        StepUsageReader.Read(new ChatResponse()).Usage.Should().Be(StepUsage.Unknown);
    }

    internal static Task<AgentTestHost> PricedHostAsync(params ScriptedResponse[] script) =>
        AgentTestHost.Create()
            .WithModel("helper", script)
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/helper"))
            .WithModelGateway(g => g.WithPrices("scripted/helper", inputPerMillion: 1m, outputPerMillion: 2m))
            .Idle()
            .BuildAsync(Ct);

    // A run admitted by the runner, and its chain context at step 0, so that the journal's writes reach a real run record.
    internal static async Task<(RunModelContext Context, IStepJournal Journal)> StartRunAsync(AgentTestHost host)
    {
        var handle = await host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        var definition = Agent(host);
        var context = new RunModelContext(handle.Tenant, handle.Id, handle.Session, null, definition, ModelBudget.For(definition.Limits), host.Time);
        context.BeginStep(0, definition.Limits.MaxActiveTime);
        return (context, host.Services.GetRequiredService<IStepJournal>());
    }

    private static async Task CommitAsync(AgentTestHost host, RunModelContext context, StepUsage usage) =>
        (await host.Services.GetRequiredService<IStepJournal>().CommitStepAsync(context.Tenant, context.Run, 0,
            new StepCommit { Writer = "segment-1", Usage = usage, CommittedAt = host.Time.GetUtcNow() }, Ct)).Should().Be(StepCommitResult.Committed);
}
