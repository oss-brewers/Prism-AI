using Microsoft.Extensions.AI;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.5: the framework's loop run one step at a time (design 04, sections 5.1 and 5.3; AGT-2): a step is one model call and the
/// calls its response requests, and a response with no call is the final answer.</summary>
[Trait("Category", "Component")]
public sealed class AgentLoopTests
{
    [Fact]
    public async Task Text_only_is_one_step_and_the_run_finishes()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 left on Monday.").WithUsage(30, 7)]);
        var cursor = await rig.StartAsync();

        var outcomes = await rig.RunAsync(cursor);

        outcomes.Should().ContainSingle().Which.Should().BeOfType<StepOutcome.Finished>()
            .Which.Completion.Should().BeEquivalentTo(new RunCompletion { Status = RunStatus.Completed, Reason = RunEndReason.Completed, Output = "Order 42 left on Monday." });
        var run = await rig.RecordAsync(cursor);
        (run.Status, run.EndReason, run.Output, run.StepCount, run.NextStep, run.InputTokens, run.OutputTokens)
            .Should().Be((RunStatus.Completed, RunEndReason.Completed, "Order 42 left on Monday.", 1, 1, 30L, 7L));
        (await rig.HistoryAsync(cursor)).Select(m => (m.Role, m.Text)).Should().Equal((ChatRole.User, "Where is my order 42?"), (ChatRole.Assistant, "Order 42 left on Monday."));
        rig.ModelCalls.Should().Be(1);
    }

    [Fact]
    public async Task One_tool_call_then_an_answer_is_two_steps()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("It shipped on Monday.")]);
        var cursor = await rig.StartAsync();

        var outcomes = await rig.RunAsync(cursor);

        outcomes.Select(o => o.GetType()).Should().Equal(typeof(StepOutcome.Continue), typeof(StepOutcome.Finished));
        ((StepOutcome.Continue)outcomes[0]).Next.Step.Should().Be(1);
        rig.Find.Calls.Should().ContainSingle().Which.Arguments["number"]!.ToString().Should().Be("42");
        var history = await rig.HistoryAsync(cursor);
        history.Select(m => m.Role).Should().Equal(ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant);
        history[1].Contents.OfType<FunctionCallContent>().Single().CallId.Should().Be("c1");
        history[2].Contents.OfType<FunctionResultContent>().Single().Result!.ToString().Should().Contain("order 42: shipped on Monday");
        history[3].Text.Should().Be("It shipped on Monday.");
        var step = await rig.StepAsync(cursor, 0);
        step!.Calls.Should().ContainSingle().Which.State.Should().Be(ToolCallState.Completed);
        (await rig.RecordAsync(cursor)).StepCount.Should().Be(2);
        rig.ModelCalls.Should().Be(2, "one model call for each step");
    }

    [Fact]
    public async Task Several_tool_calls_in_one_response_are_one_step()
    {
        await using var rig = await RigAsync([
            ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("find_order", new { number = "43" }, "c2"), ("refund_order", new { number = "42" }, "c3")),
            ScriptedSteps.Answer("Done."),
        ]);
        var cursor = await rig.StartAsync();

        var outcomes = await rig.RunAsync(cursor);

        outcomes.Should().HaveCount(2);
        rig.ModelCalls.Should().Be(2);
        (rig.Find.Calls.Count, rig.Refund.Calls.Count).Should().Be((2, 1));
        var step = await rig.StepAsync(cursor, 0);
        step!.Calls.Select(c => (c.CallId, c.State)).Should().Equal(("c1", ToolCallState.Completed), ("c2", ToolCallState.Completed), ("c3", ToolCallState.Completed));
        var history = await rig.HistoryAsync(cursor);
        history[2].Contents.OfType<FunctionResultContent>().Select(r => r.CallId).Should().Equal("c1", "c2", "c3");
    }

    [Fact]
    public async Task A_response_with_no_content_and_no_call_is_the_final_answer()
    {
        await using var rig = await RigAsync([new ScriptedResponse { Text = string.Empty }]);
        var cursor = await rig.StartAsync();

        var outcomes = await rig.RunAsync(cursor);

        var finished = outcomes.Should().ContainSingle().Which.Should().BeOfType<StepOutcome.Finished>().Which;
        (finished.Completion.Status, finished.Completion.Reason, finished.Completion.Output).Should().Be((RunStatus.Completed, RunEndReason.Completed, string.Empty));
        var run = await rig.RecordAsync(cursor);
        (run.Status, run.StepCount).Should().Be((RunStatus.Completed, 1));
        (await rig.HistoryAsync(cursor)).Select(m => m.Role).Should().Equal([ChatRole.User, ChatRole.Assistant], "an empty answer is kept in history; only the barrier's marker is dropped");
    }

    [Fact]
    public async Task A_run_is_driven_to_completion_by_a_new_stepper_for_each_step()
    {
        await using var rig = await RigAsync([
            ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"),
            ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c2"),
            ScriptedSteps.Answer("Refunded order 42."),
        ]);
        var cursor = await rig.StartAsync();
        var segment = new TestSegment();
        var outcomes = new List<StepOutcome>();

        StepOutcome outcome;
        do
        {
            outcome = await rig.Stepper().AdvanceAsync(cursor, segment, Ct);
            outcomes.Add(outcome);
            cursor = outcome is StepOutcome.Continue next ? next.Next : cursor;
        }
        while (outcome is StepOutcome.Continue);

        outcomes.Should().HaveCount(3);
        outcome.Should().BeOfType<StepOutcome.Finished>().Which.Completion.Output.Should().Be("Refunded order 42.");
        (rig.Find.Calls.Count, rig.Refund.Calls.Count, rig.ModelCalls).Should().Be((1, 1, 3));
        (await rig.RecordAsync(cursor)).Should().Match<RunRecord>(r => r.Status == RunStatus.Completed && r.StepCount == 3 && r.NextStep == 3);
    }
}
