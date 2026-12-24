using System.Net;
using Prism.Agents.Conformance.Net;
using Prism.Agents.Net;
using Prism.Agents.Security;

namespace Prism.Agents.Tests.Net;

/// <summary>WP-2.6: <c>TCK-GUARD</c> on the outbound guard of Prism-Agents (design 06, section 8; exit criterion 3 of phase 2).</summary>
[Trait("Category", "Conformance")]
public sealed class OutboundGuardConformance() : OutboundGuardConformanceTests<OutboundGuardConformance.GuardFixture>(new GuardFixture())
{
    /// <summary>The guard's factory over the limits and the resolver of each case.</summary>
    public sealed class GuardFixture : IOutboundGuardFixture
    {
        public IGuardedHttpClientFactory CreateFactory(OutboundHttpOptions options, Func<string, CancellationToken, ValueTask<IPAddress[]>>? resolve = null) =>
            new GuardedHttpClientFactory(options, resolve);
    }
}
