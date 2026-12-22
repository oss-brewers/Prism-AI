using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Abstractions.Middleware;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using Prism.Workflows.Dispatch;
using PrismRag.Abstractions.Agents;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Composition;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Host;

/// <summary>What a Prism Workflow runtime is built from: its settings, its database and what it asks of the platform.</summary>
public sealed record PrismWorkflowRuntimeParts
{
    /// <summary>The settings of the plugin.</summary>
    public required PrismWorkflowHostOptions Options { get; init; }

    /// <summary>The stores' database.</summary>
    public required PrismWorkflowDatabase Database { get; init; }

    /// <summary>Builds the graph of a run, for every start, resume and recovery.</summary>
    public required IWorkflowSource Workflows { get; init; }

    /// <summary>The checkpoint store the platform registered, whose sessions are runs.</summary>
    public required ICheckpointStore<JsonElement> Checkpoints { get; init; }

    /// <summary>Told whenever a run comes to rest; none when nothing listens.</summary>
    public IHostRunObserver? Observer { get; init; }

    /// <summary>Carries cancel and suspend signals between replicas; in process only when none.</summary>
    public IControlChannel? Control { get; init; }

    /// <summary>Opens the platform's scope of a workspace around one execution of a run; none outside the platform.</summary>
    public Func<WorkspaceId, IDisposable>? EnterWorkspace { get; init; }

    /// <summary>Whether this process claims and runs detached runs, and runs whose replica died (the <c>runs</c> role).</summary>
    public bool RunsRole { get; init; } = true;

    /// <summary>The clock of leases and timestamps.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>The loggers.</summary>
    public ILoggerFactory Logging { get; init; } = NullLoggerFactory.Instance;
}

/// <summary>
/// One replica of Prism Workflow's runtime, in a container of its own so that none of its services meets the platform's: its
/// stores on PostgreSQL, the platform's workflow source as its registry's source, the platform's checkpoint store, its
/// dispatcher and approval sweeper when the process has the <c>runs</c> role, and no HTTP interface.
/// </summary>
public sealed class PrismWorkflowRuntime : IAsyncDisposable
{
    /// <summary>The terminal reason of an instance that ended because it waited too long.</summary>
    public const string ExpiredReason = "run.expired";

    private readonly ServiceProvider _services;
    private readonly List<IHostedService> _started = [];
    private readonly ConcurrentDictionary<string, (RunId Run, WorkspaceId Workspace)> _runs = new(StringComparer.Ordinal);
    private int _stopped;

    private PrismWorkflowRuntime(ServiceProvider services, PrismWorkflowRuntimeParts parts)
    {
        _services = services;
        Parts = parts;
    }

    /// <summary>What the runtime was built from.</summary>
    public PrismWorkflowRuntimeParts Parts { get; }

    /// <summary>The replica's name, as its leases carry it.</summary>
    public string Replica => Dispatcher.ReplicaId;

    /// <summary>The runtime's own container, which Prism Workflow's instance interface is served from.</summary>
    internal IServiceProvider Services => _services;

    internal IInstanceLauncher Launcher => _services.GetRequiredService<IInstanceLauncher>();

    internal IInstanceControl Control => _services.GetRequiredService<IInstanceControl>();

    internal DispatcherService Dispatcher => _services.GetRequiredService<DispatcherService>();

    internal IInstanceStore Instances => _services.GetRequiredService<IInstanceStore>();

    internal IEventStore Events => _services.GetRequiredService<IEventStore>();

    internal IExternalRequestStore Requests => _services.GetRequiredService<IExternalRequestStore>();

    internal IApprovalStore Approvals => _services.GetRequiredService<IApprovalStore>();

    internal INotificationSink Sink => _services.GetRequiredService<INotificationSink>();

    internal NotificationSequencer Sequencer => _services.GetRequiredService<NotificationSequencer>();

    internal INotificationBus Bus => _services.GetRequiredService<INotificationBus>();

    /// <summary>The background services this replica runs, by type name.</summary>
    internal IReadOnlyList<string> BackgroundServices => [.. _services.GetServices<IHostedService>().Select(service => service.GetType().Name)];

    /// <summary>Builds a replica. Call <see cref="StartAsync"/> to run its background services.</summary>
    public static PrismWorkflowRuntime Create(PrismWorkflowRuntimeParts parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var options = parts.Options;
        var services = new ServiceCollection();
        services.AddSingleton(parts.Logging);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton(parts.Clock);
        services.AddSingleton(parts.Database);

        // The stores, before Prism Workflow registers its in-memory ones.
        services.AddSingleton<IInstanceStore>(provider => new PostgresInstanceStore(parts.Database, parts.Clock));
        services.AddSingleton<IEventStore>(new PostgresEventStore(parts.Database));
        services.AddSingleton<ILogStore>(new PostgresLogStore(parts.Database));
        services.AddSingleton<IApprovalStore>(new PostgresApprovalStore(parts.Database));
        services.AddSingleton<IGatePolicyStore>(new PostgresGatePolicyStore(parts.Database));
        services.AddSingleton<IAuditStore>(new PostgresAuditStore(parts.Database));
        services.AddSingleton<IExternalRequestStore>(new PostgresExternalRequestStore(parts.Database));
        services.AddSingleton<ICheckpointStore<JsonElement>>(provider => new RunCheckpointStore(parts.Checkpoints, provider.GetRequiredService<IInstanceStore>()));
        if (parts.Control is not null)
        {
            services.AddSingleton(parts.Control);
        }

        PrismWorkflowRuntime? runtime = null;
        services.AddSingleton<INotificationSink>(provider => new RestingRunNotifier(
            new DirectNotificationSink(provider.GetRequiredService<IEventStore>(), provider.GetService<INotificationBus>(), provider.GetRequiredService<IRedactionPolicy>()),
            () => runtime!,
            provider.GetRequiredService<ILoggerFactory>().CreateLogger<RestingRunNotifier>()));

        var host = services.AddWorkflowHost(configure: prismWorkflow =>
        {
            prismWorkflow.ReplicaId = options.Replica ?? $"{Environment.MachineName}-{Environment.ProcessId}";
            prismWorkflow.MaxConcurrentInstances = options.MaximumConcurrentRuns;
            prismWorkflow.ClaimBatchSize = options.ClaimBatchSize;
            prismWorkflow.Lease.DurationSeconds = (int)Math.Max(1, options.LeaseDuration.TotalSeconds);
            prismWorkflow.Lease.RenewalSeconds = (int)Math.Max(1, options.LeaseDuration.TotalSeconds / 3);
            prismWorkflow.Approvals.SweepIntervalSeconds = (int)Math.Max(1, options.ApprovalSweepInterval.TotalSeconds);
        });
        host.AddWorkflowSource(new SourceBackedWorkflowRegistry(parts.Workflows));
        host.Services.AddSingleton<IWorkflowMiddleware>(new RunScopeMiddleware(parts.EnterWorkspace));
        if (parts.RunsRole)
        {
            // The runs role claims and runs instances and applies approval expiry; the platform keeps its own run
            // retention, and the platform raises no domain events through Prism Workflow.
            host.AddBackgroundServices(selection =>
            {
                selection.None();
                selection.Dispatcher = true;
                selection.ApprovalExpiry = true;
            });
        }

        runtime = new PrismWorkflowRuntime(services.BuildServiceProvider(), parts);
        return runtime;
    }

    /// <summary>Starts the background services the process's role runs: none without the <c>runs</c> role.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var service in _services.GetServices<IHostedService>())
        {
            await service.StartAsync(cancellationToken).ConfigureAwait(false);
            _started.Add(service);
        }
    }

    /// <summary>Stops the background services, last started first: the drain hands back this replica's leases.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        foreach (var service in Enumerable.Reverse(_started))
        {
            await service.StopAsync(cancellationToken).ConfigureAwait(false);
        }

        // Runs claimed directly, by an interactive start or an answer, stop with the dispatcher's own.
        await Dispatcher.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The instance of a run of the workspace, or null for a run that does not exist there.</summary>
    internal async Task<WorkflowInstance?> FindAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        using (PrismWorkflowTenantScope.Begin(workspace.ToString()))
        {
            var instance = await Instances.FindByIdempotencyKeyAsync(workspace.ToString(), run.ToString(), cancellationToken).ConfigureAwait(false);
            if (instance is not null)
            {
                _runs.TryAdd(instance.InstanceId, (run, workspace));
            }

            return instance;
        }
    }

    /// <summary>The run and workspace of an instance the platform started, or null for one it did not.</summary>
    internal (RunId Run, WorkspaceId Workspace)? RunOf(WorkflowInstance instance)
    {
        if (_runs.TryGetValue(instance.InstanceId, out var known))
        {
            return known;
        }

        if (!RunId.TryParse(instance.IdempotencyKey, out var run) || !WorkspaceId.TryParse(instance.TenantId, out var workspace))
        {
            return null;
        }

        _runs.TryAdd(instance.InstanceId, (run, workspace));
        return (run, workspace);
    }

    /// <summary>Where the instance of a run stands, in the port's terms.</summary>
    internal async Task<HostRunState> StateOfAsync(WorkflowInstance instance, RunId run, WorkspaceId workspace, long? lastSequence, CancellationToken cancellationToken)
    {
        using (PrismWorkflowTenantScope.Begin(workspace.ToString()))
        {
            var status = StatusOf(instance);
            var last = lastSequence ?? await Events.MaxSequenceAsync(instance.InstanceId, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<HostPendingRequest> pending = status == HostRunStatus.Suspended
                ? [.. (await Requests.ListForInstanceAsync(instance.InstanceId, cancellationToken).ConfigureAwait(false))
                    .Where(request => request.State == ExternalRequestState.Pending)
                    .Select(request => new HostPendingRequest(request.RequestId, request.PortId, request.RequestJson is { } json ? JsonDocument.Parse(json).RootElement.Clone() : HostEventMapping.Empty))]
                : [];
            return new HostRunState(run, workspace, status, last, pending);
        }
    }

    /// <summary>A Prism Workflow status in the port's terms.</summary>
    internal static HostRunStatus StatusOf(WorkflowInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return instance.Status switch
        {
            InstanceStatus.Pending or InstanceStatus.Dispatchable or InstanceStatus.RetryScheduled => HostRunStatus.Pending,
            InstanceStatus.Running => HostRunStatus.Running,
            InstanceStatus.AwaitingInput or InstanceStatus.AwaitingApproval or InstanceStatus.Suspended => HostRunStatus.Suspended,
            InstanceStatus.Completed => HostRunStatus.Completed,
            InstanceStatus.Failed or InstanceStatus.DeadStopped => HostRunStatus.Failed,
            InstanceStatus.Cancelled when instance.TerminalReason == ExpiredReason => HostRunStatus.Expired,
            _ => HostRunStatus.Cancelled,
        };
    }

    /// <summary>Stops everything this replica does, as a process that dies: nothing more is written, and no lease is handed back.</summary>
    internal async Task KillAsync(CancellationToken cancellationToken = default)
    {
        Parts.Database.Kill();
        Dispatcher.StopClaiming();
        foreach (var service in Enumerable.Reverse(_started).Where(service => service is not DrainService))
        {
            try
            {
                await service.StopAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException or Npgsql.NpgsqlException)
            {
                // A dead process stops whatever it was doing, however it fails.
            }
        }

        await Dispatcher.StopAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Exchange(ref _stopped, 1);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Volatile.Read(ref _stopped) == 0)
        {
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                await StopAsync(patience.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The process is going; the leases it still holds run out on their own.
            }
        }

        await _services.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// Opens the scope of the run's workspace around one execution: the platform's, so that the run's nodes and the
/// checkpoint store act for that workspace, and the stores', so that every row the run reads or writes is the
/// workspace's own.
/// </summary>
internal sealed class RunScopeMiddleware(Func<WorkspaceId, IDisposable>? enterWorkspace) : IWorkflowMiddleware
{
    /// <summary>Outermost, so that every other middleware runs inside the scope.</summary>
    public int Order => int.MinValue;

    public async ValueTask InvokeAsync(WorkflowInvocationContext context, WorkflowDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        using var tenant = PrismWorkflowTenantScope.Begin(context.TenantId);
        using var workspace = enterWorkspace is not null && WorkspaceId.TryParse(context.TenantId, out var id) ? enterWorkspace(id) : null;
        await next(context, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// The platform's checkpoint store under Prism Workflow's sessions: Prism Workflow names a session by its instance, the platform by
/// its run, which is the instance's idempotency key. A checkpoint's id is the platform's.
/// </summary>
internal sealed class RunCheckpointStore(ICheckpointStore<JsonElement> inner, IInstanceStore instances) : ICheckpointStore<JsonElement>
{
    private readonly ConcurrentDictionary<string, string> _runs = new(StringComparer.Ordinal);

    public async ValueTask<CheckpointInfo> CreateCheckpointAsync(string sessionId, JsonElement value, CheckpointInfo? parent = null)
    {
        var run = await RunOfAsync(sessionId).ConfigureAwait(false);
        var created = await inner.CreateCheckpointAsync(run, value, parent is null ? null : new CheckpointInfo(run, parent.CheckpointId)).ConfigureAwait(false);
        return new CheckpointInfo(sessionId, created.CheckpointId);
    }

    public async ValueTask<JsonElement> RetrieveCheckpointAsync(string sessionId, CheckpointInfo key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var run = await RunOfAsync(sessionId).ConfigureAwait(false);
        return await inner.RetrieveCheckpointAsync(run, new CheckpointInfo(run, key.CheckpointId)).ConfigureAwait(false);
    }

    public async ValueTask<IEnumerable<CheckpointInfo>> RetrieveIndexAsync(string sessionId, CheckpointInfo? withParent = null)
    {
        var run = await RunOfAsync(sessionId).ConfigureAwait(false);
        var index = await inner.RetrieveIndexAsync(run, withParent is null ? null : new CheckpointInfo(run, withParent.CheckpointId)).ConfigureAwait(false);
        return [.. index.Select(checkpoint => new CheckpointInfo(sessionId, checkpoint.CheckpointId))];
    }

    private async ValueTask<string> RunOfAsync(string instanceId)
    {
        if (_runs.TryGetValue(instanceId, out var run))
        {
            return run;
        }

        var instance = await instances.GetAsync(instanceId, CancellationToken.None).ConfigureAwait(false);
        run = instance?.IdempotencyKey ?? instanceId;
        _runs.TryAdd(instanceId, run);
        return run;
    }
}
