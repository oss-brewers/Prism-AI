using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.Queue.Nats;

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:queue.nats</c> and from
/// <c>Prism:Rag:Plugins:JobQueue:Options</c> and <c>Prism:Rag:Plugins:EventBus:Options</c>.
/// </summary>
public sealed class NatsQueueOptions
{
    /// <summary>The server, such as <c>nats://nats:4222</c>.</summary>
    [Required]
    public Uri Url { get; set; } = new("nats://localhost:4222");

    /// <summary>A user name, with <see cref="PasswordFile"/>.</summary>
    public string? Username { get; set; }

    /// <summary>A file that holds the user's password, such as a mounted secret.</summary>
    public string? PasswordFile { get; set; }

    /// <summary>A NATS credentials file (a user JWT and its key), instead of a user name and password.</summary>
    public string? CredentialsFile { get; set; }

    /// <summary>
    /// What the plugin's subjects begin with, and, in capitals, its streams' names, so that one server can serve
    /// several deployments: <c>prismrag</c> gives the subjects <c>prismrag.jobs.…</c> and <c>prismrag.events</c> and the
    /// streams <c>PRISM_RAG_JOBS</c> and <c>PRISM_RAG_EVENTS</c>.
    /// </summary>
    [Required]
    [RegularExpression("^[A-Za-z0-9_-]+$")]
    public string Prefix { get; set; } = "prismrag";

    /// <summary>How long a worker waits for a signal before it looks for work anyway.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a connection to the server may take to open; a busy host's first connection can take seconds.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How long the server waits to hear from the host that holds an event before it gives the event to another host. A
    /// host whose handler is still at work says so at a third of this, so this bounds only how long an event waits on a
    /// host that stopped answering (a crash, a network partition), not how long a handler may run.
    /// </summary>
    public TimeSpan EventVisibilityTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The wait after an event's first failed delivery; it doubles with every further one.</summary>
    public TimeSpan EventRetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait between deliveries of an event.</summary>
    public TimeSpan EventMaximumRetryDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>After this many deliveries to a subscription, an event is given up for it.</summary>
    [Range(1, 1000)]
    public int EventMaximumDeliveries { get; set; } = 20;

    /// <summary>How long an event waits for its subscriptions, at most.</summary>
    public TimeSpan EventRetention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>How long a subscription that no host reads from is kept before the server removes it.</summary>
    public TimeSpan SubscriptionInactivity { get; set; } = TimeSpan.FromDays(1);

    /// <summary>The replicas of each stream, in a cluster.</summary>
    [Range(1, 5)]
    public int Replicas { get; set; } = 1;
}
