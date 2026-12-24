using Microsoft.Extensions.AI;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.7, the plan's <c>RunLimitsTests</c> of the component tier (the unit class of WP-1.1 has the name in its own namespace): the
/// limits of design 04, section 6 as a run meets them. The step limit ends the run at the limit; the token and cost budgets count every step;
/// the active time leaves out a wait; a request's limits replace the agent's; a response asks for at most <c>MaxToolCallsPerStep</c> calls.</summary>
[Trait("Category", "Component")]
public sealed class RunLimitsComponentTests
{
    [Fact]
    public async Task The_step_limit_ends_the_run_at_the_limit_not_after_it()
    {
        await using var rig = await RigAsync([Find("1"), Find("2"), Find("3"), Find("4"), Find("5")], a => a.WithLimits(l => l with { MaxSteps = 3 }));
        var cursor = await rig.StartAsync();

        var outcomes = await rig.RunAsync(cursor);

        outcomes.Select(o => o.GetType()).Should().Equal(typeof(StepOutcome.Continue), typeof(StepOutcome.Continue), typeof(StepOutcome.Continue), typeof(StepOutcome.Finished));
        var run = await rig.RecordAsync(cursor);
        (run.StepCount, run.EndReason).Should().Be((3, RunEndReason.StepLimit));
        (rig.ModelCalls, rig.Find.Calls.Count).Should().Be((3, 3), "the run takes its three steps and no fourth");
    }

    [Fact]
    public async Task The_token_budget_counts_every_steps_usage()
    {
        await using var rig = await RigAsync([Find("1").WithUsage(2_000, 500), Find("2").WithUsage(2_000, 500), ScriptedSteps.Answer("unused")],
            a => a.WithLimits(l => l with { MaxTokens = 5_000 }).WithParameters(p => p with { MaxOutputTokens = 50 }));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var run = await rig.RecordAsync(cursor);
        (run.InputTokens + run.OutputTokens, run.StepCount, run.EndReason).Should().Be((5_000L, 2, RunEndReason.TokenBudget),
            "the first step leaves 2,500 tokens, the second takes them, and no third step is taken");
    }

    [Fact]
    public async Task The_cost_budget_counts_every_steps_cost()
    {
        await using var rig = await RigAsync([Find("1").WithUsage(200_000, 0), Find("2").WithUsage(200_000, 0), Find("3").WithUsage(200_000, 0), ScriptedSteps.Answer("unused")],
            a => a.WithLimits(l => l with { MaxCost = 0.5m, MaxTokens = 2_000_000 }), h => h.WithModelGateway(g => g.WithPrices("scripted/helper", inputPerMillion: 1m, outputPerMillion: 1m)));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var run = await rig.RecordAsync(cursor);
        (run.Cost, run.StepCount, run.EndReason).Should().Be((0.6m, 3, RunEndReason.CostBudget));
    }

    [Fact]
    public async Task Active_time_leaves_out_a_wait_for_a_decision()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads")).WithLimits(l => l with { MaxActiveTime = TimeSpan.FromMinutes(1) }));
        var cursor = await rig.StartAsync();
        var waited = await rig.RunAsync(cursor);
        var request = waited.Last().Should().BeOfType<StepOutcome.Wait>().Which.Requests.Single();

        rig.Host.Time.Advance(TimeSpan.FromHours(3));
        var segment = new TestSegment { Answers = [new RequestAnswer(request.RequestId, ApprovalOutcome.Approve("user:ana"), null, "user:ana", rig.Host.Time.GetUtcNow())] };
        var outcomes = await rig.RunAsync(cursor, segment);

        outcomes.Last().Should().BeOfType<StepOutcome.Finished>().Which.Completion.Reason.Should().Be(RunEndReason.Completed, "three hours parked do not count against one minute");
        (await rig.RecordAsync(cursor)).ActiveTime.Should().BeLessThan(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task A_requests_limits_replace_the_agents()
    {
        await using var rig = await RigAsync([Find("1"), Find("2"), ScriptedSteps.Answer("unused")], runHost: true);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()], Limits = RunLimits.Default with { MaxSteps = 1 } }, Ct);

        var result = await handle.WaitAsync(Ct);

        (result.EndReason, result.Steps).Should().Be((RunEndReason.StepLimit, 1), "the agent allows 25 steps, and the request one");
        (await rig.Runs.GetAsync(handle.Tenant, handle.Id, Ct))!.Limits.MaxSteps.Should().Be(1);
    }

    [Fact]
    public async Task A_response_runs_at_most_MaxToolCallsPerStep_calls_and_the_others_are_denied()
    {
        await using var rig = await RigAsync([
            ScriptedSteps.ToolCalls(("find_order", new { number = "1" }, "c1"), ("find_order", new { number = "2" }, "c2"), ("find_order", new { number = "3" }, "c3")),
            ScriptedSteps.Answer("Two of three."),
        ], a => a.WithLimits(l => l with { MaxToolCallsPerStep = 2 }));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Find.Calls.Should().HaveCount(2);
        var step = await rig.StepAsync(cursor, 0);
        step!.Calls.Select(c => (c.CallId, c.Verdict)).Should().Equal(("c1", ToolVerdict.Allow), ("c2", ToolVerdict.Allow), ("c3", ToolVerdict.Deny));
        step.Calls[2].VerdictReason.Should().Contain("MaxToolCallsPerStep");
        (await rig.HistoryAsync(cursor))[2].Contents.OfType<FunctionResultContent>().Last().Result!.ToString().Should().Contain("MaxToolCallsPerStep", "the model is told why");
    }
}
