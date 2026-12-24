using Prism.Agents.Security;

namespace Prism.Agents;

/// <summary>The HTTP settings of Prism-Agents, under <c>Prism:Agents:Http</c> (design 06, section 8).</summary>
public sealed class HttpOptions
{
    /// <summary>The outbound guard's limits (<c>Prism:Agents:Http:Outbound</c>).</summary>
    public OutboundHttpOptions Outbound { get; set; } = new();
}
