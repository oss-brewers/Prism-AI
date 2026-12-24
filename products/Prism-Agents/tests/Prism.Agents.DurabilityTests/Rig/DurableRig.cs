using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Agents.Hosting;
using Prism.Agents.PrismWorkflow;
using Prism.Agents.Storage;

namespace Prism.Agents.DurabilityTests.Rig;

/// <summary>Host processes over one <see cref="DurableBackend"/>: each a generic host of its own with <c>AddPrismAgents</c> and
/// <c>UsePrismWorkflowHost</c>, its dispatcher, drain, coordinator and projection, reaching the shared stores through its own
/// <see cref="ProcessGate"/>, so that it can be killed at any write of the case's <see cref="FaultPlan"/>.</summary>
public sealed class DurableRig(DurableBackend backend, FaultPlan? plan = null) : IAsyncDisposable
{
    private readonly List<DurableProcess> _processes = [];
    private readonly Lock _lock = new();

    public DurableBackend Backend { get; } = backend;

    public FaultPlan Plan { get; } = plan ?? new FaultPlan();

    public IReadOnlyList<DurableProcess> Processes
    {
        get
        {
            lock (_lock)
            {
                return [.. _processes];
            }
        }
    }

    /// <summary>The processes that are alive.</summary>
    public IReadOnlyList<DurableProcess> Live => [.. Processes.Where(p => !p.Gate.IsDead && !p.Stopped)];

    /// <summary>Starts a process over the backend.</summary>
    public async Task<DurableProcess> StartAsync(string name, Action<DurableProcessOptions>? configure = null)
    {
        var options = new DurableProcessOptions();
        configure?.Invoke(options);
        var gate = new ProcessGate(name);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = "Test" });
        builder.Logging.ClearProviders();
        if (options.Logs is { } logs)
        {
            builder.Logging.AddProvider(logs);
        }

        var services = builder.Services;
        services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30));
        var agents = services.AddPrismAgents(o => options.Agents?.Invoke(o));
        Backend.ConfigureAgents(agents, gate, Plan);
        options.AgentsBuilder?.Invoke(agents, gate);
        agents.UsePrismWorkflowHost(host =>
        {
            host.ConfigureServices(s => Backend.ConfigureWorkflow(s, gate, Plan)).RunBackgroundServices(options.Role).ConfigureWorkflow(o =>
            {
                o.ReplicaId = name;
                o.Lease.DurationSeconds = options.LeaseSeconds;
                o.Lease.RenewalSeconds = 1;
                o.Retry.BackoffBaseSeconds = 0.05;
                o.Retry.BackoffCapSeconds = 0.2;
                o.Approvals.PolicyCacheSeconds = 0;
                o.Approvals.SweepIntervalSeconds = 1;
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

        options.Services?.Invoke(services, gate);
        var built = builder.Build();
        await built.StartAsync();
        var process = new DurableProcess(name, built, gate);
        lock (_lock)
        {
            _processes.Add(process);
        }

        return process;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var process in Enumerable.Reverse(Processes))
        {
            await process.DisposeAsync();
        }

        await Backend.DisposeAsync();
    }
}

/// <summary>What a process of a rig runs.</summary>
public sealed class DurableProcessOptions
{
    public RunHostRole Role { get; set; } = RunHostRole.All;

    public IRunStepper? Stepper { get; set; }

    public int LeaseSeconds { get; set; } = 2;

    public TimeSpan DrainGrace { get; set; } = TimeSpan.FromSeconds(2);

    public Action<PrismAgentsOptions>? Agents { get; set; }

    /// <summary>The agents and tools of the process; the gate is the process's, for a tool or a model that a dead process must not reach.</summary>
    public Action<PrismAgentsBuilder, ProcessGate>? AgentsBuilder { get; set; }

    public Action<PrismWorkflowHostBuilder>? Workflow { get; set; }

    public Action<IServiceCollection, ProcessGate>? Services { get; set; }

    public ILoggerProvider? Logs { get; set; }
}

/// <summary>A process of a rig.</summary>
public sealed class DurableProcess(string name, IHost host, ProcessGate gate) : IAsyncDisposable
{
    private int _stopped;

    public string Name { get; } = name;

    public ProcessGate Gate { get; } = gate;

    public bool Stopped => Volatile.Read(ref _stopped) == 1;

    public IServiceProvider Services => host.Services;

    public IRunHost Host => Services.GetRequiredService<IRunHost>();

    public T Get<T>()
        where T : notnull => Services.GetRequiredService<T>();

    /// <summary>A graceful stop: the drain asks every run to yield at its next step boundary.</summary>
    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 0)
        {
            await host.StopAsync();
            host.Dispose();
        }
    }

    /// <summary>The process is killed: it dies at once, writing nothing more, and is torn down without a drain.</summary>
    public async Task KillAsync()
    {
        Gate.Die();
        if (Interlocked.Exchange(ref _stopped, 1) == 0)
        {
            Gate.TearDown();
            using var now = new CancellationTokenSource();
            await now.CancelAsync();
            try
            {
                await host.StopAsync(now.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or ProcessKilledException or AggregateException or InvalidOperationException)
            {
            }

            host.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (Gate.IsDead)
            {
                await KillAsync();
            }
            else
            {
                await StopAsync();
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or ProcessKilledException or AggregateException)
        {
        }
    }
}
