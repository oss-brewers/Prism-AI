using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Tenancy;
using Prism.Gateway.Conformance;
using Prism.Gateway.Hosting;

namespace Prism.Agents.Tests.Secrets;

/// <summary>WP-3.7: Prism Gateway's suite for <see cref="ISecretProvider"/>, the interface Prism-Agents shares with it, run through Prism-Agents'
/// secret cache over a provider that scopes each tenant's secrets exactly: the cache keeps the scopes apart, case included, and never answers
/// the deployment's secret for a tenant's reference (threat T4). One interface, one suite; Prism-Agents publishes none of its own.</summary>
[Trait("Category", "Conformance")]
public sealed class SecretCacheConformanceTests : SecretProviderConformance
{
    protected override ValueTask<ISecretProvider> CreateProviderAsync(string tenantA, string tenantB)
    {
        var scoped = new ScopedProvider(new Dictionary<(string?, string), string>
        {
            [(null, "shared")] = DeploymentValue,
            [(tenantA, "own")] = TenantAValue,
        });
        return ValueTask.FromResult<ISecretProvider>(new ThroughCache(SecretRotationTests.Cache(scoped, new FakeTimeProvider(), TimeSpan.FromMinutes(5))));
    }

    private sealed class ScopedProvider(Dictionary<(string?, string), string> values) : ISecretProvider
    {
        public ValueTask<SecretValue> GetAsync(SecretReference reference, string? tenant, CancellationToken ct) =>
            values.TryGetValue((tenant, reference.Name), out var value)
                ? ValueTask.FromResult(new SecretValue(value))
                : throw new KeyNotFoundException($"No secret '{reference.Name}' in the scope '{tenant ?? "deployment"}'.");
    }

    private sealed class ThroughCache(Security.SecretCache cache) : ISecretProvider
    {
        public ValueTask<SecretValue> GetAsync(SecretReference reference, string? tenant, CancellationToken ct) =>
            cache.GetAsync(reference, TenantId.TryParse(tenant, out var id) ? id : tenant is null ? null : throw new ArgumentException("not a tenant id", nameof(tenant)), ct);
    }
}
