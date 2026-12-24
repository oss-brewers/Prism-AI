using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using Prism.Gateway;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Hosting;

/// <summary>WP-1.8: each status a caller can see on the in-process host, and each transition between them (design 04, section 4, figure 1;
/// AGT-12): the host is the authority, and the run record follows it (ADR-018).</summary>
[Trait("Category", "Component")]
public sealed class RunStatusTests
{
    [Fact]
    public async Task Admission_leaves_a_run_pending_until_its_host_starts_it()
    {
        var host = NSubstitute.Substitute.For<IRunHost>();
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithServices(s => s.AddSingleton(host)), runHost: true);

        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);

        (await rig.RecordAsync(handle)).Status.Should().Be(RunStatus.Pending);
        await host.Received(1).StartAsync(NSubstitute.Arg.Is<RunHostStartRequest>(r => r.Run == handle.Id && r.Tenant == handle.Tenant && r.Agent == "support"), NSubstitute.Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Running_then_completed()
    {
        await using var rig = await RigAsync([Find("42"), ScriptedSteps.Answer("It shipped.")], runHost: true);
        rig.Find.Blocks();
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);

        await rig.StatusAsync(handle, RunStatus.Running);
        (await rig.RecordAsync(handle, RunStatus.Running)).Status.Should().Be(RunStatus.Running, "the record follows the host");
        rig.Find.Release();
        var result = await handle.WaitAsync(Ct);

        (result.Status, (await rig.StateAsync(handle, _ => true)).Status, (await rig.RecordAsync(handle)).Status)
            .Should().Be((RunStatus.Completed, RunStatus.Completed, RunStatus.Completed));
    }

    [Fact]
    public async Task Waiting_for_approval_then_running_then_completed()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads")), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);

        var parked = await rig.StatusAsync(handle, RunStatus.WaitingForApproval);
        (await rig.RecordAsync(handle, RunStatus.WaitingForApproval)).Status.Should().Be(RunStatus.WaitingForApproval, "the record follows the host");
        parked.Pending.Should().ContainSingle().Which.Should().Match<PendingRequest>(p => p.Tool == "refund_order" && p.CallId == "c1");
        await handle.DecideAsync(parked.Pending[0].RequestId, ApprovalOutcome.Approve("user:ana"), Ct);
        var result = await handle.WaitAsync(Ct);

        (result.Status, result.Output).Should().Be((RunStatus.Completed, "Refunded."));
        rig.Refund.Calls.Should().ContainSingle();
        var decide = async () => await handle.DecideAsync(parked.Pending[0].RequestId, ApprovalOutcome.Reject("user:bo"), Ct);
        await decide.Should().NotThrowAsync("a second answer to the same request changes nothing");
    }

    [Fact]
    public async Task Suspended_then_resumed()
    {
        await using var rig = await RigAsync([Find("42"), ScriptedSteps.Answer("It shipped.")], runHost: true);
        rig.Find.Blocks();
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        await WaitUntilAsync(() => rig.Find.Calls.Count == 1);

        await rig.RunHost().SuspendAsync(handle.Tenant, handle.Id, "operator", Ct);
        rig.Find.Release();
        await rig.StatusAsync(handle, RunStatus.Suspended);
        (await rig.RecordAsync(handle, RunStatus.Suspended)).StepCount.Should().Be(1, "the step in flight committed first");
        rig.ModelCalls.Should().Be(1);
        await rig.RunHost().ResumeAsync(handle.Tenant, handle.Id, null, Ct);

        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
    }

    [Fact]
    public async Task A_suspended_tenant_suspends_its_run_at_the_next_step()
    {
        await using var rig = await RigAsync([Find("42"), ScriptedSteps.Answer("It shipped.")], runHost: true);
        rig.Find.Blocks();
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        await WaitUntilAsync(() => rig.Find.Calls.Count == 1);
        var tenants = rig.Host.Services.GetRequiredService<Prism.Agents.Storage.ITenantStore>();

        await tenants.SetStatusAsync(handle.Tenant, Prism.Agents.Storage.TenantStatus.Suspended, Ct);
        rig.Find.Release();
        var suspended = await rig.StatusAsync(handle, RunStatus.Suspended);
        await tenants.SetStatusAsync(handle.Tenant, Prism.Agents.Storage.TenantStatus.Active, Ct);
        await rig.RunHost().ResumeAsync(handle.Tenant, handle.Id, null, Ct);

        suspended.Status.Should().Be(RunStatus.Suspended);
        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
    }

    [Fact]
    public async Task Failed_and_cancelled_are_terminal()
    {
        await using var rig = await RigAsync([ScriptedResponse.Failing(new ModelRequestException("400", null, null))], runHost: true);
        var failed = await rig.Host.Runner.StartAsync(Request(), Ct);
        (await failed.WaitAsync(Ct)).Status.Should().Be(RunStatus.Failed);
        (await rig.StatusAsync(failed, RunStatus.Failed)).Status.Should().Be(RunStatus.Failed);

        rig.Model.Enqueue(Find("42"));
        rig.Find.Blocks();
        var cancelled = await rig.Host.Runner.StartAsync(Request("Cancel me."), Ct);
        await WaitUntilAsync(() => rig.Find.Calls.Count == 1);
        await cancelled.CancelAsync(null, Ct);

        (await cancelled.WaitAsync(Ct)).Status.Should().Be(RunStatus.Cancelled);
        var resume = async () => await rig.RunHost().SuspendAsync(cancelled.Tenant, cancelled.Id, null, Ct);
        (await resume.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunAlreadyEnded);
    }

    [Fact]
    public async Task The_reader_reports_the_hosts_status_when_the_projection_lags()
    {
        // WP-1.13: the host is the authority (ADR-018); a record whose projection lags is reconciled by RunStatusResolver.
        var host = NSubstitute.Substitute.For<IRunHost>();
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")],
            host: h => Management.Callers.Authorizing(h).WithServices(s => s.AddSingleton(host)), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        var at = rig.Host.Time.GetUtcNow().AddSeconds(3);
        host.GetStateAsync(handle.Tenant, handle.Id, NSubstitute.Arg.Any<CancellationToken>())
            .Returns(new RunHostState(handle.Id, RunStatus.WaitingForApproval, at, "ref", 7, [new PendingRequest("r", PendingRequestKind.Approval)]));
        var caller = Management.Callers.With(Prism.Agents.Security.Permissions.RunsRead);

        var seen = await Management.Callers.Reader(rig.Host).GetAsync(caller, handle.Id, Ct);
        var listed = (await Management.Callers.Reader(rig.Host).ListAsync(caller, new Prism.Agents.Storage.RunQuery(), Ct)).Items.Single();

        (seen!.Status, seen.StatusAt).Should().Be((RunStatus.WaitingForApproval, at), "one run's status is the host's");
        (await rig.RecordAsync(handle)).Status.Should().Be(RunStatus.Pending, "the record lags");
        listed.Status.Should().Be(RunStatus.Pending, "a list follows the host by the delay of the projection");
    }

    [Fact]
    public void The_resolver_lets_a_terminal_record_stand_and_says_when_the_host_has_let_a_run_go()
    {
        var at = DateTimeOffset.UnixEpoch;
        var record = new Prism.Agents.Storage.RunRecord
        {
            Tenant = Prism.Agents.Tenancy.TenantId.Default,
            Id = new RunId("run-1"),
            RootRun = new RunId("run-1"),
            Session = new SessionId("s-1"),
            AgentName = "support",
            AgentVersion = "1",
            ConfigHash = "h",
            Limits = RunLimits.Default,
            Status = RunStatus.Completed,
            StatusAt = at,
            ProjectedSequence = 4,
            CreatedAt = at,
        };
        var hostLater = new RunHostState(record.Id, RunStatus.Completed, at.AddSeconds(1), "ref", 9, []);

        var ended = Prism.Agents.Management.RunStatusResolver.Resolve(record, hostLater);
        var gone = Prism.Agents.Management.RunStatusResolver.Resolve(record with { Status = RunStatus.Running }, null);
        var agreed = Prism.Agents.Management.RunStatusResolver.Resolve(record with { Status = RunStatus.Running },
            hostLater with { Status = RunStatus.Running });

        (ended.Record, ended.Stale, ended.HeldByHost).Should().Be((record, false, true), "the end is written at the projected sequence plus one, below the host's last");
        (gone.Record.Status, gone.Stale, gone.HeldByHost).Should().Be((RunStatus.Running, false, false));
        (agreed.Stale, agreed.Record.StatusAt).Should().Be((false, at), "a record that agrees with its host keeps its own time");
    }
}
