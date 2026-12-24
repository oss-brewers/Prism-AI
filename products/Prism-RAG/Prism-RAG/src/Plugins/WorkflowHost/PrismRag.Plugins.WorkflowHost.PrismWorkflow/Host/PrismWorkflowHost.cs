using System.Runtime.CompilerServices;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Operations;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Host;

/// <summary>
/// Prism Workflow as the workflow host, <c>workflowhost.prismworkflow</c> (ADR-028; design document 04, section 6.7). A run
/// is a Prism Workflow instance whose idempotency key is the run id and whose tenant is the workspace, so a second start is a
/// duplicate and another workspace's run does not exist. An interactive start, and a reply, claim the instance at once on
/// this replica; a detached start waits for a replica with the <c>runs</c> role. Prism Workflow stores every event with a
/// gap-free sequence before delivering it; the port's events are those, one for one (<see cref="PrismWorkflowEventMapper"/>).
/// </summary>
public sealed class PrismWorkflowHost : IWorkflowHost, IAsyncDisposable
{
    private readonly PrismWorkflowRuntime _runtime;
    private readonly bool _ownsRuntime;

    /// <summary>The host over a runtime.</summary>
    /// <param name="runtime">The replica's Prism Workflow runtime.</param>
    /// <param name="ownsRuntime">Whether disposing the host disposes the runtime.</param>
    public PrismWorkflowHost(PrismWorkflowRuntime runtime, bool ownsRuntime = false)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = runtime;
        _ownsRuntime = ownsRuntime;
    }

    /// <inheritdoc />
    /// <remarks>It offers <see cref="WorkflowHostCapabilities.ExternalOperations"/> when Prism Workflow's instance interface is mapped.</remarks>
    public WorkflowHostDescriptor Descriptor => new(
        Composition.PrismWorkflowPlugin.PluginId,
        WorkflowHostCapabilities.ApprovalPolicies | WorkflowHostCapabilities.Rerun
            | (_runtime.Parts.Options.InstanceInterface ? WorkflowHostCapabilities.ExternalOperations : WorkflowHostCapabilities.None));

    /// <summary>The replica's runtime.</summary>
    public PrismWorkflowRuntime Runtime => _runtime;

    private TimeSpan ObserveInterval => _runtime.Parts.Options.ObserveInterval;

    /// <inheritdoc />
    public async Task StartAsync(HostStartRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenant = request.Workspace.ToString();
        using (PrismWorkflowTenantScope.Begin(tenant))
        {
            var result = await _runtime.Launcher.StartAsync(
                SourceBackedWorkflowRegistry.NameOf(request.Workflow),
                request.Workflow.VersionHash,
                new StartInstanceRequest
                {
                    Context = request.Input,
                    CorrelationId = request.Run.ToString(),
                    MaxAttempts = 1,
                    ClaimImmediately = request.Mode == HostStartMode.Interactive,
                },
                tenant,
                request.Run.ToString(),
                cancellationToken).ConfigureAwait(false);

            // A second start of a run is a duplicate and changes nothing.
            if (!result.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Prism Workflow refused the start of run {request.Run}: {result.Kind}{(result.Errors is { Count: > 0 } errors ? " (" + string.Join("; ", errors.SelectMany(error => error.Value)) + ")" : string.Empty)}.");
            }
        }
    }

    /// <inheritdoc />
    public async Task ReplyAsync(RunId run, WorkspaceId workspace, HostReply reply, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reply);
        if (await _runtime.FindAsync(run, workspace, cancellationToken).ConfigureAwait(false) is not { } instance)
        {
            return;
        }

        using (PrismWorkflowTenantScope.Begin(workspace.ToString()))
        {
            var result = await _runtime.Control.RespondAsync(instance.InstanceId, reply.RequestId, reply.Payload, null, cancellationToken).ConfigureAwait(false);

            // An answer resumes the run here, at once, as an interactive start runs; a request that is not pending changes nothing.
            if (result.Kind == ControlResultKind.Accepted && result.Instance?.Status == InstanceStatus.Dispatchable)
            {
                await _runtime.Dispatcher.TryClaimAsync(instance.InstanceId, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async Task CancelAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        if (await _runtime.FindAsync(run, workspace, cancellationToken).ConfigureAwait(false) is not { } instance || instance.Status.IsTerminal())
        {
            return;
        }

        using (PrismWorkflowTenantScope.Begin(workspace.ToString()))
        {
            await _runtime.Control.CancelAsync(instance.InstanceId, "Cancelled through the run API.", null, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task ExpireAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        if (await _runtime.FindAsync(run, workspace, cancellationToken).ConfigureAwait(false) is not { Status: InstanceStatus.AwaitingInput } instance)
        {
            return;
        }

        using (PrismWorkflowTenantScope.Begin(workspace.ToString()))
        {
            // Only from a suspension, as a compare-and-set: a reply that came first has moved the instance on.
            var now = _runtime.Parts.Clock.GetUtcNow();
            if (!await _runtime.Instances.TryTransitionAsync(instance.InstanceId, InstanceStatus.AwaitingInput, InstanceStatus.Cancelled, mutation =>
                {
                    mutation.CancellationRequested = true;
                    mutation.CompletedAt = now;
                    mutation.TerminalReason = PrismWorkflowRuntime.ExpiredReason;
                    mutation.ClearLease = true;
                }, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            await _runtime.Requests.CancelForInstanceAsync(instance.InstanceId, cancellationToken).ConfigureAwait(false);
            await _runtime.Approvals.CancelForInstanceAsync(instance.InstanceId, cancellationToken).ConfigureAwait(false);
            var sequence = await _runtime.Sequencer.NextAfterStoredAsync(instance.InstanceId, _runtime.Events, cancellationToken).ConfigureAwait(false);
            await _runtime.Sink.PublishAsync(
                NotificationFactory.Create(instance.InstanceId, sequence, WorkflowEventTypes.InstanceCancelled, new { reason = PrismWorkflowRuntime.ExpiredReason, expired = true }, tenantId: instance.TenantId, at: now),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<HostEvent> ObserveAsync(RunId run, WorkspaceId workspace, long afterSequence, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (await _runtime.FindAsync(run, workspace, cancellationToken).ConfigureAwait(false) is not { } instance)
        {
            yield break;
        }

        // Woken at once by this replica's own events; other replicas' are read at the interval.
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var wake = new SemaphoreSlim(0);
        var listening = ListenAsync(instance.InstanceId, wake, stop.Token);
        try
        {
            var last = afterSequence;
            string? lastType = null;
            var quiet = TimeSpan.Zero;
            var reporting = RestingRunNotifier.Reporting;
            while (true)
            {
                IReadOnlyList<EventEnvelope> page;
                using (PrismWorkflowTenantScope.Begin(workspace.ToString()))
                {
                    page = (await _runtime.Events.QueryAsync(new EventQuery(instance.InstanceId, last, Limit: 500), cancellationToken).ConfigureAwait(false)).Items;
                }

                foreach (var envelope in page)
                {
                    yield return PrismWorkflowEventMapper.Map(run, envelope);
                    last = envelope.Sequence;
                    lastType = envelope.EventType;
                }

                if (page.Count > 0)
                {
                    quiet = TimeSpan.Zero;
                    continue;
                }

                // At rest, the run has said all it will once its resting event is stored; the observer of runs, told
                // before that event is, reads to the rest. A rest with nothing more for a while ends too.
                WorkflowInstance? current;
                using (PrismWorkflowTenantScope.Begin(workspace.ToString()))
                {
                    current = await _runtime.Instances.GetAsync(instance.InstanceId, cancellationToken).ConfigureAwait(false);
                }

                if (current is null || (IsResting(current.Status) && (reporting || (lastType is not null && PrismWorkflowEventMapper.RestingTypes.Contains(lastType)) || quiet >= TimeSpan.FromSeconds(2))))
                {
                    yield break;
                }

                if (!await wake.WaitAsync(ObserveInterval, cancellationToken).ConfigureAwait(false))
                {
                    quiet += ObserveInterval;
                }
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await listening.ConfigureAwait(false);
            wake.Dispose();
            stop.Dispose();
        }
    }

    /// <inheritdoc />
    public async Task<HostRunState?> GetStateAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken) =>
        await _runtime.FindAsync(run, workspace, cancellationToken).ConfigureAwait(false) is { } instance
            ? await _runtime.StateOfAsync(instance, run, workspace, null, cancellationToken).ConfigureAwait(false)
            : null;

    /// <inheritdoc />
    public async Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _runtime.Parts.Database.ExecuteAsync("SELECT 1 FROM prism_workflow.instances LIMIT 1", cancellationToken).ConfigureAwait(false);
            return HealthReport.Healthy;
        }
        catch (Exception exception) when (exception is Npgsql.NpgsqlException or InvalidOperationException or TimeoutException)
        {
            return HealthReport.Unhealthy($"Prism Workflow's stores cannot be reached: {exception.Message}");
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_ownsRuntime)
        {
            await _runtime.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static bool IsResting(InstanceStatus status) => status is InstanceStatus.AwaitingInput or InstanceStatus.AwaitingApproval or InstanceStatus.Suspended
        or InstanceStatus.Completed or InstanceStatus.Failed or InstanceStatus.DeadStopped or InstanceStatus.Cancelled;

    private async Task ListenAsync(string instanceId, SemaphoreSlim wake, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var _ in _runtime.Bus.SubscribeAsync(instanceId, cancellationToken).ConfigureAwait(false))
            {
                wake.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // The observer has stopped.
        }
    }
}
