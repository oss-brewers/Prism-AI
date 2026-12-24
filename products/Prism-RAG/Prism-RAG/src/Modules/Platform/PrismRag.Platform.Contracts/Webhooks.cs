namespace PrismRag.Platform.Contracts;

/// <summary>The events a webhook subscription can choose (FR-API-040; product document 05, section 8).</summary>
public static class WebhookEventTypes
{
    /// <summary>A document's ingestion succeeded.</summary>
    public const string DocumentIngested = "document.ingested";

    /// <summary>A document's ingestion failed.</summary>
    public const string DocumentFailed = "document.failed";

    /// <summary>A dataset was deleted.</summary>
    public const string DatasetDeleted = "dataset.deleted";

    /// <summary>A sync of a data source's link succeeded.</summary>
    public const string SyncCompleted = "sync.completed";

    /// <summary>A sync of a data source's link failed.</summary>
    public const string SyncFailed = "sync.failed";

    /// <summary>A run of an agent or workflow completed.</summary>
    public const string RunCompleted = "run.completed";

    /// <summary>A run of an agent or workflow failed.</summary>
    public const string RunFailed = "run.failed";

    /// <summary>A run of an agent or workflow waits for input or approval.</summary>
    public const string RunSuspended = "run.suspended";

    /// <summary>Feedback was given on an answer.</summary>
    public const string MessageFeedback = "message.feedback";

    /// <summary>Every event a subscription can choose.</summary>
    public static IReadOnlyList<string> All { get; } = [DocumentIngested, DocumentFailed, DatasetDeleted, SyncCompleted, SyncFailed, RunCompleted, RunFailed, RunSuspended, MessageFeedback];
}

/// <summary>The error codes of webhook subscriptions.</summary>
public static class WebhookErrors
{
    /// <summary>No such subscription, or delivery, in the workspace.</summary>
    public const string NotFound = "webhook.not_found";

    /// <summary>A subscription that is not valid.</summary>
    public const string Invalid = "webhook.invalid";
}

/// <summary>A new subscription, or a change to one.</summary>
/// <param name="Name">Its name, at most 128 characters.</param>
/// <param name="Address">The address deliveries are posted to: an <c>https</c> address, or <c>http</c> where the deployment allows it.</param>
/// <param name="Events">The events it receives, among <see cref="WebhookEventTypes.All"/>.</param>
public sealed record WebhookSubscriptionRequest(string Name, string Address, IReadOnlyList<string> Events)
{
    /// <summary>Whether deliveries are made; on when left out.</summary>
    public bool? Enabled { get; init; }
}

/// <summary>A subscription; its signing secret is shown once, when it is made.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Address">Where deliveries go.</param>
/// <param name="Events">The events it receives.</param>
/// <param name="Enabled">Whether deliveries are made.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record WebhookSubscriptionDto(Guid Id, string Name, string Address, IReadOnlyList<string> Events, bool Enabled, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>A subscription just made, with the secret its deliveries are signed with, shown this once.</summary>
/// <param name="Subscription">The subscription.</param>
/// <param name="Secret">The signing secret.</param>
public sealed record CreatedWebhookSubscriptionDto(WebhookSubscriptionDto Subscription, string Secret);

/// <summary>A delivery of an event to a subscription, and how it went.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Subscription">The subscription.</param>
/// <param name="EventId">The event's id, the same for every subscription and every attempt.</param>
/// <param name="EventType">The event's type.</param>
/// <param name="Status"><c>pending</c>, <c>succeeded</c> or <c>failed</c>.</param>
/// <param name="Attempts">How many attempts were made.</param>
/// <param name="CreatedAt">When the event was delivered first.</param>
public sealed record WebhookDeliveryDto(Guid Id, Guid Subscription, string EventId, string EventType, string Status, int Attempts, DateTimeOffset CreatedAt)
{
    /// <summary>The HTTP status of the last attempt, if it was answered.</summary>
    public int? LastStatusCode { get; init; }

    /// <summary>Why the last attempt failed, if it did.</summary>
    public string? LastError { get; init; }

    /// <summary>When the next attempt is made, while it is pending.</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }

    /// <summary>When it succeeded.</summary>
    public DateTimeOffset? DeliveredAt { get; init; }
}
