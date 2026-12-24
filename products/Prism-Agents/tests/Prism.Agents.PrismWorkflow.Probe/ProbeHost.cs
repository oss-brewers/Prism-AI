using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using Prism.Workflows.Dispatch;
using Prism.Workflows.Notifications;
using Prism.Workflows.Persistence;

namespace Prism.Agents.PrismWorkflow.Probe;

/// <summary>
/// The database that every process of a probe shares: Prism AI Workflow's in-memory stores, held once and handed to each replica, and the
/// stores of Prism-Agents that the stepper stands for. Two replicas over one <see cref="ProbeStores"/> are two processes over one database:
/// each has its own dispatcher, sequencer, runners, coordinator and control service, and they meet only in the stores.
/// </summary>
public sealed class ProbeStores
{
    public const string Tenant = "tenant-a";

    public InMemoryInstanceStore Instances { get; } = new();
    public InMemoryEventStore Events { get; } = new();
    public InMemoryLogStore Logs { get; } = new();
    public InMemoryApprovalStore Approvals { get; } = new();
    public InMemoryExternalRequestStore Requests { get; } = new();
    public InMemoryGatePolicyStore GatePolicies { get; } = new();
    public InMemoryAuditStore Audit { get; } = new();
    public InMemoryAuditRecordStore AuditRecords { get; } = new();
    public InMemoryBlobStore Blobs { get; } = new();
    public OverflowCheckpointStore Checkpoints { get; }

    /// <summary>The live bus a deployment shares between processes (Prism AI Workflow's PostgreSQL messaging, in production).</summary>
    public InMemoryNotificationBus Bus { get; } = new();

    public ProbeStepper Stepper { get; } = new();

    /// <summary>Every event as some process stored or streamed it, with the process's name.</summary>
    public ConcurrentQueue<(string Process, EventEnvelope Event)> Published { get; } = new();

    public ProbeStores() => Checkpoints = new OverflowCheckpointStore(Blobs);

    public async Task<WorkflowInstance> InstanceAsync(string instanceId) => (await Instances.GetAsync(instanceId, default))!;

    public async Task<IReadOnlyList<EventEnvelope>> EventsAsync(string instanceId)
        => (await Events.QueryAsync(new EventQuery(instanceId, Limit: 10_000), default)).Items;

    public async Task<IReadOnlyList<ApprovalRequest>> ApprovalsAsync(string instanceId) => await Approvals.ListForInstanceAsync(instanceId, default);

    public async Task<int> CheckpointCountAsync(string instanceId) => (await Checkpoints.RetrieveIndexAsync(instanceId)).Count();

    /// <summary>Waits until <paramref name="condition"/> holds; false when it did not within <paramref name="timeout"/>.</summary>
    public static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition, TimeSpan? timeout = null)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < (timeout ?? TimeSpan.FromSeconds(20)))
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(5);
        }

        return await condition();
    }

    public Task<bool> WaitForStatusAsync(string instanceId, InstanceStatus status, TimeSpan? timeout = null)
        => WaitUntilAsync(async () => (await InstanceAsync(instanceId)).Status == status, timeout);

    public Task<bool> WaitForAnyStatusAsync(string instanceId, IReadOnlyCollection<InstanceStatus> statuses, TimeSpan? timeout = null)
        => WaitUntilAsync(async () => statuses.Contains((await InstanceAsync(instanceId)).Status), timeout);
}

/// <summary>What a replica runs besides the runtime.</summary>
public sealed record ReplicaOptions
{
    /// <summary>The dispatcher's polling loop and the drain. Off, the replica claims only through <see cref="ProbeReplica.TryClaimAsync"/>.</summary>
    public bool Dispatcher { get; init; } = true;

    /// <summary>The decision bridge of design 08 §4.2, step 5, for the port shape.</summary>
    public bool DecisionBridge { get; init; } = true;

    public int LeaseSeconds { get; init; } = 3;

    public int DrainGraceSeconds { get; init; } = 10;

    /// <summary>Wraps the approval store this process sees (a case interposes between the runner's look and its park).</summary>
    public Func<IApprovalStore, IApprovalStore>? ApprovalStoreDecorator { get; init; }

    /// <summary>
    /// For a process without the dispatcher (the role <c>Starter</c> of design 08 §3.1): on stop, ask its runs to yield and wait for them,
    /// as the drain does where the dispatcher runs. Design 08 §3.8 gives the host package such a hook.
    /// </summary>
    public bool StarterYieldOnStop { get; init; }
}

/// <summary>
/// One process that embeds Prism AI Workflow as design 08 §3.1 does: <c>AddWorkflowHost</c> after the stores are registered, background
/// services by role, <c>MapWorkflowApi</c> never called. A generic host, so that it starts and stops as an application does.
/// </summary>
public sealed class ProbeReplica : IAsyncDisposable
{
    private readonly IHost _host;
    private bool _stopped;

    private ProbeReplica(string name, IHost host)
    {
        Name = name;
        _host = host;
    }

    public string Name { get; }

    public IServiceProvider Services => _host.Services;

    public IInstanceLauncher Launcher => Services.GetRequiredService<IInstanceLauncher>();

    public IInstanceControl Control => Services.GetRequiredService<IInstanceControl>();

    public IApprovalService Approvals => Services.GetRequiredService<IApprovalService>();

    public IGateConfigurationService GateConfiguration => Services.GetRequiredService<IGateConfigurationService>();

    public DispatcherService Dispatcher => Services.GetRequiredService<DispatcherService>();

    public static async Task<ProbeReplica> StartAsync(string name, ProbeStores stores, IEnumerable<IWorkflowDefinition> definitions, ReplicaOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stores);
        options ??= new ReplicaOptions();
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = "Probe" });
        builder.Logging.ClearProviders();
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30));
        IServiceCollection services = builder.Services;

        // Step 1 of design 08 §3.1: the stores first, so that AddWorkflowHost's TryAddSingleton leaves them in place.
        services.AddSingleton(new ProbeProcess(name));
        services.AddSingleton(stores.Stepper);
        services.AddSingleton<IInstanceStore>(stores.Instances);
        services.AddSingleton<InMemoryInstanceStore>(stores.Instances);
        services.AddSingleton<IEventStore>(stores.Events);
        services.AddSingleton<ILogStore>(stores.Logs);
        services.AddSingleton<IApprovalStore>(options.ApprovalStoreDecorator?.Invoke(stores.Approvals) ?? stores.Approvals);
        services.AddSingleton<IExternalRequestStore>(stores.Requests);
        services.AddSingleton<IGatePolicyStore>(stores.GatePolicies);
        services.AddSingleton<IAuditStore>(stores.Audit);
        services.AddSingleton<IAuditRecordStore>(stores.AuditRecords);
        services.AddSingleton<IBlobStore>(stores.Blobs);
        services.AddSingleton(stores.Checkpoints);
        services.AddSingleton<ICheckpointStore<JsonElement>>(stores.Checkpoints);
        services.AddSingleton<ICheckpointMaintenance>(stores.Checkpoints);
        services.AddSingleton<INotificationBus>(stores.Bus);

        // Step 5: the observer sees every event this process stores.
        services.AddSingleton<INotificationSink>(sp => new ObservingSink(
            new DirectNotificationSink(stores.Events, stores.Bus), name, stores,
            options.DecisionBridge ? new DecisionBridge(sp, name) : null));

        WorkflowHostBuilder host = services.AddWorkflowHost(configure: o =>
        {
            o.ReplicaId = name;
            o.Lease.DurationSeconds = options.LeaseSeconds;
            o.Lease.RenewalSeconds = 1;
            o.Drain.GraceSeconds = options.DrainGraceSeconds;
            o.Approvals.PolicyCacheSeconds = 0;
            o.Retry.BackoffBaseSeconds = 0.1;
            o.Retry.BackoffCapSeconds = 0.5;
        });
        foreach (IWorkflowDefinition definition in definitions)
        {
            host.AddWorkflow(definition);
        }

        // Step 6: background services by role. Expiry is swept by the cases themselves; retention is left off (design 08 §5).
        host.AddBackgroundServices(s =>
        {
            s.None();
            s.Dispatcher = options.Dispatcher;
        });

        if (options.StarterYieldOnStop)
        {
            services.AddHostedService(sp => new StarterYield(sp.GetRequiredService<DispatcherService>(), TimeSpan.FromSeconds(options.DrainGraceSeconds)));
        }

        IHost built = builder.Build();
        await built.StartAsync();
        return new ProbeReplica(name, built);
    }

    /// <summary>Starts a run: the run id is the idempotency key and the correlation id (design 08 §3.2).</summary>
    public Task<StartResult> StartRunAsync(ProbeRunGraph graph, string runId, bool claimImmediately = false, string? initiator = null, string tenant = ProbeStores.Tenant)
        => Launcher.StartAsync(graph.Name, graph.Version, new StartInstanceRequest
        {
            Context = JsonSerializer.SerializeToElement(new ProbeContext(runId), JsonOptions.Default),
            CorrelationId = runId,
            MaxAttempts = 3,
            InitiatorId = initiator,
            ClaimImmediately = claimImmediately
        }, tenant, runId, default);

    public Task<bool> TryClaimAsync(string instanceId) => Dispatcher.TryClaimAsync(instanceId, default);

    /// <summary>A graceful stop: the drain asks every run to yield at its next superstep boundary.</summary>
    public async Task StopAsync()
    {
        if (!_stopped)
        {
            _stopped = true;
            await _host.StopAsync();
        }
    }

    /// <summary>
    /// The process stops abruptly: its services are disposed without a drain, which cancels each run it holds in the middle of what it is
    /// doing. Nothing it would write afterwards counts; the instance rests at its last recorded checkpoint.
    /// </summary>
    public void Kill()
    {
        _stopped = true;
        _host.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (!_stopped)
        {
            _stopped = true;
            try
            {
                await _host.StopAsync();
            }
            catch (OperationCanceledException)
            {
            }
        }

        _host.Dispose();
    }
}

/// <summary>Design 08 §3.8's shutdown hook for a process without the dispatcher: the runs it claimed directly yield, and the stop waits.</summary>
internal sealed class StarterYield(DispatcherService dispatcher, TimeSpan grace) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        dispatcher.StopClaiming();
        dispatcher.RequestYieldAll();
        await ProbeStores.WaitUntilAsync(() => Task.FromResult(dispatcher.RunningCount == 0), grace);
    }
}

/// <summary>Records what a process published, and hands <c>workflow.waiting</c> to the decision bridge.</summary>
internal sealed class ObservingSink(INotificationSink inner, string process, ProbeStores stores, DecisionBridge? bridge) : INotificationSink
{
    public async ValueTask PublishAsync(EventEnvelope envelope, CancellationToken cancellationToken)
    {
        await inner.PublishAsync(envelope, cancellationToken);
        stores.Published.Enqueue((process, envelope));
        if (bridge is not null && envelope.EventType == WorkflowEventTypes.WorkflowWaiting)
        {
            bridge.OnWaiting(envelope);
        }
    }
}

/// <summary>
/// Design 08 §4.2, step 5, for the port shape: on <c>workflow.waiting</c>, if every approval of the round on the port <c>decisions</c> has
/// left the Pending state, answer the request with a signal of kind <c>Decided</c>. Records how long each answer took after the event.
/// </summary>
internal sealed class DecisionBridge(IServiceProvider services, string process)
{
    public static ConcurrentQueue<(string Process, string InstanceId, TimeSpan Latency, ControlResultKind Result)> Answers { get; } = new();

    public void OnWaiting(EventEnvelope waiting)
    {
        var watch = Stopwatch.StartNew();
        _ = Task.Run(async () =>
        {
            IExternalRequestStore requests = services.GetRequiredService<IExternalRequestStore>();
            IApprovalStore approvals = services.GetRequiredService<IApprovalStore>();
            foreach (ExternalRequestRecord request in await requests.ListForInstanceAsync(waiting.InstanceId, default))
            {
                if (request is not { PortId: "decisions", State: ExternalRequestState.Pending, RequestJson: { } json })
                {
                    continue;
                }

                TurnSignal signal = JsonSerializer.Deserialize<TurnSignal>(json, JsonOptions.Default)!;
                var round = new List<ApprovalRequest>();
                foreach (string id in signal.ApprovalIds)
                {
                    round.Add((await approvals.GetAsync(id, default))!);
                }

                if (round.Any(a => a.State == ApprovalState.Pending))
                {
                    continue;
                }

                ControlResult result = await services.GetRequiredService<IInstanceControl>().RespondAsync(waiting.InstanceId, request.RequestId,
                    JsonSerializer.SerializeToElement(signal with { Kind = TurnSignalKind.Decided }, JsonOptions.Default), null, waiting.TenantId, default);
                Answers.Enqueue((process, waiting.InstanceId, watch.Elapsed, result.Kind));
            }
        });
    }
}
