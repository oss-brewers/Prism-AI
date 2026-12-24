using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Hosting.InProcess;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tests.Tenants;

namespace Prism.Agents.Tests.Hosting;

/// <summary>WP-3.6: the start-up sweep of the in-process host (design 08, section 2; handed on by WP-1.8 and WP-1.13). A process that starts under
/// a named instance ends with <c>host.lost</c> the runs a stopped process of that instance left in flight, in every tenant, through the system scope
/// of a background service; the runs of another instance, and runs that ended, are not touched; an instance without a name sweeps nothing.</summary>
[Trait("Category", "Component")]
public sealed class HostLostSweepTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_named_instance_ends_the_runs_its_stopped_process_left_and_no_other()
    {
        await using var rig = await LifecycleRig.CreateAsync(b => b.WithOptions(o => o.RunHost.InProcess.HostInstance = "node-a"));
        var acme = await rig.TenantAsync("acme");
        var globex = await rig.TenantAsync("globex");
        var lostAcme = await InFlightAsync(rig, acme, "node-a");
        var lostGlobex = await InFlightAsync(rig, globex, "node-a");
        var otherNode = await InFlightAsync(rig, acme, "node-b");
        var ended = await rig.RunAsync(acme, "ended");
        await rig.Runs.SetHostReferenceAsync(acme, ended.Id, $"{InProcessRunHost.HostId}/node-a/{ended.Id}", Ct);

        await new InProcessRunHostLifetime(rig.Host.Services).StartAsync(Ct);

        foreach (var (tenant, run) in new[] { (acme, lostAcme), (globex, lostGlobex) })
        {
            var record = (await rig.Runs.GetAsync(tenant, run, Ct))!;
            (record.Status, record.EndReason, record.Error?.Code).Should().Be((RunStatus.Failed, RunEndReason.HostFailed, AgentErrorCodes.HostLost));
        }

        (await rig.Runs.GetAsync(acme, otherNode, Ct))!.Status.Should().Be(RunStatus.Running, "another instance's run may be alive");
        (await rig.Runs.GetAsync(acme, ended.Id, Ct))!.EndReason.Should().Be(RunEndReason.Completed);
        (await rig.AuditOfAsync(TenantId.System)).Should().ContainSingle(r => r.Action == AuditActions.RunsReadAllTenants && r.ActorId == HostLostSweep.Service);
    }

    [Fact]
    public async Task An_instance_without_a_name_sweeps_nothing()
    {
        await using var rig = await LifecycleRig.CreateAsync();
        var acme = await rig.TenantAsync("acme");
        var run = await InFlightAsync(rig, acme, "node-a");

        await new InProcessRunHostLifetime(rig.Host.Services).StartAsync(Ct);

        (await rig.Runs.GetAsync(acme, run, Ct))!.Status.Should().Be(RunStatus.Running);
    }

    private static async Task<RunId> InFlightAsync(LifecycleRig rig, TenantId tenant, string instance)
    {
        var run = await rig.RunAsync(tenant, "in flight", ended: false);
        await rig.Runs.SetHostReferenceAsync(tenant, run.Id, $"{InProcessRunHost.HostId}/{instance}/{run.Id}", Ct);
        await rig.Runs.ProjectAsync(tenant, run.Id, new RunProjection { Status = RunStatus.Running, Sequence = 1, At = rig.Host.Time.GetUtcNow() }, Ct);
        return run.Id;
    }
}
