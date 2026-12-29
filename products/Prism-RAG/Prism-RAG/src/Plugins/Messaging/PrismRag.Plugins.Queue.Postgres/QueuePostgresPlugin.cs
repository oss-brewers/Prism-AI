using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Queue.Postgres;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(QueuePostgresPlugin))]

namespace PrismRag.Plugins.Queue.Postgres;

/// <summary>
/// The job queue, the event bus and the lease provider on PostgreSQL, under the provider key <c>postgres</c> for
/// each of the three ports. The plugin also runs the reaper in every host that enables it.
/// </summary>
public sealed class QueuePostgresPlugin() : PrismRagPluginBase(PluginId, "PostgreSQL queue, event bus and leases", PortId.JobQueue, PortId.EventBus, PortId.Leases)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "queue.postgres";

    /// <summary>The provider key of all three ports, as it is set in <c>Prism:Rag:Plugins:&lt;Port&gt;:Provider</c>.</summary>
    public const string ProviderKey = "postgres";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(QueuePostgresOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddSingleton<QueueDatabase>();
        builder.Services.AddHostedService<LeaseReaper>();
        builder
            .AddJobQueue<PostgresJobQueue>(ProviderKey)
            .AddEventBus<PostgresEventBus>(ProviderKey)
            .AddLeaseProvider<PostgresLeaseProvider>(ProviderKey)
            .AddHealthCheck<QueueDatabaseHealthCheck>(QueueDatabaseHealthCheck.Name);
    }
}
