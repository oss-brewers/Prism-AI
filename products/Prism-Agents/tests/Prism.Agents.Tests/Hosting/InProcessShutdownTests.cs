using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Events;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Hosting;

/// <summary>WP-1.8: the in-process host stops with its application (design 08, section 2): the step in flight commits, a run that cannot go on
/// ends with <c>host.lost</c>, a step that outlasts the deadline is cancelled; and its bounded event log drops the oldest events and tells a
/// reader of the gap.</summary>
[Trait("Category", "Component")]
public sealed class InProcessShutdownTests
{
    [Fact]
    public async Task Stopping_the_host_lets_the_step_in_flight_commit_and_ends_the_run_with_host_lost()
    {
        await using var rig = await RigAsync([Find("42"), ScriptedSteps.Answer("unused")], runHost: true);
        rig.Find.Blocks();
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        await WaitUntilAsync(() => rig.Find.Calls.Count == 1);

        var stopping = Lifetime(rig).StopAsync(CancellationToken.None);
        await WaitUntilAsync(() => rig.InProcess().Stopping);
        rig.Find.Release();
        await stopping;

        var run = await rig.RecordAsync(handle);
        (run.StepCount, run.Status, run.EndReason, run.Error!.Code).Should().Be((1, RunStatus.Failed, RunEndReason.HostFailed, AgentErrorCodes.HostLost));
        rig.ModelCalls.Should().Be(1, "no new step starts once the host is stopping");
    }

    [Fact]
    public async Task A_parked_run_that_cannot_finish_ends_with_host_lost()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads")), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        await rig.StatusAsync(handle, RunStatus.WaitingForApproval);

        await Lifetime(rig).StopAsync(CancellationToken.None);

        var run = await rig.RecordAsync(handle);
        (run.Status, run.EndReason, run.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.HostFailed, AgentErrorCodes.HostLost));
    }

    [Fact]
    public async Task A_step_that_outlasts_the_deadline_is_cancelled()
    {
        await using var rig = await RigAsync([Find("42"), ScriptedSteps.Answer("unused")], runHost: true);
        rig.Find.Blocks();
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        await WaitUntilAsync(() => rig.Find.Calls.Count == 1);

        await Lifetime(rig).StopAsync(new CancellationToken(canceled: true));

        var run = await rig.RecordAsync(handle);
        (run.StepCount, run.EndReason, run.Error!.Code).Should().Be((0, RunEndReason.HostFailed, AgentErrorCodes.HostLost));
        var start = async () => await rig.Host.Runner.StartAsync(Request("Too late."), Ct);
        (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.HostStartRefused);
    }

    [Fact]
    public async Task The_event_log_drops_the_oldest_events_at_capacity_and_reports_the_gap()
    {
        await using var rig = await RigAsync([Find("1"), Find("2"), Find("3"), ScriptedSteps.Answer("Done.")], host: h => h.WithOptions(o => o.RunHost.InProcess.EventLogCapacity = 5), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        await handle.WaitAsync(Ct);
        var last = (await rig.StateAsync(handle, _ => true)).LastSequence;

        var events = await rig.RunHost().ReadEventsAsync(handle.Tenant, handle.Id, 0, follow: false, Ct).CollectAsync();

        var gap = events[0].Event.Should().BeOfType<EventsDroppedEvent>().Which;
        (gap.FirstDropped, gap.LastDropped).Should().Be((1, last - 5));
        events.Skip(1).Select(e => e.Sequence).Should().Equal(Enumerable.Range((int)last - 4, 5).Select(n => (long)n), "the five newest are kept");
        events[^1].Event.Should().BeOfType<RunEndedEvent>();
        (await rig.RunHost().ReadEventsAsync(handle.Tenant, handle.Id, last - 2, follow: false, Ct).CollectAsync()).Should().HaveCount(2, "a reader inside the log is told of no gap");
    }

    private static IHostedService Lifetime(Runtime.Rig rig) =>
        rig.Host.Services.GetServices<IHostedService>().Single(s => s.GetType().Name == "InProcessRunHostLifetime");
}
