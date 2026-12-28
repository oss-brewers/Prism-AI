using System.Security.Cryptography;
using System.Text;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Security;

namespace PrismRag.Testing.Plugins;

/// <summary>
/// An event bus in memory. Every subscription name gets each event once; handlers that subscribe under the
/// same name share the events between them. A handler that fails gets the event again, up to a limit, after
/// which the event is set aside in <see cref="Undelivered"/>. Delivery happens inside the publish call.
/// </summary>
public sealed class InMemoryEventBus : IEventBus
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Group> _groups = new(StringComparer.Ordinal);
    private readonly List<(string Subscription, IntegrationEvent Event)> _undelivered = [];

    /// <summary>How many times an event is handed to a subscription before it is set aside.</summary>
    public int MaximumDeliveryAttempts { get; init; } = 5;

    /// <summary>The events that were published, in order.</summary>
    public IList<IntegrationEvent> Published { get; } = [];

    /// <summary>The events a subscription failed to handle after every attempt.</summary>
    public IReadOnlyList<(string Subscription, IntegrationEvent Event)> Undelivered
    {
        get
        {
            lock (_gate)
            {
                return [.. _undelivered];
            }
        }
    }

    /// <inheritdoc />
    public async Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        Group[] groups;
        lock (_gate)
        {
            Published.Add(integrationEvent);
            groups = [.. _groups.Values];
        }

        foreach (var group in groups)
        {
            var delivered = false;
            for (var attempt = 1; attempt <= MaximumDeliveryAttempts && !delivered; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (group.Next() is not { } handler)
                {
                    break;
                }

                try
                {
                    await handler(integrationEvent, cancellationToken).ConfigureAwait(false);
                    delivered = true;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // The handler failed: the event is handed out again, to whichever handler is next.
                }
            }

            if (!delivered && group.HasHandlers)
            {
                lock (_gate)
                {
                    _undelivered.Add((group.Name, integrationEvent));
                }
            }
        }
    }

    /// <inheritdoc />
    public IAsyncDisposable Subscribe(string subscription, Func<IntegrationEvent, CancellationToken, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subscription);
        ArgumentNullException.ThrowIfNull(handler);

        lock (_gate)
        {
            if (!_groups.TryGetValue(subscription, out var group))
            {
                _groups[subscription] = group = new Group(subscription);
            }

            group.Add(handler);
            return new Unsubscribe(() => group.Remove(handler));
        }
    }

    private sealed class Group(string name)
    {
        private readonly List<Func<IntegrationEvent, CancellationToken, Task>> _handlers = [];
        private int _next;

        public string Name { get; } = name;

        public bool HasHandlers
        {
            get
            {
                lock (_handlers)
                {
                    return _handlers.Count > 0;
                }
            }
        }

        public void Add(Func<IntegrationEvent, CancellationToken, Task> handler)
        {
            lock (_handlers)
            {
                _handlers.Add(handler);
            }
        }

        public void Remove(Func<IntegrationEvent, CancellationToken, Task> handler)
        {
            lock (_handlers)
            {
                _handlers.Remove(handler);
            }
        }

        public Func<IntegrationEvent, CancellationToken, Task>? Next()
        {
            lock (_handlers)
            {
                return _handlers.Count == 0 ? null : _handlers[_next++ % _handlers.Count];
            }
        }
    }

    private sealed class Unsubscribe(Action action) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            action();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// A lease provider in memory, with time taken from a <see cref="TimeProvider"/>. A lease that is not renewed
/// expires, and every grant carries a fencing token larger than any before it.
/// </summary>
public sealed class InMemoryLeaseProvider(TimeProvider? timeProvider = null) : ILeaseProvider
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Lease> _held = new(StringComparer.Ordinal);
    private long _fencing;

    /// <inheritdoc />
    public Task<ILease?> TryAcquireAsync(string resource, TimeSpan ttl, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            if (_held.TryGetValue(resource, out var current) && current.ExpiresAt > now)
            {
                return Task.FromResult<ILease?>(null);
            }

            var lease = new Lease(this, resource, ++_fencing, now + ttl);
            _held[resource] = lease;
            return Task.FromResult<ILease?>(lease);
        }
    }

    private bool IsHeld(Lease lease)
    {
        lock (_gate)
        {
            return _held.TryGetValue(lease.Resource, out var current) && ReferenceEquals(current, lease) && lease.ExpiresAt > _timeProvider.GetUtcNow();
        }
    }

    private bool Renew(Lease lease, TimeSpan ttl)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            if (!_held.TryGetValue(lease.Resource, out var current) || !ReferenceEquals(current, lease) || lease.ExpiresAt <= now)
            {
                return false;
            }

            lease.ExpiresAt = now + ttl;
            return true;
        }
    }

    private void Release(Lease lease)
    {
        lock (_gate)
        {
            if (_held.TryGetValue(lease.Resource, out var current) && ReferenceEquals(current, lease))
            {
                _held.Remove(lease.Resource);
            }
        }
    }

    private sealed class Lease(InMemoryLeaseProvider owner, string resource, long fencingToken, DateTimeOffset expiresAt) : ILease
    {
        public string Resource { get; } = resource;

        public long FencingToken { get; } = fencingToken;

        public DateTimeOffset ExpiresAt { get; set; } = expiresAt;

        public bool IsHeld => owner.IsHeld(this);

        public Task<bool> RenewAsync(TimeSpan ttl, CancellationToken cancellationToken) => Task.FromResult(owner.Renew(this, ttl));

        public Task ReleaseAsync(CancellationToken cancellationToken)
        {
            owner.Release(this);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            owner.Release(this);
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// A secret store in memory. Secrets are encrypted with AES-GCM under a key that exists only in this
/// process, so what the store holds is never the plaintext, and rotating the key re-encrypts everything.
/// </summary>
public sealed class InMemorySecretStore : ISecretStore, IDisposable
{
    private const int NonceLength = 12;
    private const int TagLength = 16;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Sealed> _secrets = new(StringComparer.Ordinal);
    private byte[] _key = RandomNumberGenerator.GetBytes(32);
    private long _references;

    /// <summary>The number of times the key was rotated.</summary>
    public int KeyVersion { get; private set; } = 1;

    /// <summary>What the store holds for each secret: the ciphertext, never the value.</summary>
    public IReadOnlyList<byte[]> StoredPayloads
    {
        get
        {
            lock (_gate)
            {
                return [.. _secrets.Values.Select(secret => (byte[])secret.Ciphertext.Clone())];
            }
        }
    }

    /// <summary>The number of secrets the store holds for a workspace, or for the platform when none is given.</summary>
    /// <param name="workspace">The workspace, as its scope names it.</param>
    public int CountFor(string? workspace)
    {
        var prefix = $"mem:{workspace ?? "platform"}:";
        lock (_gate)
        {
            return _secrets.Keys.Count(reference => reference.StartsWith(prefix, StringComparison.Ordinal));
        }
    }

    /// <inheritdoc />
    public Task<SecretRef> StoreAsync(SecretScope scope, string name, string value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            // The scope is part of the reference, so the same name in two workspaces is two secrets.
            var owner = scope.Workspace?.ToString() ?? "platform";
            var reference = new SecretRef($"mem:{owner}:{name}:{++_references}");
            _secrets[reference.Value] = Seal(value);
            return Task.FromResult(reference);
        }
    }

    /// <inheritdoc />
    public Task<string> RevealAsync(SecretRef reference, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return _secrets.TryGetValue(reference.Value ?? string.Empty, out var secret)
                ? Task.FromResult(Open(secret))
                : throw new PermanentPortException("There is no secret for this reference: it was deleted, or it was never stored here.");
        }
    }

    /// <inheritdoc />
    public Task DeleteAsync(SecretRef reference, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _secrets.Remove(reference.Value ?? string.Empty);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RotateKeysAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var values = _secrets.ToDictionary(pair => pair.Key, pair => Open(pair.Value), StringComparer.Ordinal);
            CryptographicOperations.ZeroMemory(_key);
            _key = RandomNumberGenerator.GetBytes(32);
            KeyVersion++;

            foreach (var (reference, value) in values)
            {
                _secrets[reference] = Seal(value);
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose() => CryptographicOperations.ZeroMemory(_key);

    private Sealed Seal(string value)
    {
        var plaintext = Encoding.UTF8.GetBytes(value);
        var nonce = RandomNumberGenerator.GetBytes(NonceLength);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagLength];

        using var aes = new AesGcm(_key, TagLength);
        aes.Encrypt(nonce, plaintext, ciphertext, tag);
        return new Sealed(nonce, ciphertext, tag);
    }

    private string Open(Sealed secret)
    {
        var plaintext = new byte[secret.Ciphertext.Length];
        using var aes = new AesGcm(_key, TagLength);
        aes.Decrypt(secret.Nonce, secret.Ciphertext, secret.Tag, plaintext);
        return Encoding.UTF8.GetString(plaintext);
    }

    private sealed record Sealed(byte[] Nonce, byte[] Ciphertext, byte[] Tag);
}
