using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.5: two segments on one run, as when one process lost its lease and another took the run over (design 02, section 6;
/// NFR-SCL-2): one commits, and the other observes that it was superseded, runs no tool after that, and writes nothing. The events it would
/// have emitted join with WP-1.9; it has none to emit.</summary>
[Trait("Category", "Component")]
public sealed class StepSupersededTests
{
    [Fact]
    public async Task A_segment_that_learns_at_its_response_that_another_recorded_the_step_runs_no_tool()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "late"), ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "first"), ScriptedSteps.Answer("Done.")]);
        var held = new RecordingJournal(rig.Journal) { HoldBefore = "T1" };
        var cursor = await rig.StartAsync();

        // The first segment has its response and is held before it records it; the second takes the step over and commits it.
        var late = rig.Stepper(held).AdvanceAsync(cursor, new TestSegment("instance-a"), Ct).AsTask();
        await held.Held.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var other = await rig.Stepper().AdvanceAsync(cursor, new TestSegment("instance-b"), Ct);
        held.Release();
        var outcome = await late;

        other.Should().BeOfType<StepOutcome.Continue>();
        outcome.Should().Be(new StepOutcome.Superseded(cursor));
        rig.Refund.Calls.Should().ContainSingle("only the segment that recorded the step ran its call");
        var step = (await rig.StepAsync(cursor, 0))!;
        (step.CommittedBy, step.Calls.Single().CallId).Should().Be(("instance-b", "first"));
        (await rig.HistoryAsync(cursor)).Should().HaveCount(3);
    }

    [Fact]
    public async Task A_segment_whose_commit_comes_late_observes_Superseded_and_writes_nothing()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")]);
        var held = new RecordingJournal(rig.Journal) { HoldBefore = "T5" };
        var cursor = await rig.StartAsync();

        var late = rig.Stepper(held).AdvanceAsync(cursor, new TestSegment("instance-a"), Ct).AsTask();
        await held.Held.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var other = await rig.Stepper().AdvanceAsync(cursor, new TestSegment("instance-b"), Ct);
        held.Release();
        var outcome = await late;

        other.Should().BeOfType<StepOutcome.Continue>("the second segment replayed the first's response and result, and committed");
        outcome.Should().Be(new StepOutcome.Superseded(cursor));
        rig.Refund.Calls.Should().ContainSingle();
        rig.ModelCalls.Should().Be(1);
        var run = await rig.RecordAsync(cursor);
        (run.StepCount, run.NextStep).Should().Be((1, 1));
        (await rig.StepAsync(cursor, 0))!.CommittedBy.Should().Be("instance-b");
        (await rig.HistoryAsync(cursor)).Should().HaveCount(3, "the late commit appended nothing");
    }

    [Fact]
    public async Task The_same_segment_repeating_its_commit_moves_on()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")]);
        var journal = new RecordingJournal(rig.Journal) { CrashAfter = "T5" };
        var cursor = await rig.StartAsync();
        var advance = () => rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment("instance-a"), Ct).AsTask();
        await advance.Should().ThrowAsync<SimulatedCrashException>();

        var again = await rig.Stepper().AdvanceAsync(cursor, new TestSegment("instance-a"), Ct);

        again.Should().Be(new StepOutcome.Continue(cursor.Next()));
        (await rig.Journal.CommitStepAsync(cursor.Tenant, cursor.Run, 0, new StepCommit { Writer = "instance-a", CommittedAt = rig.Host.Time.GetUtcNow() }, Ct))
            .Should().Be(StepCommitResult.AlreadyCommitted);
    }
}
