using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.7: the parts of the limits that need no run (design 04, section 6): the budget computed from a run's record, the active-time
/// clock, and the canonical form that the loop detector compares.</summary>
[Trait("Category", "Unit")]
public sealed class RunLimitsUnitTests
{
    [Fact]
    public void The_budget_says_what_is_left_and_which_limit_is_reached_first()
    {
        var limits = RunLimits.Default with { MaxSteps = 5, MaxTokens = 1_000, MaxCost = 2m, MaxActiveTime = TimeSpan.FromMinutes(1) };

        var fresh = new RunBudget(limits, 0, 0, 0, TimeSpan.Zero);
        var spent = new RunBudget(limits, 5, 1_000, 2m, TimeSpan.FromMinutes(1));

        (fresh.RemainingSteps, fresh.RemainingTokens, fresh.RemainingCost, fresh.RemainingActiveTime).Should().Be((5, 1_000L, (decimal?)2m, TimeSpan.FromMinutes(1)));
        fresh.Exhausted().Should().BeNull();
        spent.Exhausted()!.Reason.Should().Be(RunEndReason.StepLimit, "steps are checked first");
        (spent with { StepsTaken = 4 }).Exhausted()!.Reason.Should().Be(RunEndReason.TokenBudget);
        (spent with { StepsTaken = 4, TokensUsed = 10 }).Exhausted()!.Reason.Should().Be(RunEndReason.CostBudget);
        (spent with { StepsTaken = 4, TokensUsed = 10, CostUsed = 1m }).Exhausted()!.Reason.Should().Be(RunEndReason.TimeLimit);
        new RunBudget(limits with { MaxCost = null }, 0, 0, 99m, TimeSpan.Zero).RemainingCost.Should().BeNull("a run with no cost budget has nothing to run out of");
        (spent with { TokensUsed = 2_000, ActiveTimeUsed = TimeSpan.FromHours(1) }).Should().Match<RunBudget>(b => b.RemainingTokens == 0 && b.RemainingActiveTime == TimeSpan.Zero);
    }

    [Fact]
    public void The_clock_counts_the_segment_and_carries_an_earlier_model_call()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));
        var clock = ActiveTimeClock.Start(time);
        time.Advance(TimeSpan.FromSeconds(3));

        clock.Carry(time.GetUtcNow().AddSeconds(-10), time.GetUtcNow().AddSeconds(-4));
        clock.Carry(time.GetUtcNow(), time.GetUtcNow().AddSeconds(-1));

        (clock.Carried, clock.Elapsed).Should().Be((TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(9)), "a call that took six seconds is carried, and one with no duration adds nothing");
    }

    [Fact]
    public void Canonical_json_sorts_keys_at_every_depth_and_keeps_the_order_of_arrays()
    {
        var a = JsonElement.Parse("""{ "b": [3, {"z": 1, "y": [true, null]}], "a": "x" }""");
        var b = JsonElement.Parse("""{"a":"x","b":[3,{"y":[true,null],"z":1}]}""");

        CanonicalJson.Write(a).Should().Be("""{"a":"x","b":[3,{"y":[true,null],"z":1}]}""").And.Be(CanonicalJson.Write(b));
        CanonicalJson.Write(JsonElement.Parse("[2,1]")).Should().NotBe(CanonicalJson.Write(JsonElement.Parse("[1,2]")));
    }

    [Fact]
    public void A_run_with_one_unpriced_call_has_an_unknown_cost()
    {
        var at = new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
        RunModelCall Call(decimal? cost, long? input) => new() { Step = 0, Agent = "a", Usage = new StepUsage { InputTokens = input, OutputTokens = input, Cost = cost, Currency = cost is null ? null : "EUR" }, StartedAt = at, RespondedAt = at };

        var priced = RunUsage.Of([Call(1m, 10), Call(2m, 20)]);
        var unpriced = RunUsage.Of([Call(1m, 10), Call(null, null)]);

        (priced.Cost, priced.Currency, priced.Totals.InputTokens, priced.Totals.UnreportedCalls).Should().Be((3m, "EUR", 30L, 0));
        (unpriced.Cost, unpriced.Totals.ModelCalls, unpriced.Totals.UnreportedCalls).Should().Be(((decimal?)null, 2, 1));
        RunUsage.Of([]).Cost.Should().BeNull();
    }
}
