using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.Queue.Postgres;

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:queue.postgres</c> and the <c>Options</c>
/// of the job queue, event bus and lease ports.
/// </summary>
public sealed class QueuePostgresOptions
{
    /// <summary>
    /// The database: the platform's own, whose migrator created the plugin's tables. The login needs only to read
    /// and write rows, as the application role <c>prism_rag_app</c> can.
    /// </summary>
    [Required]
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>How long a worker or a subscription waits for a notification before it looks anyway.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How many leases a job may have. A job whose lease runs out on the last one, because the workers holding it
    /// kept dying, is set aside by the reaper. A worker gives up earlier by its own retry policy.
    /// </summary>
    [Range(1, 1000)]
    public int MaximumLeases { get; set; } = 10;

    /// <summary>How often the reaper returns expired leases, sets aside exhausted jobs and removes delivered events.</summary>
    public TimeSpan ReaperInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a subscription's handler holds an event before another handler may take it.</summary>
    public TimeSpan EventVisibilityTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The wait after an event's first failed delivery; it doubles with every further one.</summary>
    public TimeSpan EventRetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait between deliveries of an event.</summary>
    public TimeSpan EventMaximumRetryDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>After this many failed deliveries to a subscription, the event is set aside for it.</summary>
    [Range(1, 1000)]
    public int EventMaximumDeliveries { get; set; } = 20;

    /// <summary>How long an event delivered to every subscription is kept, for diagnosis.</summary>
    public TimeSpan EventRetention { get; set; } = TimeSpan.FromHours(1);
}
