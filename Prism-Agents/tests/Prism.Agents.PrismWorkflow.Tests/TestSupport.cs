using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Conformance.Hosting;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>What the component cases share: a tenant, starting a scripted run, and waiting on the host with a deadline.</summary>
internal static class Runs
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public static TenantId Tenant { get; } = new("tenant-wf");

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Admits a run of the scripted agent and starts it on the process.</summary>
    public static async Task<RunId> StartAsync(WorkflowHostProcess process, ScriptedRunStepper stepper, params ScriptedAdvance[] script)
    {
        var run = new RunId(Guid.NewGuid().ToString("N"));
        stepper.Script(run, script);
        await Admission.CreateAsync(process.Services.GetRequiredService<IRunStore>(), Tenant, run, "scripted", "1", Ct);
        await process.Host.StartAsync(new RunHostStartRequest(run, Tenant, "scripted", "1", "tester", RunStartMode.Interactive, null), Ct);
        return run;
    }

    public static async Task<RunHostState> StateAsync(IRunHost host, RunId run, Func<RunHostState, bool> until)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(Patience);
        while (true)
        {
            if (await host.GetStateAsync(Tenant, run, patience.Token) is { } state && until(state))
            {
                return state;
            }

            await Task.Delay(10, patience.Token);
        }
    }

    public static Task<RunHostState> EndedAsync(IRunHost host, RunId run) =>
        StateAsync(host, run, s => s.Status is RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled);

    public static async Task<T> UntilAsync<T>(Func<Task<T>> read, Func<T, bool> until)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(Patience);
        while (true)
        {
            var value = await read();
            if (until(value))
            {
                return value;
            }

            await Task.Delay(10, patience.Token);
        }
    }

    public static async Task<WorkflowInstance> InstanceAsync(WorkflowHostRig rig, RunId run)
    {
        using var scope = TenantScope.Begin(Tenant.Value);
        return (await rig.Instances.FindByIdempotencyKeyAsync(Tenant.Value, run.ToString(), default))!;
    }

    public static async Task<List<RunHostEvent>> EventsAsync(IRunHost host, RunId run, TenantId? tenant = null)
    {
        var events = new List<RunHostEvent>();
        await foreach (var e in host.ReadEventsAsync(tenant ?? Tenant, run, 0, follow: false, Ct))
        {
            events.Add(e);
        }

        return events;
    }

    public static RequestAnswer Approve(string request, string by = "approver") =>
        new(request, Hosting.ApprovalOutcome.Approve(by), null, by, TimeProvider.System.GetUtcNow());

    public static Task<WorkflowHostProcess> StartProcessAsync(this WorkflowHostRig rig, string name, IRunStepper stepper, Action<WorkflowProcessOptions>? configure = null,
        RecordingLifecycleHandler? lifecycle = null) =>
        rig.StartAsync(name, o =>
        {
            PrismWorkflowRunHostFixture.Configure(o, stepper, lifecycle);
            configure?.Invoke(o);
        });
}
