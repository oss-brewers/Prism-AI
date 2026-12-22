using PrismRag.Infrastructure.Tenancy;
using PrismRag.Platform.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Domain;

/// <summary>The states of a delivery.</summary>
internal static class DeliveryStatuses
{
    public const string Pending = "pending";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
}

/// <summary>
/// A workspace's subscription to events (FR-API-040): where deliveries are posted, which events it receives, and the
/// reference to the secret its deliveries are signed with.
/// </summary>
internal sealed class WebhookSubscription : IWorkspaceOwned
{
    public const int MaximumNameLength = 128;

    public const int MaximumUrlLength = 2000;

    public Guid Id { get; set; }

    public WorkspaceId WorkspaceId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    public List<string> Events { get; set; } = [];

    public string SecretRef { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public UserId CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    /// The request's name, address and events, or why they are not valid: an absolute <c>https</c> address (or
    /// <c>http</c> where the deployment allows private networks), not one on this host's private networks, and events
    /// among those known.
    /// </summary>
    public static Result Check(WebhookSubscriptionRequest request, bool allowPrivate)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new List<KeyValuePair<string, string>>();
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > MaximumNameLength)
        {
            errors.Add(new("name", $"Give a name of at most {MaximumNameLength} characters."));
        }

        if (!Uri.TryCreate(request.Address?.Trim(), UriKind.Absolute, out var url) || url.OriginalString.Length > MaximumUrlLength
            || !(url.Scheme == Uri.UriSchemeHttps || (allowPrivate && url.Scheme == Uri.UriSchemeHttp)))
        {
            errors.Add(new("address", "Give an https address."));
        }
        else if (!allowPrivate && (url.IsLoopback || (System.Net.IPAddress.TryParse(url.DnsSafeHost, out var address) && PrismRag.Infrastructure.Resilience.SsrfGuard.IsPrivate(address))))
        {
            errors.Add(new("address", "The address is on a private network, which webhooks may not reach."));
        }

        if (request.Events is not { Count: > 0 } events || events.Any(type => !WebhookEventTypes.All.Contains(type, StringComparer.Ordinal)))
        {
            errors.Add(new("events", $"Choose at least one of the events {string.Join(", ", WebhookEventTypes.All)}."));
        }

        return errors.Count == 0 ? Result.Success() : new ValidationError(errors, WebhookErrors.Invalid);
    }

    public void Apply(WebhookSubscriptionRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        Name = request.Name.Trim();
        Url = request.Address.Trim();
        Events = [.. request.Events.Distinct(StringComparer.Ordinal)];
        Enabled = request.Enabled ?? Enabled;
        UpdatedAt = now;
    }

    public WebhookSubscriptionDto ToDto() => new(Id, Name, Url, Events, Enabled, CreatedAt, UpdatedAt);
}

/// <summary>
/// A delivery of one event to one subscription: the body posted, the same for every attempt, and how the attempts went.
/// A failed attempt is made again with a growing wait until <see cref="RetryUntil"/>, 24 hours after the event.
/// </summary>
internal sealed class WebhookDelivery : IWorkspaceOwned
{
    /// <summary>How long a delivery is tried for.</summary>
    public static readonly TimeSpan RetryWindow = TimeSpan.FromHours(24);

    /// <summary>The longest wait between two attempts.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromHours(1);

    public Guid Id { get; set; }

    public WorkspaceId WorkspaceId { get; set; }

    public Guid SubscriptionId { get; set; }

    public string EventId { get; set; } = string.Empty;

    public string EventType { get; set; } = string.Empty;

    public string Body { get; set; } = "{}";

    public string Status { get; set; } = DeliveryStatuses.Pending;

    public int Attempts { get; set; }

    public int? LastStatusCode { get; set; }

    public string? LastError { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset RetryUntil { get; set; }

    public DateTimeOffset? NextAttemptAt { get; set; }

    public DateTimeOffset? DeliveredAt { get; set; }

    /// <summary>The wait after the attempt given failed: a minute, doubling, at most an hour.</summary>
    public static TimeSpan WaitAfter(int attempt)
    {
        var minutes = Math.Pow(2, Math.Clamp(attempt - 1, 0, 10));
        var wait = TimeSpan.FromMinutes(minutes);
        return wait > LongestWait ? LongestWait : wait;
    }

    public void Succeeded(int status, DateTimeOffset now)
    {
        Attempts++;
        Status = DeliveryStatuses.Succeeded;
        LastStatusCode = status;
        LastError = null;
        NextAttemptAt = null;
        DeliveredAt = now;
    }

    /// <summary>Records a failed attempt; the wait before the next, or null when it is not tried again.</summary>
    public TimeSpan? Failed(int? status, string error, bool retryable, DateTimeOffset now)
    {
        Attempts++;
        LastStatusCode = status;
        LastError = error.Length > 1000 ? error[..1000] : error;
        var wait = WaitAfter(Attempts);
        if (retryable && now + wait <= RetryUntil)
        {
            NextAttemptAt = now + wait;
            return wait;
        }

        Status = DeliveryStatuses.Failed;
        NextAttemptAt = null;
        return null;
    }

    /// <summary>Delivers again: pending once more, tried for another 24 hours.</summary>
    public void Redeliver(DateTimeOffset now)
    {
        Status = DeliveryStatuses.Pending;
        RetryUntil = now + RetryWindow;
        NextAttemptAt = now;
    }

    public WebhookDeliveryDto ToDto() => new(Id, SubscriptionId, EventId, EventType, Status, Attempts, CreatedAt)
    {
        LastStatusCode = LastStatusCode,
        LastError = LastError,
        NextAttemptAt = NextAttemptAt,
        DeliveredAt = DeliveredAt,
    };
}
