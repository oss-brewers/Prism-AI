using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.Queue.AzureServiceBus;

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:queue.azure-service-bus</c> and from
/// <c>Prism:Rag:Plugins:JobQueue:Options</c> and <c>Prism:Rag:Plugins:EventBus:Options</c>. Either a connection string or
/// the namespace under a managed identity, which needs the Azure Service Bus Data Owner role to make the topics and
/// subscriptions.
/// </summary>
public sealed class ServiceBusQueueOptions
{
    /// <summary>A connection string of the namespace. <see cref="ConnectionStringFile"/> is preferred, so that the key is not in the environment.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>A file that holds the connection string, such as a mounted secret.</summary>
    public string? ConnectionStringFile { get; set; }

    /// <summary>
    /// The connection string of the namespace's management endpoint, when it differs from <see cref="ConnectionString"/>,
    /// as it does for the local emulator.
    /// </summary>
    public string? AdministrationConnectionString { get; set; }

    /// <summary>The namespace, such as <c>prismrag.servicebus.windows.net</c>, reached with the host's identity when no connection string is given.</summary>
    public string? FullyQualifiedNamespace { get; set; }

    /// <summary>The client id of a user-assigned managed identity. Empty for the system-assigned one or the environment's.</summary>
    public string? ManagedIdentityClientId { get; set; }

    /// <summary>What the names of the plugin's topics begin with, so that one namespace can serve several deployments.</summary>
    [Required]
    [RegularExpression("^[A-Za-z0-9_-]{1,40}$")]
    public string Prefix { get; set; } = "prismrag";

    /// <summary>How long a worker waits for a signal before it looks for work anyway.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a subscription's handler holds an event before the service gives it to another; at most five minutes, renewed while the handler runs.</summary>
    public TimeSpan EventVisibilityTimeout { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The wait after an event's first failed delivery; it doubles with every further one.</summary>
    public TimeSpan EventRetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait between deliveries of an event.</summary>
    public TimeSpan EventMaximumRetryDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>After this many deliveries to a subscription, the service sets an event aside in its dead-letter queue. The local emulator takes at most ten.</summary>
    [Range(1, 2000)]
    public int EventMaximumDeliveries { get; set; } = 20;

    /// <summary>How long a subscription that no host reads from is kept before the service removes it; at least five minutes.</summary>
    public TimeSpan SubscriptionInactivity { get; set; } = TimeSpan.FromDays(1);

    /// <summary>How many events one handler of a subscription handles at once.</summary>
    [Range(1, 100)]
    public int ConcurrentHandlers { get; set; } = 4;
}
