using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Hosting;
using Prism.Agents.Tests.ToolCalls;
using static Prism.Agents.Tests.Orchestration.Trees;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Orchestration;

/// <summary>WP-7.1: cancellation and the end of a tree (design 04, section 10.1; ORC-4). Cancelling a root cancels every run beneath it, which
/// ends before the root does; a child's failure is a result for its parent, and ends the root only where the definition says so.</summary>
[Trait("Category", "Component")]
public sealed class TreeCancellationTests
{
    [Fact]
    public async Task Cancelling_the_root_ends_every_descendant_with_Cancelled()
    {
        Trees.WaitStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (rig, _) = await Trees.RigAsync([Delegate("d1"), Delegate("d2"), Wait("w1")], runHost: true);
        await using var _ = rig;
        var handle = await rig.Host.Runner.StartAsync(Hosts.Request(), Ct);
        await Trees.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);

        await handle.CancelAsync("The user left.", Ct);
        var result = await handle.WaitAsync(Ct);

        result.Status.Should().Be(RunStatus.Cancelled);
        var tree = await rig.TreeAsync(RunCursor.Start(handle.Tenant, handle.Id));
        tree.Should().HaveCount(3);
        tree.Should().OnlyContain(r => r.Status == RunStatus.Cancelled && r.EndReason == RunEndReason.Cancelled);
        tree.Skip(1).Should().OnlyContain(r => r.FinishedAt <= tree[0].FinishedAt, "no descendant ends after its root");
    }

    [Fact]
    public async Task A_descendant_that_is_not_running_is_cancelled_with_its_root()
    {
        var (rig, _) = await Trees.RigAsync([]);
        await using var _ = rig;
        var cursor = await rig.StartAsync();
        var child = (await rig.Children().StartAsync(cursor.Tenant, cursor.Run, 0, "c1", "researcher", [Ask("Find it.")], Ct)).Run!;
        var grandchild = (await rig.Children().StartAsync(cursor.Tenant, child.Id, 0, "c2", "researcher", [Ask("Find more.")], Ct)).Run!;

        await new RunEnder(rig.Runs, rig.Journal, rig.Host.Time).EndAsync(cursor.Tenant, cursor.Run,
            new RunCompletion { Status = RunStatus.Cancelled, Reason = RunEndReason.Cancelled }, null, Ct);

        foreach (var run in new[] { child, grandchild })
        {
            var record = await rig.Runs.GetAsync(cursor.Tenant, run.Id, Ct);
            (record!.Status, record.EndReason, record.Error!.Code).Should().Be((RunStatus.Cancelled, (RunEndReason?)RunEndReason.Cancelled, AgentErrorCodes.RunCancelled));
        }
    }

    [Fact]
    public async Task A_childs_failure_does_not_end_the_root_unless_the_definition_says_so()
    {
        var (rig, _) = await Trees.RigAsync([Delegate("d1"), Note("n1"), ScriptedSteps.Answer("The researcher stopped; here is what I know.")],
            researcher: a => a.WithLimits(l => l with { MaxSteps = 1 }));
        await using (rig)
        {
            var cursor = await rig.StartAsync();

            Completion((await rig.RunAsync(cursor)).Last()).Reason.Should().Be(RunEndReason.Completed, "a failed child is a result, and the root goes on");
            (await rig.TreeAsync(cursor))[1].EndReason.Should().Be(RunEndReason.StepLimit);
            (await rig.ResultTextAsync(cursor, "d1")).Should().StartWith("failed: run.step_limit");
        }

        var (ending, delegator) = await Trees.RigAsync([Delegate("d1"), Note("n1"), ScriptedSteps.Answer("unused")],
            researcher: a => a.WithLimits(l => l with { MaxSteps = 1 }), delegateTool: t => t.ErrorsEndRun = true, delegator: new Delegator { ThrowOnFailure = true });
        await using (ending)
        {
            var cursor = await ending.StartAsync();

            var end = Completion((await ending.RunAsync(cursor)).Last());

            (end.Reason, end.Error!.Code).Should().Be((RunEndReason.ToolFailed, AgentErrorCodes.ToolFailed), "the definition marks the delegation to end the run");
            delegator.Starts.Should().ContainSingle();
        }
    }
}
