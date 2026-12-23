namespace Prism.Agents.Definition;

/// <summary>An agent registered with <c>AddAgent</c>: how to make its definition when the catalogue is built, from the host's services and the
/// deployment's default limits.</summary>
internal sealed class AgentRegistration(string? name, Func<IServiceProvider, RunLimits, RunLimits?, (AgentDefinition? Definition, IReadOnlyList<ConfigurationError> Errors)> create)
{
    /// <summary>The agent's name, where known before the definition is made.</summary>
    public string? Name { get; } = name;

    /// <summary>Makes the definition and its errors, from the services, the default limits and the ceiling.</summary>
    public Func<IServiceProvider, RunLimits, RunLimits?, (AgentDefinition? Definition, IReadOnlyList<ConfigurationError> Errors)> Create { get; } = create;
}
