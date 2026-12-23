using Prism.Agents.Tenancy;

namespace Prism.Agents;

/// <summary>Where the runtime finds an agent (design 04, section 2.2; AGT-16, STA-16). It is the only way the runtime reaches a definition. It
/// holds several versions of one agent, so that a new build keeps the versions that still have runs to resume.</summary>
public interface IAgentCatalog
{
    /// <summary>The definitions registered at start-up, every version of each.</summary>
    IReadOnlyList<AgentDescriptor> Registered { get; }

    /// <summary>Finds a version of an agent: a definition registered at start-up wins, then the sources in the order they were added.</summary>
    /// <param name="name">The agent's name.</param>
    /// <param name="version">The version; the current one when null.</param>
    /// <param name="tenant">The tenant that asks.</param>
    /// <param name="ct">Cancels the lookup.</param>
    /// <returns>The agent, or null when there is no such agent or version.</returns>
    /// <exception cref="AgentConfigurationException">A source supplied a definition that is not valid, or whose version is recorded with
    /// another configuration.</exception>
    ValueTask<AgentDescriptor?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct);
}
