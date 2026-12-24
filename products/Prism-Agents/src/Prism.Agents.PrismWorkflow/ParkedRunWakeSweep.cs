using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Prism.Agents.Hosting;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace Prism.Agents.PrismWorkflow;

/// <summary>Wakes a parked run whose wait is already over (WP-9.7; STA-2, NFR-REL-4; design 08, section 4.3). Prism AI Workflow stores a decision
/// (<c>ApprovalCoordinator.ApplyDecisionAsync</c>) or an answer (<c>InstanceControlService.RespondAsync</c>) and then, in a write of its own, moves the
/// parked instance to <see cref="InstanceStatus.Dispatchable"/>. A process that stops between the two writes, or a backup taken between them and
/// restored, leaves a settled approval or an answered question beside an instance that is still parked; a parked instance whose lease is not
/// held is never claimed, so the run would wait for ever. In a process that executes runs, every
/// <see cref="PrismWorkflowRunHostOptions.ProjectionSweepInterval"/>, this reads the run graphs' instances that wait for an approval or for input
/// with no lease held, and wakes, with the same conditional transition Prism AI Workflow uses, each one that waits on nothing any more: an
/// approval wait with no approval pending and one settled, an input wait with no request pending and one answered. A run that still waits is
/// left alone, and an instance woken twice is moved once (the second transition is refused). Interim, until Prism AI Workflow wakes in the
/// write that settles the wait or sweeps itself (STATUS.md, section 2, <c>PW-WAKE</c>).</summary>
internal sealed class ParkedRunWakeSweep(IServiceProvider services, PrismWorkflowHostRole role, IOptions<PrismWorkflowRunHostOptions> options, TimeProvider time,
    ILogger<ParkedRunWakeSweep>? logger = null) : BackgroundService
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!role.Role.HasFlag(RunHostRole.Worker))
        {
            return;
        }

        using var timer = new PeriodicTimer(options.Value.ProjectionSweepInterval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await SweepOnceAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _logger.LogWarning(e, "The sweep of the parked runs whose wait is over failed; it runs again in {Interval}.", options.Value.ProjectionSweepInterval);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    /// <summary>Wakes every parked run graph instance whose wait is over.</summary>
    /// <param name="ct">Stops the sweep.</param>
    /// <returns>The number of instances woken.</returns>
    public async Task<int> SweepOnceAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var instances = services.GetRequiredService<IInstanceStore>();
        var approvals = services.GetService<IApprovalStore>();
        var requests = services.GetService<IExternalRequestStore>();
        var over = new List<WorkflowInstance>();
        using (TenantScope.BeginSystem("prism-agents: parked run wake sweep"))
        {
            var parked = (await instances.QueryAsync(new InstanceQuery { Statuses = [InstanceStatus.AwaitingApproval, InstanceStatus.AwaitingInput], Limit = 1000 }, ct)).Items;
            foreach (var instance in parked.Where(i => AgentRunWorkflow.AgentOf(i.WorkflowName) is not null && (i.LeaseExpiresAt is null || i.LeaseExpiresAt <= now)))
            {
                if (instance.Status == InstanceStatus.AwaitingApproval && approvals is not null)
                {
                    var all = await approvals.ListForInstanceAsync(instance.InstanceId, ct);
                    if (all.Count > 0 && all.All(a => a.State != ApprovalState.Pending))
                    {
                        over.Add(instance);
                    }
                }
                else if (instance.Status == InstanceStatus.AwaitingInput && requests is not null)
                {
                    var all = await requests.ListForInstanceAsync(instance.InstanceId, ct);
                    if (all.Any(r => r.State == ExternalRequestState.Answered) && all.All(r => r.State != ExternalRequestState.Pending))
                    {
                        over.Add(instance);
                    }
                }
            }
        }

        var woken = 0;
        foreach (var instance in over)
        {
            using var scope = TenantScope.Begin(instance.TenantId);
            if (await instances.TryTransitionAsync(instance.InstanceId, instance.Status, InstanceStatus.Dispatchable, m => m.ClearLease = true, ct))
            {
                woken++;
                _logger.LogWarning("The run {Run} of the tenant {Tenant} waited in {Status} on nothing: its decision or answer was stored without the wake that follows it " +
                    "(a process stopped between the two writes, or the database was restored from a backup taken between them). It is woken now.",
                    instance.IdempotencyKey, instance.TenantId, instance.Status);
            }
        }

        return woken;
    }
}
