using static Prism.Agents.Configuration.ConfigurationErrors;

namespace Prism.Agents.Configuration;

/// <summary>Validates <c>Prism:Agents:Telemetry</c> (design 11, sections 2, 3 and 5): the section is present and the resume mode is one of its
/// values.</summary>
internal static class TelemetryOptionsValidator
{
    public const string Section = PrismAgentsOptions.SectionName + ":Telemetry";

    public static IEnumerable<ConfigurationError> Collect(TelemetryOptions? options, string prefix)
    {
        if (options is null)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, prefix, "The section is empty.", "Remove the null value, or give the section its settings.");
            yield break;
        }

        if (!Enum.IsDefined(options.ResumeMode))
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.ResumeMode)),
                $"The resume mode is {Show((int)options.ResumeMode)}, which is not a mode.", "Set it to Continue or Link.");
        }
    }
}
