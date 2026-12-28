using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Messaging;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Access.Application;

/// <summary>What a validated API key acts as: the parts of its row the principal is made from.</summary>
/// <param name="Id">The key's id.</param>
/// <param name="Prefix">Its prefix, by which a revocation names it.</param>
/// <param name="Tenant">Its tenant.</param>
/// <param name="Subject">The subject who made it, with which it acts.</param>
/// <param name="Role">The role it acts with.</param>
/// <param name="Scopes">Its scopes.</param>
/// <param name="ResourceScope">The resources it is limited to, if it is.</param>
/// <param name="ExpiresAt">When it expires, if it does.</param>
internal sealed record ValidatedKey(Guid Id, string Prefix, TenantId Tenant, string Subject, WorkspaceRole Role, IReadOnlyList<string> Scopes, IReadOnlyList<string>? ResourceScope, DateTimeOffset? ExpiresAt);

/// <summary>The payload of the event that tells every host a key was revoked.</summary>
/// <param name="Prefix">The revoked key's prefix.</param>
internal sealed record ApiKeyRevoked(string Prefix)
{
    /// <summary>The event's type.</summary>
    public const string EventType = "access.api_key.revoked";
}

/// <summary>
/// The validated-principal cache of API keys (L09, section 2): a key that was found, matched and is usable is kept for
/// <see cref="AccessOptions.KeyCacheLifetime"/> by the SHA-256 of the value presented, so that a busy key does not read its
/// row on every request. Revoking a key removes it here and publishes <see cref="ApiKeyRevoked"/>, which the relay of every
/// host, this one's included, receives and removes it from its own cache: a revoked key is refused everywhere at once, not
/// when the entries end.
/// </summary>
internal sealed class ApiKeyPrincipalCache(AccessOptions options, TimeProvider clock, IServiceProvider services)
{
    private readonly ConcurrentDictionary<string, (ValidatedKey Key, DateTimeOffset Until)> _entries = new(StringComparer.Ordinal);

    /// <summary>The name of this host's subscription to revocations: its own, so that every host receives each one.</summary>
    public string Subscription { get; } = $"access.api_keys.{Environment.MachineName}.{Environment.ProcessId}.{IdFactory.System.NewGuid():N}";

    /// <summary>How many keys are held, for the tests.</summary>
    public int Count => _entries.Count;

    /// <summary>The key cached for a presented value's hash, if it is held and its entry has not ended.</summary>
    public ValidatedKey? Find(string presentedHash)
    {
        if (!_entries.TryGetValue(presentedHash, out var entry))
        {
            return null;
        }

        if (clock.GetUtcNow() < entry.Until)
        {
            return entry.Key;
        }

        _entries.TryRemove(new KeyValuePair<string, (ValidatedKey, DateTimeOffset)>(presentedHash, entry));
        return null;
    }

    /// <summary>Keeps a validated key for the cache's lifetime.</summary>
    public void Remember(string presentedHash, ValidatedKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (options.KeyCacheLifetime > TimeSpan.Zero)
        {
            _entries[presentedHash] = (key, clock.GetUtcNow() + options.KeyCacheLifetime);
        }
    }

    /// <summary>Forgets the key of a prefix on this host.</summary>
    public void Forget(string prefix)
    {
        foreach (var entry in _entries.Where(entry => string.Equals(entry.Value.Key.Prefix, prefix, StringComparison.Ordinal)))
        {
            _entries.TryRemove(entry);
        }
    }

    /// <summary>Forgets the key here and tells every other host to, through the event bus when the host has one.</summary>
    public async Task InvalidateAsync(string prefix, CancellationToken cancellationToken)
    {
        Forget(prefix);
        if (services.GetService<IEventBus>() is { } bus)
        {
            await bus.PublishAsync(
                new IntegrationEvent
                {
                    Id = IdFactory.System.NewGuid().ToString("N"),
                    Type = ApiKeyRevoked.EventType,
                    OccurredAt = clock.GetUtcNow(),
                    Payload = JsonSerializer.Serialize(new ApiKeyRevoked(prefix), JsonSerializerOptions.Web),
                },
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Applies a revocation received from the bus; other events are ignored.</summary>
    public void Receive(IntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.Type == ApiKeyRevoked.EventType
            && JsonSerializer.Deserialize<ApiKeyRevoked>(integrationEvent.Payload, JsonSerializerOptions.Web) is { Prefix: { Length: > 0 } prefix })
        {
            Forget(prefix);
        }
    }
}

/// <summary>Takes the revocations of every host off the bus, under this host's own subscription, for its key cache.</summary>
// The bus is found when the relay starts, after the plugins have been checked; a host without one has nothing to relay.
internal sealed partial class ApiKeyRevocationRelay(IServiceProvider services, ApiKeyPrincipalCache cache, ILogger<ApiKeyRevocationRelay> logger) : IHostedService
{
    private IAsyncDisposable? _subscription;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (services.GetService<IEventBus>() is not { } bus)
        {
            return Task.CompletedTask;
        }

        _subscription = bus.Subscribe(cache.Subscription, (integrationEvent, _) =>
        {
            try
            {
                cache.Receive(integrationEvent);
            }
            catch (JsonException exception)
            {
                LogUnreadable(logger, exception);
            }

            return Task.CompletedTask;
        });
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_subscription is not null)
        {
            await _subscription.DisposeAsync().ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A key revocation could not be read; the key stays cached until its entry ends.")]
    private static partial void LogUnreadable(ILogger logger, Exception exception);
}
