using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tests.ToolCalls;
using static Prism.Agents.Tests.Orchestration.Trees;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Orchestration;

/// <summary>WP-7.1: one budget for the tree of runs (design 04, sections 6 and 10.1; ORC-4). A child reserves from what its parent has left of
/// the root's budget when it starts, spends against the reservation, and returns what it did not use when it ends; the reservation is a
/// conditional write on the root, so children that start at once cannot overspend; and the budget is computed from the stores, so it is the same
/// after a resume.</summary>
[Trait("Category", "Component")]
public sealed class TreeBudgetTests
{
    [Fact]
    public async Task Children_draw_on_the_roots_budget()
    {
        var (rig, _) = await Trees.RigAsync(
            [Delegate("d1").WithUsage(1_000, 200), ScriptedSteps.Answer("It left on Monday.").WithUsage(500, 100), ScriptedSteps.Answer("It shipped on Monday.").WithUsage(300, 50)],
            root: a => a.WithLimits(l => l with { MaxTokens = 10_000 }));
        await using var _ = rig;
        var cursor = await rig.StartAsync();

        Completion((await rig.RunAsync(cursor)).Last()).Reason.Should().Be(RunEndReason.Completed);

        var tree = await rig.TreeAsync(cursor);
        tree.Should().HaveCount(2);
        var child = tree[1];
        (child.RootRun, child.ParentRun, child.ParentCallId, child.Depth, child.AgentName).Should().Be((cursor.Run, (RunId?)cursor.Run, "d1", 1, "researcher"));
        child.Limits.MaxTokens.Should().Be(10_000 - 1_200, "the child reserved what the root had left when it started");
        child.Status.Should().Be(RunStatus.Completed);
        var view = await rig.Budget().ReadAsync(cursor.Tenant, cursor.Run, Ct);
        view.Own(child.Id).Tokens.Should().Be(600, "the child's step answered from the second response");
        view.Subtree(cursor.Run).Tokens.Should().Be(1_200 + 350 + 600, "the root's two steps and the child's one, each counted once");
        (await rig.Budget().BudgetAsync(await rig.RecordAsync(cursor), Ct)).TokensUsed.Should().Be(1_550 + 600, "the root counts what its child spent as spent");
    }

    [Fact]
    public async Task Two_concurrent_children_cannot_overspend()
    {
        var (rig, _) = await Trees.RigAsync([], root: a => a.WithLimits(l => l with { MaxTokens = 1_000, MaxAgents = 20 }),
            researcher: a => a.WithLimits(l => l with { MaxTokens = 300 }));
        await using var _ = rig;
        var cursor = await rig.StartAsync();

        var starts = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(async () =>
            await rig.Children().StartAsync(cursor.Tenant, cursor.Run, 0, "c" + i, "researcher", [Ask("Find it.")], Ct), Ct)));

        var created = starts.Where(s => s.Run is not null).Select(s => s.Run!).ToList();
        created.Sum(r => r.Limits.MaxTokens).Should().Be(1_000, "three children of 300 and one of the 100 left; never more than the root has");
        created.Should().HaveCount(4);
        starts.Where(s => s.Error is not null).Should().HaveCount(8).And.OnlyContain(s => s.Error!.Code == AgentErrorCodes.RunTokenBudget);
        (await rig.TreeAsync(cursor)).Should().HaveCount(5, "a refused child writes nothing");
        (await rig.RecordAsync(cursor)).TreeVersion.Should().Be(4);
    }

    [Fact]
    public async Task An_unused_reservation_returns()
    {
        var (rig, _) = await Trees.RigAsync([ScriptedSteps.Answer("Found.").WithUsage(700, 100)], root: a => a.WithLimits(l => l with { MaxTokens = 10_000 }));
        await using var _ = rig;
        var cursor = await rig.StartAsync();
        var first = (await rig.Children().StartAsync(cursor.Tenant, cursor.Run, 0, "c1", "researcher", [Ask("Find it.")], Ct)).Run!;
        first.Limits.MaxTokens.Should().Be(10_000);
        var whileRunning = await rig.Children().StartAsync(cursor.Tenant, cursor.Run, 0, "c2", "researcher", [Ask("Find it.")], Ct);
        whileRunning.Error!.Code.Should().Be(AgentErrorCodes.RunTokenBudget, "the first child holds all of it while it runs");

        Completion(await rig.Children().RunAsync(first, new TestSegment(), Ct)).Status.Should().Be(RunStatus.Completed);
        var second = (await rig.Children().StartAsync(cursor.Tenant, cursor.Run, 0, "c3", "researcher", [Ask("Find more.")], Ct)).Run!;

        second.Limits.MaxTokens.Should().Be(10_000 - 800, "the first child returned what it did not use");
    }

    [Fact]
    public async Task A_child_that_exhausts_its_share_ends_with_the_budget_reason_and_the_parent_reads_it()
    {
        var (rig, _) = await Trees.RigAsync(
            [Delegate("d1").WithUsage(4_000, 1_000), Note("n1").WithUsage(2_000, 1_000), ScriptedSteps.Answer("The researcher ran out.").WithUsage(100, 20)],
            root: a => a.WithLimits(l => l with { MaxTokens = 10_000 }), researcher: a => a.WithLimits(l => l with { MaxTokens = 3_000 }));
        await using var _ = rig;
        var cursor = await rig.StartAsync();

        Completion((await rig.RunAsync(cursor)).Last()).Reason.Should().Be(RunEndReason.Completed, "the parent goes on");

        var child = (await rig.TreeAsync(cursor))[1];
        (child.Limits.MaxTokens, child.EndReason, child.Error!.Code).Should().Be((3_000L, (RunEndReason?)RunEndReason.TokenBudget, AgentErrorCodes.RunTokenBudget));
        (await rig.ResultTextAsync(cursor, "d1")).Should().StartWith("failed: run.token_budget", "the parent's model reads why");
        (await rig.Budget().ReadAsync(cursor.Tenant, cursor.Run, Ct)).Subtree(cursor.Run).Tokens.Should().BeLessThanOrEqualTo(10_000);
    }

    [Fact]
    public async Task The_budget_after_a_resume_equals_the_budget_before()
    {
        var (rig, delegator) = await Trees.RigAsync(
            [Delegate("d1").WithUsage(1_000, 200), ScriptedSteps.Answer("Found.").WithUsage(300, 50), ScriptedSteps.Answer("Done.").WithUsage(100, 10)],
            root: a => a.WithLimits(l => l with { MaxTokens = 10_000 }));
        await using var _ = rig;
        var cursor = await rig.StartAsync();
        var crashing = new RecordingJournal(rig.Journal) { CrashBefore = "T5" };

        var crash = async () => await rig.Stepper(crashing).AdvanceAsync(cursor, new TestSegment(), Ct);
        await crash.Should().ThrowAsync<SimulatedCrashException>();
        var before = (await new Prism.Agents.Orchestration.TreeBudget(rig.Runs, rig.Journal).ReadAsync(cursor.Tenant, cursor.Run, Ct)).Subtree(cursor.Run);
        var budgetBefore = await new Prism.Agents.Orchestration.TreeBudget(rig.Runs, rig.Journal).BudgetAsync(await rig.RecordAsync(cursor), Ct);

        var resumed = (await new Prism.Agents.Orchestration.TreeBudget(rig.Runs, rig.Journal).ReadAsync(cursor.Tenant, cursor.Run, Ct)).Subtree(cursor.Run);
        resumed.Should().Be(before, "nothing of the budget is held in memory");
        (await new Prism.Agents.Orchestration.TreeBudget(rig.Runs, rig.Journal).BudgetAsync(await rig.RecordAsync(cursor), Ct)).Should().Be(budgetBefore);
        before.Tokens.Should().Be(1_200 + 350, "the root's step in flight and the child's, which ended");

        Completion((await rig.RunAsync(cursor, new TestSegment("instance-2"))).Last()).Reason.Should().Be(RunEndReason.Completed);
        delegator.Starts.Should().ContainSingle("the replayed step found the delegation's result and started no second child");
        (await rig.Budget().ReadAsync(cursor.Tenant, cursor.Run, Ct)).Subtree(cursor.Run).Tokens.Should().Be(before.Tokens + 110);
    }
}
