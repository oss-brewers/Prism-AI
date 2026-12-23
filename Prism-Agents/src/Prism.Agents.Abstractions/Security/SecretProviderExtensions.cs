using Prism.Agents.Tenancy;
using Prism.Gateway.Hosting;

namespace Prism.Agents.Security;

/// <summary>Reads secrets through the host's <see cref="ISecretProvider"/> (design 09, section 7; SEC-4). Prism-Agents uses Prism Gateway's
/// interface, its <see cref="SecretReference"/> and its <see cref="SecretValue"/>, so that a host registers one provider for both; by default
/// it is the provider that <c>AddPrismGateway</c> registers over .NET configuration.</summary>
public static class SecretProviderExtensions
{
    /// <summary>Fetches a secret for a tenant, or for the deployment. A tenant's reference resolves in that tenant's own scope and nowhere
    /// else; tenant identifiers are compared exactly.</summary>
    /// <param name="provider">The host's provider.</param>
    /// <param name="reference">The reference; never a value.</param>
    /// <param name="tenant">The tenant; null for a reference of the deployment's configuration.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The value, which prints as a mask.</returns>
    public static ValueTask<SecretValue> GetAsync(this ISecretProvider provider, SecretReference reference, TenantId? tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(reference);
        return provider.GetAsync(reference, tenant?.Value, ct);
    }
}
