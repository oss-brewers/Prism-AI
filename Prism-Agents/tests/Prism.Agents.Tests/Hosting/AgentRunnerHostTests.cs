using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Hosting;

/// <summary>WP-1.8: the runner and the run host together (design 04, section 4, step 7): a host that refuses a start ends the run it was handed,
/// and the start is refused with <c>host.start_refused</c>; a run on another host is streamed from that host's events; a handle steers the run
/// on its host.</summary>
[Trait("Category", "Component")]
public sealed class AgentRunnerHostTests
{
    [Fact]
    public async Task A_host_that_refuses_the_start_ends_the_run_and_the_start_is_refused()
    {
        var host = Substitute.For<IRunHost>();
        host.StartAsync(Arg.Any<RunHostStartRequest>(), Arg.Any<CancellationToken>()).Throws(new InvalidOperationException("no capacity"));
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithServices(s => s.AddSingleton(host)), runHost: true);

        var start = async () => await rig.Host.Runner.StartAsync(Request(), Ct);

        var refused = (await start.Should().ThrowAsync<RunRefusedException>()).Which;
        refused.Error.Code.Should().Be(AgentErrorCodes.HostStartRefused);
        var run = (await rig.Runs.ListAsync(rig.Host.Tenant, new Prism.Agents.Storage.RunQuery { Limit = 10 }, Ct)).Items.Single();
        (run.Status, run.EndReason, run.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.HostFailed, AgentErrorCodes.HostStartRefused), "the run exists, and its end is written");
    }

    [Fact]
    public async Task A_run_on_another_host_is_streamed_from_that_hosts_events()
    {
        var host = Substitute.For<IRunHost>();
        RunId? started = null;
        host.StartAsync(Arg.Do<RunHostStartRequest>(r => started = r.Run), Arg.Any<CancellationToken>()).Returns(new RunHostStart(false, "other/1"));
        host.ReadEventsAsync(Arg.Any<TenantId>(), Arg.Any<RunId>(), 0, true, Arg.Any<CancellationToken>())
            .Returns(c => Events(c.ArgAt<RunId>(1)));
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithServices(s => s.AddSingleton(host)), runHost: true);

        var events = await rig.Host.Runner.RunStreamingAsync(Request(), Ct).CollectAsync();

        events.Select(e => e.Type).Should().Equal("run.started", "run.completed");
        events.Should().OnlyContain(e => e.Run == started);
    }

    [Fact]
    public async Task A_handle_steers_its_run_on_the_host()
    {
        await using var rig = await RigAsync([Find("42"), ScriptedSteps.Answer("It shipped.")], runHost: true);
        rig.Find.Blocks();
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        await WaitUntilAsync(() => rig.Find.Calls.Count == 1);

        var answer = async () => await handle.AnswerAsync("q1", JsonElement.Parse("\"yes\""), "user:ana", Ct);
        var decide = async () => await handle.DecideAsync("r1", ApprovalOutcome.Approve("user:ana"), Ct);

        (await answer.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotWaiting);
        (await decide.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotWaiting);
        rig.Find.Release();
        var stored = await handle.ReadEventsAsync(0, Ct).CollectAsync();
        stored.Should().Contain(e => e is RunEndedEvent);
        (await handle.Completion).Output.Should().Be("It shipped.");
    }

    private static async IAsyncEnumerable<RunHostEvent> Events(RunId run)
    {
        var at = new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
        yield return new RunHostEvent(run, 1, at, new RunStartedEvent { Run = run, RootRun = run, Agent = "support", At = at, AgentVersion = "1", Session = SessionId.New(TimeProvider.System), Sequence = 1 });
        await Task.Yield();
        yield return new RunHostEvent(run, 2, at, new RunEndedEvent { Run = run, RootRun = run, Agent = "support", At = at, Status = RunStatus.Completed, Reason = RunEndReason.Completed, Usage = UsageTotals.None, Sequence = 2 });
    }
}
