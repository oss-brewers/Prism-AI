using Prism.Agents.Tools;
using static Prism.Agents.Configuration.ConfigurationErrors;

namespace Prism.Agents.Configuration;

/// <summary>Validates <c>Prism:Agents:Secrets</c> and <c>Prism:Agents:Tools</c> (design 09, sections 2 and 7).</summary>
internal static class SecurityOptionsValidator
{
    public const string SecretsSection = PrismAgentsOptions.SectionName + ":Secrets";

    public const string ToolsSection = PrismAgentsOptions.SectionName + ":Tools";

    public static IEnumerable<ConfigurationError> CollectSecrets(SecretsOptions? options, string prefix)
    {
        if (options is null)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, prefix, "The section is empty.", "Remove the null value, or give the section its settings.");
        }
        else if (options.MaxAge <= TimeSpan.Zero || options.MaxAge > TimeSpan.FromDays(1))
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.MaxAge)), $"The maximum age is {Show(options.MaxAge)}, which is not above zero and at most a day.",
                "Set it above zero and at most 1.00:00:00, such as 00:05:00, so that a rotated credential takes effect without a restart (SEC-12).");
        }
    }

    public static IEnumerable<ConfigurationError> CollectTools(ToolsOptions? options, string prefix)
    {
        if (options is null)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, prefix, "The section is empty.", "Remove the null value, or give the section its settings.");
            yield break;
        }

        if (!Enum.IsDefined(options.MaxRisk))
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.MaxRisk)), $"The risk class is {Show(options.MaxRisk)}, which is not a class.",
                "Set it to ReadOnly, StateChanging or Destructive.");
        }

        if (options.Allowed?.Any(string.IsNullOrWhiteSpace) == true)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.Allowed)), "The list has an empty name.", "Name each tool the deployment permits.");
        }

        if (options.HostedTools is null)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.HostedTools)), "The list is null.", "Leave it empty to permit no hosted tool, or list the kinds.");
        }
        else
        {
            foreach (var unknown in options.HostedTools.Where(k => !Enum.IsDefined(k)).Distinct())
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.HostedTools)), $"The kind {Show(unknown)} is not a hosted tool.",
                    $"Use {string.Join(", ", Enum.GetNames<HostedToolKind>())}.");
            }
        }

        if (options.DefaultTimeout <= TimeSpan.Zero || options.DefaultTimeout > TimeSpan.FromHours(1))
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.DefaultTimeout)), $"The timeout is {Show(options.DefaultTimeout)}, which is not above zero and at most an hour.",
                "Set it above zero and at most 01:00:00, such as 00:01:00 (design 06, section 4.2).");
        }
    }
}
