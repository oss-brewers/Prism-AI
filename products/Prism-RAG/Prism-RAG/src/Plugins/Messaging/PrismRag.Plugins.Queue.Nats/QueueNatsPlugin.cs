using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Queue.Nats;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(QueueNatsPlugin))]

namespace PrismRag.Plugins.Queue.Nats;

/// <summary>
/// The job queue and the event bus on NATS JetStream, under the provider key <c>nats</c> for both ports. The jobs' rows
/// are the PostgreSQL queue's, so the plugin <c>queue.postgres</c> is enabled with it.
/// </summary>
public sealed class QueueNatsPlugin() : PrismRagPluginBase(PluginId, "NATS JetStream job queue and event bus", PortId.JobQueue, PortId.EventBus)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "queue.nats";

    /// <summary>The provider key of both ports, as it is set in <c>Prism:Rag:Plugins:JobQueue:Provider</c> and <c>Prism:Rag:Plugins:EventBus:Provider</c>.</summary>
    public const string ProviderKey = "nats";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(NatsQueueOptions);

    /// <inheritdoc />
    protected override IReadOnlyList<string> RequiresPlugins => ["queue.postgres"];

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<NatsBroker>();
        builder
            .AddJobQueue<NatsJobQueue>(ProviderKey)
            .AddEventBus<NatsEventBus>(ProviderKey)
            .AddHealthCheck<NatsHealthCheck>(NatsHealthCheck.Name);
    }
}

/// <summary>Healthy while the server answers and the plugin's streams are in place.</summary>
internal sealed class NatsHealthCheck(NatsBroker broker) : IHealthCheck
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "queue.nats";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var connection = await broker.ConnectionAsync(cancellationToken).ConfigureAwait(false);
            var latency = await connection.PingAsync(cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy($"NATS answered in {latency.TotalMilliseconds:0} ms.");
        }
        catch (Exception exception) when (exception is NATS.Client.Core.NatsException or NATS.Client.JetStream.NatsJSException or TimeoutException or OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy($"NATS cannot be reached: {exception.Message}");
        }
    }
}
