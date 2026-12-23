using System.Text;

namespace Prism.Agents;

/// <summary>The configuration, or an agent's definition, is not valid. Every error is listed together, not the first only (design 01,
/// section 7; EXT-3).</summary>
public sealed class AgentConfigurationException : AgentException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="errors">Every error found; at least one.</param>
    /// <param name="agent">The agent whose definition is invalid, or null for the host's options.</param>
    public AgentConfigurationException(IReadOnlyList<ConfigurationError> errors, string? agent = null)
        : base(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid, Describe(errors, agent)))
    {
        Errors = errors;
        Agent = agent;
    }

    /// <summary>The agent whose definition is invalid, or null for the host's options.</summary>
    public string? Agent { get; }

    /// <summary>Every error found.</summary>
    public IReadOnlyList<ConfigurationError> Errors { get; }

    private static string Describe(IReadOnlyList<ConfigurationError> errors, string? agent)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count == 0)
        {
            throw new ArgumentException("A configuration exception lists at least one error.", nameof(errors));
        }

        var text = new StringBuilder(agent is null ? "The configuration of Prism-Agents is not valid" : $"The definition of the agent '{agent}' is not valid");
        text.Append(errors.Count == 1 ? ": 1 error." : $": {errors.Count} errors.");
        foreach (var error in errors)
        {
            text.Append('\n').Append("- ").Append(error);
        }

        return text.ToString();
    }
}
