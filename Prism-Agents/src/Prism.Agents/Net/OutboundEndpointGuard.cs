using System.Net;
using Microsoft.Extensions.Options;
using Prism.Gateway.Hosting;

namespace Prism.Agents.Net;

/// <summary>The outbound guard behind Prism Gateway's <see cref="IEndpointGuard"/> (design 06, section 8), so that the model endpoints a tenant
/// names and the runtime's own destinations are judged by one rule: a host registers it with the gateway's <c>UseEndpointGuard&lt;OutboundEndpointGuard&gt;()</c>.
/// An endpoint is refused for its scheme, TLS and credentials as the guard refuses an address, and a resolved address unless it is public or its
/// host is allowed by <c>Prism:Agents:Http:Outbound</c> for every purpose or for the purpose <c>model</c>. Unlike Prism Gateway's <c>PublicEndpointGuard</c> it does not restrict the port.</summary>
/// <param name="options">The settings of Prism-Agents.</param>
public sealed class OutboundEndpointGuard(IOptions<PrismAgentsOptions> options) : IEndpointGuard
{
    private readonly OutboundGuard _guard = Guard((options ?? throw new ArgumentNullException(nameof(options))).Value.Http.Outbound);

    /// <summary>The purpose whose allow-list a tenant's model endpoint is judged by: <c>model</c>, in
    /// <c>Prism:Agents:Http:Outbound:AllowedHostsByPurpose</c>, beside the hosts every purpose may reach.</summary>
    public const string Purpose = "model";

    private static OutboundGuard Guard(Security.OutboundHttpOptions outbound) => new(outbound, allowedHosts: outbound.AllowedHostsFor(Purpose));

    /// <inheritdoc />
    public ValueTask<EndpointVerdict> CheckEndpointAsync(string tenant, Uri endpoint, CancellationToken ct)
    {
        try
        {
            _guard.CheckUri(endpoint);
        }
        catch (Security.OutboundBlockedException refused)
        {
            return ValueTask.FromResult(EndpointVerdict.Deny(refused.Message));
        }

        return ValueTask.FromResult(IPAddress.TryParse(endpoint.DnsSafeHost, out var literal) ? CheckAddress(tenant, endpoint, literal) : EndpointVerdict.Allow);
    }

    /// <inheritdoc />
    public EndpointVerdict CheckAddress(string tenant, Uri endpoint, IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return _guard.Allows(endpoint.IdnHost, address) ? EndpointVerdict.Allow : EndpointVerdict.Deny("the endpoint resolves to an address that is not public");
    }
}
