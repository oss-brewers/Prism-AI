using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using RunStatus = Prism.Agents.Runs.RunStatus;
using TenantScope = Prism.Workflows.Abstractions.TenantScope;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.12 (design 08, section 7): a workflow instance that ended while the run its agent node started goes on. The process that
/// cancelled the instance may be lost before its linker cancelled the run, and the event that would have told another process's linker is then
/// never seen: the sweep of every process that executes runs finds the node's run, reads the workflow instance it names, and cancels the run
/// when that instance has ended or is gone. And an erasure that Prism AI Workflow does not complete is <c>host.erase_failed</c>, retryable
/// when the instance is still running.</summary>
[Trait("Category", "Component")]
public sealed class AgentNodeSweepTests
{
    [Fact]
    public async Task A_run_whose_workflow_was_cancelled_by_a_lost_process_is_cancelled_by_another_processs_sweep()
    {
        await using var rig = await RigAsync();
        var (instance, run) = await ParkedNodeRunAsync(rig, "C-20");

        // The cancelling process wrote the instance's end and was lost before any linker saw it: no event reaches a linker.
        rig.Process.Kill();
        await EndInstanceAsync(rig, instance);
        var second = await rig.StartProcessAsync("b");

        var ended = await Runs.EndedAsync(second.Host, run);
        ended.Status.Should().Be(RunStatus.Cancelled, "the run that the cancelled workflow started goes no further");
        (await Runs.UntilAsync(() => second.Services.GetRequiredService<IRunStore>().GetAsync(Runs.Tenant, run, Runs.Ct).AsTask(), r => r!.IsTerminal))!
            .EndReason.Should().Be(RunEndReason.Cancelled, "the record follows the host");
        rig.Refund.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_workflow_instance_erased_while_its_nodes_run_waits_leaves_the_run_cancelled()
    {
        await using var rig = await RigAsync();
        var (instance, run) = await ParkedNodeRunAsync(rig, "C-21");

        var erased = await rig.Process.Services.GetRequiredService<IInstanceEraser>().EraseInstanceAsync(instance, Runs.Tenant.Value, "operator", Runs.Ct);

        erased.Kind.Should().Be(ErasureResultKind.Erased);
        (await Runs.EndedAsync(rig.Host, run)).Status.Should().Be(RunStatus.Cancelled, "nothing waits for the run of a workflow that is gone");
    }

    [Fact]
    public async Task A_live_workflow_keeps_its_nodes_run_through_the_sweeps()
    {
        await using var rig = await RigAsync();
        var (_, run) = await ParkedNodeRunAsync(rig, "C-22");
        var sweeps = rig.Process.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<AgentNodeService>().Single();

        await sweeps.SweepOnceAsync(Runs.Ct);
        await sweeps.SweepOnceAsync(Runs.Ct);

        (await rig.Host.GetStateAsync(Runs.Tenant, run, Runs.Ct))!.Status.Should().Be(RunStatus.WaitingForApproval, "the workflow still waits for its node");
    }

    [Theory]
    [InlineData(ErasureResultKind.Unsupported, false)]
    [InlineData(ErasureResultKind.Running, true)]
    public async Task An_erasure_that_Prism_AI_Workflow_does_not_complete_is_host_erase_failed(ErasureResultKind kind, bool retryable)
    {
        var eraser = new RefusingEraser(kind);
        await using var rig = await AgentRig.StartAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Never read.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead")), o => o.Services += s => s.AddSingleton<IInstanceEraser>(eraser));
        var handle = await rig.StartRunAsync();
        await rig.ParkedAsync(handle.Id);

        var tenant = await FluentActions.Awaiting(() => rig.Host.EraseTenantAsync(Runs.Tenant, Runs.Ct).AsTask()).Should().ThrowAsync<AgentException>();

        tenant.Which.Error.Code.Should().Be(AgentErrorCodes.HostEraseFailed, "an erasure that did not complete is not a refused start");
        tenant.Which.Error.Retryable.Should().Be(retryable, "an instance still running may be erased later; a store that cannot erase will not");
        if (!retryable)
        {
            var one = await FluentActions.Awaiting(() => rig.Host.EraseAsync(Runs.Tenant, handle.Id, Runs.Ct).AsTask()).Should().ThrowAsync<AgentException>();
            one.Which.Error.Code.Should().Be(AgentErrorCodes.HostEraseFailed);
            one.Which.Error.Retryable.Should().BeFalse();
        }
    }

    private static Task<AgentRig> RigAsync() =>
        AgentRig.StartAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Never read.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead")),
            o => o.Services += s => s.AddSingleton<IWorkflowDefinition>(new ClaimsWorkflow(gatedSettle: false)));

    // A claim whose agent node's run parks on an approval, with the workflow waiting for the node.
    private static async Task<(string Instance, RunId Run)> ParkedNodeRunAsync(AgentRig rig, string claim)
    {
        var started = await rig.Process.Services.GetRequiredService<IInstanceLauncher>().StartAsync(ClaimsWorkflow.WorkflowName, "1", new StartInstanceRequest
        {
            Context = JsonSerializer.SerializeToElement(new ClaimContext(claim), JsonOptions.Default),
            InitiatorId = "clerk",
            ClaimImmediately = true,
        }, Runs.Tenant.Value, "claim-" + claim, Runs.Ct);
        started.Kind.Should().Be(StartResultKind.Accepted);
        var instance = started.Instance!.InstanceId;
        var key = new AgentNodeLineage(instance, "review", 0).Key;
        var run = (await Runs.UntilAsync(() => rig.Process.Services.GetRequiredService<IRunStore>().FindByIdempotencyKeyAsync(Runs.Tenant, key, Runs.Ct).AsTask(),
            r => r is not null))!.Id;
        await rig.ParkedAsync(run);
        await Runs.UntilAsync(async () =>
        {
            using var scope = TenantScope.Begin(Runs.Tenant.Value);
            return await rig.Stores.Instances.GetAsync(instance, Runs.Ct);
        }, i => i?.Status == InstanceStatus.AwaitingInput);
        return (instance, run);
    }

    // What IInstanceControl.CancelAsync writes for a parked instance, written to the shared store alone, as by a process lost before it published.
    private static async Task EndInstanceAsync(AgentRig rig, string instance)
    {
        using var scope = TenantScope.Begin(Runs.Tenant.Value);
        var cancelled = await rig.Stores.Instances.TryTransitionAsync(instance, InstanceStatus.AwaitingInput, InstanceStatus.Cancelled, m =>
        {
            m.TerminalReason = "The claim was withdrawn.";
            m.CompletedAt = DateTimeOffset.UtcNow;
        }, Runs.Ct);
        cancelled.Should().BeTrue();
    }

    private sealed class RefusingEraser(ErasureResultKind kind) : IInstanceEraser
    {
        public Task<ErasureResult> EraseInstanceAsync(string instanceId, string? tenantId, string actorId, CancellationToken cancellationToken) =>
            Task.FromResult(new ErasureResult(kind, new Dictionary<string, int>(), "Refused by the test."));

        public Task<ErasureResult> EraseTenantAsync(string tenantId, string actorId, CancellationToken cancellationToken) =>
            Task.FromResult(new ErasureResult(kind, new Dictionary<string, int>(), "Refused by the test."));
    }
}
