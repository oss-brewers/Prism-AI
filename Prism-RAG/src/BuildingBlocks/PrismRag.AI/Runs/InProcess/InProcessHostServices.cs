using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Plugins;
using PrismRag.Infrastructure.Persistence;

[assembly: PrismRagPlugin(typeof(PrismRag.AI.Runs.InProcess.InProcessWorkflowHostPlugin))]

namespace PrismRag.AI.Runs.InProcess;

/// <summary>
/// Listens on <see cref="RunChannel.Name"/> and hands what the replicas say to the host of this process: stored events
/// wake observers, a cancel stops a run held here, a detached run makes a replica with the <c>runs</c> role look for
/// work. It does nothing when another workflow host is selected.
/// </summary>
internal sealed partial class RunNotificationListener(IServiceProvider services, TimeProvider clock, ILogger<RunNotificationListener> logger) : BackgroundService
{
    private readonly TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completed once the listener is listening.</summary>
    public Task Listening => _listening.Task;

    /// <summary>The host the notifications are for; set when the listener is made outside a container.</summary>
    public InProcessWorkflowHost? Host { get; init; }

    /// <summary>The connection string; read from the persistence options unless set.</summary>
    public string? ConnectionString { get; init; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var host = Host ?? services.GetService<IWorkflowHost>() as InProcessWorkflowHost;
        var connectionString = ConnectionString ?? services.GetService<PersistenceOptions>()?.ConnectionString;
        if (host is null || connectionString is null)
        {
            _listening.TrySetResult();
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var connection = new NpgsqlConnection(connectionString);
                await using (connection.ConfigureAwait(false))
                {
                    connection.Notification += (_, notification) => host.OnNotification(notification.Payload);
                    await connection.OpenAsync(stoppingToken).ConfigureAwait(false);
                    var listen = new NpgsqlCommand($"LISTEN {RunChannel.Name}", connection);
                    await using (listen.ConfigureAwait(false))
                    {
                        await listen.ExecuteNonQueryAsync(stoppingToken).ConfigureAwait(false);
                    }

                    _listening.TrySetResult();

                    // Whatever was said while the listener was away: a look for work catches up on detached runs.
                    host.OnNotification(RunChannel.Pending);
                    while (!stoppingToken.IsCancellationRequested)
                    {
                        await connection.WaitAsync(stoppingToken).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or TimeoutException)
            {
                LogLost(logger, exception);
                await Task.Delay(TimeSpan.FromSeconds(5), clock, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The run notification listener lost its connection; it reconnects, and observers read at their interval meanwhile")]
    private static partial void LogLost(ILogger logger, Exception exception);
}

/// <summary>
/// On a host with the <c>runs</c> role, looks for detached runs and for runs whose lease ran out at half the lease
/// duration, on the host's clock, and has the built-in host take them (design document 04, section 6.4). It does
/// nothing on other hosts, or when another workflow host is selected.
/// </summary>
internal sealed partial class RunRecoveryService(IServiceProvider services, TimeProvider clock, ILogger<RunRecoveryService> logger) : BackgroundService
{
    /// <summary>The host it works for; set when the service is made outside a container.</summary>
    public InProcessWorkflowHost? Host { get; init; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if ((Host ?? services.GetService<IWorkflowHost>() as InProcessWorkflowHost) is not { RunsRole: true } host)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(host.LeaseDuration / 2, clock, stoppingToken).ConfigureAwait(false);
            try
            {
                await host.SweepAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or TimeoutException)
            {
                LogFailed(logger, exception);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A look for runs to take over failed; the next one tries again")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

/// <summary>
/// Stops the built-in host's replica when its process is asked to stop, before the process's services are disposed: the
/// replica's executions rest at their last checkpoint and their runs are handed over (<see cref="InProcessWorkflowHost.StopAsync"/>).
/// Registered before the listener and the recovery service, it is stopped after them. It does nothing when another
/// workflow host is selected.
/// </summary>
internal sealed class WorkflowHostStopper(IServiceProvider services) : IHostedService
{
    /// <summary>The host it stops; set when the service is made outside a container.</summary>
    public InProcessWorkflowHost? Host { get; init; }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) =>
        (Host ?? services.GetService<IWorkflowHost>() as InProcessWorkflowHost)?.StopAsync(cancellationToken) ?? Task.CompletedTask;
}

/// <summary>
/// The built-in workflow host, provider key <c>inprocess</c> (ADR-028). It is part of the AI runtime, which references
/// no plugin SDK, so it states its manifest itself.
/// </summary>
public sealed class InProcessWorkflowHostPlugin : IPrismRagPlugin
{
    /// <summary>The plugin's id.</summary>
    public const string PluginId = "workflowhost.inprocess";

    /// <summary>The provider key.</summary>
    public const string ProviderKey = "inprocess";

    /// <inheritdoc />
    public PluginManifest Manifest { get; } = new()
    {
        Id = PluginId,
        DisplayName = "Built-in workflow host",
        Version = typeof(InProcessWorkflowHostPlugin).Assembly.GetName().Version ?? new Version(0, 1, 0),
        ContractVersion = ContractVersion.Current,
        Implements = [PortId.WorkflowHost],
        OptionsType = typeof(InProcessWorkflowHostOptions),
    };

    /// <inheritdoc />
    public void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<RunSignals>();
        builder.Services.AddHostedService<WorkflowHostStopper>();
        builder.Services.AddHostedService<RunNotificationListener>();
        builder.Services.AddHostedService<RunRecoveryService>();
        builder.AddWorkflowHost<InProcessWorkflowHost>(ProviderKey);
    }
}
