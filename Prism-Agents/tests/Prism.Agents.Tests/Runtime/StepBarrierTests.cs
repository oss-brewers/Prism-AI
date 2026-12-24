using Microsoft.Extensions.AI;
using Prism.Agents.Hosting;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.5: the step ends after one model response and its calls (design 04, sections 5.1 and 5.6), with <c>Terminate</c> as the short
/// way out of the framework's loop and the barrier behind it, on the whole and the streaming path; and the behaviours of the framework that
/// the barrier rests on (design 04, section 12: B1 to B8, B10, B11), each with a case here. B9 (the text before a streamed call) is the
/// streaming bridge's, WP-1.9.</summary>
[Trait("Category", "Component")]
public sealed class StepBarrierTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_loop_makes_no_second_model_call_in_one_step(bool streaming)
    {
        // B1: Terminate on the last call ends the loop after the response's calls.
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")]);
        var cursor = await rig.StartAsync();

        var outcome = await rig.Stepper(streaming: streaming).AdvanceAsync(cursor, new TestSegment(), Ct);

        outcome.Should().BeOfType<StepOutcome.Continue>();
        (rig.ModelCalls, rig.Model.Requests.Count, rig.Find.Calls.Count).Should().Be((1, 1, 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_unknown_call_last_in_the_response_is_denied_and_the_barrier_answers_the_second_request(bool streaming)
    {
        // B6: the client answers a call to a tool the agent does not have itself, and nothing sets Terminate. B7: it asks again, although one
        // iteration is allowed, and the barrier answers instead of the model.
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("delete_everything", null, "c2")), ScriptedSteps.Answer("Done.")]);
        var cursor = await rig.StartAsync();

        var outcome = await rig.Stepper(streaming: streaming).AdvanceAsync(cursor, new TestSegment(), Ct);

        outcome.Should().BeOfType<StepOutcome.Continue>();
        (rig.ModelCalls, rig.Model.Requests.Count).Should().Be((1, 1), "the second request of the segment reached neither the gateway nor the model");
        var step = (await rig.StepAsync(cursor, 0))!;
        step.Calls.Select(c => (c.CallId, c.Verdict, c.State)).Should().Equal(("c1", ToolVerdict.Allow, ToolCallState.Completed), ("c2", ToolVerdict.Deny, ToolCallState.Denied));
        step.State.Should().Be(StepState.Committed);
        var history = await rig.HistoryAsync(cursor);
        history.Select(m => m.Role).Should().Equal(ChatRole.User, ChatRole.Assistant, ChatRole.Tool);
        history[2].Contents.OfType<FunctionResultContent>().Select(r => r.CallId).Should().Equal("c1", "c2");
        history.Should().NotContain(m => m.MessageId == StepBarrier.MarkerId || (m.Role == ChatRole.Assistant && m.Contents.Count == 0), "the marker never reaches history");
    }

    [Fact]
    public async Task An_unknown_call_alone_is_answered_by_the_client_and_the_step_commits()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("no_such_tool", null, "c1"), ScriptedSteps.Answer("I cannot.")]);
        var cursor = await rig.StartAsync();

        var outcomes = await rig.RunAsync(cursor);

        outcomes.Select(o => o.GetType()).Should().Equal(typeof(StepOutcome.Continue), typeof(StepOutcome.Finished));
        rig.ModelCalls.Should().Be(2);
        (await rig.StepAsync(cursor, 0))!.Calls.Single().VerdictReason.Should().Contain("The tool 'no_such_tool' does not exist");
    }

    [Fact]
    public async Task A_tool_that_asks_to_terminate_ends_the_step_and_the_responses_other_calls_still_run()
    {
        // B2: in serial mode the call that sets Terminate is the last invoked; the pipeline keeps a tool from cutting its response short.
        var stopper = new StoppingTool();
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("stop_here", null, "c1"), ("find_order", new { number = "42" }, "c2")), ScriptedSteps.Answer("Done.")],
            a => a.AddTool(stopper, ToolRisk.ReadOnly));
        var cursor = await rig.StartAsync();

        var outcome = await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);

        outcome.Should().BeOfType<StepOutcome.Continue>();
        (stopper.Calls, rig.Find.Calls.Count, rig.ModelCalls).Should().Be((1, 1, 1));
        (await rig.StepAsync(cursor, 0))!.State.Should().Be(StepState.Committed);
    }

    [Fact]
    public async Task The_agent_adds_no_function_invoking_client_of_its_own()
    {
        // B3: with UseProvidedChatClientAsIs the chain's client is the only one; one model call answers the step, and the tool runs once.
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")]);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        (rig.Find.Calls.Count, rig.ModelCalls).Should().Be((1, 2));
    }

    [Fact]
    public async Task A_step_after_a_tool_call_continues_from_a_history_that_ends_with_its_result()
    {
        // B4: the second step sends no new message, and its history ends with the tool's result.
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")]);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var second = rig.Model.Requests[1].Messages;
        second.Select(m => m.Role).Should().Equal(ChatRole.User, ChatRole.Assistant, ChatRole.Tool);
        second[2].Contents.OfType<FunctionResultContent>().Single().CallId.Should().Be("c1");
    }

    [Fact]
    public async Task On_the_streaming_path_nothing_is_invoked_before_the_response_is_recorded()
    {
        // B5: the client invokes nothing before the inner stream has ended, so T1 comes before the call's writes.
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1") with { ChunkSize = 3 }, ScriptedSteps.Answer("Refunded.")]);
        var journal = new RecordingJournal(rig.Journal);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor, journal: journal, streaming: true);

        journal.Writes.Should().Equal("T1:0", "T3:0:c1", "T4:0:c1", "T5:0", "T1:1", "T5:1");
        rig.Model.Requests.Should().OnlyContain(r => r.Streaming);
    }

    [Fact]
    public async Task A_tool_that_throws_does_not_end_the_loop_early_and_the_step_commits()
    {
        // B8: an invoker that throws before it set Terminate would not end the loop; the pipeline sets it first and records the failure.
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("refund_order", new { number = "42" }, "c2")), ScriptedSteps.Answer("Done.")]);
        rig.Find.Fails(new InvalidOperationException("boom"));
        var cursor = await rig.StartAsync();

        var outcome = await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);

        outcome.Should().BeOfType<StepOutcome.Continue>();
        (rig.ModelCalls, rig.Refund.Calls.Count).Should().Be((1, 1));
        (await rig.StepAsync(cursor, 0))!.Calls.Select(c => c.State).Should().Equal(ToolCallState.Failed, ToolCallState.Completed);
    }

    [Fact]
    public async Task A_replayed_response_is_a_new_object_so_its_calls_are_handed_to_the_pipeline_again()
    {
        // B10: the client marks the calls it handled InformationalOnly on the response object itself; the journal never hands it the same
        // object twice, so a replay reaches the pipeline, which returns the recorded result.
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")]);
        var journal = new RecordingJournal(rig.Journal) { CrashBefore = "T5" };
        var cursor = await rig.StartAsync();
        var first = () => rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        await first.Should().ThrowAsync<SimulatedCrashException>();

        var replay = await rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct);

        replay.Should().BeOfType<StepOutcome.Continue>();
        rig.Refund.Calls.Should().ContainSingle("the recorded result was returned, not the tool run again");
        var history = await rig.HistoryAsync(cursor);
        history[2].Contents.OfType<FunctionResultContent>().Single().Result!.ToString().Should().Contain("refunded");
    }

    [Fact]
    public async Task A_tool_that_returns_nothing_gives_the_model_a_result_that_is_not_null()
    {
        // B11: a null from the invoker would be replaced by a text of the client's own; the pipeline returns JSON instead, recorded as such.
        var nothing = new FakeTool("say_nothing").Returns([null]);
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("say_nothing", null, "c1"), ScriptedSteps.Answer("Done.")], a => a.AddTool(nothing, ToolRisk.ReadOnly));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        call.Result!.Value.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await rig.HistoryAsync(cursor))[2].Contents.OfType<FunctionResultContent>().Single().CallId.Should().Be("c1");
    }

    private sealed class StoppingTool : AIFunction
    {
        public int Calls { get; private set; }

        public override string Name => "stop_here";

        public override string Description => "Asks the loop to stop.";

        public override System.Text.Json.JsonElement JsonSchema { get; } = System.Text.Json.JsonElement.Parse("""{"type":"object","properties":{}}""");

        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            Calls++;
            FunctionInvokingChatClient.CurrentContext!.Terminate = true;
            return ValueTask.FromResult<object?>("stopped");
        }
    }
}
