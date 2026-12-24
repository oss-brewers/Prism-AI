using Microsoft.Extensions.AI;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.5: every row of the replay table of design 04, section 5.4 (exit criterion 3), as a process that stops between two writes
/// of a step and a new stepper that enters the step again. No step runs twice: a recorded response is never asked for again (STA-13), a
/// recorded result is never executed again (STA-14), and a replayed step reaches neither the budget nor the gateway. A call that was started
/// and has no result runs again, with the same call id and the next attempt (STA-4: at least once).</summary>
[Trait("Category", "Component")]
public sealed class StepReplayTests
{
    [Fact]
    public async Task Nothing_recorded_the_step_runs_and_calls_the_model_again()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")]);
        var journal = new RecordingJournal(rig.Journal) { CrashBefore = "T1" };
        var cursor = await rig.StartAsync();

        await CrashAsync(rig, journal, cursor);
        (await rig.StepAsync(cursor, 0)).Should().BeNull();
        var outcomes = await rig.RunAsync(cursor, journal: journal);

        outcomes.Last().Should().BeOfType<StepOutcome.Finished>();
        rig.ModelCalls.Should().Be(3, "the response that was never journalled is asked for again, then the last step");
        rig.Refund.Calls.Should().ContainSingle("no call of the lost response ran");
    }

    [Fact]
    public async Task A_recorded_response_is_reused_and_reaches_neither_the_budget_nor_the_gateway()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1").WithUsage(100, 20), ScriptedSteps.Answer("Refunded.").WithUsage(150, 5)]);
        var journal = new RecordingJournal(rig.Journal) { CrashAfter = "T1" };
        var cursor = await rig.StartAsync();

        await CrashAsync(rig, journal, cursor);
        var providerCalls = rig.Model.Calls;
        var replay = await rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct);

        replay.Should().BeOfType<StepOutcome.Continue>();
        rig.ModelCalls.Should().Be(1, "the replayed step asked the gateway for no client");
        rig.Model.Requests.Should().ContainSingle();
        rig.Model.Calls.Should().Be(providerCalls, "the provider was not called, so the gateway reserved and recorded nothing");
        rig.Refund.Calls.Should().ContainSingle();
        var run = await rig.RecordAsync(cursor);
        (run.InputTokens, run.OutputTokens).Should().Be((100L, 20L), "the step's usage is added once, with its commit");
    }

    [Fact]
    public async Task A_call_with_a_recorded_result_is_not_run_again()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("refund_order", new { number = "42" }, "c1"), ("close_account", new { id = "7" }, "c2")), ScriptedSteps.Answer("Done.")]);
        var journal = new RecordingJournal(rig.Journal) { CrashAfter = "T4" };
        var cursor = await rig.StartAsync();

        await CrashAsync(rig, journal, cursor);
        var outcomes = await rig.RunAsync(cursor, journal: journal);

        outcomes.Last().Should().BeOfType<StepOutcome.Finished>();
        (rig.Refund.Calls.Count, rig.Close.Calls.Count).Should().Be((1, 1), "the first call's result was recorded before the stop; the second ran once, after it");
        journal.Writes.Should().Equal("T1:0", "T3:0:c1", "T4:0:c1", "T3:0:c2", "T4:0:c2", "T5:0", "T1:1", "T5:1");
    }

    [Fact]
    public async Task A_read_only_call_with_no_result_is_run_again()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")]);
        var journal = new RecordingJournal(rig.Journal) { CrashBefore = "T4" };
        var cursor = await rig.StartAsync();

        await CrashAsync(rig, journal, cursor);
        await rig.RunAsync(cursor, journal: journal);

        rig.Find.Calls.Should().HaveCount(2, "a read-only tool runs twice without harm, and it is not marked started");
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.State, call.Attempts).Should().Be((ToolCallState.Completed, 1));
    }

    [Fact]
    public async Task A_call_marked_started_with_no_result_runs_again_with_the_same_call_id_and_the_next_attempt()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")]);
        var journal = new RecordingJournal(rig.Journal) { CrashBefore = "T4" };
        var cursor = await rig.StartAsync();

        await CrashAsync(rig, journal, cursor);
        var started = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (started.State, started.Attempts).Should().Be((ToolCallState.Started, 1));
        await rig.RunAsync(cursor, journal: journal);

        rig.Refund.Calls.Should().HaveCount(2, "the at-least-once case: the call id is how the tool recognises a repeat");
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.CallId, call.State, call.Attempts).Should().Be(("c1", ToolCallState.Completed, 2));
        journal.Writes.Should().Equal("T1:0", "T3:0:c1", "T3:0:c1", "T4:0:c1", "T5:0", "T1:1", "T5:1");
    }

    [Fact]
    public async Task A_denied_call_returns_its_denial()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("wipe_disk", null, "c2")), ScriptedSteps.Answer("Done.")]);
        var journal = new RecordingJournal(rig.Journal) { CrashAfter = "T4" };
        var cursor = await rig.StartAsync();

        await CrashAsync(rig, journal, cursor);
        await rig.RunAsync(cursor, journal: journal);

        var history = await rig.HistoryAsync(cursor);
        var results = history[2].Contents.OfType<FunctionResultContent>().ToDictionary(r => r.CallId, r => r.Result!.ToString());
        results["c2"].Should().Contain("wipe_disk");
        rig.Find.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task A_rejected_call_returns_its_rejection_and_does_not_run()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("I could not refund it.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads")));
        var cursor = await rig.StartAsync();
        var wait = (StepOutcome.Wait)await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);

        var rejection = new RequestAnswer(wait.Requests[0].RequestId, ApprovalOutcome.Reject("lead-1", "not eligible"), null, "lead-1", rig.Host.Time.GetUtcNow());
        var outcomes = await rig.RunAsync(wait.Resume, new TestSegment { Answers = [rejection] });

        outcomes.Last().Should().BeOfType<StepOutcome.Finished>();
        rig.Refund.Calls.Should().BeEmpty();
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.State, call.Decision).Should().Be((ToolCallState.Rejected, ToolDecisionKind.Rejected));
        (await rig.HistoryAsync(cursor))[2].Contents.OfType<FunctionResultContent>().Single().Result!.ToString().Should().Contain("rejected by lead-1");
    }

    [Fact]
    public async Task A_call_that_waits_for_a_decision_waits_again()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("refund_order", new { number = "42" }, "c2")), ScriptedSteps.Answer("Refunded.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads")));
        var cursor = await rig.StartAsync();

        var first = await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);
        var again = await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);
        var unrelated = await rig.Stepper().AdvanceAsync(cursor, new TestSegment { Answers = [new RequestAnswer("another/0/c9", ApprovalOutcome.Approve("lead-1"), null, "lead-1", rig.Host.Time.GetUtcNow())] }, Ct);

        var wait = first.Should().BeOfType<StepOutcome.Wait>().Which;
        wait.Resume.Should().Be(cursor);
        wait.Requests.Should().ContainSingle().Which.Should().Be(new PendingRequest($"{cursor.Run}/0/c2", PendingRequestKind.Approval)
        {
            Step = 0,
            CallId = "c2",
            Tool = "refund_order",
            Approval = wait.Requests[0].Approval,
        });
        wait.Requests[0].Approval!.Rule.Should().Be("agent:0", "the request carries the terms screening wrote (WP-4.6)");
        again.Should().BeOfType<StepOutcome.Wait>().Which.Requests.Should().Equal(wait.Requests);
        unrelated.Should().BeOfType<StepOutcome.Wait>();
        (rig.ModelCalls, rig.Find.Calls.Count, rig.Refund.Calls.Count).Should().Be((1, 0, 0), "no call of a response runs while one of them waits");
        (await rig.RecordAsync(cursor)).NextStep.Should().Be(0, "nothing of a waiting step is committed");
        (await rig.HistoryAsync(cursor)).Should().ContainSingle("the marker and the step's messages never reach history");
    }

    [Fact]
    public async Task An_approved_call_runs_once_when_the_step_is_advanced_with_the_decision()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("refund_order", new { number = "42" }, "c2")), ScriptedSteps.Answer("Refunded.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads")));
        var cursor = await rig.StartAsync();
        var wait = (StepOutcome.Wait)await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct);
        var approval = new TestSegment { Answers = [new RequestAnswer(wait.Requests[0].RequestId, ApprovalOutcome.Approve("lead-1"), null, "lead-1", rig.Host.Time.GetUtcNow())] };

        var outcomes = await rig.RunAsync(wait.Resume, approval);

        outcomes.Last().Should().BeOfType<StepOutcome.Finished>();
        (rig.ModelCalls, rig.Find.Calls.Count, rig.Refund.Calls.Count).Should().Be((2, 1, 1));
    }

    [Fact]
    public async Task A_committed_step_is_skipped_whole()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")]);
        var journal = new RecordingJournal(rig.Journal) { CrashAfter = "T5" };
        var cursor = await rig.StartAsync();

        await CrashAsync(rig, journal, cursor);
        var replay = await rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct);

        replay.Should().Be(new StepOutcome.Continue(cursor.Next()));
        (rig.ModelCalls, rig.Refund.Calls.Count).Should().Be((1, 1));
        journal.Writes.Should().Equal("T1:0", "T3:0:c1", "T4:0:c1", "T5:0");
        (await rig.HistoryAsync(cursor)).Should().HaveCount(3, "the step's messages were appended once");
    }

    [Theory]
    [InlineData("T1", true)]
    [InlineData("T3", false)]
    [InlineData("T3", true)]
    [InlineData("T4", false)]
    [InlineData("T4", true)]
    [InlineData("T5", false)]
    [InlineData("T5", true)]
    public async Task A_stop_at_any_write_leaves_a_run_that_completes_with_one_commit_per_step(string write, bool after)
    {
        await using var rig = await RigAsync([
            ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("close_account", new { id = "7" }, "c2")),
            ScriptedSteps.Answer("Closed."),
        ]);
        var journal = new RecordingJournal(rig.Journal);
        if (after)
        {
            journal.CrashAfter = write;
        }
        else
        {
            journal.CrashBefore = write;
        }

        var cursor = await rig.StartAsync();
        await CrashAsync(rig, journal, cursor);
        var outcomes = await rig.RunAsync(cursor, journal: journal);

        outcomes.Last().Should().BeOfType<StepOutcome.Finished>().Which.Completion.Output.Should().Be("Closed.");
        journal.Writes.Count(w => w == "T5:0").Should().Be(1);
        journal.Writes.Count(w => w == "T1:0").Should().Be(1, "a step's response is recorded once");
        var run = await rig.RecordAsync(cursor);
        (run.Status, run.StepCount).Should().Be((RunStatus.Completed, 2));
        (await rig.HistoryAsync(cursor)).Select(m => m.Role).Should().Equal(ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Assistant);
        rig.ModelCalls.Should().Be(2, "a recorded response is never asked for again");
        rig.Close.Calls.Should().ContainSingle("the destructive call either had not started, or its result was recorded, at the stop");
        rig.Find.Calls.Should().HaveCount(write == "T4" && !after ? 2 : 1, "only the read-only call that ran and has no result runs again");
    }

    // WP-2.3: the tool rows of the replay table, through the pipeline's execution: a call that the pipeline retried, failed or bounded is
    // recorded once, and a replay returns what it recorded without executing the tool again.
    [Fact]
    public async Task A_call_the_pipeline_retried_is_not_run_again_once_its_result_is_recorded()
    {
        await using var rig = await ToolCalls.ExecutionRigs.ToolRigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")],
            find: o => o.Retry = new Prism.Agents.Tools.ToolRetryPolicy(3, TimeSpan.Zero, TimeSpan.Zero));
        rig.Find.Fails(new HttpRequestException("the order service is restarting"), times: 1);
        var journal = new RecordingJournal(rig.Journal) { CrashAfter = "T4" };
        var cursor = await rig.StartAsync();

        await CrashAsync(rig, journal, cursor);
        var outcomes = await rig.RunAsync(cursor, journal: journal);

        outcomes.Last().Should().BeOfType<StepOutcome.Finished>();
        rig.Find.Calls.Should().HaveCount(2, "the failed attempt and the retry, and nothing after the stop");
        journal.Writes.Count(w => w == "T4:0:c1").Should().Be(1);
    }

    [Fact]
    public async Task A_failure_the_pipeline_recorded_is_returned_on_replay_and_the_tool_does_not_run_again()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("It failed.")]);
        rig.Refund.Fails(new InvalidOperationException("the payment service refused"));
        var journal = new RecordingJournal(rig.Journal) { CrashAfter = "T4" };
        var cursor = await rig.StartAsync();

        await CrashAsync(rig, journal, cursor);
        await rig.RunAsync(cursor, journal: journal);

        rig.Refund.Calls.Should().ContainSingle();
        var result = (await rig.HistoryAsync(cursor)).SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().Result?.ToString();
        result.Should().Be($"The tool failed. Error {cursor.Run}/0/c1#1.");
    }

    [Fact]
    public async Task A_bounded_result_is_replayed_as_it_was_recorded()
    {
        await using var rig = await ToolCalls.ExecutionRigs.ToolRigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")],
            find: o => o.MaxResultBytes = 64, finds: [new string('x', 500)]);
        var journal = new RecordingJournal(rig.Journal) { CrashAfter = "T4" };
        var cursor = await rig.StartAsync();

        await CrashAsync(rig, journal, cursor);
        await rig.RunAsync(cursor, journal: journal);

        rig.Find.Calls.Should().ContainSingle();
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        call.Truncated.Should().BeTrue();
        var result = (await rig.HistoryAsync(cursor)).SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().Result?.ToString();
        result.Should().Be(call.Result!.Value.GetString()).And.Contain("bytes of the result were left out");
    }

    private static async Task CrashAsync(Rig rig, RecordingJournal journal, RunCursor cursor)
    {
        var advance = () => rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        await advance.Should().ThrowAsync<SimulatedCrashException>();
    }
}
