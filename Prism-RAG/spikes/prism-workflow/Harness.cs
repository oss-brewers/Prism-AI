using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using Prism.Workflows.Dispatch;
using Prism.Workflows.Persistence;

namespace PrismWorkflowSpike;

/// <summary>The stores two replicas share, as a deployment's database would be shared.</summary>
public sealed class SharedStores
{
    public InMemoryInstanceStore Instances { get; } = new(TimeProvider.System);

    public InMemoryEventStore Events { get; } = new();

    public InMemoryApprovalStore Approvals { get; } = new();

    public InMemoryGatePolicyStore GatePolicies { get; } = new();

    public InMemoryLogStore Logs { get; } = new();

    public InMemoryAuditStore Audit { get; } = new();

    public InMemoryBlobStore Blobs { get; } = new();

    public InMemoryExternalRequestStore Requests { get; } = new();

    public OverflowCheckpointStore Checkpoints { get; }

    public SharedStores() => Checkpoints = new OverflowCheckpointStore(Blobs, clock: TimeProvider.System);

    public void Register(IServiceCollection services)
    {
        services.AddSingleton(Instances);
        services.AddSingleton<IInstanceStore>(Instances);
        services.AddSingleton<IEventStore>(Events);
        services.AddSingleton<IApprovalStore>(Approvals);
        services.AddSingleton<IExternalRequestStore>(Requests);
        services.AddSingleton<IGatePolicyStore>(GatePolicies);
        services.AddSingleton<ILogStore>(Logs);
        services.AddSingleton<IAuditStore>(Audit);
        services.AddSingleton<IBlobStore>(Blobs);
        services.AddSingleton(Checkpoints);
        services.AddSingleton<Microsoft.Agents.AI.Workflows.Checkpointing.ICheckpointStore<JsonElement>>(Checkpoints);
    }
}

/// <summary>
/// One replica: Prism Workflow's runtime in a plain service provider, with no web host and no HTTP routes, on the shared
/// stores, with the spike's workflow source. With <c>background</c> it also runs Prism Workflow's background services;
/// without, the tests drive the dispatcher themselves.
/// </summary>
public sealed class Replica : IAsyncDisposable
{
    private readonly List<Microsoft.Extensions.Hosting.IHostedService> _started = [];

    private Replica(ServiceProvider provider, string name)
    {
        Provider = provider;
        Name = name;
    }

    public ServiceProvider Provider { get; }

    public string Name { get; }

    public IInstanceLauncher Launcher => Provider.GetRequiredService<IInstanceLauncher>();

    public DispatcherService Dispatcher => Provider.GetRequiredService<DispatcherService>();

    public static async Task<Replica> StartAsync(SharedStores stores, string name, IWorkflowDefinitionSource source, bool background = false, Action<IServiceCollection>? configure = null, Action<BackgroundServiceSelection>? select = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
        stores.Register(services);
        configure?.Invoke(services);
        var host = services.AddWorkflowHost(configure: options =>
        {
            options.ReplicaId = name;
            options.Approvals.SweepIntervalSeconds = 1;
        }).AddWorkflowSource(source);
        if (select is not null)
        {
            host.AddBackgroundServices(select);
        }
        else if (background)
        {
            host.AddBackgroundServices();
        }

        var replica = new Replica(services.BuildServiceProvider(), name);
        foreach (var hosted in replica.Provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>())
        {
            await hosted.StartAsync(CancellationToken.None);
            replica._started.Add(hosted);
        }

        return replica;
    }

    /// <summary>Starts an instance of a workflow by name, in a tenant, with an idempotency key; claimed at once on this replica when asked.</summary>
    public Task<StartResult> StartAsync(string workflow, object context, string tenant = "ws_1", string? key = null, bool claim = false) =>
        Launcher.StartAsync(workflow, null, new StartInstanceRequest { Context = JsonSerializer.SerializeToElement(context), ClaimImmediately = claim }, tenant, key, CancellationToken.None);

    /// <summary>Claims and runs what is pending until the instance rests (completed, failed, waiting).</summary>
    public async Task<WorkflowInstance> DriveAsync(string instanceId, TimeSpan? within = null)
    {
        var until = DateTimeOffset.UtcNow + (within ?? TimeSpan.FromSeconds(30));
        while (true)
        {
            await Dispatcher.PollOnceAsync(CancellationToken.None);
            var instance = (await Provider.GetRequiredService<IInstanceStore>().GetAsync(instanceId, CancellationToken.None))!;
            if (instance.Status is not (InstanceStatus.Pending or InstanceStatus.Running or InstanceStatus.Dispatchable or InstanceStatus.RetryScheduled))
            {
                return instance;
            }

            if (DateTimeOffset.UtcNow > until)
            {
                throw new TimeoutException($"{instanceId} is still {instance.Status}.");
            }

            await Task.Delay(20);
        }
    }

    public async Task<IReadOnlyList<EventEnvelope>> EventsAsync(string instanceId) =>
        (await Provider.GetRequiredService<IEventStore>().QueryAsync(new EventQuery(instanceId, Limit: 1000), CancellationToken.None)).Items;

    public async ValueTask DisposeAsync()
    {
        foreach (var hosted in _started)
        {
            await hosted.StopAsync(CancellationToken.None);
        }

        await Provider.DisposeAsync();
    }
}

/// <summary>Records what a test needs to see, across replicas.</summary>
public sealed class Probe
{
    public ConcurrentQueue<string> Calls { get; } = new();
}
