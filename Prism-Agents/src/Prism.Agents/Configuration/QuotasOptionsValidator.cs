using static Prism.Agents.Configuration.ConfigurationErrors;

namespace Prism.Agents.Configuration;

/// <summary>Validates <c>Prism:Agents:Quotas</c> (design 09, section 3): a default limit and a ceiling on concurrent runs are not negative, the
/// default is not above the ceiling, and the warning fraction is above 0 and at most 1.</summary>
internal static class QuotasOptionsValidator
{
    public const string Section = PrismAgentsOptions.SectionName + ":Quotas";

    public static IEnumerable<ConfigurationError> Collect(QuotasOptions? options, string prefix)
    {
        if (options is null)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, prefix, "The section is empty.", "Remove the null value, or give the section its settings.");
            yield break;
        }

        if (options.DefaultConcurrentRuns is < 0)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.DefaultConcurrentRuns)),
                $"The limit is {Show(options.DefaultConcurrentRuns)}, which is negative.", "Set it to zero or more, or remove it for no limit.");
        }

        if (options.MaxConcurrentRuns is < 0)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.MaxConcurrentRuns)),
                $"The ceiling is {Show(options.MaxConcurrentRuns)}, which is negative.", "Set it to zero or more, or remove it to use DefaultConcurrentRuns as the ceiling.");
        }
        else if (options.MaxConcurrentRuns is { } ceiling && options.DefaultConcurrentRuns is { } fallback && fallback > ceiling)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.DefaultConcurrentRuns)),
                $"The default limit is {Show(fallback)}, above the ceiling MaxConcurrentRuns ({Show(ceiling)}).", "Set DefaultConcurrentRuns to the ceiling or lower, or raise MaxConcurrentRuns.");
        }

        if (!(options.WarningFraction is > 0 and <= 1))
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.WarningFraction)),
                $"The fraction is {Show(options.WarningFraction)}, which is not above 0 and at most 1.", "Set it between 0 and 1, such as 0.8.");
        }
    }
}
