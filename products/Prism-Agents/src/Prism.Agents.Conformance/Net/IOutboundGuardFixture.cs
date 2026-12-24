using System.Net;
using Prism.Agents.Security;

namespace Prism.Agents.Conformance.Net;

/// <summary>What a guard implementation supplies to run <c>TCK-GUARD</c> (design 06, section 8): a factory of guarded clients over the limits
/// given and, so that a case can make a name resolve as it needs, over a resolver of the case's own.</summary>
public interface IOutboundGuardFixture
{
    /// <summary>Makes a factory of guarded clients.</summary>
    /// <param name="options">The limits.</param>
    /// <param name="resolve">Resolves a host name; the system's resolver when null.</param>
    /// <returns>The factory.</returns>
    IGuardedHttpClientFactory CreateFactory(OutboundHttpOptions options, Func<string, CancellationToken, ValueTask<IPAddress[]>>? resolve = null);
}
