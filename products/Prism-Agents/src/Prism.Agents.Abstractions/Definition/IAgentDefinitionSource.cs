using Prism.Agents.Tenancy;

namespace Prism.Agents;

/// <summary>Supplies definitions that were not registered at start-up, such as agents stored in a database (design 04, section 2.2;
/// PLT-13). A source promises what a durable run needs: a version never changes, and it answers after a restart on every instance (STA-16).</summary>
public interface IAgentDefinitionSource
{
    /// <summary>Finds a version of an agent.</summary>
    /// <param name="name">The agent's name.</param>
    /// <param name="version">The version; the source's current one when null.</param>
    /// <param name="tenant">The tenant that asks.</param>
    /// <param name="ct">Cancels the lookup.</param>
    /// <returns>The definition, or null when the source has no such agent or version.</returns>
    ValueTask<AgentDefinition?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct);
}
