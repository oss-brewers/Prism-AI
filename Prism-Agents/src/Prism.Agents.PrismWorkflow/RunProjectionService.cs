using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace Prism.Agents.PrismWorkflow;

/// <summary>Runs the projection (design 08, section 3.6): it projects each instance that the observer asks for, as soon as it is asked, and in a
/// process that executes runs it sweeps every <see cref="PrismWorkflowRunHostOptions.ProjectionSweepInterval"/> for the runs not yet ended whose
/// instance moved, which covers what another process stored.</summary>
internal sealed class RunProjectionService(IServiceProvider services, RunProjectionQueue queue, RunProjector projector, PrismWorkflowHostRole role,
    IOptions<PrismWorkflowRunHostOptions> options, TimeProvider time, ILogger<RunProjectionService>? logger = null) : BackgroundService
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;
    private readonly Dictionary<string, long> _seen = new(StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var sweep = role.Role.HasFlag(RunHostRole.Worker) ? SweepAsync(stoppingToken) : Task.CompletedTask;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var instance = await queue.TakeAsync(stoppingToken);
                try
                {
                    await projector.ProjectInstanceAsync(instance, stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _logger.LogWarning(e, "The run of the instance {Instance} was not projected; the sweep tries again.", instance);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }

        await sweep.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>Asks for the projection of every run graph's instance that is not terminal and has moved since the last sweep.</summary>
    public async Task SweepOnceAsync(CancellationToken ct)
    {
        IReadOnlyList<WorkflowInstance> live;
        using (TenantScope.BeginSystem("prism-agents: run projection sweep"))
        {
            live = (await services.GetRequiredService<IInstanceStore>().QueryAsync(new InstanceQuery
            {
                Statuses = [InstanceStatus.Pending, InstanceStatus.Running, InstanceStatus.AwaitingApproval, InstanceStatus.AwaitingInput, InstanceStatus.Suspended,
                    InstanceStatus.RetryScheduled, InstanceStatus.Dispatchable],
                Limit = 1000,
            }, ct)).Items;
        }

        foreach (var instance in live.Where(i => AgentRunWorkflow.AgentOf(i.WorkflowName) is not null))
        {
            if (!_seen.TryGetValue(instance.InstanceId, out var version) || version != instance.Version)
            {
                _seen[instance.InstanceId] = instance.Version;
                queue.Request(instance.InstanceId);
            }
        }
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(options.Value.ProjectionSweepInterval, time);
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await SweepOnceAsync(ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogWarning(e, "The sweep of the runs to project failed; it runs again in {Interval}.", options.Value.ProjectionSweepInterval);
            }
        }
    }
}
