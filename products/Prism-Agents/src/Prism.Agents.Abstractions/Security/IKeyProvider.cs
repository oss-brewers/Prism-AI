using Prism.Agents.Tenancy;

namespace Prism.Agents.Security;

/// <summary>The data keys that encrypt content at rest (design 02, section 9; design 09, section 9; NFR-SEC-4). Encryption is on when the host
/// registers one. The provider decides whether tenants share a key, and how long it keeps a retired key: content written under a key stays
/// readable for as long as <see cref="GetKeyAsync"/> returns it. A provider backed by a key service should cache what it returns, since a
/// store asks for the current key once for every write.</summary>
public interface IKeyProvider
{
    /// <summary>The key that new content is written under. A new key id is used for writes from the moment the provider returns it.</summary>
    /// <param name="tenant">The tenant whose content is written.</param>
    /// <param name="purpose">What the key protects; <see cref="ContentProtector.KeyPurpose"/> for content.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The current key.</returns>
    ValueTask<DataKey> GetCurrentKeyAsync(TenantId tenant, string purpose, CancellationToken ct);

    /// <summary>The key that wrote a value, by the id the value's envelope names.</summary>
    /// <param name="tenant">The tenant whose content is read.</param>
    /// <param name="purpose">What the key protects.</param>
    /// <param name="keyId">The key's id.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The key, or null when the provider does not hold it (any more).</returns>
    ValueTask<DataKey?> GetKeyAsync(TenantId tenant, string purpose, string keyId, CancellationToken ct);
}
