using Prism.Agents.Runs;
using Prism.Agents.Testing;
using Prism.Agents.Tests.ToolCalls;
using static Prism.Agents.Tests.Orchestration.Trees;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Orchestration;

/// <summary>WP-7.1: the finite shape of a tree (design 04, section 10.1; ORC-5). A call that would start a child deeper than the root's
/// <c>MaxDepth</c>, or bring the tree above its <c>MaxAgents</c>, is refused with the reason as a result that the calling model reads, and the
/// caller goes on.</summary>
[Trait("Category", "Component")]
public sealed class TreeDepthTests
{
    [Fact]
    public async Task A_call_beyond_MaxDepth_is_denied_with_the_reason()
    {
        var (rig, delegator) = await Trees.RigAsync(
            [Delegate("d1"), Delegate("d2"), ScriptedSteps.Answer("I could not go deeper."), ScriptedSteps.Answer("Done.")],
            root: a => a.WithLimits(l => l with { MaxDepth = 1 }));
        await using var _ = rig;
        var cursor = await rig.StartAsync();

        Completion((await rig.RunAsync(cursor)).Last()).Reason.Should().Be(RunEndReason.Completed);

        delegator.Starts.Select(s => s.Error?.Code).Should().Equal(null, AgentErrorCodes.RunDepthLimit);
        var tree = await rig.TreeAsync(cursor);
        tree.Should().HaveCount(2, "the refused child was never created");
        var child = RunCursorOf(tree[1]);
        (await rig.ResultTextAsync(child, "d2")).Should().StartWith("refused: run.depth_limit").And.Contain("MaxDepth", "the calling model reads the reason");
        tree[1].Status.Should().Be(RunStatus.Completed, "the caller went on");
    }

    [Fact]
    public async Task A_call_beyond_MaxAgents_is_denied_likewise()
    {
        var (rig, delegator) = await Trees.RigAsync(
            [Delegate("d1"), ScriptedSteps.Answer("First."), Delegate("d2"), ScriptedSteps.Answer("Done with one.")],
            root: a => a.WithLimits(l => l with { MaxAgents = 2 }));
        await using var _ = rig;
        var cursor = await rig.StartAsync();

        Completion((await rig.RunAsync(cursor)).Last()).Reason.Should().Be(RunEndReason.Completed);

        delegator.Starts.Select(s => s.Error?.Code).Should().Equal(null, AgentErrorCodes.RunAgentLimit);
        (await rig.ResultTextAsync(cursor, "d2")).Should().StartWith("refused: run.agent_limit").And.Contain("MaxAgents");
        (await rig.TreeAsync(cursor)).Should().HaveCount(2);
    }

    [Fact]
    public async Task An_agent_that_delegates_to_itself_is_bounded_by_depth()
    {
        var delegator = new Delegator { Target = "support" };
        var (rig, _) = await Trees.RigAsync(
            [Delegate("d1"), Delegate("d2"), Delegate("d3"), ScriptedSteps.Answer("Deepest."), ScriptedSteps.Answer("Middle."), ScriptedSteps.Answer("Root.")],
            root: a => a.WithLimits(l => l with { MaxDepth = 2 }), delegator: delegator);
        await using var _ = rig;
        var cursor = await rig.StartAsync();

        Completion((await rig.RunAsync(cursor)).Last()).Reason.Should().Be(RunEndReason.Completed);

        var tree = await rig.TreeAsync(cursor);
        tree.Select(r => (r.AgentName, r.Depth)).Should().Equal(("support", 0), ("support", 1), ("support", 2));
        delegator.Starts.Last().Error!.Code.Should().Be(AgentErrorCodes.RunDepthLimit);
        rig.ModelCalls.Should().Be(6, "the recursion stopped at the depth, and each level answered");
    }

    private static Prism.Agents.Hosting.RunCursor RunCursorOf(Prism.Agents.Storage.RunRecord run) => Prism.Agents.Hosting.RunCursor.Start(run.Tenant, run.Id);
}
