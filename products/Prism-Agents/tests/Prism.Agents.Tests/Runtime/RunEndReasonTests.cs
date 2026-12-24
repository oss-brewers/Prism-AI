using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.7: every reason a run of phase 1 can end with is reached (design 04, section 6; AGT-3; exit criterion 4 of phase 1), the end
/// is written to the run record once, by <see cref="RunEnder"/>, and a run that has ended cannot be advanced.</summary>
[Trait("Category", "Component")]
public sealed class RunEndReasonTests
{
    [Fact]
    public async Task A_final_answer_completes_the_run()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 left on Monday.")]);
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Last();

        Completion(outcome).Should().Match<RunCompletion>(c => c.Status == RunStatus.Completed && c.Reason == RunEndReason.Completed && c.Error == null);
        (await rig.RecordAsync(cursor)).EndReason.Should().Be(RunEndReason.Completed);
    }

    [Fact]
    public async Task The_step_limit_ends_the_run_with_run_step_limit()
    {
        await using var rig = await RigAsync([Find("1"), Find("2"), Find("3")], a => a.WithLimits(l => l with { MaxSteps = 2 }));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Last();

        await AssertEndedAsync(rig, cursor, outcome, RunEndReason.StepLimit, AgentErrorCodes.RunStepLimit);
        rig.ModelCalls.Should().Be(2);
    }

    [Fact]
    public async Task The_token_budget_ends_the_run_with_run_token_budget()
    {
        await using var rig = await RigAsync([Find("1").WithUsage(6_000, 5_000), ScriptedSteps.Answer("unused")],
            a => a.WithLimits(l => l with { MaxTokens = 10_000 }).WithParameters(p => p with { MaxOutputTokens = 50 }));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Last();

        await AssertEndedAsync(rig, cursor, outcome, RunEndReason.TokenBudget, AgentErrorCodes.RunTokenBudget);
        rig.ModelCalls.Should().Be(1, "the second step is not taken with the budget spent");
    }

    [Fact]
    public async Task The_cost_budget_ends_the_run_with_run_cost_budget()
    {
        await using var rig = await RigAsync([Find("1").WithUsage(600_000, 1_000), ScriptedSteps.Answer("unused")], a => a.WithLimits(l => l with { MaxCost = 0.5m, MaxTokens = 2_000_000 }),
            h => h.WithModelGateway(g => g.WithPrices("scripted/helper", inputPerMillion: 1m, outputPerMillion: 2m)));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Last();

        await AssertEndedAsync(rig, cursor, outcome, RunEndReason.CostBudget, AgentErrorCodes.RunCostBudget);
        (await rig.RecordAsync(cursor)).Cost.Should().Be(0.602m, "600,000 input tokens at 1 and 1,000 output tokens at 2 a million");
    }

    [Fact]
    public async Task The_time_limit_ends_the_run_with_run_time_limit_mid_step()
    {
        FakeTimeProvider? clock = null;
        var slow = AIFunctionFactory.Create(() =>
        {
            clock!.Advance(TimeSpan.FromMinutes(2));
            return "found, slowly";
        }, "slow_lookup", "Looks something up, slowly.");
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("slow_lookup", null, "c1"), ScriptedSteps.Answer("unused")],
            a => a.AddTool(slow, ToolRisk.ReadOnly).WithLimits(l => l with { MaxActiveTime = TimeSpan.FromMinutes(1) }));
        clock = rig.Host.Time;
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Last();

        await AssertEndedAsync(rig, cursor, outcome, RunEndReason.TimeLimit, AgentErrorCodes.RunTimeLimit);
        var run = await rig.RecordAsync(cursor);
        run.StepCount.Should().Be(0, "the step in flight is cancelled and not committed");
        (await rig.StepAsync(cursor, 0))!.Response.Should().NotBeNull("what the step recorded stays in the journal");
    }

    [Fact]
    public async Task A_repeated_call_ends_the_run_with_run_loop_detected()
    {
        await using var rig = await RigAsync([Find("42"), Find("42"), Find("42"), ScriptedSteps.Answer("unused")], a => a.WithLimits(l => l with { RepeatedCallLimit = 2 }));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Last();

        await AssertEndedAsync(rig, cursor, outcome, RunEndReason.LoopDetected, AgentErrorCodes.RunLoopDetected);
        rig.Find.Calls.Should().HaveCount(2, "the run ends before the model is asked again");
    }

    [Fact]
    public async Task A_failed_model_call_ends_the_run_with_the_gateways_code_and_the_end_is_written()
    {
        await using var rig = await RigAsync([ScriptedResponse.Failing(new ModelRequestException("400", null, null))]);
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Last();

        Completion(outcome).Reason.Should().Be(RunEndReason.ModelFailed);
        var run = await rig.RecordAsync(cursor);
        (run.Status, run.EndReason, run.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.ModelFailed, AgentErrorCodes.ModelBadRequest), "the ender writes an end that no commit wrote");
    }

    [Fact]
    public async Task A_failed_tool_marked_to_end_the_run_ends_it_with_tool_failed()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("charge_card", new { amount = 10 }, "c1"), ScriptedSteps.Answer("unused")],
            a => a.AddTool(new FakeTool("charge_card", "Charges a card.").Fails(new InvalidOperationException("the processor is down")), ToolRisk.StateChanging, o => o.ErrorsEndRun = true));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Last();

        await AssertEndedAsync(rig, cursor, outcome, RunEndReason.ToolFailed, AgentErrorCodes.ToolFailed);
        var run = await rig.RecordAsync(cursor);
        run.StepCount.Should().Be(1, "the failing call was the step's last, so the step is committed with the end");
        rig.ModelCalls.Should().Be(1);
    }

    [Fact]
    public async Task A_cancelled_run_ends_with_run_cancelled()
    {
        await using var rig = await RigAsync([Find("42"), ScriptedSteps.Answer("unused")], runHost: true);
        rig.Find.Blocks();
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        await WaitUntilAsync(() => rig.Find.Calls.Count == 1);

        await handle.CancelAsync("the user left", Ct);
        var result = await handle.WaitAsync(Ct);

        (result.Status, result.EndReason, result.Error!.Code).Should().Be((RunStatus.Cancelled, RunEndReason.Cancelled, AgentErrorCodes.RunCancelled));
        var run = await rig.Runs.GetAsync(handle.Tenant, handle.Id, Ct);
        (run!.Status, run.EndReason).Should().Be((RunStatus.Cancelled, RunEndReason.Cancelled));
    }

    [Fact]
    public async Task The_end_is_written_once_and_a_second_end_returns_the_first()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var cursor = await rig.StartAsync();
        var ender = new RunEnder(rig.Runs, rig.Journal, rig.Host.Time);

        var first = await ender.EndAsync(cursor.Tenant, cursor.Run, RunBudget.Failed(RunEndReason.StepLimit, AgentErrorCodes.RunStepLimit, "first"), null, Ct);
        var second = await ender.EndAsync(cursor.Tenant, cursor.Run, RunBudget.Failed(RunEndReason.TokenBudget, AgentErrorCodes.RunTokenBudget, "second"), null, Ct);

        second.Completion.Should().BeEquivalentTo(first.Completion);
        var run = await rig.RecordAsync(cursor);
        (run.EndReason, run.Error!.Message).Should().Be((RunEndReason.StepLimit, "first"));
    }

    [Fact]
    public async Task A_run_that_has_ended_cannot_be_advanced()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 left on Monday."), ScriptedSteps.Answer("unused")]);
        var cursor = await rig.StartAsync();
        var ended = Completion((await rig.RunAsync(cursor)).Last());
        var segment = new TestSegment();

        var again = await rig.Stepper().AdvanceAsync(cursor, segment, Ct);
        var later = await rig.Stepper().AdvanceAsync(cursor.Next(), segment, Ct);

        Completion(again).Should().BeEquivalentTo(ended);
        Completion(later).Should().BeEquivalentTo(ended);
        rig.ModelCalls.Should().Be(1);
        segment.Events.Should().BeEmpty("an ended run emits nothing more");
    }

    internal static ScriptedResponse Find(string number) => ScriptedSteps.ToolCall("find_order", new { number }, "c" + number + "-" + Guid.NewGuid().ToString("N")[..6]);

    internal static RunCompletion Completion(StepOutcome outcome) => outcome.Should().BeOfType<StepOutcome.Finished>().Which.Completion;

    internal static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(20));
        while (!condition())
        {
            await Task.Delay(5, patience.Token);
        }
    }

    private static async Task AssertEndedAsync(Rig rig, RunCursor cursor, StepOutcome outcome, RunEndReason reason, string code)
    {
        var completion = Completion(outcome);
        (completion.Status, completion.Reason, completion.Error!.Code).Should().Be((RunStatus.Failed, reason, code));
        var run = await rig.RecordAsync(cursor);
        (run.Status, run.EndReason, run.Error!.Code).Should().Be((RunStatus.Failed, reason, code), "the end is written to the run record");
    }
}
