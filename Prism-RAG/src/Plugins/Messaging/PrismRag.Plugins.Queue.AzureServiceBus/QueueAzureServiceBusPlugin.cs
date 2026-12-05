using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Queue.AzureServiceBus;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(QueueAzureServiceBusPlugin))]

namespace PrismRag.Plugins.Queue.AzureServiceBus;

/// <summary>
/// The job queue and the event bus on Azure Service Bus, under the provider key <c>azure-service-bus</c> for both
/// ports. The jobs' rows are the PostgreSQL queue's, so the plugin <c>queue.postgres</c> is enabled with it.
/// </summary>
public sealed class QueueAzureServiceBusPlugin() : PrismRagPluginBase(PluginId, "Azure Service Bus job queue and event bus", PortId.JobQueue, PortId.EventBus)
{
    /// <summary>The id of the plugin, as it is listed in <c>PrismRag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "queue.azure-service-bus";

    /// <summary>The provider key of both ports.</summary>
    public const string ProviderKey = "azure-service-bus";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(ServiceBusQueueOptions);

    /// <inheritdoc />
    protected override IReadOnlyList<string> RequiresPlugins => ["queue.postgres"];

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<ServiceBusBroker>();
        builder
            .AddJobQueue<ServiceBusJobQueue>(ProviderKey)
            .AddEventBus<ServiceBusEventBus>(ProviderKey)
            .AddHealthCheck<ServiceBusHealthCheck>(ServiceBusHealthCheck.Name);
    }
}

/// <summary>Healthy while the events' topic can be reached.</summary>
internal sealed class ServiceBusHealthCheck(ServiceBusBroker broker) : IHealthCheck
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "queue.azure-service-bus";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            return await broker.ProbeAsync(cancellationToken).ConfigureAwait(false)
                ? HealthCheckResult.Healthy("Service Bus can be reached, and the events' topic is there.")
                : HealthCheckResult.Healthy("Service Bus can be reached; the events' topic is made with the first event.");
        }
        catch (Exception exception) when (exception is ServiceBusException or Azure.RequestFailedException or Azure.Identity.AuthenticationFailedException or TimeoutException or OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy($"Service Bus cannot be reached: {exception.Message}");
        }
    }
}
