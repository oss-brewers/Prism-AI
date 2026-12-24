using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using Prism.Workflows.Dispatch;
using TenantScope = Prism.Workflows.Abstractions.TenantScope;

namespace Prism.Agents.PrismWorkflow;

/// <summary>Joins the runs of agent nodes to the workflow instances that wait for them (design 08, section 7). For an instance it reads the
/// requests on its agent nodes' ports: one whose run has ended is answered, which wakes the instance; and when the instance itself has ended,
/// cancelled or stopped, its runs that have not ended are cancelled. It is asked when a port's request is stored, when an instance is
/// cancelled or stopped, and when a node's run ends, whichever comes last finding the other's write; and a process that executes runs sweeps
/// the instances that wait, so that a process lost between two of these leaves nothing waiting for ever. Answering is idempotent: a request
/// already answered is not answered again.</summary>
internal sealed class AgentNodeLinker(IServiceProvider services, IRunStore runs, PrismWorkflowHostRole role, ILogger<AgentNodeLinker>? logger = null)
{
    private static readonly ClaimsPrincipal Actor = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, PrismWorkflowRunHost.Actor),
        new Claim(ClaimTypes.Name, PrismWorkflowRunHost.Actor)], PrismWorkflowRunHost.HostId));

    private readonly Channel<(string Instance, string Tenant)> _channel = Channel.CreateUnbounded<(string, string)>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<(string, string), byte> _queued = new();
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    /// <summary>Asks for the instance to be linked to its nodes' runs; an instance asked for twice before it is taken is linked once.</summary>
    public void Request(string instanceId, string? tenant)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || tenant is null || Prism.Workflows.Abstractions.Tenancy.IsAllTenants(tenant))
        {
            return;
        }

        if (_queued.TryAdd((instanceId, tenant), 0))
        {
            _channel.Writer.TryWrite((instanceId, tenant));
        }
    }

    public async ValueTask<(string Instance, string Tenant)> TakeAsync(CancellationToken ct)
    {
        var next = await _channel.Reader.ReadAsync(ct);
        _queued.TryRemove(next, out _);
        return next;
    }

    /// <summary>Answers the requests of the instance whose runs have ended; for an instance that has ended, cancels the runs that have not.</summary>
    /// <returns>The number of requests answered and runs cancelled.</returns>
    public async ValueTask<int> LinkAsync(string instanceId, string tenant, CancellationToken ct)
    {
        using var scope = TenantScope.Begin(tenant);
        var instance = await services.GetRequiredService<IInstanceStore>().GetAsync(instanceId, ct);
        if (instance is null || !string.Equals(instance.TenantId, tenant, StringComparison.Ordinal) || AgentRunWorkflow.AgentOf(instance.WorkflowName) is not null)
        {
            return 0;
        }

        var changed = 0;
        foreach (var request in await services.GetRequiredService<IExternalRequestStore>().ListForInstanceAsync(instanceId, ct))
        {
            if (!AgentNode.IsPort(request.PortId) || SignalOf(request) is not { } signal || !RunId.TryParse(signal.Run, out var run))
            {
                continue;
            }

            var record = await runs.GetAsync(new TenantId(tenant), run, ct);
            if (instance.Status.IsTerminal())
            {
                if (record is { IsTerminal: false } && await CancelRunAsync(instance, run, ct))
                {
                    changed++;
                }

                continue;
            }

            if (request.State != ExternalRequestState.Pending || record is not { IsTerminal: true })
            {
                continue;
            }

            var answer = JsonSerializer.SerializeToElement(signal with { Ended = true }, JsonOptions.Default);
            var result = await services.GetRequiredService<IInstanceControl>().RespondAsync(instanceId, request.RequestId, answer, Actor, tenant, ct);
            if (result.Kind == ControlResultKind.Accepted)
            {
                changed++;
                _logger.LogDebug("The run {Run} of the agent node {Node} ended; the instance {Instance} that waits for it is woken.", run, signal.Node, instanceId);
                await WakeAsync(instanceId, ct);
            }
        }

        return changed;
    }

    // The workflow ended, was cancelled or was stopped: the run it started goes no further (design 08, section 7).
    private async ValueTask<bool> CancelRunAsync(WorkflowInstance instance, RunId run, CancellationToken ct)
    {
        try
        {
            await services.GetRequiredService<IRunHost>().CancelAsync(new TenantId(instance.TenantId), run,
                $"The workflow instance '{instance.InstanceId}' that started the run is {instance.Status}.", ct);
            return true;
        }
        catch (AgentException e) when (e.Error.Code is AgentErrorCodes.RunAlreadyEnded or AgentErrorCodes.RunNotFound)
        {
            return false;
        }
    }

    // An instance woken from its park is claimed at once by this process where it executes runs; another process's dispatcher may take it too.
    private async ValueTask WakeAsync(string instanceId, CancellationToken ct)
    {
        if (!role.Role.HasFlag(RunHostRole.Worker) || services.GetService<DispatcherService>() is not { } dispatcher)
        {
            return;
        }

        try
        {
            await dispatcher.TryClaimAsync(instanceId, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogDebug(e, "The instance {Instance} was not claimed at once; the dispatcher will take it.", instanceId);
        }
    }

    internal static AgentNodeSignal? SignalOf(ExternalRequestRecord request)
    {
        if (request.RequestJson is not { } json)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<AgentNodeSignal>(json, JsonOptions.Default);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Runs the linker (design 08, section 7): links each instance it is asked for, and in a process that executes runs sweeps every
/// <see cref="PrismWorkflowRunHostOptions.ProjectionSweepInterval"/> for the business workflows' instances that wait on a port.</summary>
internal sealed class AgentNodeService(IServiceProvider services, AgentNodeLinker linker, PrismWorkflowHostRole role, IOptions<PrismWorkflowRunHostOptions> options,
    TimeProvider time, ILogger<AgentNodeService>? logger = null) : BackgroundService
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var sweep = role.Role.HasFlag(RunHostRole.Worker) ? SweepAsync(stoppingToken) : Task.CompletedTask;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var (instance, tenant) = await linker.TakeAsync(stoppingToken);
                try
                {
                    await linker.LinkAsync(instance, tenant, stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _logger.LogWarning(e, "The instance {Instance} was not linked to its agent nodes' runs; the sweep tries again.", instance);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }

        await sweep.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>Asks for every business workflow's instance that waits on a port to be linked.</summary>
    public async Task SweepOnceAsync(CancellationToken ct)
    {
        IReadOnlyList<WorkflowInstance> waiting;
        using (TenantScope.BeginSystem("prism-agents: agent nodes sweep"))
        {
            waiting = (await services.GetRequiredService<IInstanceStore>().QueryAsync(new InstanceQuery { Statuses = [InstanceStatus.AwaitingInput], Limit = 1000 }, ct)).Items;
        }

        foreach (var instance in waiting.Where(i => AgentRunWorkflow.AgentOf(i.WorkflowName) is null))
        {
            linker.Request(instance.InstanceId, instance.TenantId);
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
                _logger.LogWarning(e, "The sweep of the instances that wait for agent nodes failed; it runs again in {Interval}.", options.Value.ProjectionSweepInterval);
            }
        }
    }
}

/// <summary>Sees every event this process stores for Prism AI Workflow (design 08, section 7), and asks the linker for a business workflow's
/// instance that stored a request, or that was cancelled or stopped. The event is stored and delivered first; the observer only asks.</summary>
internal sealed class AgentNodeObserver(INotificationSink inner, AgentNodeLinker linker) : INotificationSink
{
    public async ValueTask PublishAsync(EventEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        await inner.PublishAsync(envelope, cancellationToken);
        if (!envelope.IsStreamOnly && (envelope.WorkflowName is null || AgentRunWorkflow.AgentOf(envelope.WorkflowName) is null)
            && envelope.EventType is WorkflowEventTypes.RequestPending or WorkflowEventTypes.InstanceCancelled or WorkflowEventTypes.WorkflowTerminated)
        {
            linker.Request(envelope.InstanceId, envelope.TenantId);
        }
    }
}

/// <summary>Told when a run ends (design 08, sections 3.6 and 7): a run that an agent node started asks the linker for its workflow instance.</summary>
internal sealed class AgentNodeRunEnded(IRunStore runs, AgentNodeLinker linker) : IRunLifecycleHandler
{
    public async ValueTask HandleAsync(RunLifecycleEvent lifecycleEvent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(lifecycleEvent);
        if (lifecycleEvent.Kind is not (RunLifecycleKind.Completed or RunLifecycleKind.Failed or RunLifecycleKind.Cancelled))
        {
            return;
        }

        if (AgentNodeLineage.Parse((await runs.GetAsync(lifecycleEvent.Tenant, lifecycleEvent.Run, ct))?.IdempotencyKey) is { } lineage)
        {
            linker.Request(lineage.Instance, lifecycleEvent.Tenant.Value);
        }
    }
}
