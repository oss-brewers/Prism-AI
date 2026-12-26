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
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Adapters;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Composition;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Host;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;

[assembly: PrismRagPlugin(typeof(PrismWorkflowPlugin))]

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Composition;

/// <summary>
/// Prism Workflow as the workflow host, under the provider key <c>prismworkflow</c> (ADR-028, WP-6.18). Prism Workflow's runtime is
/// built only when the setting <c>Prism:Rag:Plugins:WorkflowHost:Provider</c> selects it, in a container of its own,
/// without its HTTP interface unless <see cref="PrismWorkflowHostOptions.InstanceInterface"/> maps it read only (<see cref="PrismWorkflowInstanceInterface"/>); its dispatcher and approval sweeper run only on hosts with the <c>runs</c> role. Its
/// stores are in the schema <c>prism_workflow</c> of the platform's database, and it uses the platform's checkpoint store.
/// </summary>
public sealed class PrismWorkflowPlugin() : PrismRagPluginBase(PluginId, "Prism Workflow host", PortId.WorkflowHost, PortId.ProtocolAdapter)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "workflowhost.prismworkflow";

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:WorkflowHost:Provider</c>.</summary>
    public const string ProviderKey = "prismworkflow";

    /// <inheritdoc />
    protected override string? License => "MIT";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(PrismWorkflowHostOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddSingleton(CreateRuntime);
        builder.Services.AddHostedService<PrismWorkflowRuntimeService>();
        builder.AddWorkflowHost<PrismWorkflowHost>(ProviderKey);

        // Prism Workflow's instance interface, mapped only when it is switched on and Prism Workflow is the selected host.
        builder.Services.AddEndpointModule<PrismWorkflowInstanceInterface>();
    }

    // The replica's runtime over what the platform registered; built when the host is first resolved.
    internal static PrismWorkflowRuntime CreateRuntime(IServiceProvider services)
    {
        var options = services.GetService<PrismWorkflowHostOptions>() ?? new PrismWorkflowHostOptions();
        var persistence = services.GetService<PersistenceOptions>();
        var connectionString = string.IsNullOrWhiteSpace(options.ConnectionString) ? persistence?.ConnectionString : options.ConnectionString;
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("The Prism Workflow host needs a database: set Prism:Rag:Plugins:WorkflowHost:Options:ConnectionString, or the platform's connection string.");
        }

        var clock = services.GetRequiredService<TimeProvider>();
        var logging = services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;
        var replica = options.Replica ?? $"{Environment.MachineName}-{Environment.ProcessId}";
        var bus = services.GetService<IEventBus>();
        return PrismWorkflowRuntime.Create(new PrismWorkflowRuntimeParts
        {
            Options = options.Replica is null ? CopyWithReplica(options, replica) : options,
            Database = new PrismWorkflowDatabase(new PrismWorkflowDatabaseOptions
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

    private static PrismWorkflowHostOptions CopyWithReplica(PrismWorkflowHostOptions options, string replica) => new()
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
/// Starts the Prism Workflow runtime's background services with the process, and stops them — handing back the replica's
/// leases — when it is asked to stop. It does nothing when another workflow host is selected.
/// </summary>
internal sealed class PrismWorkflowRuntimeService(IServiceProvider services) : IHostedService
{
    private PrismWorkflowHost? Host => services.GetService<IWorkflowHost>() as PrismWorkflowHost;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (Host is { } host)
        {
            // A host does not start against a schema older than its own.
            await PrismWorkflowSchemaCheck.EnsureCurrentAsync(host.Runtime.Parts.Database, cancellationToken).ConfigureAwait(false);
            await host.Runtime.StartAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Host?.Runtime.StopAsync(cancellationToken) ?? Task.CompletedTask;
}
