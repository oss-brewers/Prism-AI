using Prism.Agents.Tenancy;

namespace Prism.Agents.Security;

/// <summary>Destroys the keys a key provider holds for a tenant, when the tenant is deleted (design 02, section 10; TEN-8). A key provider over a
/// key service implements it, beside <see cref="IKeyProvider"/>, and the deletion of a tenant calls it after the tenant's rows are gone, so that
/// no copy of its content, in a backup or elsewhere, can be read again. A provider that derives its keys, such as the development provider,
/// holds none and need not implement it.</summary>
public interface ITenantKeyEraser
{
    /// <summary>Destroys every key of the tenant.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="ct">Cancels the erasure.</param>
    /// <returns>A task that completes when no key of the tenant is held.</returns>
    ValueTask EraseTenantKeysAsync(TenantId tenant, CancellationToken ct);
}
