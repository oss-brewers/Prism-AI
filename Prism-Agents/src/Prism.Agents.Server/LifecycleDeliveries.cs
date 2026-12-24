using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Audit;
using Prism.Agents.Hosting;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Gateway.Hosting;

namespace Prism.Agents.Server;

/// <summary>Lifecycle deliveries (design 11, section 9; design 03, section 2: "a webhook handler, in the server package"; SYS-FUNC-126): an
/// optional <see cref="IRunLifecycleHandler"/> that posts each lifecycle event of a tenant's runs to the URL the tenant registered in its settings
/// (<see cref="TenantSettings.LifecycleDeliveries"/>), signed, through the guarded HTTP client (SEC-11).</summary>
/// <remarks>
/// <para>A delivery is a <c>POST</c> of <c>application/json</c>: <c>deliveryId</c>, <c>kind</c>, <c>tenant</c>, <c>run</c>, <c>redelivered</c>
/// and <c>event</c>, the run event as the event stream carries it (identifiers and hashes, no content of the run). Its headers are
/// <see cref="DeliveryIdHeader"/>, <see cref="TimestampHeader"/> (seconds since the Unix epoch) and <see cref="SignatureHeader"/>,
/// <c>sha256=</c> and the lowercase hex of the HMAC-SHA256 of <c>&lt;timestamp&gt;.&lt;body&gt;</c> under the tenant's signing secret, which a
/// receiver recomputes (<see cref="Sign"/>) and compares in constant time, rejecting an old timestamp.</para>
/// <para>A delivery is made at least once, in order for a run (the run host's rule for its handlers); a repeat carries the same
/// <c>deliveryId</c>. A receiver that does not answer 2xx, or does not answer within the time limit, fails the delivery, which the run host
/// retries; a run never waits on it beyond that. A destination the outbound guard refuses is not retried: it is audited as
/// <c>outbound.blocked</c> in the tenant's chain. A tenant with no URL, or a URL with no signing secret, is sent nothing.</para>
/// </remarks>
public static class LifecycleDeliveries
{
    /// <summary>The header that carries the delivery's identifier, stable across repeats.</summary>
    public const string DeliveryIdHeader = "Prism-Delivery-Id";

    /// <summary>The header that carries the moment the delivery was signed, in seconds since the Unix epoch.</summary>
    public const string TimestampHeader = "Prism-Timestamp";

    /// <summary>The header that carries the signature: <c>sha256=&lt;hex&gt;</c>.</summary>
    public const string SignatureHeader = "Prism-Signature";

    /// <summary>The purpose of the guarded client, which names it in the guard's records.</summary>
    public const string ClientPurpose = "lifecycle-delivery";

    /// <summary>Adds the handler: every lifecycle event of a run is posted to its tenant's registered URL, if it has one.</summary>
    /// <param name="services">The host's services, with <c>AddPrismAgents</c>.</param>
    /// <param name="timeout">How long a delivery may take before it fails and is retried: ten seconds when null.</param>
    /// <returns>The services.</returns>
    public static IServiceCollection AddPrismAgentsLifecycleDeliveries(this IServiceCollection services, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var limit = timeout ?? TimeSpan.FromSeconds(10);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero, nameof(timeout));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRunLifecycleHandler, LifecycleDeliveryHandler>(sp => new LifecycleDeliveryHandler(sp, limit)));
        return services;
    }

    /// <summary>The signature of a delivery's body, as <see cref="SignatureHeader"/> carries it.</summary>
    /// <param name="secret">The tenant's signing secret.</param>
    /// <param name="timestamp">The value of <see cref="TimestampHeader"/>.</param>
    /// <param name="body">The body, as sent.</param>
    /// <returns><c>sha256=</c> and the lowercase hex of the HMAC-SHA256 of <c>&lt;timestamp&gt;.&lt;body&gt;</c>.</returns>
    public static string Sign(string secret, string timestamp, ReadOnlySpan<byte> body)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);
        ArgumentException.ThrowIfNullOrEmpty(timestamp);
        var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
        var signed = new byte[prefix.Length + body.Length];
        prefix.CopyTo(signed, 0);
        body.CopyTo(signed.AsSpan(prefix.Length));
        return "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed));
    }
}

/// <summary>The handler of <see cref="LifecycleDeliveries"/>.</summary>
internal sealed class LifecycleDeliveryHandler(IServiceProvider services, TimeSpan timeout) : IRunLifecycleHandler
{
    private readonly ILogger _logger = services.GetService<ILoggerFactory>()?.CreateLogger<LifecycleDeliveryHandler>() ?? (ILogger)NullLogger.Instance;
    private readonly TimeProvider _time = services.GetService<TimeProvider>() ?? TimeProvider.System;

    public async ValueTask HandleAsync(RunLifecycleEvent lifecycleEvent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(lifecycleEvent);
        var tenant = lifecycleEvent.Tenant;
        var settings = (await services.GetRequiredService<ITenantStore>().ReadSettingsAsync(tenant, null, ct))?.Settings.LifecycleDeliveries;
        if (settings is not { Url: { } url })
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(settings.SigningSecret))
        {
            _logger.LogWarning("The tenant {Tenant} registered a lifecycle delivery URL with no signing secret; nothing is delivered.", tenant);
            return;
        }

        var secrets = services.GetService<ISecretProvider>() ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid,
            "Lifecycle deliveries are signed with a secret, and no ISecretProvider is registered. Call AddPrismGateway, whose provider reads .NET configuration, or register the host's own."));
        var secret = (await secrets.GetAsync(new SecretReference(settings.SigningSecret), tenant, ct)).Reveal();
        var body = JsonSerializer.SerializeToUtf8Bytes(new Delivery(lifecycleEvent.DeliveryId, lifecycleEvent.Kind, tenant.Value, lifecycleEvent.Run.Value,
            lifecycleEvent.Redelivered, JsonSerializer.SerializeToElement(lifecycleEvent.Event, lifecycleEvent.Event.GetType(), ServerJson.Options)), ServerJson.Options);
        var timestamp = _time.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add(LifecycleDeliveries.DeliveryIdHeader, lifecycleEvent.DeliveryId);
        request.Headers.Add(LifecycleDeliveries.TimestampHeader, timestamp);
        request.Headers.Add(LifecycleDeliveries.SignatureHeader, LifecycleDeliveries.Sign(secret, timestamp, body));

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            var client = services.GetRequiredService<IGuardedHttpClientFactory>().CreateClient(LifecycleDeliveries.ClientPurpose);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                // Retried by the run host; the response's body is the receiver's and is not read.
                throw new HttpRequestException($"The lifecycle delivery {lifecycleEvent.DeliveryId} of the tenant '{tenant}' was answered {(int)response.StatusCode}.",
                    null, response.StatusCode);
            }
        }
        catch (OutboundBlockedException blocked)
        {
            // The guard knows no tenant: its refusal is recorded here, in the tenant's chain, and not retried. No credential is in it.
            _logger.LogWarning("The lifecycle delivery {Delivery} of the tenant {Tenant} was refused by the outbound guard ({Reason}, {Host}).", lifecycleEvent.DeliveryId, tenant,
                blocked.Reason, blocked.Host);
            await RecordBlockedAsync(tenant, blocked);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"The lifecycle delivery {lifecycleEvent.DeliveryId} of the tenant '{tenant}' was not answered within {timeout}.");
        }
    }

    private async Task RecordBlockedAsync(TenantId tenant, OutboundBlockedException blocked)
    {
        if (services.GetService<IAuditWriter>() is not { } audit)
        {
            return;
        }

        await audit.WriteAsync(tenant, new AuditRecordDraft
        {
            ActorKind = AuditActorKinds.System,
            ActorId = LifecycleDeliveries.ClientPurpose,
            Action = AuditActions.OutboundBlocked,
            TargetKind = "lifecycle_delivery",
            TargetId = blocked.Host,
            Outcome = AuditOutcomes.Denied,
            Details = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["host"] = blocked.Host,
                ["reason"] = blocked.Reason.ToString(),
                ["purpose"] = LifecycleDeliveries.ClientPurpose,
            },
            At = _time.GetUtcNow(),
        }, CancellationToken.None);
    }

    private sealed record Delivery(string DeliveryId, RunLifecycleKind Kind, string Tenant, string Run, bool Redelivered, JsonElement Event);
}
