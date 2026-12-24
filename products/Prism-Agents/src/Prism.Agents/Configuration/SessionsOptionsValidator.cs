using static Prism.Agents.Configuration.ConfigurationErrors;

namespace Prism.Agents.Configuration;

/// <summary>Validates <c>Prism:Agents:Sessions</c> (design 07, section 2): a retention, where set, is positive.</summary>
internal static class SessionsOptionsValidator
{
    public const string Section = PrismAgentsOptions.SectionName + ":Sessions";

    public static IEnumerable<ConfigurationError> Collect(SessionsOptions? options, string prefix)
    {
        if (options is null)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, prefix, "The section is empty.", "Remove the null value, or give the section its settings.");
            yield break;
        }

        if (options.Retention is { } retention && retention <= TimeSpan.Zero)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.Retention)),
                $"The retention is {Show(retention)}, which is not positive.", "Set it above zero, such as 30.00:00:00, or remove it to keep sessions until they are deleted.");
        }
    }
}
