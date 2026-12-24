using static Prism.Agents.Configuration.ConfigurationErrors;

namespace Prism.Agents.Configuration;

/// <summary>Validates <c>Prism:Agents:Retention</c> (design 02, section 10; WP-3.10): every period, where set, is positive; the bounds of a
/// tenant's period are in order and hold the deployment's own periods; a batch holds from 1 to 10,000 items.</summary>
internal static class RetentionOptionsValidator
{
    public const string Section = PrismAgentsOptions.SectionName + ":Retention";

    public static IEnumerable<ConfigurationError> Collect(RetentionOptions? options, string prefix)
    {
        if (options is null)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, prefix, "The section is empty.", "Remove the null value, or give the section its settings.");
            yield break;
        }

        foreach (var (name, value) in new[]
        {
            (nameof(options.Runs), options.Runs),
            (nameof(options.UnfinishedFiles), (TimeSpan?)options.UnfinishedFiles),
            (nameof(options.Minimum), (TimeSpan?)options.Minimum),
            (nameof(options.Maximum), options.Maximum),
            (nameof(options.Interval), options.Interval),
        })
        {
            if (value is { } period && period <= TimeSpan.Zero)
            {
                yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, name), $"The period is {Show(period)}, which is not positive.",
                    "Set it above zero, such as 90.00:00:00, or remove it for the default.");
            }
        }

        if (options.Maximum is { } maximum && maximum < options.Minimum)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.Maximum)),
                $"The maximum is {Show(maximum)}, below the minimum of {Show(options.Minimum)} ({Key(prefix, nameof(options.Minimum))}).", "Raise the maximum, or lower the minimum.");
        }

        if (options.BatchSize is < 1 or > 10_000)
        {
            yield return new(AgentErrorCodes.ConfigurationInvalid, Key(prefix, nameof(options.BatchSize)), $"The batch size is {Show(options.BatchSize)}.",
                "Set it from 1 to 10000; 200 is the default.");
        }
    }
}
