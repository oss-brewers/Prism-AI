using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Queue.RabbitMq;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(QueueRabbitMqPlugin))]

namespace PrismRag.Plugins.Queue.RabbitMq;

/// <summary>
/// The job queue and the event bus on RabbitMQ, under the provider key <c>rabbitmq</c> for both ports. The jobs' rows
/// are the PostgreSQL queue's, so the plugin <c>queue.postgres</c> is enabled with it.
/// </summary>
public sealed class QueueRabbitMqPlugin() : PrismRagPluginBase(PluginId, "RabbitMQ job queue and event bus", PortId.JobQueue, PortId.EventBus)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "queue.rabbitmq";

    /// <summary>The provider key of both ports.</summary>
    public const string ProviderKey = "rabbitmq";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(RabbitMqQueueOptions);

    /// <inheritdoc />
    protected override IReadOnlyList<string> RequiresPlugins => ["queue.postgres"];

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<RabbitMqBroker>();
        builder
            .AddJobQueue<RabbitMqJobQueue>(ProviderKey)
            .AddEventBus<RabbitMqEventBus>(ProviderKey)
            .AddHealthCheck<RabbitMqHealthCheck>(RabbitMqHealthCheck.Name);
    }
}

/// <summary>Healthy while the broker's connection is open.</summary>
internal sealed class RabbitMqHealthCheck(RabbitMqBroker broker) : IHealthCheck
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "queue.rabbitmq";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var connection = await broker.ConnectionAsync(cancellationToken).ConfigureAwait(false);
            return connection.IsOpen
                ? HealthCheckResult.Healthy("The connection to RabbitMQ is open.")
                : HealthCheckResult.Unhealthy($"The connection to RabbitMQ is closed: {connection.CloseReason?.ReplyText}");
        }
        catch (Exception exception) when (exception is RabbitMQ.Client.Exceptions.RabbitMQClientException or RabbitMQ.Client.Exceptions.BrokerUnreachableException or IOException or TimeoutException or OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy($"RabbitMQ cannot be reached: {exception.Message}");
        }
    }
}
