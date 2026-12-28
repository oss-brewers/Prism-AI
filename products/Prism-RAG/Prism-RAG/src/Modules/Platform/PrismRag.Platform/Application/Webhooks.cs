using PrismRag.Abstractions.Access;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Platform.Contracts;
using PrismRag.Platform.Domain;
using PrismRag.Platform.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Application;

/// <summary>
/// A workspace's webhook subscriptions (FR-API-040): made with a signing secret shown once and kept in the secret store,
/// changed, deleted with their deliveries, and their deliveries listed and delivered again. Only the workspace's owners
/// and admins reach them, as the routes require.
/// </summary>
internal sealed class WebhookService(PlatformDbContext context, ISecretStore secrets, IJobScheduler jobs, IWorkspaceContext workspace, IOptions<OutboundHttpOptions> outbound, TimeProvider clock)
{
    public static readonly Error NotFound = Error.NotFound(WebhookErrors.NotFound, "There is no such webhook subscription, or delivery, in the workspace.");

    public async Task<IReadOnlyList<WebhookSubscriptionDto>> ListAsync(CancellationToken cancellationToken) =>
        [.. (await context.WebhookSubscriptions.AsNoTracking().OrderBy(subscription => subscription.Name).Take(200).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(subscription => subscription.ToDto())];

    public async Task<Result<WebhookSubscriptionDto>> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await context.WebhookSubscriptions.AsNoTracking().FirstOrDefaultAsync(subscription => subscription.Id == id, cancellationToken).ConfigureAwait(false) is { } found ? found.ToDto() : NotFound;

    public async Task<Result<CreatedWebhookSubscriptionDto>> CreateAsync(WebhookSubscriptionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.Current is not { } current || workspace.User is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "A webhook subscription is made by a user in a workspace.");
        }

        var checkedRequest = WebhookSubscription.Check(request, outbound.Value.AllowPrivateNetworks);
        if (checkedRequest.IsFailure)
        {
            return checkedRequest.Error;
        }

        var now = clock.GetUtcNow();
        var subscription = new WebhookSubscription { Id = IdFactory.System.NewGuid(), TenantId = current, CreatedBy = user, CreatedAt = now };
        subscription.Apply(request, now);
        var secret = RandomNumberGenerator.GetHexString(64, lowercase: true);
        subscription.SecretRef = (await secrets.StoreAsync(SecretScope.ForWorkspace(current), $"webhook/{subscription.Id:N}", secret, cancellationToken).ConfigureAwait(false)).Value;
        context.WebhookSubscriptions.Add(subscription);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new CreatedWebhookSubscriptionDto(subscription.ToDto(), secret);
    }

    public async Task<Result<WebhookSubscriptionDto>> UpdateAsync(Guid id, WebhookSubscriptionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await context.WebhookSubscriptions.FirstOrDefaultAsync(subscription => subscription.Id == id, cancellationToken).ConfigureAwait(false) is not { } subscription)
        {
            return NotFound;
        }

        var checkedRequest = WebhookSubscription.Check(request, outbound.Value.AllowPrivateNetworks);
        if (checkedRequest.IsFailure)
        {
            return checkedRequest.Error;
        }

        subscription.Apply(request, clock.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return subscription.ToDto();
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await context.WebhookSubscriptions.FirstOrDefaultAsync(subscription => subscription.Id == id, cancellationToken).ConfigureAwait(false) is not { } subscription)
        {
            return NotFound;
        }

        await context.WebhookDeliveries.Where(delivery => delivery.SubscriptionId == id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        context.WebhookSubscriptions.Remove(subscription);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await secrets.DeleteAsync(new SecretRef(subscription.SecretRef), cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<Result<IReadOnlyList<WebhookDeliveryDto>>> DeliveriesAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!await context.WebhookSubscriptions.AnyAsync(subscription => subscription.Id == id, cancellationToken).ConfigureAwait(false))
        {
            return NotFound;
        }

        var deliveries = await context.WebhookDeliveries.AsNoTracking().Where(delivery => delivery.SubscriptionId == id)
            .OrderByDescending(delivery => delivery.CreatedAt).ThenByDescending(delivery => delivery.Id).Take(200).ToListAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<WebhookDeliveryDto>>([.. deliveries.Select(delivery => delivery.ToDto())]);
    }

    public async Task<Result<WebhookDeliveryDto>> RedeliverAsync(Guid id, Guid deliveryId, CancellationToken cancellationToken)
    {
        if (await context.WebhookDeliveries.FirstOrDefaultAsync(delivery => delivery.Id == deliveryId && delivery.SubscriptionId == id, cancellationToken).ConfigureAwait(false) is not { } delivery)
        {
            return NotFound;
        }

        delivery.Redeliver(clock.GetUtcNow());
        WebhookDeliveryJob.Schedule(jobs, context, delivery, delay: null);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return delivery.ToDto();
    }
}

/// <summary>An attempt to deliver an event to a subscription, which a worker of the <c>webhooks</c> queue makes.</summary>
internal sealed record WebhookDeliveryJob(TenantId Workspace, Guid Delivery) : IJobPayload<WebhookDeliveryJob>
{
    public const string Queue = "webhooks";

    public static string JobType => "webhooks.deliver";

    public static WebhookDeliveryJob FromEnvelope(JobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new WebhookDeliveryJob(envelope.Workspace.GetValueOrDefault(), Guid.Parse(envelope.Routing["delivery"]));
    }

    /// <summary>Schedules the next attempt of a delivery with the change that asks for it, once per attempt.</summary>
    public static void Schedule(IJobScheduler jobs, PlatformDbContext context, WebhookDelivery delivery, TimeSpan? delay)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(delivery);
        jobs.Schedule(context, new JobEnvelope
        {
            JobId = IdFactory.System.NewGuid().ToString("N"),
            Queue = Queue,
            JobType = JobType,
            Workspace = delivery.TenantId,
            FairShareKey = delivery.TenantId.ToString(),
            Routing = new Dictionary<string, string>(StringComparer.Ordinal) { ["delivery"] = delivery.Id.ToString() },
        }, new EnqueueOptions { DeduplicationKey = $"webhooks.deliver:{delivery.Id:N}:{delivery.Attempts.ToString(CultureInfo.InvariantCulture)}:{delivery.RetryUntil.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}", Delay = delay });
    }
}

/// <summary>
/// Posts a delivery (FR-API-040; product document 05, section 8): its body, the same for every attempt, signed with the
/// subscription's secret: <c>X-PrismRag-Signature: t=&lt;seconds&gt;,v1=&lt;hex HMAC-SHA256 of "t.body"&gt;</c>, with the
/// event's type, id and the delivery's id in headers, through the guarded client. An answer of 2xx delivers it; 5xx,
/// 408, 429 or no answer is tried again with a growing wait for 24 hours; any other answer fails it.
/// </summary>
internal sealed partial class WebhookDeliveryJobHandler(PlatformDbContext context, ISecretStore secrets, IJobScheduler jobs, IGuardedHttpClientFactory clients, TimeProvider clock, ILogger<WebhookDeliveryJobHandler> logger)
    : IJobHandler<WebhookDeliveryJob>
{
    /// <summary>The header of the signature.</summary>
    public const string SignatureHeader = "X-PrismRag-Signature";

    /// <summary>How long an attempt waits for an answer.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>The signature of a body at a time: <c>t=&lt;seconds&gt;,v1=&lt;hex HMAC-SHA256 of "t.body" under the secret&gt;</c>.</summary>
    public static string Signature(string secret, long timestamp, string body)
    {
        var stamp = timestamp.ToString(CultureInfo.InvariantCulture);
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{stamp}.{body}"));
        return $"t={stamp},v1={Convert.ToHexStringLower(mac)}";
    }

    public async Task<JobOutcome> HandleAsync(WebhookDeliveryJob job, JobContext jobContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (await context.WebhookDeliveries.FirstOrDefaultAsync(delivery => delivery.Id == job.Delivery, cancellationToken).ConfigureAwait(false) is not { Status: DeliveryStatuses.Pending } delivery)
        {
            return JobOutcome.Completed;
        }

        var now = clock.GetUtcNow();
        if (await context.WebhookSubscriptions.AsNoTracking().FirstOrDefaultAsync(subscription => subscription.Id == delivery.SubscriptionId, cancellationToken).ConfigureAwait(false) is not { Enabled: true } subscription)
        {
            delivery.Failed(null, "The subscription was turned off or deleted.", retryable: false, now);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return JobOutcome.Completed;
        }

        var secret = await secrets.RevealAsync(new SecretRef(subscription.SecretRef), cancellationToken).ConfigureAwait(false);
        var (status, error, retryable) = await PostAsync(subscription.Url, delivery, secret, now, cancellationToken).ConfigureAwait(false);
        if (error is null)
        {
            delivery.Succeeded(status!.Value, clock.GetUtcNow());
        }
        else if (delivery.Failed(status, error, retryable, clock.GetUtcNow()) is { } wait)
        {
            WebhookDeliveryJob.Schedule(jobs, context, delivery, wait);
            LogRetry(logger, delivery.Id, delivery.Attempts, wait, error);
        }
        else
        {
            LogFailed(logger, delivery.Id, delivery.Attempts, error);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return JobOutcome.Completed;
    }

    // One attempt: the status it was answered with, why it failed (none when it succeeded), and whether to try again.
    private async Task<(int? Status, string? Error, bool Retryable)> PostAsync(string url, WebhookDelivery delivery, string secret, DateTimeOffset now, CancellationToken cancellationToken)
    {
        using var client = clients.CreateClient("webhooks");
        client.Timeout = Timeout;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url, UriKind.Absolute))
        {
            Content = new StringContent(delivery.Body, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation(SignatureHeader, Signature(secret, now.ToUnixTimeSeconds(), delivery.Body));
        request.Headers.TryAddWithoutValidation("X-PrismRag-Event", delivery.EventType);
        request.Headers.TryAddWithoutValidation("X-PrismRag-Event-Id", delivery.EventId);
        request.Headers.TryAddWithoutValidation("X-PrismRag-Delivery", delivery.Id.ToString());
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            var code = (int)response.StatusCode;
            return response.IsSuccessStatusCode
                ? (code, null, false)
                : (code, $"The address answered {code}.", code >= 500 || response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests);
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or TimeoutException && !cancellationToken.IsCancellationRequested)
        {
            return (null, $"The address could not be reached: {failure.Message}", true);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Webhook delivery {Delivery} failed attempt {Attempt}; it is tried again in {Wait}: {Error}")]
    private static partial void LogRetry(ILogger logger, Guid delivery, int attempt, TimeSpan wait, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Webhook delivery {Delivery} failed after {Attempts} attempt(s): {Error}")]
    private static partial void LogFailed(ILogger logger, Guid delivery, int attempts, string error);
}

/// <summary>
/// Turns an event into a delivery to each of the workspace's enabled subscriptions that chose its type, each with the
/// body <c>{ id, type, timestamp, workspaceId, data }</c>, and schedules the first attempt, all in the change the event's
/// consumer saves.
/// </summary>
internal sealed class WebhookPublisher(PlatformDbContext context, IJobScheduler jobs)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>The body of a delivery.</summary>
    public static string Body(string eventId, string type, DateTimeOffset occurredAt, TenantId workspace, object data) =>
        JsonSerializer.Serialize(new { id = eventId, type, timestamp = occurredAt, workspaceId = workspace.ToString(), data }, _json);

    public async Task<int> PublishAsync(TenantId workspace, string type, string eventId, DateTimeOffset occurredAt, object data, CancellationToken cancellationToken)
    {
        var subscriptions = await context.WebhookSubscriptions.AsNoTracking()
            .Where(subscription => subscription.TenantId == workspace && subscription.Enabled && subscription.Events.Contains(type))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var body = Body(eventId, type, occurredAt, workspace, data);
        foreach (var subscription in subscriptions)
        {
            var delivery = new WebhookDelivery
            {
                Id = IdFactory.System.NewGuid(),
                TenantId = workspace,
                SubscriptionId = subscription.Id,
                EventId = eventId,
                EventType = type,
                Body = body,
                CreatedAt = occurredAt,
                RetryUntil = occurredAt + WebhookDelivery.RetryWindow,
                NextAttemptAt = occurredAt,
            };
            context.WebhookDeliveries.Add(delivery);
            WebhookDeliveryJob.Schedule(jobs, context, delivery, delay: null);
        }

        return subscriptions.Count;
    }
}

/// <summary>Turns an integration event of another module into the webhook event it is, if any.</summary>
internal abstract class WebhookEvents<TEvent>(WebhookPublisher publisher) : IIntegrationEventHandler<TEvent>
    where TEvent : IIntegrationEventPayload
{
    public async Task<Result> HandleAsync(TEvent integrationEvent, IntegrationEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        ArgumentNullException.ThrowIfNull(context);
        if (Describe(integrationEvent) is { } described)
        {
            await publisher.PublishAsync(described.Workspace, described.Type, context.MessageId, context.OccurredAt, described.Data, cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }

    /// <summary>The workspace, webhook type and data of the event; null for one no webhook carries.</summary>
    protected abstract (TenantId Workspace, string Type, object Data)? Describe(TEvent integrationEvent);
}

/// <summary>
/// The payloads of the integration events the webhooks deliver, as the Platform module reads them. Platform is shared
/// by every module and references none, so it reads each event by its type name into its own record of the fields it
/// needs; the tests hold each record to the publishing module's contract by a round trip through the outbox's JSON.
/// The run and feedback events left with the agent runtime and the Conversations module (C3.3, C3.6).
/// </summary>
/// <summary><c>ingestion.document_ingested</c>.</summary>
internal sealed record IngestedDocument(TenantId TenantId, DatasetId DatasetId, DocumentId DocumentId, Guid RunId, int Generation) : IIntegrationEventPayload
{
    public static string EventType => "ingestion.document_ingested";
}

/// <summary><c>ingestion.document_failed</c>.</summary>
internal sealed record FailedDocument(TenantId TenantId, DatasetId DatasetId, DocumentId DocumentId, Guid RunId, string? Stage, string? Error) : IIntegrationEventPayload
{
    public static string EventType => "ingestion.document_failed";
}

/// <summary><c>knowledge.dataset_deleted</c>.</summary>
internal sealed record DeletedDataset(DatasetId DatasetId, TenantId TenantId) : IIntegrationEventPayload
{
    public static string EventType => "knowledge.dataset_deleted";
}

/// <summary><c>connectors.sync_completed</c>.</summary>
internal sealed record EndedSync(TenantId Workspace, Guid DataSource, Guid Link, DatasetId Dataset, Guid Run, string Kind, string Status, JsonElement Counters, string? Error) : IIntegrationEventPayload
{
    public static string EventType => "connectors.sync_completed";
}

internal sealed class DocumentIngestedWebhooks(WebhookPublisher publisher) : WebhookEvents<IngestedDocument>(publisher)
{
    public const string Consumer = "platform.webhooks.document_ingested";

    protected override (TenantId, string, object)? Describe(IngestedDocument ingested) =>
        (ingested.TenantId, WebhookEventTypes.DocumentIngested, new { datasetId = ingested.DatasetId.ToString(), documentId = ingested.DocumentId.ToString(), generation = ingested.Generation });
}

internal sealed class DocumentFailedWebhooks(WebhookPublisher publisher) : WebhookEvents<FailedDocument>(publisher)
{
    public const string Consumer = "platform.webhooks.document_failed";

    protected override (TenantId, string, object)? Describe(FailedDocument failed) =>
        (failed.TenantId, WebhookEventTypes.DocumentFailed, new { datasetId = failed.DatasetId.ToString(), documentId = failed.DocumentId.ToString(), stage = failed.Stage, error = failed.Error });
}

internal sealed class DatasetDeletedWebhooks(WebhookPublisher publisher) : WebhookEvents<DeletedDataset>(publisher)
{
    public const string Consumer = "platform.webhooks.dataset_deleted";

    protected override (TenantId, string, object)? Describe(DeletedDataset deleted) =>
        (deleted.TenantId, WebhookEventTypes.DatasetDeleted, new { datasetId = deleted.DatasetId.ToString() });
}

internal sealed class SyncWebhooks(WebhookPublisher publisher) : WebhookEvents<EndedSync>(publisher)
{
    public const string Consumer = "platform.webhooks.sync_completed";

    protected override (TenantId, string, object)? Describe(EndedSync sync) => sync.Status switch
    {
        "succeeded" => (sync.Workspace, WebhookEventTypes.SyncCompleted, Data(sync)),
        "failed" => (sync.Workspace, WebhookEventTypes.SyncFailed, Data(sync)),
        _ => null,
    };

    private static object Data(EndedSync sync) =>
        new { dataSourceId = sync.DataSource, linkId = sync.Link, datasetId = sync.Dataset.ToString(), runId = sync.Run, kind = sync.Kind, counters = sync.Counters, error = sync.Error };
}

/// <summary>
/// The secrets of an erased tenant's webhook subscriptions, deleted from the secret store before their rows go (L09,
/// section 9; C6.5). It runs in the tenant's scope, so the subscriptions read are that tenant's.
/// </summary>
internal sealed class WebhookSecretEraser(PlatformDbContext context, ISecretStore secrets) : ITenantDataEraser
{
    public string Name => "platform.secrets";

    public string Module => "platform";

    public TenantDataStore Store => TenantDataStore.Secrets;

    public async Task<long> EraseAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var references = await context.WebhookSubscriptions.AsNoTracking().Where(subscription => subscription.TenantId == tenant && subscription.SecretRef != string.Empty)
            .Select(subscription => subscription.SecretRef).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var reference in references)
        {
            await secrets.DeleteAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false);
        }

        return references.Count;
    }
}
