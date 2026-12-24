using Prism.Agents.Testing;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Events;

/// <summary>WP-1.9: every event names the agent that produced it, its run and its root (design 04, section 7.1; ORC-6). The cases of several
/// agents join with WP-7.1.</summary>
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
}
