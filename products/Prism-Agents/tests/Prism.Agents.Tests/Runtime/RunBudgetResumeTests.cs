using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Testing;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.7: no limit is kept in memory only (design 04, section 6). The budget of a run is computed from what its committed steps wrote,
/// so a budget computed after a resume, by another process, equals the budget before the crash, and a step replayed after the crash is counted
/// once.</summary>
[Trait("Category", "Component")]
public sealed class RunBudgetResumeTests
{
    [Fact]
    public async Task A_budget_computed_after_a_resume_equals_the_budget_before_the_crash()
    {
        await using var rig = await RigAsync([Find("1").WithUsage(100, 20), Find("2").WithUsage(150, 30), ScriptedSteps.Answer("Done.").WithUsage(200, 40)],
            a => a.WithLimits(l => l with { MaxTokens = 10_000, MaxSteps = 10 }));
        var cursor = await rig.StartAsync();
        var first = await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);
        var before = RunBudget.Of(await rig.RecordAsync(cursor));
        var crashing = new RecordingJournal(rig.Journal) { CrashAfter = "T1" };

        var crash = async () => await rig.Stepper(crashing).AdvanceAsync(((StepOutcome.Continue)first).Next, new TestSegment(), Ct);
        await crash.Should().ThrowAsync<SimulatedCrashException>();
        var after = RunBudget.Of(await rig.RecordAsync(cursor));

        after.Should().Be(before, "the step in flight is not committed, so it is not counted");
        (after.RemainingSteps, after.RemainingTokens).Should().Be((9, 10_000 - 120));
        var outcomes = await rig.RunAsync(((StepOutcome.Continue)first).Next, new TestSegment("instance-2"));
        outcomes[^1].Should().BeOfType<StepOutcome.Finished>();
        var run = await rig.RecordAsync(cursor);
        (run.InputTokens, run.OutputTokens, run.StepCount).Should().Be((450L, 90L, 3), "the replayed step's usage is counted once");
        rig.ModelCalls.Should().Be(3, "the replayed step reaches no model");
    }

    [Fact]
    public async Task Active_time_used_before_a_crash_is_kept_and_counted_after_the_resume()
    {
        Microsoft.Extensions.Time.Testing.FakeTimeProvider? clock = null;
        var slow = Microsoft.Extensions.AI.AIFunctionFactory.Create(() =>
        {
            clock!.Advance(TimeSpan.FromSeconds(40));
            return "ok";
        }, "slow_lookup", "Looks something up, slowly.");
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("slow_lookup", null, "c1"), ScriptedSteps.ToolCall("slow_lookup", null, "c2"), ScriptedSteps.Answer("unused")],
            a => a.AddTool(slow, Tools.ToolRisk.ReadOnly).WithLimits(l => l with { MaxActiveTime = TimeSpan.FromSeconds(60) }));
        clock = rig.Host.Time;
        var cursor = await rig.StartAsync();

        var outcomes = await rig.RunAsync(cursor);

        Completion(outcomes[^1]).Reason.Should().Be(RunEndReason.TimeLimit, "40 seconds were committed by the first step, and the second step's 40 more exceed 60");
        (await rig.RecordAsync(cursor)).ActiveTime.Should().Be(TimeSpan.FromSeconds(40));
    }
}
