using System.Text.Json;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using Prism.Workflows.Notifications;
using Prism.Workflows.Persistence;
using AgentsAuditStore = Prism.Agents.Storage.IAuditStore;
using WorkflowAuditStore = Prism.Workflows.Core.IAuditStore;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>One database, as Prism AI Workflow's in-memory stores and Prism-Agents' stores held once, and the processes started over it: each a
/// generic host of its own, with <c>AddPrismAgents</c> and <c>UsePrismWorkflowHost</c>, its dispatcher, drain, coordinator and control service.
/// Two processes over one rig are two processes over one database, as the probe of WP-0.6 has them.</summary>
public sealed class WorkflowHostRig : IAsyncDisposable
{
    private readonly List<WorkflowHostProcess> _processes = [];
    private List<(Type Service, object Instance)>? _agentStores;

    public InMemoryInstanceStore Instances { get; } = new();
    public InMemoryEventStore Events { get; } = new();
    public InMemoryLogStore Logs { get; } = new();
    public InMemoryApprovalStore Approvals { get; } = new();
    public InMemoryExternalRequestStore Requests { get; } = new();
    public InMemoryGatePolicyStore GatePolicies { get; } = new();
    public InMemoryAuditStore WorkflowAudit { get; } = new();
    public InMemoryAuditRecordStore AuditRecords { get; } = new();
    public InMemoryBlobStore Blobs { get; } = new();
    public OverflowCheckpointStore Checkpoints { get; }
    public InMemoryNotificationBus Bus { get; } = new();

    public WorkflowHostRig() => Checkpoints = new OverflowCheckpointStore(Blobs);

    public IReadOnlyList<WorkflowHostProcess> Processes => _processes;

    /// <summary>Starts a process over the rig's stores.</summary>
    public async Task<WorkflowHostProcess> StartAsync(string name, Action<WorkflowProcessOptions>? configure = null)
    {
        var options = new WorkflowProcessOptions();
        configure?.Invoke(options);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = "Test" });
        builder.Logging.ClearProviders();
        if (options.Logs is { } logs)
        {
            builder.Logging.AddProvider(logs);
        }

        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30));
        var services = builder.Services;
        foreach (var (service, instance) in _agentStores ?? [])
        {
            services.AddSingleton(service, instance);
        }

        var agents = services.AddPrismAgents(o => options.Agents?.Invoke(o));
        options.AgentsBuilder?.Invoke(agents);
        agents.UsePrismWorkflowHost(host =>
        {
            host.ConfigureServices(Shared).RunBackgroundServices(options.Role).ConfigureWorkflow(o =>
            {
                o.ReplicaId = name;
                o.Lease.DurationSeconds = options.LeaseSeconds;
                o.Lease.RenewalSeconds = 1;
                o.Retry.BackoffBaseSeconds = 0.05;
                o.Retry.BackoffCapSeconds = 0.2;
                o.Approvals.PolicyCacheSeconds = 0;
            });
            options.Workflow?.Invoke(host);
        });
        services.Configure<PrismWorkflowRunHostOptions>(o =>
        {
            o.HostInstance = name;
            o.DrainGrace = options.DrainGrace;
            o.ProjectionSweepInterval = TimeSpan.FromMilliseconds(200);
        });
        if (options.Stepper is { } stepper)
        {
            services.Replace(ServiceDescriptor.Singleton(stepper));
        }

        options.Services?.Invoke(services);
        var built = builder.Build();
        await built.StartAsync();
        _agentStores ??= [.. new[] { typeof(IRunStore), typeof(IStepJournal), typeof(ISessionStore), typeof(ITenantStore), typeof(AgentsAuditStore), typeof(IFileStore),
            typeof(IContextItemStore), typeof(IAgentVersionStore) }.Select(t => (t, built.Services.GetRequiredService(t)))];
        var process = new WorkflowHostProcess(name, built);
        _processes.Add(process);
        return process;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var process in Enumerable.Reverse(_processes))
        {
            await process.DisposeAsync();
        }
    }

    private void Shared(IServiceCollection services)
    {
        services.AddSingleton<IInstanceStore>(Instances);
        services.AddSingleton(Instances);
        services.AddSingleton<IEventStore>(Events);
        services.AddSingleton<ILogStore>(Logs);
        services.AddSingleton<IApprovalStore>(Approvals);
        services.AddSingleton<IExternalRequestStore>(Requests);
        services.AddSingleton<IGatePolicyStore>(GatePolicies);
        services.AddSingleton<WorkflowAuditStore>(WorkflowAudit);
        services.AddSingleton<IAuditRecordStore>(AuditRecords);
        services.AddSingleton<IBlobStore>(Blobs);
        services.AddSingleton(Checkpoints);
        services.AddSingleton<ICheckpointStore<JsonElement>>(Checkpoints);
        services.AddSingleton<ICheckpointMaintenance>(Checkpoints);
        services.AddSingleton<INotificationBus>(Bus);
    }
}

/// <summary>What a process of a rig runs.</summary>
public sealed class WorkflowProcessOptions
{
    public RunHostRole Role { get; set; } = RunHostRole.All;
    public IRunStepper? Stepper { get; set; }
    public int LeaseSeconds { get; set; } = 3;
    public TimeSpan DrainGrace { get; set; } = TimeSpan.FromSeconds(2);
    public Action<PrismAgentsOptions>? Agents { get; set; }
    public Action<PrismAgentsBuilder>? AgentsBuilder { get; set; }
    public Action<PrismWorkflowHostBuilder>? Workflow { get; set; }
    public Action<IServiceCollection>? Services { get; set; }
    public ILoggerProvider? Logs { get; set; }
}

/// <summary>A process of a rig.</summary>
public sealed class WorkflowHostProcess(string name, IHost host) : IAsyncDisposable
{
    private int _stopped;

    public string Name { get; } = name;

    public IServiceProvider Services => host.Services;

    public IRunHost Host => Services.GetRequiredService<IRunHost>();

    /// <summary>A graceful stop: the drain asks every run to yield at its next step boundary.</summary>
    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 0)
        {
            await host.StopAsync();
            host.Dispose();
        }
    }

    /// <summary>The process stops abruptly: its services are disposed without a drain.</summary>
    public void Kill()
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 0)
        {
            host.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
