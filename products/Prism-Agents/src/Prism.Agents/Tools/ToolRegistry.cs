using Microsoft.Extensions.AI;

namespace Prism.Agents.Tools;

/// <summary>Builds an agent's tool set from what its builder was given (design 06, section 1; WP-2.1): the functions added one by one, and the
/// tools of each provider as the provider describes them. A provider's tool joins the set with its descriptor and a function that stands for it
/// until a run creates the real one (<see cref="ProvidedToolFunction"/>). The descriptors are immutable values, so the set the configuration
/// hash reads is the set that runs. The checks of the set (a duplicate name, a schema that is not an object, a risk class that is not one) are
/// the definition validator's, made on every definition however it was made.</summary>
internal static class ToolRegistry
{
    /// <summary>The bindings of an agent's tools, in the order they were added, and the errors of the providers.</summary>
    /// <param name="tools">The functions added one by one.</param>
    /// <param name="providers">The providers, each with the names of its tools to take; every tool it describes when null.</param>
    /// <returns>The bindings and the errors.</returns>
    public static (IReadOnlyList<ToolBinding> Tools, IReadOnlyList<ConfigurationError> Errors) Build(IReadOnlyList<ToolBinding> tools,
        IReadOnlyList<(IToolProvider Provider, IReadOnlyList<string>? Names)> providers)
    {
        var bindings = new List<ToolBinding>(tools);
        var errors = new List<ConfigurationError>();
        foreach (var (provider, names) in providers)
        {
            IReadOnlyList<ToolDescriptor> described;
            try
            {
                described = provider.Describe() ?? [];
            }
            catch (Exception exception)
            {
                errors.Add(new(AgentErrorCodes.ToolInvalid, $"Tools[{provider.Name}]", $"The tool provider '{provider.Name}' could not describe its tools: {exception.Message}",
                    "Fix the provider, or remove it from the agent."));
                continue;
            }

            foreach (var name in names?.Where(n => !described.Any(d => string.Equals(d.Name, n, StringComparison.Ordinal))) ?? [])
            {
                errors.Add(new(AgentErrorCodes.ToolInvalid, $"Tools[{name}]", $"The tool provider '{provider.Name}' has no tool '{name}'.",
                    $"Name one of: {string.Join(", ", described.Select(d => d.Name))}."));
            }

            foreach (var descriptor in described.Where(d => names is null || names.Contains(d.Name, StringComparer.Ordinal)))
            {
                bindings.Add(new ToolBinding(new ProvidedToolFunction(provider, descriptor), descriptor));
            }
        }

        return (bindings, errors);
    }

    /// <summary>The provider's function of a tool, among those it created for a run: the one of the tool's name.</summary>
    /// <param name="created">The functions the provider created.</param>
    /// <param name="tool">The tool's name.</param>
    /// <returns>The function, or null when the provider did not create it.</returns>
    public static AIFunction? Match(IReadOnlyList<AIFunction> created, string tool) =>
        created.FirstOrDefault(f => string.Equals(f.Name, tool, StringComparison.Ordinal));
}
