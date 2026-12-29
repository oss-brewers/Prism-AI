using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.Queue.RabbitMq;

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:queue.rabbitmq</c> and from
/// <c>Prism:Rag:Plugins:JobQueue:Options</c> and <c>Prism:Rag:Plugins:EventBus:Options</c>.
/// </summary>
public sealed class RabbitMqQueueOptions
{
    /// <summary>The broker, such as <c>amqp://prismrag@rabbitmq:5672/</c>, with the virtual host as its path.</summary>
    [Required]
    public Uri Url { get; set; } = new("amqp://localhost:5672/");

    /// <summary>A file that holds the user's password, such as a mounted secret, when the address has none.</summary>
    public string? PasswordFile { get; set; }

    /// <summary>What the names of the plugin's exchanges and queues begin with, so that one broker can serve several deployments.</summary>
    [Required]
    [RegularExpression("^[A-Za-z0-9_-]+$")]
    public string Prefix { get; set; } = "prismrag";

    /// <summary>How long a worker waits for a signal before it looks for work anyway.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The wait after an event's first failed delivery; it doubles with every further one.</summary>
    public TimeSpan EventRetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait between deliveries of an event.</summary>
    public TimeSpan EventMaximumRetryDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>After this many deliveries to a subscription, an event is given up for it.</summary>
    [Range(1, 1000)]
    public int EventMaximumDeliveries { get; set; } = 20;

    /// <summary>How long a subscription that no host reads from is kept before the broker removes its queue.</summary>
    public TimeSpan SubscriptionInactivity { get; set; } = TimeSpan.FromDays(1);

    /// <summary>How many events a host's handler of one subscription holds unacknowledged at once.</summary>
    [Range(1, 1000)]
    public int Prefetch { get; set; } = 16;
}
