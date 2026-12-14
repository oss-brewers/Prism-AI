using System.Text.Json;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Plugins;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.WorkflowHost.Flowline.Adapters;
using PrismRag.Plugins.WorkflowHost.Flowline.Composition;
using PrismRag.Plugins.WorkflowHost.Flowline.Host;
using PrismRag.Plugins.WorkflowHost.Flowline.Stores;

[assembly: PrismRagPlugin(typeof(FlowlinePlugin))]

namespace PrismRag.Plugins.WorkflowHost.Flowline.Composition;

/// <summary>
/// Prism Flowline as the workflow host, under the provider key <c>flowline</c> (ADR-028, WP-6.18). Flowline's runtime is
/// built only when the setting <c>PrismRag:Plugins:WorkflowHost:Provider</c> selects it, in a container of its own,
/// without its HTTP interface unless <see cref="FlowlineHostOptions.InstanceInterface"/> maps it read only (<see cref="FlowlineInstanceInterface"/>); its dispatcher and approval sweeper run only on hosts with the <c>runs</c> role. Its
/// stores are in the schema <c>flowline</c> of the platform's database, and it uses the platform's checkpoint store.
/// </summary>
public sealed class FlowlinePlugin() : PrismRagPluginBase(PluginId, "Prism Flowline workflow host", PortId.WorkflowHost, PortId.ProtocolAdapter)
{
    /// <summary>The id of the plugin, as it is listed in <c>PrismRag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "workflowhost.flowline";

    /// <summary>The provider key, as it is set in <c>PrismRag:Plugins:WorkflowHost:Provider</c>.</summary>
    public const string ProviderKey = "flowline";

    /// <inheritdoc />
    protected override string? License => "MIT";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(FlowlineHostOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddSingleton(CreateRuntime);
        builder.Services.AddHostedService<FlowlineRuntimeService>();
        builder.AddWorkflowHost<FlowlineWorkflowHost>(ProviderKey);

        // Flowline's instance interface, mapped only when it is switched on and Flowline is the selected host.
        builder.Services.AddEndpointModule<FlowlineInstanceInterface>();
    }

    // The replica's runtime over what the platform registered; built when the host is first resolved.
    internal static FlowlineRuntime CreateRuntime(IServiceProvider services)
    {
        var options = services.GetService<FlowlineHostOptions>() ?? new FlowlineHostOptions();
        var persistence = services.GetService<PersistenceOptions>();
        var connectionString = string.IsNullOrWhiteSpace(options.ConnectionString) ? persistence?.ConnectionString : options.ConnectionString;
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("The Flowline workflow host needs a database: set PrismRag:Plugins:WorkflowHost:Options:ConnectionString, or the platform's connection string.");
        }

        var clock = services.GetRequiredService<TimeProvider>();
        var logging = services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;
        var replica = options.Replica ?? $"{Environment.MachineName}-{Environment.ProcessId}";
        var bus = services.GetService<IEventBus>();
        return FlowlineRuntime.Create(new FlowlineRuntimeParts
        {
            Options = options.Replica is null ? CopyWithReplica(options, replica) : options,
            Database = new FlowlineDatabase(new FlowlineDatabaseOptions
            {
                ConnectionString = connectionString,
                ApplicationRole = string.IsNullOrWhiteSpace(options.ApplicationRole) ? persistence?.ApplicationRole : options.ApplicationRole,
            }),
            Workflows = services.GetRequiredService<IWorkflowSource>(),
            Checkpoints = services.GetRequiredService<ICheckpointStore<JsonElement>>(),
            Observer = services.GetService<IHostRunObserver>(),
            Control = bus is null ? null : new EventBusControlChannel(bus, replica, clock),
            EnterWorkspace = workspace => WorkspaceScope.Begin(workspace),
            RunsRole = services.GetService<RoleGate>()?.IsEnabled(HostRoles.Runs) ?? false,
            Clock = clock,
            Logging = logging,
        });
    }

    private static FlowlineHostOptions CopyWithReplica(FlowlineHostOptions options, string replica) => new()
    {
        ConnectionString = options.ConnectionString,
        ApplicationRole = options.ApplicationRole,
        Replica = replica,
        LeaseDuration = options.LeaseDuration,
        MaximumConcurrentRuns = options.MaximumConcurrentRuns,
        ClaimBatchSize = options.ClaimBatchSize,
        ApprovalSweepInterval = options.ApprovalSweepInterval,
        ObserveInterval = options.ObserveInterval,
        InstanceInterface = options.InstanceInterface,
    };
}

/// <summary>
/// Starts the Flowline runtime's background services with the process, and stops them — handing back the replica's
/// leases — when it is asked to stop. It does nothing when another workflow host is selected.
/// </summary>
internal sealed class FlowlineRuntimeService(IServiceProvider services) : IHostedService
{
    private FlowlineWorkflowHost? Host => services.GetService<IWorkflowHost>() as FlowlineWorkflowHost;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (Host is { } host)
        {
            // A host does not start against a schema older than its own.
            await FlowlineSchemaCheck.EnsureCurrentAsync(host.Runtime.Parts.Database, cancellationToken).ConfigureAwait(false);
            await host.Runtime.StartAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Host?.Runtime.StopAsync(cancellationToken) ?? Task.CompletedTask;
}
