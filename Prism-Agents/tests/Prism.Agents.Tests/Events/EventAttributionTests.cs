using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Orchestration;
using Prism.Agents.Tests.Runtime;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Events;

/// <summary>WP-1.9 and WP-7.1: every event names the agent that produced it, its run and its root, and, for a child run, its parent run, the
/// parent's call and the parent's agent (design 04, sections 7.1 and 10.1; ORC-6).</summary>
[Trait("Category", "Component")]
public sealed class EventAttributionTests
{
    [Fact]
    public async Task Every_event_names_the_agent_its_run_and_its_root()
    {
        await using var rig = await RigAsync([Find("42"), new Prism.Gateway.Testing.ScriptedResponse { Text = "It shipped.", ChunkSize = 4 }], runHost: true);

        var events = await rig.Host.Runner.RunStreamingAsync(Request(), Ct).CollectAsync();

        events.Should().NotBeEmpty();
        var run = events[0].Run;
        events.Should().OnlyContain(e => e.Agent == "support" && e.Run == run && e.RootRun == run && e.ParentRun == null && e.ParentAgent == null);
        events.Where(e => e.Type.StartsWith("step.", StringComparison.Ordinal) || e.Type.StartsWith("tool.", StringComparison.Ordinal) || e.Type.EndsWith(".delta", StringComparison.Ordinal))
            .Should().OnlyContain(e => e.Step != null, "an event of a step names the step");
    }

    [Fact]
    public async Task Each_event_of_a_three_level_tree_names_agent_run_and_parent()
    {
        var (rig, _) = await Trees.RigAsync([Trees.Delegate("d1"), Trees.Delegate("d2"), ScriptedSteps.Answer("Deepest."), ScriptedSteps.Answer("Middle."), ScriptedSteps.Answer("Root.")]);
        await using var _ = rig;
        var cursor = await rig.StartAsync();
        var segment = new TestSegment();

        (await rig.RunAsync(cursor, segment)).Last().Should().BeOfType<StepOutcome.Finished>();

        var tree = await rig.TreeAsync(cursor);
        var (root, child, grandchild) = (tree[0], tree[1], tree[2]);
        var events = segment.Events;
        events.Select(e => e.Run).Distinct().Should().BeEquivalentTo([root.Id, child.Id, grandchild.Id], "the tree's events reach the root's host");
        events.Should().OnlyContain(e => e.RootRun == root.Id);
        events.Where(e => e.Run == root.Id).Should().OnlyContain(e => e.Agent == "support" && e.ParentRun == null && e.ParentAgent == null && e.ParentCallId == null);
        events.Where(e => e.Run == child.Id).Should().NotBeEmpty()
            .And.OnlyContain(e => e.Agent == "researcher" && e.ParentRun == root.Id && e.ParentAgent == "support" && e.ParentCallId == "d1");
        events.Where(e => e.Run == grandchild.Id).Should().NotBeEmpty()
            .And.OnlyContain(e => e.Agent == "researcher" && e.ParentRun == child.Id && e.ParentAgent == "researcher" && e.ParentCallId == "d2");
        events.Where(e => e.Run != root.Id).OfType<RunStartedEvent>().Should().HaveCount(2, "each child's start is an event of its own");
        events.Where(e => e.Run != root.Id).OfType<RunEndedEvent>().Should().HaveCount(2);
    }

    [Fact]
    public async Task The_roots_stream_can_include_the_tree()
    {
        var (rig, _) = await Trees.RigAsync([Trees.Delegate("d1"), ScriptedSteps.Answer("Found."), ScriptedSteps.Answer("Done.")], runHost: true);
        await using var _ = rig;
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);

        var tree = await handle.TreeEvents.CollectAsync();
        var own = await handle.Events.CollectAsync();

        var child = tree.Select(e => e.Run).Distinct().Should().HaveCount(2).And.Subject.Single(r => r != handle.Id);
        own.Should().OnlyContain(e => e.Run == handle.Id, "the run's own stream leaves out its tree");
        own.Where(e => !e.IsTransient).Select(e => e.Sequence).Should().Equal(tree.Where(e => e.Run == handle.Id && !e.IsTransient).Select(e => e.Sequence));
        tree.Where(e => e.Run == child && !e.IsTransient).Select(e => e.Sequence).Should().BeInAscendingOrder("each run's events are in order");
        tree.Where(e => e.Run == child).Select(e => e.Type).Should().StartWith("run.started").And.EndWith("run.completed");
        (await handle.WaitAsync(Ct)).Output.Should().Be("Done.", "a child's end is not the root's");
    }

    [Fact]
    public async Task A_childs_events_are_never_attributed_to_the_parent()
    {
        var (rig, _) = await Trees.RigAsync([Trees.Delegate("d1"), ScriptedSteps.Answer("Found."), ScriptedSteps.Answer("Done.")]);
        await using var _ = rig;
        var cursor = await rig.StartAsync();
        var segment = new TestSegment();

        await rig.RunAsync(cursor, segment);

        var childEvents = segment.Events.Where(e => e.Agent == "researcher").ToList();
        childEvents.Should().NotBeEmpty().And.OnlyContain(e => e.Run != cursor.Run && e.ParentRun == cursor.Run);
        segment.Events.Where(e => e.Run == cursor.Run).Should().OnlyContain(e => e.Agent == "support");
        segment.Events.Where(e => e.Run == cursor.Run).OfType<ToolCompletedEvent>().Should().ContainSingle(e => e.CallId == "d1", "the delegation is the parent's call");
    }
}
