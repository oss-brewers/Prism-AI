using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Tenancy;
using Prism.Gateway.Hosting;

namespace Prism.Agents.Security;

/// <summary>Fetches secrets from the host's <see cref="ISecretProvider"/> when they are needed, and keeps each no longer than
/// <c>Prism:Agents:Secrets:MaxAge</c>, keyed by the tenant and the reference (design 09, section 7; SEC-4, SEC-12): a rotated credential takes
/// effect after at most that age, with no restart. It holds <see cref="SecretValue"/>s, which print as a mask, and never a revealed string; a
/// caller reveals the value in the call that needs it. A tenant's reference is fetched in that tenant's scope only, and the deployment's
/// (no tenant) in its own: one tenant's secret is never returned for another, nor for an id that differs only in case.</summary>
/// <remarks>The provider is the host's: by default Prism Gateway's over .NET configuration, which <c>AddPrismGateway</c> registers, so that a
/// host registers one provider for both. A host with none cannot fetch a secret, and the error says what to register.</remarks>
internal sealed class SecretCache(IServiceProvider services, IOptions<PrismAgentsOptions> options, TimeProvider time)
{
    private readonly ConcurrentDictionary<(string? Tenant, string Name), Entry> _entries = new();

    /// <summary>The value behind a reference, from the cache while it is younger than the maximum age, else from the provider.</summary>
    public async ValueTask<SecretValue> GetAsync(SecretReference reference, TenantId? tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var key = (tenant?.Value, reference.Name);
        var now = time.GetUtcNow();
        if (_entries.TryGetValue(key, out var entry) && now - entry.FetchedAt < options.Value.Secrets.MaxAge)
        {
            return entry.Value;
        }

        var provider = services.GetService<ISecretProvider>() ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid,
            $"The secret '{reference.Name}' is needed, and no ISecretProvider is registered. Call AddPrismGateway, whose provider reads .NET configuration, or register the host's own."));
        var value = await provider.GetAsync(reference, tenant, ct);
        _entries[key] = new Entry(value, now);
        return value;
    }

    /// <summary>Drops every value kept, such as when a tenant is deleted.</summary>
    /// <param name="tenant">The tenant whose values are dropped; the deployment's when null.</param>
    public void Forget(TenantId? tenant)
    {
        foreach (var key in _entries.Keys.Where(k => string.Equals(k.Tenant, tenant?.Value, StringComparison.Ordinal)))
        {
            _entries.TryRemove(key, out _);
        }
    }

    private sealed record Entry(SecretValue Value, DateTimeOffset FetchedAt);
}
