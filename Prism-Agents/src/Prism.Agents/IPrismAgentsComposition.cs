using Microsoft.Extensions.Configuration;

namespace Prism.Agents;

/// <summary>A host's composition of Prism-Agents, in one place that the host and the command-line tool both call (design 11, section 10;
/// WP-8.5): the stores, the key provider and the redactor, the sandbox providers, the authoriser, the tenant resolver and the agents the host
/// registers. The host calls it after <c>AddPrismAgents</c>; <c>prism-agents</c> loads the host's assembly named by <c>--host</c>, creates the
/// one public type that implements this interface with its parameterless constructor, and calls it on a container of its own, which it never
/// starts. A command that needs what only the host knows, such as <c>content rekey</c> with the host's key provider or <c>sandbox probe</c> with
/// its providers, then works with exactly what the host's runs work with.</summary>
public interface IPrismAgentsComposition
{
    /// <summary>Adds the host's registrations to the builder.</summary>
    /// <param name="agents">The builder that <c>AddPrismAgents</c> returned.</param>
    /// <param name="configuration">The host's configuration.</param>
    void Compose(PrismAgentsBuilder agents, IConfiguration configuration);
}
